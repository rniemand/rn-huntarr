using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace RnHuntarr.Transcode;

public sealed class EncodeException(string message) : Exception(message);

/// <summary>WATCH-11: an ffmpeg at work. Exited gives its exit code and last error line.</summary>
public interface IFfmpegRun
{
    Task<(int Code, string Error)> Exited { get; }
    void Kill();
}

/// <summary>ENC-01: runs ffmpeg and ffprobe (FFMPEG_PATH / FFPROBE_PATH, else from PATH). Virtual so tests can stand in for it.</summary>
public partial class Ffmpeg(IConfiguration config)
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

    /// <summary>WATCH-02: a video file's length and streams.</summary>
    public virtual async Task<Watch.MediaProbe> Probe(string path, CancellationToken ct)
    {
        var (code, output, error) = await Run(FfprobeExe, ["-v", "error", "-show_entries",
            "format=duration,start_time:stream=index,codec_type,codec_name,pix_fmt,color_transfer,field_order,width,height,sample_aspect_ratio:stream_disposition=default,attached_pic,forced,hearing_impaired,comment,visual_impaired:stream_tags=language,title:stream_side_data=side_data_type,dv_bl_signal_compatibility_id:chapter=start_time,end_time:chapter_tags=title", "-of", "json", $"file:{path}"], ct);
        return code == 0 ? ParseProbe(output) : throw new EncodeException($"ffprobe can't read the file: {LastLine(error)}");
    }

    /// <summary>SUBS-09: the time in seconds of the last picture of a file's video, read from <paramref name="from"/> on; null when there is none.</summary>
    public virtual async Task<double?> VideoEnd(string path, double from, CancellationToken ct)
    {
        var (code, output, error) = await Run(FfprobeExe, ["-v", "error", "-select_streams", "V:0", "-read_intervals", string.Create(CultureInfo.InvariantCulture, $"{from:0.###}%"),
            "-show_entries", "packet=pts_time", "-of", "csv=p=0", $"file:{path}"], ct);
        if (code != 0) throw new EncodeException($"ffprobe can't read the file: {LastLine(error)}");
        return output.Split('\n').Select(l => double.TryParse(l.Trim().TrimEnd(','), CultureInfo.InvariantCulture, out var t) ? t : (double?)null).Max();
    }

    /// <summary>WATCH-43: a sound track's fingerprint (Chromaprint), a number for each <see cref="Watch.IntroFinder.Step"/>, of so many seconds from <paramref name="from"/> on.</summary>
    public virtual async Task<uint[]> Fingerprint(string path, int stream, double from, double seconds, CancellationToken ct)
    {
        var start = new ProcessStartInfo(FfmpegExe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in (string[])["-v", "error", "-nostdin", "-threads", "1", "-ss", from.ToString("0.###", CultureInfo.InvariantCulture), "-t", seconds.ToString("0.###", CultureInfo.InvariantCulture), "-i", $"file:{path}",
            "-map", $"0:{stream}", "-ac", "1", "-ar", "11025", "-f", "chromaprint", "-fp_format", "raw", "-"]) start.ArgumentList.Add(a);
        using var p = Process.Start(start) ?? throw new Win32Exception($"Can't start {FfmpegExe}.");
        using var bytes = new MemoryStream();
        var error = p.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await p.StandardOutput.BaseStream.CopyToAsync(bytes, ct);
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* already gone */ }
            throw;
        }
        if (p.ExitCode != 0) throw new EncodeException($"ffmpeg can't read its sound: {LastLine(await error)}");
        return System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(bytes.ToArray()).ToArray();
    }

    /// <summary>PLAY-40: how loud a song is as a whole, in LUFS (EBU R 128). Reads all of it.</summary>
    public virtual async Task<double> Loudness(string path, CancellationToken ct)
    {
        // framelog=verbose: not a line for every tenth of a second, only the summary
        var (code, _, error) = await Run(FfmpegExe, ["-hide_banner", "-nostats", "-v", "info", "-nostdin", "-threads", "1", "-i", $"file:{path}", "-map", "0:a:0", "-af", "ebur128=framelog=verbose", "-f", "null", "-"], ct);
        return code == 0 && ParseLoudness(error) is { } lufs ? lufs : throw new EncodeException($"ffmpeg can't measure it: {LastLine(error)}");
    }

    /// <summary>From the filter's summary: "Integrated loudness:" and under it "I:  -9.6 LUFS".</summary>
    public static double? ParseLoudness(string output) => IntegratedLoudness().Matches(output) is { Count: > 0 } all
        && double.TryParse(all[^1].Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var lufs) ? lufs : null;

    [System.Text.RegularExpressions.GeneratedRegex(@"\bI:\s*(-?\d+(?:\.\d+)?) LUFS")]
    private static partial System.Text.RegularExpressions.Regex IntegratedLoudness();

    /// <summary>LIB-79: everything the media info dialog shows of a video file.</summary>
    public virtual async Task<MediaDetails> Details(string path, CancellationToken ct)
    {
        var (code, output, error) = await Run(FfprobeExe, ["-v", "error", "-show_entries",
            "format=duration,bit_rate,format_long_name:stream=index,codec_type,codec_name,profile,pix_fmt,color_transfer,width,height,avg_frame_rate,channels,channel_layout,sample_rate,bit_rate:stream_disposition=default,attached_pic,forced,hearing_impaired,comment,visual_impaired:stream_tags=language,title,BPS,BPS-eng:stream_side_data=side_data_type,dv_bl_signal_compatibility_id", "-of", "json", $"file:{path}"], ct);
        return code == 0 ? ParseDetails(output) : throw new EncodeException($"ffprobe can't read the file: {LastLine(error)}");
    }

    public static MediaDetails ParseDetails(string json)
    {
        var probe = ParseProbe(json);
        var root = System.Text.Json.JsonDocument.Parse(json).RootElement;
        static string? Text(System.Text.Json.JsonElement e, params string[] path)
        {
            foreach (var name in path)
                if (!e.TryGetProperty(name, out e)) return null;
            return e.ToString();
        }
        static long Number(string? text) => long.TryParse(text, out var n) ? n : 0;
        static double Rate(string? fraction) => fraction?.Split('/') is [var a, var b] && Number(b) > 0 ? Math.Round((double)Number(a) / Number(b), 3) : 0;
        var streams = root.TryGetProperty("streams", out var all) ? all.EnumerateArray().ToList() : [];
        return new(Text(root, "format", "format_long_name"), probe.Duration, Number(Text(root, "format", "bit_rate")),
            [.. probe.Streams.Zip(streams).Where(x => x.First is { Picture: false, Type: "video" or "audio" or "subtitle" }).Select(x =>
            {
                var (s, e) = x;
                return new TrackDetails(s.Type, s.Codec, Text(e, "profile"), Subtitles.SubtitleFiles.Named(s.Language), s.Title, s.Default, s.Forced, s.Sdh, s.Extra,
                    s.Width, s.Height, Rate(Text(e, "avg_frame_rate")), s.PixelFormat is { } p && BitDepth().Match(p) is { Success: true } m ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : s.PixelFormat is null ? 0 : 8,
                    string.Join(", ", new[] { s.DolbyVision is null ? null : "Dolby Vision", s.Transfer switch { "smpte2084" => "HDR10", "arib-std-b67" => "HLG", _ => null } }.OfType<string>()),
                    (int)Number(Text(e, "channels")), Text(e, "channel_layout"), (int)Number(Text(e, "sample_rate")),
                    // Matroska has no bit rate of its own; mkvmerge writes it as a tag
                    Number(Text(e, "bit_rate") ?? Text(e, "tags", "BPS") ?? Text(e, "tags", "BPS-eng")));
            })]);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"p0?(\d+)(le|be)$")] // yuv420p10le, p010le
    private static partial System.Text.RegularExpressions.Regex BitDepth();

    public static Watch.MediaProbe ParseProbe(string json)
    {
        var root = System.Text.Json.JsonDocument.Parse(json).RootElement;
        static string? Text(System.Text.Json.JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.ToString() : null;
        static bool Flag(System.Text.Json.JsonElement e, string name) => e.TryGetProperty("disposition", out var d) && Text(d, name) == "1";
        static string? Tag(System.Text.Json.JsonElement e, string name) => e.TryGetProperty("tags", out var t) ? Text(t, name) : null;
        static int Size(System.Text.Json.JsonElement e, string name) => int.TryParse(Text(e, name), out var n) ? n : 0;
        static double Number(System.Text.Json.JsonElement e, string name) => double.TryParse(Text(e, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : 0;
        double Seconds(string name) => root.TryGetProperty("format", out var f) ? Number(f, name) : 0;
        return new(Seconds("duration"), root.TryGetProperty("streams", out var streams) ? [.. streams.EnumerateArray().Select(e => new Watch.MediaStream(
            e.GetProperty("index").GetInt32(), Text(e, "codec_type") ?? "", Text(e, "codec_name") ?? "", Text(e, "pix_fmt"), Text(e, "color_transfer"), Text(e, "field_order"),
            Flag(e, "default"), Flag(e, "attached_pic"), Size(e, "width"), Size(e, "height"), Tag(e, "language"), Tag(e, "title"),
            Flag(e, "forced"), Flag(e, "hearing_impaired"), Text(e, "sample_aspect_ratio"),
            e.TryGetProperty("side_data_list", out var side) ? side.EnumerateArray().Where(d => Text(d, "side_data_type")?.StartsWith("DOVI", StringComparison.Ordinal) == true)
                .Select(d => (int?)Size(d, "dv_bl_signal_compatibility_id")).FirstOrDefault() : null,
            Flag(e, "comment") || Flag(e, "visual_impaired") || Tag(e, "title") is { } title && (title.Contains("commentary", StringComparison.OrdinalIgnoreCase) || title.Contains("descripti", StringComparison.OrdinalIgnoreCase))))] : [])
        {
            Start = Seconds("start_time"),
            Chapters = root.TryGetProperty("chapters", out var chapters) ? [.. chapters.EnumerateArray().Select(c => new Watch.MediaChapter(Number(c, "start_time"), Number(c, "end_time"), Tag(c, "title")))] : [],
        };
    }

    /// <summary>WATCH-15: a text subtitle as WebVTT. Reads the whole file when it's a video.</summary>
    public virtual async Task<string> WebVtt(string path, int stream, CancellationToken ct)
    {
        var (code, output, error) = await Run(FfmpegExe, ["-v", "error", "-nostdin", "-i", $"file:{path}", "-map", $"0:{stream}", "-f", "webvtt", "pipe:1"], ct);
        return code == 0 ? output : throw new EncodeException($"This subtitle can't be read: {LastLine(error)}");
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

    /// <summary>SUBS-09: copies a video without some of its subtitle or (<paramref name="audio"/>) audio tracks; nothing is encoded. mkvmerge (MKVMERGE_PATH, else from PATH) does .mkv: ffmpeg would
    /// make its cover a video track. An .mp4 is ffmpeg's.</summary>
    public virtual async Task RemoveTracks(string path, string output, bool mkv, bool audio, Watch.MediaProbe probe, IReadOnlyList<int> tracks, Action<double> progress, CancellationToken ct)
    {
        var args = RemovalArgs(path, output, mkv, audio, probe, tracks);
        await (mkv ? Mkvmerge(args, progress, ct) : Encode(args, Share(probe, progress), ct));
    }

    private static Action<TimeSpan> Share(Watch.MediaProbe probe, Action<double> progress) =>
        t => { if (probe.Duration > 0) progress(Math.Clamp(t.TotalSeconds / probe.Duration, 0, 1)); };

    private async Task Mkvmerge(List<string> args, Action<double> progress, CancellationToken ct)
    {
        var error = "no details";
        var (code, _, _) = await Run(config["MKVMERGE_PATH"] ?? "mkvmerge", ["--gui-mode", .. args], ct, line =>
        {
            const string at = "#GUI#progress ", wrong = "#GUI#error ";
            if (line.StartsWith(at, StringComparison.Ordinal) && int.TryParse(line.AsSpan(at.Length).TrimEnd('%'), out var percent)) progress(percent / 100.0);
            else if (line.StartsWith(wrong, StringComparison.Ordinal)) error = line[wrong.Length..];
        });
        if (code is not (0 or 1)) throw new EncodeException($"mkvmerge failed: {error}"); // 1: done, with warnings
    }

    /// <summary>What <see cref="RemoveTracks"/> tells mkvmerge (.mkv) or ffmpeg.</summary>
    public static List<string> RemovalArgs(string path, string output, bool mkv, bool audio, Watch.MediaProbe probe, IReadOnlyList<int> tracks) => mkv
        ? ["--output", output, audio ? "--audio-tracks" : "--subtitle-tracks", $"!{string.Join(',', tracks)}", path]
        : ["-v", "error", "-nostdin", "-y", "-i", $"file:{path}", "-map", "0", .. tracks.SelectMany(t => new[] { "-map", $"-0:{t}" }), "-map", "-0:d", "-c", "copy",
            // the first -disposition: without one, ffmpeg turns the first subtitle left on by default
            "-disposition:v:0", probe.Video?.Default == false ? "0" : "default", "-strict", "unofficial", "-movflags", "+faststart", "-f", "mp4", $"file:{output}"];

    /// <summary>VENC-24: what MP4 holds as it is.</summary>
    public static readonly HashSet<string> Mp4Video = ["h264", "hevc", "av1", "vp9", "mpeg4", "mpeg2video", "mpeg1video"],
        Mp4Audio = ["aac", "ac3", "eac3", "mp3", "mp2", "alac", "flac", "opus"], TextSubtitles = ["subrip", "ass", "ssa", "mov_text", "webvtt", "text"];

    /// <summary>VENC-24: copies a video into another container (<paramref name="target"/>: mkv or mp4).</summary>
    public virtual Task Rewrap(string path, string output, string target, Watch.MediaProbe probe, Action<double> progress, CancellationToken ct)
    {
        var args = RewrapArgs(path, output, target, probe);
        return ByMkvmerge(path, target) ? Mkvmerge(args, progress, ct) : Encode(args, Share(probe, progress), ct);
    }

    /// <summary>mkvmerge writes .mkv (it keeps a cover as one), but can't read Windows Media.</summary>
    public static bool ByMkvmerge(string path, string target) => target == "mkv" && Path.GetExtension(path).ToLowerInvariant() is not (".wmv" or ".asf");

    /// <summary>What <see cref="Rewrap"/> tells mkvmerge or ffmpeg. MP4: sound it can't hold becomes AAC, and text subtitles its own kind.</summary>
    public static List<string> RewrapArgs(string path, string output, string target, Watch.MediaProbe probe)
    {
        if (ByMkvmerge(path, target))
        {
            // from an .mp4 it would mark every track as default
            var marked = probe.Streams.Where(s => s.Default).Select(s => s.Type).ToHashSet();
            return ["--output", output, .. probe.Streams.Where(s => s.Type is "audio" or "subtitle" && !s.Default && marked.Contains(s.Type)).SelectMany(s => new[] { "--default-track-flag", $"{s.Index}:0" }), path];
        }
        List<string> start = ["-v", "error", "-nostdin", "-y", "-fflags", "+genpts", "-i", $"file:{path}"]; // .avi has no times of its own
        if (target == "mkv") return [.. start, "-map", "0", "-map", "-0:d", "-c", "copy", "-f", "matroska", $"file:{output}"];
        var audio = probe.Streams.Where(s => s.Type == "audio").ToList();
        return [.. start, .. probe.Streams.Where(s => s.Type is "audio" or "subtitle" || s is { Type: "video", Picture: false }).SelectMany(s => new[] { "-map", $"0:{s.Index}" }), "-c", "copy", "-c:s", "mov_text",
            .. audio.SelectMany((s, i) => Mp4Audio.Contains(s.Codec) ? Array.Empty<string>() : [$"-c:a:{i}", "aac"]),
            .. probe.Video?.Codec switch { "hevc" => new[] { "-tag:v", "hvc1" }, "mpeg4" => ["-bsf:v", "mpeg4_unpack_bframes"], _ => [] }, // Apple's players know no other tag
            "-disposition:v:0", "default", "-strict", "unofficial", "-movflags", "+faststart", "-f", "mp4", $"file:{output}"];
    }

    /// <summary>WATCH-11: starts ffmpeg without waiting for it.</summary>
    public virtual IFfmpegRun Start(IReadOnlyList<string> args) => new FfmpegRun(FfmpegExe, args);

    private sealed class FfmpegRun : IFfmpegRun
    {
        private readonly Process _process;
        public Task<(int Code, string Error)> Exited { get; }

        public FfmpegRun(string exe, IReadOnlyList<string> args)
        {
            var start = new ProcessStartInfo(exe) { RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in args) start.ArgumentList.Add(a);
            _process = Process.Start(start) ?? throw new Win32Exception($"Can't start {exe}.");
            Exited = Wait();
        }

        private async Task<(int, string)> Wait()
        {
            var last = "no details"; // a damaged file can give an error per frame: only the last is kept
            while (await _process.StandardError.ReadLineAsync() is { } line)
                if (!string.IsNullOrWhiteSpace(line)) last = line.Trim();
            await _process.WaitForExitAsync();
            return (_process.ExitCode, last);
        }

        public void Kill()
        {
            try
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(2000); // it writes nothing more after this
            }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception) { /* already gone */ }
        }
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
        var start = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        foreach (var a in args) start.ArgumentList.Add(a);
        if (!OperatingSystem.IsWindows()) start.Environment["LC_ALL"] = "C.UTF-8"; // mkvmerge reads file names in the locale's encoding, and the container has none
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
            // Until it is gone it may hold its output file, which the caller deletes next.
            try { await p.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None); } catch (TimeoutException) { }
            throw;
        }
        return (p.ExitCode, await output, await error);
    }
}
