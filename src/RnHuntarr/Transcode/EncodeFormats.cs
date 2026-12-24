namespace RnHuntarr.Transcode;

public sealed record EncodeQuality(string Label, string[] Args);

/// <summary>A target format: its ffmpeg codec name (as ffprobe reports it), encoder arguments and quality presets.</summary>
public sealed record EncodeFormat(string Label, string Extension, string Codec, string[] Args, bool KeepsCover,
    IReadOnlyDictionary<string, EncodeQuality> Qualities);

/// <summary>ENC-01: the formats the Encoding settings offer; the first quality of each is its default.</summary>
public static class EncodeFormats
{
    public static readonly IReadOnlyDictionary<string, EncodeFormat> All = new Dictionary<string, EncodeFormat>
    {
        ["flac"] = new("FLAC", ".flac", "flac", ["-c:a", "flac"], true, new Dictionary<string, EncodeQuality>
        {
            ["8"] = new("Level 8 (smallest)", ["-compression_level", "8"]),
            ["5"] = new("Level 5 (faster)", ["-compression_level", "5"]),
        }),
        // ENC-25
        ["alac"] = new("ALAC (Apple Lossless, .m4a)", ".m4a", "alac", ["-c:a", "alac"], true, new Dictionary<string, EncodeQuality>
        {
            ["lossless"] = new("Lossless", []),
        }),
        ["mp3"] = new("MP3", ".mp3", "mp3", ["-c:a", "libmp3lame", "-id3v2_version", "3"], true, new Dictionary<string, EncodeQuality>
        {
            ["v0"] = new("VBR V0 (~245 kbps)", ["-q:a", "0"]),
            ["320"] = new("CBR 320 kbps", ["-b:a", "320k"]),
            ["256"] = new("CBR 256 kbps", ["-b:a", "256k"]),
            ["192"] = new("CBR 192 kbps", ["-b:a", "192k"]),
            ["v2"] = new("VBR V2 (~190 kbps)", ["-q:a", "2"]),
        }),
        ["aac"] = new("AAC (.m4a)", ".m4a", "aac", ["-c:a", "aac"], true, new Dictionary<string, EncodeQuality>
        {
            ["256"] = new("256 kbps", ["-b:a", "256k"]),
            ["320"] = new("320 kbps", ["-b:a", "320k"]),
            ["192"] = new("192 kbps", ["-b:a", "192k"]),
            ["128"] = new("128 kbps", ["-b:a", "128k"]),
        }),
        // ffmpeg's Ogg muxer can't carry cover art, so Opus and Vorbis files lose it (Lidarr can still show the album's cover).
        ["opus"] = new("Opus", ".opus", "opus", ["-c:a", "libopus"], false, new Dictionary<string, EncodeQuality>
        {
            ["192"] = new("192 kbps", ["-b:a", "192k"]),
            ["160"] = new("160 kbps", ["-b:a", "160k"]),
            ["256"] = new("256 kbps", ["-b:a", "256k"]),
            ["128"] = new("128 kbps", ["-b:a", "128k"]),
            ["96"] = new("96 kbps", ["-b:a", "96k"]),
        }),
        ["vorbis"] = new("Ogg Vorbis", ".ogg", "vorbis", ["-c:a", "libvorbis"], false, new Dictionary<string, EncodeQuality>
        {
            ["q8"] = new("Quality 8 (~256 kbps)", ["-q:a", "8"]),
            ["q7"] = new("Quality 7 (~224 kbps)", ["-q:a", "7"]),
            ["q6"] = new("Quality 6 (~192 kbps)", ["-q:a", "6"]),
            ["q10"] = new("Quality 10 (~500 kbps)", ["-q:a", "10"]),
            ["q5"] = new("Quality 5 (~160 kbps)", ["-q:a", "5"]),
            ["q4"] = new("Quality 4 (~128 kbps)", ["-q:a", "4"]),
        }),
    };

    /// <summary>Extensions that may hold lossless audio; .m4a may be ALAC or AAC, so ffprobe decides (ENC-03).</summary>
    public static readonly HashSet<string> LosslessExtensions = new([".flac", ".m4a", ".wav", ".aif", ".aiff", ".ape", ".wv", ".tta"],
        StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> LosslessCodecs = ["flac", "alac", "ape", "wavpack", "tta", "mlp", "truehd"];

    public static bool IsLossless(string codec) => codec.StartsWith("pcm_", StringComparison.Ordinal) || LosslessCodecs.Contains(codec);

    /// <summary>ENC-26: a file that is plainly lossy, by its extension and Lidarr's quality name ("AAC-256" tells an .m4a from ALAC).</summary>
    public static bool IsLossyFile(string path, string? lidarrQuality) =>
        !LosslessExtensions.Contains(Path.GetExtension(path)) || (IsM4a(path) && lidarrQuality?.StartsWith("AAC", StringComparison.OrdinalIgnoreCase) == true);

    private static bool IsM4a(string path) => Path.GetExtension(path).Equals(".m4a", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// ENC-26: whether a file RnHuntarr didn't encode is in the format and quality already, going by Lidarr's quality name. A quality
    /// Lidarr doesn't name, or only estimates (Opus, Vorbis), counts as a match. Lidarr names every VBR MP3 V0 and any odd AAC bitrate VBR.
    /// </summary>
    public static bool Matches(string path, string? lidarrQuality, string formatKey, string quality)
    {
        if (!Path.GetExtension(path).Equals(All[formatKey].Extension, StringComparison.OrdinalIgnoreCase)) return false;
        var name = lidarrQuality ?? "";
        bool Is(string prefix) => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        return formatKey switch
        {
            "alac" => Is("ALAC"), // an unnamed .m4a may be AAC: ffprobe decides (ENC-03)
            "aac" => !Is("ALAC") && (!Is("AAC-") || Is("AAC-VBR") || Is($"AAC-{quality}")),
            "mp3" => !Is("MP3-") || Is(quality.StartsWith('v') ? "MP3-VBR" : $"MP3-{quality}"),
            _ => true,
        };
    }

    /// <summary>The first audio stream, its tags and (where the container allows) the first cover picture.</summary>
    /// <summary>ENC-03: the hidden temp file beside the original that ffmpeg writes to.</summary>
    public static string TempFor(string source, EncodeFormat format) =>
        Path.Combine(Path.GetDirectoryName(source)!, $".{Path.GetFileNameWithoutExtension(source)}.rnh-encoding{format.Extension}");

    /// <summary>ENC-09: a job's command line, quoted for a POSIX shell; null when its format or quality is unknown, the backup it read is deleted, or it removes tracks and hasn't run one.</summary>
    public static string? Command(Data.EncodeJob job) =>
        Data.EncodeJob.Removals.Contains(job.Format) ? job.Options
        : job.App != Data.ArrApp.Lidarr
            ? job.OutputPath is { } o ? CommandLine("HandBrakeCLI", HandBrake.Args(job.SourcePath, o, job.Quality, job.Format, job.Options)) : null
        : All.TryGetValue(job.Format, out var f) && f.Qualities.TryGetValue(job.Quality, out var q)
            && (job.Message == Encoder.FromBackup ? job.BackupPath : job.SourcePath) is { } input // ENC-30: no backup path once it's deleted
            ? CommandLine("ffmpeg", FfmpegArgs(input, TempFor(job.SourcePath, f), f, q, job.Options))
            : null;

    public static string CommandLine(string tool, IEnumerable<string> args) => $"{tool} {string.Join(' ', args.Select(Quote))}";

    private static string Quote(string a) =>
        a.Length > 0 && a.All(c => char.IsAsciiLetterOrDigit(c) || "-_.:/=?,+@%".Contains(c)) ? a : $"'{a.Replace("'", "'\\''")}'";

    private const string SixteenBit = "16bit", Stereo = "stereo", Rate = "rate=";

    /// <summary>ENC-25: the settings' audio limits as a job keeps them; 16-bit only means something for a lossless format.</summary>
    public static string? Options(Data.GeneralSettings s) => Join(
        s.EncodingMaxRate > 0 ? $"{Rate}{s.EncodingMaxRate}" : null,
        s.EncodingSixteenBit && IsLossless(All[s.EncodingFormat].Codec) ? SixteenBit : null,
        s.EncodingStereo ? Stereo : null);

    /// <summary>
    /// ENC-25: the limits that change this file: never a higher sample rate or more channels than it has. 88.2 and 176.4 kHz go to
    /// 44.1 kHz, an exact fraction, under either limit.
    /// </summary>
    public static string? Fit(string? options, int rate, int channels) => Join([.. (options ?? "").Split(',').Select(o =>
        o.StartsWith(Rate, StringComparison.Ordinal)
            ? int.Parse(o[Rate.Length..]) is var max && rate <= max ? null : $"{Rate}{(rate % 44100 == 0 ? 44100 : max)}"
            : o == Stereo && channels <= 2 ? null : o)]);

    private static string? Join(params string?[] parts) =>
        string.Join(',', parts.Where(p => !string.IsNullOrEmpty(p))) is { Length: > 0 } o ? o : null;

    /// <summary>The filter, not -ar: ffmpeg then still resamples to a rate the encoder takes (Opus has no 44.1 kHz).</summary>
    private static string? Filter(string? options)
    {
        var set = (options ?? "").Split(',');
        var resample = string.Join(':', new[] { set.FirstOrDefault(o => o.StartsWith(Rate, StringComparison.Ordinal))?[Rate.Length..],
            set.Contains(SixteenBit) ? "osf=s16:dither_method=triangular" : null }.OfType<string>());
        return string.Join(',', new[] { set.Contains(Stereo) ? "aformat=channel_layouts=stereo" : null,
            resample.Length > 0 ? "aresample=" + resample : null }.OfType<string>()) is { Length: > 0 } f ? f : null;
    }

    public static List<string> FfmpegArgs(string source, string output, EncodeFormat format, EncodeQuality quality, string? options = null)
    {
        List<string> args = ["-hide_banner", "-nostdin", "-loglevel", "error", "-y", "-i", source, "-map", "0:a:0", "-map_metadata", "0"];
        if (format.KeepsCover) args.AddRange(["-map", "0:v:0?", "-c:v", "copy", "-disposition:v:0", "attached_pic"]);
        args.AddRange(format.Args);
        args.AddRange(quality.Args);
        if (Filter(options) is { } filter) args.AddRange(["-af", filter]);
        args.Add(output);
        return args;
    }
}
