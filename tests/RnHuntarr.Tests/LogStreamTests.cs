using System.Net;

namespace RnHuntarr.Tests;

public sealed class LogTailTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("rn-huntarr-tests").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private void Append(string file, params string[] lines) =>
        File.AppendAllText(Path.Combine(_dir, file), string.Concat(lines.Select(l => l + "\n")));

    private static string Line(int second, string message, string instance = "Sonarr 1") =>
        $"2026-12-09 10:00:{second:00} - sonarr - INFO - [{instance}] {message}";

    [Fact]
    public void Reads_complete_lines_only_and_resumes_after_a_partial_one()
    {
        var tail = new LogTail(_dir, "sonarr", null, null);
        Assert.Empty(tail.Read(100)); // no file yet
        Append("sonarr.log", Line(1, "a"));
        File.AppendAllText(Path.Combine(_dir, "sonarr.log"), "2026-12-09 10:00:02 - sonarr - INFO - par");
        Assert.Equal([Line(1, "a")], tail.Read(100));
        File.AppendAllText(Path.Combine(_dir, "sonarr.log"), "tial\n");
        Assert.Equal(["2026-12-09 10:00:02 - sonarr - INFO - partial"], tail.Read(100));
    }

    [Fact] // LOG-12
    public void A_larger_backlog_goes_back_into_the_rotated_files()
    {
        Append("sonarr.log", Enumerable.Range(0, 3000).Select(i => Line(1, $"a{i:0000} " + new string('x', 40))).ToArray());
        Append("sonarr_001.log", Enumerable.Range(0, 1000).Select(i => Line(2, $"b{i:0000} " + new string('x', 40))).ToArray());
        var tail = new LogTail(_dir, "sonarr", null, null);

        var lines = LogTail.Backlog([tail], 200_000);

        Assert.InRange(lines.Sum(l => l.Length + 1), 199_000, 200_000);
        Assert.Contains("a2999", lines[^1001]);
        Assert.Contains("b0999", lines[^1]);
        Assert.Equal(lines.Count, lines.Distinct().Count());
        Assert.Empty(tail.Read(100));
    }

    [Fact]
    public void Reads_at_most_the_limit_per_call()
    {
        Append("sonarr.log", Enumerable.Range(0, 150).Select(i => Line(i % 60, $"m{i}")).ToArray());
        var tail = new LogTail(_dir, "sonarr", null, null);
        Assert.Equal(100, tail.Read(100).Count);
        Assert.Equal(50, tail.Read(100).Count);
        Assert.Empty(tail.Read(100));
    }

    [Fact]
    public void Follows_a_rollover_after_draining_the_old_file()
    {
        Append("sonarr.log", Line(1, "old"));
        var tail = new LogTail(_dir, "sonarr", null, null);
        Assert.Single(tail.Read(100));
        Append("sonarr.log", Line(2, "last in old"));
        Append("sonarr_001.log", Line(3, "first in new"));
        Append("sonarrx.log", Line(4, "another stem")); // not ours
        Assert.Equal([Line(2, "last in old")], tail.Read(100));
        Assert.Equal([Line(3, "first in new")], tail.Read(100));
    }

    [Fact]
    public void Instance_filter_keeps_that_instances_entries_with_their_continuation_lines()
    {
        Append("sonarr.log", Line(1, "mine"), Line(2, "boom", "Sonarr 2"), "   at Stack.Frame()", Line(3, "fail"), "   at Mine.Frame()");
        var tail = new LogTail(_dir, "sonarr", null, "Sonarr 1");
        Assert.Equal([Line(1, "mine"), Line(3, "fail"), "   at Mine.Frame()"], tail.Read(100));
    }

    [Fact]
    public void Backlog_is_about_the_last_5_KB_merged_by_time_and_prefixed()
    {
        Append("sonarr.log", Enumerable.Range(0, 200).Select(i => Line(10, $"filler {i:000} " + new string('x', 40))).ToArray());
        Append("sonarr.log", Line(30, "sonarr late"));
        Append("rn-huntarr.log", "2026-12-09 10:00:20 - Host - INFO - system middle");
        var tails = new[] { new LogTail(_dir, "rn-huntarr", "[SYSTEM] ", null), new LogTail(_dir, "sonarr", "[SONARR] ", null) };

        var backlog = LogTail.Backlog(tails, 5 * 1024);

        Assert.InRange(backlog.Sum(l => l.Length + 1), 4 * 1024, 5 * 1024);
        Assert.All(backlog, l => Assert.Matches(@"^\[(SYSTEM|SONARR)\] 2026-12-09 10:00:\d\d - ", l)); // no cut-off first line
        Assert.Equal(["[SYSTEM] 2026-12-09 10:00:20 - Host - INFO - system middle", "[SONARR] " + Line(30, "sonarr late")], backlog[^2..]);
        Assert.Empty(tails[1].Read(100)); // positioned at the end
        Append("sonarr.log", Line(40, "new"));
        Assert.Equal(["[SONARR] " + Line(40, "new")], tails[1].Read(100));
    }
}

public sealed class LogStreamEndpointTests
{
    private static async Task<HttpResponseMessage> Open(HttpClient api, string query = "") =>
        await api.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/logs/stream" + query), HttpCompletionOption.ResponseHeadersRead);

    [Fact]
    public async Task The_whole_log_downloads_as_a_zip()
    {
        await using var app = new TestApp();
        using var api = app.Api();
        using var zip = new System.IO.Compression.ZipArchive(await api.GetStreamAsync("/api/logs/download"));
        using var reader = new StreamReader(Assert.Single(zip.Entries, e => e.Name == "rn-huntarr.log").Open());
        Assert.Contains("started; config dir", await reader.ReadToEndAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync("/api/logs/download?app=bogus")).StatusCode);
    }

    [Fact]
    public async Task Streams_the_backlog_as_events_with_sse_headers()
    {
        await using var app = new TestApp();
        using var api = app.Api();
        using var res = await Open(api, "?app=system");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/event-stream", res.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no", res.Headers.GetValues("X-Accel-Buffering").Single());
        Assert.True(res.Headers.CacheControl?.NoCache);
        using var reader = new StreamReader(await res.Content.ReadAsStreamAsync());
        string? line;
        do line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        while (line is not null && !line.Contains("started; config dir"));
        Assert.Matches(@"^data: \d{4}-\d\d-\d\d \d\d:\d\d:\d\d - .* - INFO - RnHuntarr .* started", line); // Program's start-up line
    }

    [Theory]
    [InlineData("?app=bogus", HttpStatusCode.BadRequest)]
    [InlineData("?instance=00000000-0000-0000-0000-000000000001", HttpStatusCode.NotFound)]
    public async Task Rejects_bad_filters(string query, HttpStatusCode expected)
    {
        await using var app = new TestApp();
        using var api = app.Api();
        using var res = await Open(api, query);
        Assert.Equal(expected, res.StatusCode);
    }

    [Fact]
    public async Task Needs_a_session()
    {
        await using var app = new TestApp();
        using var res = await Open(app.Api(signIn: false));
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task The_eleventh_stream_gets_429_until_one_closes()
    {
        await using var app = new TestApp();
        using var api = app.Api();
        var streams = new List<HttpResponseMessage>();
        for (var i = 0; i < 10; i++) streams.Add(await Open(api));
        Assert.All(streams, s => Assert.Equal(HttpStatusCode.OK, s.StatusCode));

        using (var eleventh = await Open(api)) Assert.Equal(HttpStatusCode.TooManyRequests, eleventh.StatusCode);

        streams[0].Dispose();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        HttpStatusCode status;
        do
        {
            using var again = await Open(api);
            status = again.StatusCode;
            if (status == HttpStatusCode.OK) break;
            await Task.Delay(50);
        } while (DateTime.UtcNow < deadline);
        Assert.Equal(HttpStatusCode.OK, status);
        streams.ForEach(s => s.Dispose());
    }
}
