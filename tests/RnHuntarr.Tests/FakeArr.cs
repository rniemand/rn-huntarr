using System.Net;
using System.Text;
using Microsoft.Extensions.Time.Testing;

namespace RnHuntarr.Tests;

/// <summary>A fake *arr server: records requests and answers with <see cref="Respond"/>.</summary>
public sealed class FakeArr(TimeProvider? clock = null) : HttpMessageHandler
{
    public sealed record Request(HttpMethod Method, string Url, string? ApiKey, string? UserAgent, string? Body, DateTimeOffset At, byte[]? Raw = null)
    {
        /// <summary>Every request header, values joined by ", ".</summary>
        public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();
    }

    private readonly List<Request> _requests = [];

    /// <summary>A snapshot; safe to read while loops are sending.</summary>
    public IReadOnlyList<Request> Requests { get { lock (_requests) return _requests.ToArray(); } }

    /// <summary>Gets the path and query after <c>/api/vN/</c>, returns the response (or throws).</summary>
    public Func<string, CancellationToken, Task<HttpResponseMessage>> Respond { get; set; } =
        (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var entry = new Request(request.Method, request.RequestUri!.ToString(),
            request.Headers.TryGetValues("X-Api-Key", out var k) ? k.Single() : null,
            request.Headers.UserAgent.ToString(),
            request.Content is null ? null : await request.Content.ReadAsStringAsync(ct),
            (clock ?? TimeProvider.System).GetUtcNow(),
            request.Content is null ? null : await request.Content.ReadAsByteArrayAsync(ct))
        { Headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(", ", h.Value), StringComparer.OrdinalIgnoreCase) };
        lock (_requests) _requests.Add(entry);
        var path = request.RequestUri.PathAndQuery;
        var api = path.IndexOf("/api/v", StringComparison.Ordinal);
        return await Respond(api >= 0 ? path[(path.IndexOf('/', api + 6) + 1)..] : path, ct);
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Status(HttpStatusCode status) => new(status);

    public static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    /// <summary>Runs <paramref name="task"/> to completion, advancing the fake clock while it waits on timers.</summary>
    public static async Task<T> Drive<T>(FakeTimeProvider clock, Task<T> task, TimeSpan? step = null)
    {
        while (!task.IsCompleted)
        {
            clock.Advance(step ?? TimeSpan.FromSeconds(1));
            await Task.Delay(1);
        }
        return await task;
    }
}

/// <summary>Hands out HttpClients over a <see cref="FakeArr"/> and records which named client was asked for.</summary>
public sealed class FakeHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    private readonly List<string> _names = [];

    public IReadOnlyList<string> Names { get { lock (_names) return _names.ToArray(); } }

    public HttpClient CreateClient(string name)
    {
        lock (_names) _names.Add(name);
        return new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
    }
}
