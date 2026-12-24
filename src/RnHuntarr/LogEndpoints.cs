using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr;

/// <summary>LOG-03: <c>GET /api/logs/stream</c>, Server-Sent Events tailing the rotating log files.</summary>
public static class LogEndpoints
{
    /// <summary>What the page opens with; LOG-12: Load earlier asks for more, up to the most.</summary>
    public const int BacklogBytes = 5 * 1024, MostBacklogBytes = 1024 * 1024;
    public const int MaxLinesPerRead = 100;
    public const int MaxStreams = 10;
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(15);

    public static void MapLogEndpoints(this IEndpointRouteBuilder app)
    {
        var open = 0; // streams of this host

        app.MapGet("/api/logs/stream", async (HttpContext http, string? app, Guid? instance, int? backlog, HuntarrDb db, AppPaths paths,
            TimeProvider clock, IHostApplicationLifetime lifetime) =>
        {
            app ??= "all";
            if (app != "all" && app != "system" && !Logging.Apps.Contains(app))
                return Results.BadRequest(new { error = "app must be all, system, " + string.Join(", ", Logging.Apps) + "." });

            string? instanceName = null;
            if (instance is { } id)
            {
                var found = await db.Instances.AsNoTracking().Where(i => i.Id == id).Select(i => new { i.Name, i.App }).SingleOrDefaultAsync();
                if (found is null) return Results.NotFound(new { error = "Instance not found." });
                var instanceApp = found.App.ToString().ToLowerInvariant();
                if (app != "all" && app != instanceApp)
                    return Results.BadRequest(new { error = $"That instance belongs to {instanceApp}." });
                (app, instanceName) = (instanceApp, found.Name); // instance names are unique per app only
            }

            if (Interlocked.Increment(ref open) > MaxStreams)
            {
                Interlocked.Decrement(ref open);
                return Results.Json(new { error = "Too many log streams open." }, statusCode: StatusCodes.Status429TooManyRequests);
            }
            try
            {
                var dir = Path.Combine(paths.ConfigDir, "logs");
                var tails = app == "all"
                    ? new[] { new LogTail(dir, Logging.SystemLog, "[SYSTEM] ", null) }
                        .Concat(Logging.Apps.Select(a => new LogTail(dir, a, $"[{a.ToUpperInvariant()}] ", null))).ToList()
                    : [new LogTail(dir, app == "system" ? Logging.SystemLog : app, null, instanceName)];

                using var stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
                var ct = stop.Token;
                var res = http.Response;
                res.ContentType = "text/event-stream";
                res.Headers.CacheControl = "no-cache";
                res.Headers["X-Accel-Buffering"] = "no";

                await Send(res, LogTail.Backlog(tails, Math.Clamp(backlog ?? BacklogBytes, BacklogBytes, MostBacklogBytes)), ct);
                var quietSince = clock.GetUtcNow();
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(PollInterval, clock, ct);
                    var lines = tails.SelectMany(t => t.Read(MaxLinesPerRead)).ToList();
                    if (lines.Count > 0) quietSince = clock.GetUtcNow();
                    else if (clock.GetUtcNow() - quietSince >= KeepAlive)
                    {
                        await res.WriteAsync(": keep-alive\n\n", ct);
                        quietSince = clock.GetUtcNow();
                    }
                    await Send(res, lines, ct);
                }
            }
            catch (OperationCanceledException) { } // client went away or the host is stopping
            finally { Interlocked.Decrement(ref open); }
            return Results.Empty;
        });

        // LOG-12: the whole log files, of one app or all, as a zip. An instance's lines are in its app's files.
        app.MapGet("/api/logs/download", (HttpContext http, string? app, AppPaths paths, TimeProvider clock, CancellationToken ct) =>
        {
            app ??= "all";
            string[] stems = app == "all" ? [Logging.SystemLog, .. Logging.Apps] : app == "system" ? [Logging.SystemLog] : Logging.Apps.Contains(app) ? [app] : [];
            var dir = Path.Combine(paths.ConfigDir, "logs");
            var files = stems.SelectMany(s => LogTail.Files(dir, s)).ToList();
            return files.Count == 0 ? Results.NotFound(new { error = "There are no log files of this app yet." })
                : Arr.LibraryEndpoints.Zip(http, files, $"rn-huntarr-logs-{clock.GetLocalNow():yyyy-MM-dd}", "logs", ct, CompressionLevel.Fastest);
        });
    }

    private static async Task Send(HttpResponse res, IEnumerable<string> lines, CancellationToken ct)
    {
        var sb = new StringBuilder();
        foreach (var line in lines) sb.Append("data: ").Append(line).Append("\n\n");
        if (sb.Length > 0) await res.WriteAsync(sb.ToString(), ct);
        await res.Body.FlushAsync(ct);
    }
}

/// <summary>
/// Follows the newest <c>{stem}*.log</c> file (Serilog rolls to <c>{stem}_001.log</c>, …), returning complete lines.
/// With an instance name, keeps only that instance's entries (an entry's continuation lines, e.g. stack traces, follow it).
/// </summary>
public sealed partial class LogTail(string dir, string stem, string? prefix, string? instance)
{
    private readonly int _prefixLength = prefix?.Length ?? 0;
    private string? _path;
    private long _pos;
    private bool _keep = true;
    private bool _skipPartial;

    /// <summary>The last ~<paramref name="bytes"/> of the tails' files, merged by timestamp; positions each tail at the end.</summary>
    public static List<string> Backlog(IReadOnlyList<LogTail> tails, int bytes)
    {
        var entries = new List<(string Key, string Line)>();
        foreach (var tail in tails)
        {
            tail.StartNear(bytes);
            var key = "";
            for (var at = (tail._path, tail._pos); ; at = (tail._path, tail._pos)) // a read takes 64 KB at most
            {
                foreach (var line in tail.Read(int.MaxValue))
                {
                    if (Timestamp().Match(line, tail._prefixLength) is { Success: true } m) key = m.Value;
                    entries.Add((key, line));
                }
                if (at == (tail._path, tail._pos)) break;
            }
        }
        var merged = entries.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => e.Line).ToList(); // stable
        var size = 0;
        var from = merged.Count;
        while (from > 0 && (size += merged[from - 1].Length + 1) <= bytes) from--;
        return merged[from..];
    }

    /// <summary>LOG-12: goes back into the files before the newest when that isn't enough.</summary>
    private void StartNear(int bytes)
    {
        (_path, _pos) = (null, 0);
        foreach (var file in Files(dir, stem).Reverse())
        {
            var length = new FileInfo(file).Length;
            (_path, _pos) = (file, Math.Max(0, length - bytes));
            if ((bytes -= (int)Math.Min(length, bytes)) == 0) break;
        }
        _skipPartial = _pos > 0;
    }

    /// <summary>Up to <paramref name="maxLines"/> new complete lines (fewer if filtered out).</summary>
    public List<string> Read(int maxLines)
    {
        var lines = new List<string>();
        var newest = Newest();
        if (newest is null) return lines;
        if (_path is null) (_path, _pos) = (newest, 0); // created after we started: read it all
        else if (newest != _path && (!File.Exists(_path) || new FileInfo(_path).Length <= _pos))
            (_path, _pos) = (Files(dir, stem).FirstOrDefault(f => string.CompareOrdinal(f, _path) > 0) ?? newest, 0); // rolled over and the old file is drained

        try
        {
            using var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length < _pos) _pos = 0; // truncated
            file.Seek(_pos, SeekOrigin.Begin);
            var buffer = new byte[64 * 1024];
            var read = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            var start = 0;
            for (var i = 0; i < read && lines.Count < maxLines; i++)
            {
                if (buffer[i] != '\n') continue;
                Take(Encoding.UTF8.GetString(buffer, start, i - start).TrimEnd('\r'), lines);
                start = i + 1;
            }
            if (start == 0 && read == buffer.Length) // one huge line: emit what fits rather than stall
            {
                Take(Encoding.UTF8.GetString(buffer, 0, read), lines);
                start = read;
            }
            _pos += start;
        }
        catch (IOException) { } // deleted or locked between listing and opening; try again next poll
        return lines;
    }

    private void Take(string line, List<string> lines)
    {
        if (_skipPartial) { _skipPartial = false; return; }
        if (Timestamp().IsMatch(line))
            _keep = instance is null || line.Contains($" - [{instance}] ", StringComparison.Ordinal);
        if (_keep) lines.Add(prefix + line);
    }

    // shortcut: ordinal order is right up to Serilog's _999 roll (~10 GB per app); compare the number if that ever matters.
    public static string[] Files(string dir, string stem) =>
        Directory.Exists(dir)
            ? [.. Directory.GetFiles(dir, stem + "*.log").Where(f => Path.GetFileNameWithoutExtension(f) is var n
                && (n == stem || n.StartsWith(stem + "_", StringComparison.Ordinal))).Order(StringComparer.Ordinal)]
            : [];
    private string? Newest() => Files(dir, stem).LastOrDefault();

    [GeneratedRegex(@"\G\d{4}-\d\d-\d\d \d\d:\d\d:\d\d")]
    private static partial Regex Timestamp();
}
