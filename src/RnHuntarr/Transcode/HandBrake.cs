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
}

/// <summary>VENC-02: runs HandBrakeCLI (HANDBRAKE_PATH, else from PATH) to encode Sonarr and Radarr files. Virtual so tests can stand in for it.</summary>
public partial class HandBrake(IConfiguration config)
{
    private string Exe => config["HANDBRAKE_PATH"] ?? "HandBrakeCLI";
    private IReadOnlyList<HandBrakePreset>? _presets;

    /// <summary>HandBrake's version line ("HandBrake 1.7.2"), or null when it isn't installed.</summary>
    public virtual async Task<string?> Version(CancellationToken ct)
    {
        try
        {
            var (code, output, _) = await Ffmpeg.Run(Exe, ["--version"], ct);
            return code == 0 ? output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("HandBrake", StringComparison.Ordinal)) : null;
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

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

    /// <summary>Runs HandBrakeCLI; with <paramref name="progress"/>, reports how far it got, 0–1.</summary>
    public virtual async Task Encode(IReadOnlyList<string> args, Action<double>? progress, CancellationToken ct)
    {
        var (code, _, error) = await Ffmpeg.Run(Exe, args, ct, line => { if (progress is not null && Progress(line) is { } p) progress(p); });
        if (code != 0)
            throw new EncodeException($"HandBrake failed: {error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "no details"}");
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

    public static List<string> Args(string source, string output, string preset, string container) =>
        ["-i", source, "-o", output, "--preset", preset, "-f", container == "mkv" ? "av_mkv" : "av_mp4"];
}
