using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;

namespace RnHuntarr.Transcode;

/// <summary>VENC-03: one of HandBrake's built-in presets, as <c>HandBrakeCLI --preset-list</c> lists it.</summary>
public sealed record HandBrakePreset(string Category, string Name, string Description)
{
    /// <summary>The container the output is written in: Matroska for HandBrake's Matroska and Production presets, else MP4.</summary>
    // shortcut: guessed from the category and name, not read from the preset; read the preset's FileFormat if a preset is ever mislabelled.
    public string Container => Category is "Matroska" or "Production" || Name.Contains("MKV", StringComparison.OrdinalIgnoreCase)
        || Name.Contains("WebM", StringComparison.OrdinalIgnoreCase) ? "mkv" : "mp4";

    /// <summary>VENC-13: the hardware encoder family a preset needs (from its name: NVENC, QSV, VCN, MF, VideoToolbox), or null for software.</summary>
    public string? Hardware => Name.Split(' ') switch
    {
        var w when w.Contains("NVENC") => "nvenc",
        var w when w.Contains("QSV") => "qsv",
        var w when w.Contains("VCN") => "vce",
        var w when w.Contains("MF") => "mf",
        var w when w.Contains("VideoToolbox") => "vt",
        _ => null,
    };
}

/// <summary>VENC-02: runs HandBrakeCLI (HANDBRAKE_PATH, else from PATH) to encode Sonarr and Radarr files. Virtual so tests can stand in for it.</summary>
public partial class HandBrake(IConfiguration config)
{
    private string Exe => config["HANDBRAKE_PATH"] ?? "HandBrakeCLI";
    private IReadOnlyList<HandBrakePreset>? _presets;
    private string? _version;

    /// <summary>HandBrake's version line ("HandBrake 1.7.2"), read once (HandBrakeCLI starts slowly); null when it isn't installed.</summary>
    public virtual async Task<string?> Version(CancellationToken ct)
    {
        if (_version is not null) return _version;
        try
        {
            var (code, output, error) = await Ffmpeg.Run(Exe, ["--version"], ct);
            // "HandBrake has exited." comes first; the version line is "HandBrake 1.7.2"
            return _version = code == 0 ? VersionLine().Match(output + "\n" + error) is { Success: true } m ? m.Value.Trim() : null : null;
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    [GeneratedRegex(@"^HandBrake \d[^\r\n]*", RegexOptions.Multiline)]
    private static partial Regex VersionLine();

    /// <summary>
    /// VENC-13: the hardware encoder families HandBrake can use here (nvenc, qsv, vce, mf, vt), from <c>--help</c>, which lists only the
    /// encoders it found at start; read once.
    /// </summary>
    public virtual async Task<IReadOnlySet<string>> HardwareEncoders(CancellationToken ct)
    {
        if (_hardware is not null) return _hardware;
        return await Help(ct) is { } help ? _hardware = HardwareIn(help) : new HashSet<string>();
    }

    private IReadOnlySet<string>? _hardware;
    private string? _help;

    /// <summary>HandBrake's <c>--help</c>, read once; null when it isn't installed.</summary>
    private async Task<string?> Help(CancellationToken ct)
    {
        if (_help is not null) return _help;
        try
        {
            var (_, output, error) = await Ffmpeg.Run(Exe, ["--help"], ct);
            return _help = output + "\n" + error;
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    /// <summary>VENC-19: whether <paramref name="preset"/> encodes on an NVIDIA GPU and this HandBrake (1.7 or newer) can decode there too.</summary>
    public virtual async Task<bool> DecodesOnGpu(string preset, CancellationToken ct) =>
        new HandBrakePreset("", preset, "").Hardware == "nvenc" && await Help(ct) is { } help && NvdecIn(help);

    public static bool NvdecIn(string help) => help.Contains("--enable-hw-decoding", StringComparison.Ordinal) && help.Contains("'nvdec'", StringComparison.Ordinal);

    public static IReadOnlySet<string> HardwareIn(string help) =>
        EncoderName().Matches(help).Select(m => m.Groups[1].Value.ToLowerInvariant()).ToHashSet();

    [GeneratedRegex(@"^\s+(nvenc|qsv|vce|mf|vt)_\w+\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex EncoderName();

    /// <summary>VENC-03: HandBrake's own presets, read once; empty when HandBrakeCLI isn't installed.</summary>
    public virtual async Task<IReadOnlyList<HandBrakePreset>> Presets(CancellationToken ct)
    {
        if (_presets is not null) return _presets;
        try
        {
            var (code, output, error) = await Ffmpeg.Run(Exe, ["--preset-list"], ct);
            var presets = ParsePresets(error + "\n" + output); // HandBrakeCLI lists them on stderr
            if (code == 0 && presets.Count > 0) _presets = presets;
            return presets;
        }
        catch (Win32Exception)
        {
            return [];
        }
    }

    /// <summary>
    /// Runs HandBrakeCLI with <c>--json</c> progress, at low priority (<c>nice -n 10</c> on Linux) so the server stays responsive;
    /// with <paramref name="progress"/>, reports how far it got, 0–1.
    /// </summary>
    public virtual async Task Encode(IReadOnlyList<string> args, Action<double>? progress, CancellationToken ct)
    {
        var json = new JsonProgress();
        List<string> all = OperatingSystem.IsWindows() ? ["--json", .. args] : ["-n", "10", Exe, "--json", .. args];
        var (code, _, error) = await Ffmpeg.Run(OperatingSystem.IsWindows() ? Exe : "nice", all, ct,
            line => { if (progress is not null && (json.Read(line) ?? Progress(line)) is { } p) progress(p); });
        if (code != 0) throw new EncodeException($"HandBrake failed: {ErrorFrom(error)}");
    }

    /// <summary>The reason in HandBrake's log: its last few error lines (without timestamps), else its last line.</summary>
    public static string ErrorFrom(string log)
    {
        var lines = log.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => Timestamp().Replace(l, "")).Where(l => l.Length > 0 && !Noise().IsMatch(l)).ToList();
        var errors = lines.Where(l => ErrorLine().IsMatch(l)).Distinct().TakeLast(3).ToList();
        return errors.Count > 0 ? string.Join(" ", errors) : lines.LastOrDefault() ?? "no details";
    }

    [GeneratedRegex(@"^\[\d{2}:\d{2}:\d{2}\]\s*")]
    private static partial Regex Timestamp();

    // Logged on every run: a missing NVIDIA library, and each decoder's (usually zero) error count.
    [GeneratedRegex(@"^Cannot load lib|\b0 decoder errors|not available on this system")]
    private static partial Regex Noise();

    [GeneratedRegex(@"error|invalid|fail|no title found|unable|cannot|not found", RegexOptions.IgnoreCase)]
    private static partial Regex ErrorLine();

    /// <summary>
    /// VENC-02: reads <c>--json</c> progress, one line at a time: <c>"Progress": 0.42</c> inside a <c>"Working"</c> block, with that
    /// block's <c>Pass</c> and <c>PassCount</c> (two-pass encodes run the bar twice otherwise).
    /// </summary>
    public sealed partial class JsonProgress
    {
        private string? _section;
        private int _pass = 1, _passes = 1;

        public double? Read(string line)
        {
            var m = JsonLine().Match(line);
            if (!m.Success) return null;
            var (key, value) = (m.Groups[1].Value, m.Groups[2].Value);
            if (value == "{")
            {
                _section = key;
                return null;
            }
            if (_section != "Working") return null;
            switch (key)
            {
                case "Pass" when int.TryParse(value, out var p): _pass = Math.Max(p, 1); break;
                case "PassCount" when int.TryParse(value, out var n): _passes = Math.Max(n, 1); break;
                case "Progress" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var x):
                    return Math.Clamp((Math.Min(_pass, _passes) - 1 + x) / _passes, 0, 1);
            }
            return null;
        }

        [GeneratedRegex(@"^\s*""(\w+)""\s*:\s*(\{|-?[\d.]+(?:[eE][-+]?\d+)?)")]
        private static partial Regex JsonLine();
    }

    /// <summary>
    /// Reads <c>--preset-list</c>: a category at the margin ending in "/", each preset name indented 4 spaces, its description
    /// indented 8 (possibly over several lines). Log lines ("[12:00:00] …") are skipped.
    /// </summary>
    public static IReadOnlyList<HandBrakePreset> ParsePresets(string text)
    {
        var presets = new List<HandBrakePreset>();
        string? category = null;
        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            var line = raw.TrimEnd();
            var indent = line.Length - line.TrimStart().Length;
            var value = line.Trim();
            if (value.Length == 0) continue;
            if (indent == 0) category = value.EndsWith('/') ? value.TrimEnd('/') : null;
            else if (category is null) continue;
            else if (indent < 8) presets.Add(new(category, value, ""));
            else if (presets.Count > 0 && presets[^1].Category == category)
                presets[^1] = presets[^1] with { Description = (presets[^1].Description + " " + value).Trim() };
        }
        return presets;
    }

    /// <summary>How far an encode is, 0–1, from one line of HandBrakeCLI's output ("Encoding: task 1 of 2, 45.67 % (…)").</summary>
    public static double? Progress(string line) =>
        ProgressLine().Match(line) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var task) && int.TryParse(m.Groups[2].Value, out var tasks)
            && tasks > 0 && double.TryParse(m.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct)
            ? Math.Clamp((task - 1 + pct / 100) / tasks, 0, 1) : null;

    [GeneratedRegex(@"Encoding: task (\d+) of (\d+), ([\d.]+) %")]
    private static partial Regex ProgressLine();

    /// <summary>VENC-09: <paramref name="options"/> adds every audio track and every subtitle track (none burned into the picture).</summary>
    public static List<string> Args(string source, string output, string preset, string container, string? options = null)
    {
        List<string> args = ["-i", source, "-o", output, "--preset", preset, "-f", container == "mkv" ? "av_mkv" : "av_mp4"];
        var opts = (options ?? "").Split(',');
        if (opts.Contains(AllAudio)) args.Add("--all-audio");
        if (opts.Contains(AllSubtitles)) args.AddRange(["--all-subtitles", "--subtitle-burned=none"]);
        if (opts.Contains(GpuDecode)) args.AddRange(["--enable-hw-decoding", "nvdec"]);
        return args;
    }

    public const string AllAudio = "all-audio", AllSubtitles = "all-subtitles", GpuDecode = "gpu-decode";

    /// <summary>VENC-19: a job's options with or without decoding on the GPU.</summary>
    public static string? WithGpuDecode(string? options, bool on) =>
        string.Join(',', (options ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Where(o => o != GpuDecode).Concat(on ? [GpuDecode] : [])) is { Length: > 0 } o ? o : null;

    public static string? Options(Data.GeneralSettings s) =>
        string.Join(',', new[] { s.VideoAllAudio ? AllAudio : null, s.VideoAllSubtitles ? AllSubtitles : null }.OfType<string>()) is { Length: > 0 } o ? o : null;
}
