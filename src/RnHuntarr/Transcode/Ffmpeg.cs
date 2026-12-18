using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace RnHuntarr.Transcode;

public sealed class EncodeException(string message) : Exception(message);

/// <summary>ENC-01: runs ffmpeg and ffprobe (FFMPEG_PATH / FFPROBE_PATH, else from PATH). Virtual so tests can stand in for it.</summary>
public class Ffmpeg(IConfiguration config)
{
    private string FfmpegExe => config["FFMPEG_PATH"] ?? "ffmpeg";
    private string FfprobeExe => config["FFPROBE_PATH"] ?? "ffprobe";

    /// <summary>ffmpeg's version line, or null when it isn't installed.</summary>
    public virtual async Task<string?> Version(CancellationToken ct)
    {
        try
        {
            var (code, output, _) = await Run(FfmpegExe, ["-hide_banner", "-version"], ct);
            return code == 0 ? output.Split('\n')[0].Trim() : null;
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    /// <summary>The codec of the file's first audio stream, e.g. flac, alac, mp3.</summary>
    public virtual async Task<string> Codec(string path, CancellationToken ct)
    {
        var (code, output, error) = await Run(FfprobeExe,
            ["-v", "error", "-select_streams", "a:0", "-show_entries", "stream=codec_name", "-of", "default=nw=1:nk=1", path], ct);
        var codec = output.Trim();
        return code == 0 && codec.Length > 0 ? codec : throw new EncodeException($"ffprobe can't read the file: {LastLine(error)}");
    }

    /// <summary>ENC-25: the first audio stream's sample rate and channel count.</summary>
    public virtual async Task<(int Rate, int Channels)> AudioShape(string path, CancellationToken ct)
    {
        var (code, output, error) = await Run(FfprobeExe,
            ["-v", "error", "-select_streams", "a:0", "-show_entries", "stream=sample_rate,channels", "-of", "default=nw=1", path], ct);
        int? Value(string name) => output.Split('\n', StringSplitOptions.TrimEntries).FirstOrDefault(l => l.StartsWith(name + "=", StringComparison.Ordinal)) is { } line
            && int.TryParse(line.AsSpan(name.Length + 1), out var n) ? n : null;
        return code == 0 && Value("sample_rate") is { } rate && Value("channels") is { } channels ? (rate, channels)
            : throw new EncodeException($"ffprobe can't read the file's sample rate: {LastLine(error)}");
    }

    /// <summary>LIB-35: an encoded copy's resolution ("1920x1080") and first video and audio codecs; nulls when ffprobe can't tell.</summary>
    // CACHE (§8): the movie page probes its encoded copy on every view; a file that hasn't changed answers the same.
    // shortcut: never trimmed; one small entry per encoded copy viewed since start-up.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Path, long Size, DateTime Modified), (string?, string?, string?)> _videoInfo = new();

    public virtual async Task<(string? Resolution, string? Video, string? Audio)> VideoInfo(string path, CancellationToken ct)
    {
        try
        {
            var file = new FileInfo(path);
            var key = (path, file.Exists ? file.Length : -1, file.Exists ? file.LastWriteTimeUtc : default);
            if (_videoInfo.TryGetValue(key, out var known)) return known;
            var (code, output, _) = await Run(FfprobeExe,
                ["-v", "error", "-show_entries", "stream=codec_type,codec_name,width,height", "-of", "json", path], ct);
            if (code != 0) return default; // not remembered: the file may be mid-write
            return _videoInfo[key] = ParseVideoInfo(output);
        }
        catch (Exception e) when (e is Win32Exception or System.Text.Json.JsonException)
        {
            return default;
        }
    }

    public static (string? Resolution, string? Video, string? Audio) ParseVideoInfo(string json)
    {
        var streams = System.Text.Json.JsonDocument.Parse(json).RootElement.GetProperty("streams").EnumerateArray().ToList();
        string? Prop(System.Text.Json.JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.ToString() : null;
        var video = streams.FirstOrDefault(e => Prop(e, "codec_type") == "video");
        var audio = streams.FirstOrDefault(e => Prop(e, "codec_type") == "audio");
        var hasVideo = video.ValueKind == System.Text.Json.JsonValueKind.Object;
        return (hasVideo && Prop(video, "width") is { } w && Prop(video, "height") is { } h ? $"{w}x{h}" : null,
            hasVideo ? Prop(video, "codec_name") : null,
            audio.ValueKind == System.Text.Json.JsonValueKind.Object ? Prop(audio, "codec_name") : null);
    }

    /// <summary>ENC-10: the file's length, for the progress bar; null when ffprobe can't tell.</summary>
    public virtual async Task<TimeSpan?> Duration(string path, CancellationToken ct)
    {
        try
        {
            var (code, output, _) = await Run(FfprobeExe, ["-v", "error", "-show_entries", "format=duration", "-of", "default=nw=1:nk=1", path], ct);
            return code == 0 && double.TryParse(output.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s > 0
                ? TimeSpan.FromSeconds(s) : null;
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    /// <summary>Runs ffmpeg; with <paramref name="progress"/>, reports how far it got (ffmpeg's <c>-progress</c> output).</summary>
    public virtual async Task Encode(IReadOnlyList<string> args, Action<TimeSpan>? progress, CancellationToken ct)
    {
        var (code, _, error) = progress is null
            ? await Run(FfmpegExe, args, ct)
            : await Run(FfmpegExe, ["-progress", "pipe:1", "-nostats", .. args], ct, line => { if (Progress(line) is { } t) progress(t); });
        if (code != 0) throw new EncodeException($"ffmpeg failed: {LastLine(error)}");
    }

    /// <summary>The time encoded so far, from one line of ffmpeg's <c>-progress</c> output (<c>out_time_us=…</c>).</summary>
    public static TimeSpan? Progress(string line) =>
        line.StartsWith("out_time_us=", StringComparison.Ordinal) && long.TryParse(line.AsSpan(12), out var us) && us >= 0
            ? TimeSpan.FromMicroseconds(us) : null;

    private static async Task<string> Lines(StreamReader reader, Action<string> onLine)
    {
        while (await reader.ReadLineAsync(CancellationToken.None) is { } line) onLine(line);
        return "";
    }

    private static string LastLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "no details";

    /// <summary>Runs a tool to the end; cancelling kills it.</summary>
    internal static async Task<(int Code, string Output, string Error)> Run(string exe, IEnumerable<string> args, CancellationToken ct,
        Action<string>? onLine = null)
    {
        var start = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var p = Process.Start(start) ?? throw new Win32Exception($"Can't start {exe}.");
        var output = onLine is null ? p.StandardOutput.ReadToEndAsync(CancellationToken.None) : Lines(p.StandardOutput, onLine);
        var error = p.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* already gone */ }
            throw;
        }
        return (p.ExitCode, await output, await error);
    }
}
