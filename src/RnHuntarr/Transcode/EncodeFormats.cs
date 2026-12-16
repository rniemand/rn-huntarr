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
        ["mp3"] = new("MP3", ".mp3", "mp3", ["-c:a", "libmp3lame", "-id3v2_version", "3"], true, new Dictionary<string, EncodeQuality>
        {
            ["v0"] = new("VBR V0 (~245 kbps)", ["-q:a", "0"]),
            ["320"] = new("CBR 320 kbps", ["-b:a", "320k"]),
            ["256"] = new("CBR 256 kbps", ["-b:a", "256k"]),
            ["192"] = new("CBR 192 kbps", ["-b:a", "192k"]),
        }),
        ["aac"] = new("AAC (.m4a)", ".m4a", "aac", ["-c:a", "aac"], true, new Dictionary<string, EncodeQuality>
        {
            ["256"] = new("256 kbps", ["-b:a", "256k"]),
            ["192"] = new("192 kbps", ["-b:a", "192k"]),
        }),
        // ffmpeg's Ogg muxer can't carry cover art, so Opus and Vorbis files lose it (Lidarr can still show the album's cover).
        ["opus"] = new("Opus", ".opus", "opus", ["-c:a", "libopus"], false, new Dictionary<string, EncodeQuality>
        {
            ["192"] = new("192 kbps", ["-b:a", "192k"]),
            ["160"] = new("160 kbps", ["-b:a", "160k"]),
            ["128"] = new("128 kbps", ["-b:a", "128k"]),
        }),
        ["vorbis"] = new("Ogg Vorbis", ".ogg", "vorbis", ["-c:a", "libvorbis"], false, new Dictionary<string, EncodeQuality>
        {
            ["q8"] = new("Quality 8 (~256 kbps)", ["-q:a", "8"]),
            ["q7"] = new("Quality 7 (~224 kbps)", ["-q:a", "7"]),
            ["q6"] = new("Quality 6 (~192 kbps)", ["-q:a", "6"]),
        }),
    };

    /// <summary>Extensions that may hold lossless audio; .m4a may be ALAC or AAC, so ffprobe decides (ENC-03).</summary>
    public static readonly HashSet<string> LosslessExtensions = new([".flac", ".m4a", ".wav", ".aif", ".aiff", ".ape", ".wv", ".tta"],
        StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> LosslessCodecs = ["flac", "alac", "ape", "wavpack", "tta", "mlp", "truehd"];

    public static bool IsLossless(string codec) => codec.StartsWith("pcm_", StringComparison.Ordinal) || LosslessCodecs.Contains(codec);

    /// <summary>Whether a file is worth queuing for <paramref name="format"/>: maybe lossless, and not plainly that format already.</summary>
    public static bool Candidate(string path, EncodeFormat format)
    {
        var ext = Path.GetExtension(path);
        return LosslessExtensions.Contains(ext) && (ext.Equals(".m4a", StringComparison.OrdinalIgnoreCase) || !ext.Equals(format.Extension, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The first audio stream, its tags and (where the container allows) the first cover picture.</summary>
    public static List<string> FfmpegArgs(string source, string output, EncodeFormat format, EncodeQuality quality)
    {
        List<string> args = ["-hide_banner", "-nostdin", "-loglevel", "error", "-y", "-i", source, "-map", "0:a:0", "-map_metadata", "0"];
        if (format.KeepsCover) args.AddRange(["-map", "0:v:0?", "-c:v", "copy", "-disposition:v:0", "attached_pic"]);
        args.AddRange(format.Args);
        args.AddRange(quality.Args);
        args.Add(output);
        return args;
    }
}
