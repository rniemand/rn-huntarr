using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

public sealed class ArrClientTests
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero));
    private readonly FakeArr _arr;

    public ArrClientTests() => _arr = new FakeArr(_clock);

    private ArrClient Client(ArrApp app = ArrApp.Sonarr, string url = "http://sonarr:8989", int timeoutSeconds = 120) =>
        new(new HttpClient(_arr), app, url, Key, TimeSpan.FromSeconds(timeoutSeconds), _clock);

    private void Answer(params Func<HttpResponseMessage>[] responses)
    {
        var queue = new Queue<Func<HttpResponseMessage>>(responses);
        _arr.Respond = (_, _) => Task.FromResult(queue.Count > 1 ? queue.Dequeue()() : queue.Peek()());
    }

    // --- request shape (HUNT-25) -----------------------------------------------------------------------------------

    [Theory]
    [InlineData(ArrApp.Sonarr, "http://sonarr:8989", "http://sonarr:8989/api/v3/system/status")]
    [InlineData(ArrApp.Radarr, "https://host/radarr/", "https://host/radarr/api/v3/system/status")]
    [InlineData(ArrApp.Lidarr, "http://lidarr:8686", "http://lidarr:8686/api/v1/system/status")]
    [InlineData(ArrApp.Readarr, "http://readarr:8787", "http://readarr:8787/api/v1/system/status")]
    public async Task Requests_use_app_api_version_key_and_user_agent(ArrApp app, string url, string expected)
    {
        Answer(() => Json(Fixture($"{app.ToString().ToLowerInvariant()}/system-status.json")));
        var status = await Client(app, url).GetSystemStatus(default);

        Assert.Equal(app.ToString(), status.AppName);
        var req = Assert.Single(_arr.Requests);
        Assert.Equal(expected, req.Url);
        Assert.Equal(Key, req.ApiKey);
        Assert.StartsWith("rn-huntarr/", req.UserAgent);
        Assert.DoesNotContain(Key, req.Url);
    }

    [Fact]
    public async Task Timeout_becomes_TimeoutException()
    {
        _arr.Respond = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return Status(HttpStatusCode.OK); };
        var call = Client(timeoutSeconds: 10).GetSystemStatus(default);
        var e = await Assert.ThrowsAsync<TimeoutException>(() => Drive(_clock, call));
        Assert.Contains("10 s", e.Message);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_a_timeout()
    {
        using var cts = new CancellationTokenSource();
        _arr.Respond = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return Status(HttpStatusCode.OK); };
        var call = Client().GetSystemStatus(cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
    }

    // --- queue size (§8.2) -----------------------------------------------------------------------------------------

    [Fact]
    public async Task Queue_size_reads_totalRecords_of_paged_shape()
    {
        Answer(() => Json(Fixture("sonarr/queue-page1-size1.json")));
        Assert.Equal(7, await Client().GetQueueSize(default));
        Assert.EndsWith("/api/v3/queue?page=1&pageSize=1", _arr.Requests.Single().Url);
    }

    [Fact]
    public async Task Queue_size_counts_list_shape()
    {
        Answer(() => Json(Fixture("lidarr/queue-list.json")));
        Assert.Equal(2, await Client(ArrApp.Lidarr).GetQueueSize(default));
    }

    // --- paging with retry (HUNT-26) -------------------------------------------------------------------------------

    private sealed record Episode(int Id, string Title);

    [Fact]
    public async Task Page_is_parsed_and_query_appended()
    {
        Answer(() => Json(Fixture("sonarr/wanted-missing-page.json")));
        var page = await Client().GetPage<Episode>("wanted/missing?includeSeries=true", 2, 2, default);

        Assert.Equal(5, page.TotalRecords);
        Assert.Equal([345, 346], page.Records.Select(r => r.Id));
        Assert.EndsWith("/api/v3/wanted/missing?includeSeries=true&page=2&pageSize=2", _arr.Requests.Single().Url);
    }

    [Fact]
    public async Task Page_retries_server_errors_twice_3s_apart_then_succeeds()
    {
        Answer(() => Status(HttpStatusCode.BadGateway), () => Status(HttpStatusCode.ServiceUnavailable),
            () => Json(Fixture("sonarr/wanted-missing-page.json")));
        var page = await Drive(_clock, Client().GetPage<Episode>("wanted/missing", 1, 2, default));

        Assert.Equal(2, page.Records.Count);
        var at = _arr.Requests.Select(r => r.At).ToArray();
        Assert.Equal(3, at.Length);
        Assert.True(at[1] - at[0] >= TimeSpan.FromSeconds(3));
        Assert.True(at[2] - at[1] >= TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task Page_gives_up_after_three_attempts()
    {
        Answer(() => Status(HttpStatusCode.InternalServerError));
        var e = await Assert.ThrowsAsync<HttpRequestException>(() => Drive(_clock, Client().GetPage<Episode>("wanted/missing", 1, 2, default)));
        Assert.Equal(HttpStatusCode.InternalServerError, e.StatusCode);
        Assert.Equal(3, _arr.Requests.Count);
    }

    [Fact]
    public async Task Page_waits_6s_after_a_timeout()
    {
        var calls = 0;
        _arr.Respond = async (_, ct) =>
        {
            if (++calls == 1) await Task.Delay(Timeout.Infinite, ct);
            return Json(Fixture("sonarr/wanted-missing-page.json"));
        };
        await Drive(_clock, Client(timeoutSeconds: 10).GetPage<Episode>("wanted/missing", 1, 2, default));

        var at = _arr.Requests.Select(r => r.At).ToArray();
        Assert.True(at[1] - at[0] >= TimeSpan.FromSeconds(10 + 6));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Page_does_not_retry_client_errors(HttpStatusCode status)
    {
        Answer(() => Status(status));
        await Assert.ThrowsAsync<HttpRequestException>(() => Client().GetPage<Episode>("wanted/missing", 1, 2, default));
        Assert.Single(_arr.Requests);
    }

    // --- commands (HUNT-23/24/27) ----------------------------------------------------------------------------------

    [Fact]
    public async Task Post_command_sends_body_and_returns_id()
    {
        Answer(() => Json(Fixture("sonarr/command-queued.json"), HttpStatusCode.Created));
        var id = await Client().PostCommand(new { name = "EpisodeSearch", episodeIds = new[] { 345, 346 } }, default);

        Assert.Equal(9876, id);
        var req = _arr.Requests.Single();
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.EndsWith("/api/v3/command", req.Url);
        Assert.Equal("""{"name":"EpisodeSearch","episodeIds":[345,346]}""", req.Body);
    }

    [Fact]
    public async Task Post_command_without_id_is_an_error()
    {
        Answer(() => Json("""{"name":"EpisodeSearch"}"""));
        await Assert.ThrowsAsync<JsonException>(() => Client().PostCommand(new { name = "EpisodeSearch" }, default));
    }

    [Theory]
    [InlineData("completed", CommandOutcome.Completed)]
    [InlineData("failed", CommandOutcome.Failed)]
    [InlineData("aborted", CommandOutcome.Failed)]
    public async Task Wait_polls_until_a_final_status(string final, CommandOutcome expected)
    {
        Answer(() => Json(Fixture("sonarr/command-queued.json")), () => Json(Fixture("sonarr/command-started.json")),
            () => Json(Fixture($"sonarr/command-{final}.json")));
        var outcome = await Drive(_clock, Client().WaitForCommand(9876, 2, 10, default));

        Assert.Equal(expected, outcome);
        Assert.Equal(3, _arr.Requests.Count);
        Assert.All(_arr.Requests, r => Assert.EndsWith("/api/v3/command/9876", r.Url));
        Assert.True(_arr.Requests[1].At - _arr.Requests[0].At >= TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Wait_times_out_after_attempts_and_counts_poll_errors()
    {
        Answer(() => Status(HttpStatusCode.InternalServerError), () => Json(Fixture("sonarr/command-started.json")));
        var outcome = await Drive(_clock, Client().WaitForCommand(9876, 1, 4, default));

        Assert.Equal(CommandOutcome.TimedOut, outcome);
        Assert.Equal(4, _arr.Requests.Count);
    }

    [Theory]
    [InlineData(0, 600)]
    [InlineData(1, 0)]
    public async Task Wait_is_skipped_when_delay_or_attempts_not_positive(int delay, int attempts)
    {
        Assert.Equal(CommandOutcome.NotWaited, await Client().WaitForCommand(9876, delay, attempts, default));
        Assert.Empty(_arr.Requests);
    }

    [Fact]
    public async Task Wait_stops_when_cancelled()
    {
        using var cts = new CancellationTokenSource();
        Answer(() => Json(Fixture("sonarr/command-started.json")));
        var wait = Client().WaitForCommand(9876, 1, 600, cts.Token);
        _clock.Advance(TimeSpan.FromSeconds(3));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
    }

    // --- error messages (test connection) --------------------------------------------------------------------------

    public static TheoryData<Exception, string> Errors => new()
    {
        { new HttpRequestException(HttpRequestError.NameResolutionError, "x"), "could not be resolved (DNS)" },
        { new HttpRequestException(HttpRequestError.ConnectionError, "x"), "Connection refused" },
        { new HttpRequestException(HttpRequestError.SecureConnectionError, "x"), "SSL/TLS" },
        { new HttpRequestException("x", null, HttpStatusCode.Unauthorized), "API key is wrong" },
        { new HttpRequestException("x", null, HttpStatusCode.Forbidden), "Forbidden (403)" },
        { new HttpRequestException("x", null, HttpStatusCode.NotFound), "not a Sonarr API" },
        { new HttpRequestException("x", null, HttpStatusCode.BadGateway), "server error (502)" },
        { new HttpRequestException("x", null, HttpStatusCode.Found), "Redirected (302)" },
        { new TimeoutException("No response within 120 s."), "Timed out: No response within 120 s." },
        { new JsonException("<html>"), "not from a Sonarr API" },
    };

    [Theory]
    [MemberData(nameof(Errors))]
    public void Errors_map_to_friendly_messages(Exception e, string expected) =>
        Assert.Contains(expected, ArrErrors.Describe(e, ArrApp.Sonarr));

    [Fact]
    public async Task Html_response_is_not_an_arr()
    {
        _arr.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent("<html>login</html>", System.Text.Encoding.UTF8, "text/html") });
        var e = await Assert.ThrowsAnyAsync<Exception>(() => Client().GetSystemStatus(default));
        Assert.Contains("not from a Sonarr API", ArrErrors.Describe(e, ArrApp.Sonarr));
    }

    [Fact] // LOG-06
    public async Task Transport_errors_log_their_real_cause()
    {
        var log = new ListLogger();
        _arr.Respond = (_, _) => throw new HttpRequestException(HttpRequestError.ResponseEnded, "An error occurred while sending the request.",
            new IOException("The response ended prematurely."));
        var client = new ArrClient(new HttpClient(_arr), ArrApp.Sonarr, "http://sonarr:8989", Key, TimeSpan.FromSeconds(30), _clock, log);

        var e = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetSystemStatus(default));
        Assert.Equal("Could not connect.", ArrErrors.Describe(e, ArrApp.Sonarr)); // the user still sees the summary
        var line = Assert.Single(log.Lines, l => l.StartsWith("Warning:"));
        Assert.Contains("GET http://sonarr:8989/api/v3/system/status failed (ResponseEnded)", line);
        Assert.Contains("An error occurred while sending the request. -> The response ended prematurely.", line);
        Assert.DoesNotContain(Key, string.Join("\n", log.Lines)); // LOG-05: the key is a header, never logged
    }

    [Fact] // LOG-11
    public async Task A_refusal_logs_the_request_and_the_answer_but_not_of_an_address_only_being_tried()
    {
        _arr.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            { Content = new StringContent($"[{{\"errorMessage\":\"Path is already used\"}}]\n2026 - fake line {Key}") });
        async Task<List<string>> Warnings(string? instance)
        {
            var log = new ListLogger();
            var client = new ArrClient(new HttpClient(_arr), ArrApp.Sonarr, "http://sonarr:8989", Key, TimeSpan.FromSeconds(30), _clock, log, instance);
            var e = await Assert.ThrowsAsync<HttpRequestException>(() => client.Post("series", new { }, default));
            Assert.Equal("Unexpected response (400).", ArrErrors.Describe(e, ArrApp.Sonarr));
            return [.. log.Lines.Where(l => l.StartsWith("Warning:"))];
        }
        var line = Assert.Single(await Warnings("Main"));
        Assert.Contains("POST http://sonarr:8989/api/v3/series was refused (400 Bad Request). The answer: [{\"errorMessage\":\"Path is already used\"}] 2026 - fake line [REDACTED]", line);
        Assert.DoesNotContain("The answer", Assert.Single(await Warnings(null)));
    }

    [Fact]
    public async Task Real_refused_connection_is_reported_as_refused()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop(); // nothing listens there now

        var client = new ArrClient(new HttpClient(), ArrApp.Sonarr, $"http://127.0.0.1:{port}", Key, TimeSpan.FromSeconds(30), TimeProvider.System);
        var e = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetSystemStatus(default));
        Assert.Equal("Connection refused or host unreachable.", ArrErrors.Describe(e, ArrApp.Sonarr));
    }
}
