using System.ComponentModel;
using System.Diagnostics;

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

    public virtual async Task Encode(IReadOnlyList<string> args, CancellationToken ct)
    {
        var (code, _, error) = await Run(FfmpegExe, args, ct);
        if (code != 0) throw new EncodeException($"ffmpeg failed: {LastLine(error)}");
    }

    private static string LastLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "no details";

    /// <summary>Runs a tool to the end; cancelling kills it.</summary>
    private static async Task<(int Code, string Output, string Error)> Run(string exe, IEnumerable<string> args, CancellationToken ct)
    {
        var start = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var p = Process.Start(start) ?? throw new Win32Exception($"Can't start {exe}.");
        var output = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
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
