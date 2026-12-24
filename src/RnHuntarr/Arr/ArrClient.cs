using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RnHuntarr.Data;
using RnHuntarr.Engine.Strategies;

namespace RnHuntarr.Arr;

public sealed record SystemStatus(string? AppName, string? Version);

public sealed record Page<T>(int TotalRecords, List<T> Records);

public sealed record CommandStatus(int Id, string? Name, string? Status, DateTimeOffset? Queued = null);

public enum CommandOutcome { NotWaited, Completed, Failed, TimedOut }

/// <summary>
/// Talks to one *arr instance's REST API (HUNT-25): sends X-Api-Key and our User-Agent, applies api_timeout per
/// request. TLS verification and redirects are decided by the HttpClient it's given (see <see cref="ArrClientFactory"/>).
/// </summary>
public sealed class ArrClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string UserAgent = $"rn-huntarr/{SystemEndpoints.Version.Split('+')[0]}";

    private readonly HttpClient _http;
    private readonly Uri _base;
    private readonly string _apiKey;
    private readonly TimeSpan _timeout;
    private readonly TimeProvider _clock;
    private readonly ILogger _log;
    private readonly string _app;
    private readonly string? _instance; // null: only being tried

    public ArrClient(HttpClient http, ArrApp app, string apiUrl, string apiKey, TimeSpan timeout, TimeProvider clock, ILogger? log = null, string? instance = null)
    {
        (_app, _instance) = (app.ToString().ToLowerInvariant(), instance);
        _http = http;
        _base = new Uri($"{apiUrl.TrimEnd('/')}/api/{ApiVersion(app)}/");
        _apiKey = apiKey;
        _timeout = timeout;
        _clock = clock;
        _log = log ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
    }

    public static string ApiVersion(ArrApp app) => app is ArrApp.Sonarr or ArrApp.Radarr ? "v3" : "v1";

    /// <summary>HUNT-04 connection check.</summary>
    public Task<SystemStatus> GetSystemStatus(CancellationToken ct) => Get<SystemStatus>("system/status", ct);

    /// <summary>§8.2: <c>totalRecords</c> of the paged queue, or the list length for the v1 list shape.</summary>
    public async Task<int> GetQueueSize(CancellationToken ct)
    {
        var queue = await Get<JsonElement>("queue?page=1&pageSize=1", ct);
        return queue.ValueKind == JsonValueKind.Array ? queue.GetArrayLength() : queue.GetProperty("totalRecords").GetInt32();
    }

    /// <summary>One page of a paged list. HUNT-26: retried up to 2 more times, 3 s apart (6 s after a timeout).</summary>
    public async Task<Page<T>> GetPage<T>(string path, int page, int pageSize, CancellationToken ct)
    {
        var url = $"{path}{(path.Contains('?') ? '&' : '?')}page={page}&pageSize={pageSize}";
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await Get<Page<T>>(url, ct);
            }
            catch (Exception e) when (attempt < 3 && IsTransient(e) && !ct.IsCancellationRequested)
            {
                var wait = TimeSpan.FromSeconds(e is TimeoutException ? 6 : 3);
                _log.LogWarning("GET {Path} page {Page} failed ({Error}); retry {Attempt} of 2 in {Wait} s",
                    path, page, e.Message, attempt, wait.TotalSeconds);
                await Task.Delay(wait, _clock, ct);
            }
        }
    }

    /// <summary>Every record of a paged list, page by page (each page retried as in <see cref="GetPage{T}"/>).</summary>
    public async Task<List<T>> GetAllPages<T>(string path, int pageSize, CancellationToken ct)
    {
        var all = new List<T>();
        for (var page = 1; ; page++)
        {
            var result = await GetPage<T>(path, page, pageSize, ct);
            all.AddRange(result.Records);
            if (result.Records.Count == 0 || all.Count >= result.TotalRecords) return all;
        }
    }

    /// <summary>Sends a command; returns its id. A response without an id is an error (HUNT-23 counts only accepted commands).</summary>
    public async Task<int> PostCommand(object command, CancellationToken ct)
    {
        var status = await Send<CommandStatus>(HttpMethod.Post, "command", command, ct);
        return status.Id > 0 ? status.Id : throw new JsonException("The command response has no id.");
    }

    /// <summary>
    /// HUNT-24: polls the command every <paramref name="delaySeconds"/> up to <paramref name="attempts"/> times.
    /// Poll errors count as an attempt. Cancellation throws (HUNT-27).
    /// </summary>
    public async Task<CommandOutcome> WaitForCommand(int id, int delaySeconds, int attempts, CancellationToken ct)
    {
        if (delaySeconds <= 0 || attempts <= 0) return CommandOutcome.NotWaited;
        for (var i = 0; i < attempts; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(delaySeconds), _clock, ct);
            try
            {
                switch ((await Get<CommandStatus>($"command/{id}", ct)).Status?.ToLowerInvariant())
                {
                    case "completed": return CommandOutcome.Completed;
                    case "failed" or "aborted": return CommandOutcome.Failed;
                }
            }
            catch (Exception e) when (e is HttpRequestException or TimeoutException or JsonException)
            {
                _log.LogDebug("Polling command {Id} failed: {Error}", id, e.Message);
            }
        }
        return CommandOutcome.TimedOut;
    }

    public Task<T> Get<T>(string path, CancellationToken ct) => Send<T>(HttpMethod.Get, path, null, ct);

    /// <summary>A GET of raw bytes (an image), with the response's content type. <paramref name="path"/> is relative to the API base.</summary>
    public Task<(byte[] Bytes, string? ContentType)> GetFile(string path, CancellationToken ct) =>
        Send(HttpMethod.Get, path, null, ct, async (c, t) => (await c.ReadAsByteArrayAsync(t), c.Headers.ContentType?.MediaType));

    /// <summary>A DELETE whose response body is ignored.</summary>
    public Task Delete(string path, CancellationToken ct) => Send(HttpMethod.Delete, path, null, ct, Ignore);

    /// <summary>A PUT whose response body is ignored.</summary>
    public Task Put(string path, object body, CancellationToken ct) => Send(HttpMethod.Put, path, body, ct, Ignore);

    public Task<T> Post<T>(string path, object body, CancellationToken ct) => Send<T>(HttpMethod.Post, path, body, ct);

    /// <summary>A POST whose response body is ignored.</summary>
    public Task Post(string path, object body, CancellationToken ct) => Send(HttpMethod.Post, path, body, ct, Ignore);

    private static readonly Func<HttpContent, CancellationToken, Task<object?>> Ignore = (_, _) => Task.FromResult<object?>(null);

    private Task<T> Send<T>(HttpMethod method, string path, object? body, CancellationToken ct) =>
        Send(method, path, body, ct, async (c, t) => await c.ReadFromJsonAsync<T>(Json, t) ?? throw new JsonException("Empty response."));

    private async Task<T> Send<T>(HttpMethod method, string path, object? body, CancellationToken ct,
        Func<HttpContent, CancellationToken, Task<T>> read)
    {
        using var timeout = new CancellationTokenSource(_timeout, _clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        using var request = new HttpRequestMessage(method, new Uri(_base, path));
        request.Headers.Add("X-Api-Key", _apiKey);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        if (body is not null) request.Content = JsonContent.Create(body, options: Json);
        _log.LogDebug("{Method} {Url}", method, request.RequestUri);
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token);
            if (!response.IsSuccessStatusCode)
            {
                // LOG-11: why it refused is in its answer, which the user never sees; not of an address that is only being tried (SEC-09). 404: often just gone.
                var said = _instance is null ? "" : Logging.Short(await Logging.Start(response.Content, linked.Token));
                if (_apiKey.Length > 0) said = said.Replace(_apiKey, "[REDACTED]");
                using (_log.BeginAppScope(_app, _instance))
                    _log.Log(response.StatusCode == HttpStatusCode.NotFound ? LogLevel.Debug : LogLevel.Warning, "{Method} {Url} was refused ({Status} {Reason}){Answer}", method,
                        request.RequestUri, (int)response.StatusCode, response.ReasonPhrase, said.Length > 0 ? $". The answer: {said}" : "");
                throw new HttpRequestException($"{(int)response.StatusCode} {response.ReasonPhrase}", null, response.StatusCode);
            }
            return await read(response.Content, linked.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"No response within {_timeout.TotalSeconds:0} s.");
        }
        catch (HttpRequestException e) when (e.StatusCode is null)
        {
            // LOG-06: the user only sees ArrErrors' summary ("Could not connect."); keep the real cause in the log.
            _log.LogWarning("{Method} {Url} failed ({Kind}): {Cause}", method, request.RequestUri, e.HttpRequestError, Causes(e));
            _log.LogDebug(e, "{Method} {Url} failed", method, request.RequestUri);
            throw;
        }
    }

    /// <summary>The exception's message and its inner exceptions' messages, outermost first.</summary>
    private static string Causes(Exception e)
    {
        var messages = new List<string>();
        for (Exception? x = e; x is not null; x = x.InnerException) messages.Add(x.Message);
        return string.Join(" -> ", messages);
    }

    private static bool IsTransient(Exception e) =>
        e is TimeoutException || e is HttpRequestException h && (h.StatusCode is null || (int)h.StatusCode >= 500);
}

/// <summary>Turns client exceptions into messages safe to show the user (SEC-09: no response bodies echoed).</summary>
public static class ArrErrors
{
    public static string Describe(Exception e, ArrApp app) => Describe(e, app.ToString());

    public static string Describe(Exception e, string app) => e switch
    {
        MissingQualityProfile => e.Message, // LPROF-01
        TimeoutException => $"Timed out: {e.Message}",
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } => "The host name could not be resolved (DNS).",
        HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError } => "Connection refused or host unreachable.",
        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } =>
            "SSL/TLS error. Check the certificate, or turn off 'Verify SSL certificates'.",
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } => "Unauthorized (401): the API key is wrong.",
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden } => "Forbidden (403): the server refused access.",
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } => $"Not found (404): this URL is not a {app} API.",
        HttpRequestException { StatusCode: { } c } when (int)c >= 500 => $"{app} returned a server error ({(int)c}).",
        HttpRequestException { StatusCode: { } c } when (int)c is >= 300 and < 400 => $"Redirected ({(int)c}); enter the final URL instead.",
        HttpRequestException { StatusCode: { } c } => $"Unexpected response ({(int)c}).",
        HttpRequestException => "Could not connect.",
        JsonException or NotSupportedException => $"The response is not from a {app} API.",
        _ => "Unexpected error.",
    };
}

/// <summary>Creates an <see cref="ArrClient"/> for an instance using the general settings (HUNT-25).</summary>
public sealed class ArrClientFactory(IHttpClientFactory http, TimeProvider clock, ILoggerFactory logs)
{
    public const string Verified = "arr";
    public const string Unverified = "arr-no-ssl-verify";

    public ArrClient Create(ArrApp app, string apiUrl, string apiKey, GeneralSettings general, string? instance = null) =>
        new(http.CreateClient(general.SslVerify ? Verified : Unverified), app, apiUrl, apiKey,
            TimeSpan.FromSeconds(general.ApiTimeout), clock, logs.CreateLogger<ArrClient>(), instance);

    public ArrClient Create(Instance instance, GeneralSettings general) => Create(instance.App, instance.ApiUrl, instance.ApiKey, general, instance.Name);

    public static void Register(IServiceCollection services)
    {
        foreach (var (name, verify) in new[] { (Verified, true), (Unverified, false) })
            services.AddHttpClient(name, c => c.Timeout = Timeout.InfiniteTimeSpan) // per-request timeout in ArrClient
                .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
                {
                    AllowAutoRedirect = false, // SEC-09: don't follow a server to somewhere else
                    SslOptions = verify ? new() : new() { RemoteCertificateValidationCallback = (_, _, _, _) => true },
                });
        services.AddSingleton<ArrClientFactory>();
    }
}
