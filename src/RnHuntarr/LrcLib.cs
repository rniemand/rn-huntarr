using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr;

/// <summary>LYR-01: LRCLIB (lrclib.net), a free and open lyrics database that needs no key.</summary>
public sealed partial class LrcLib(IHttpClientFactory factory, TimeProvider clock)
{
    public const string Api = "https://lrclib.net/api/";
    /// <summary>LRCLIB requires an app's name, version and project page.</summary>
    internal static readonly string UserAgent = $"rn-huntarr/{SystemEndpoints.Version.Split('+')[0]} (https://github.com/rniemand/rn-huntarr)";

    /// <summary>LRCLIB asks for one request at a time; holding this also keeps two lookups from storing the same track.</summary>
    public SemaphoreSlim Turn { get; } = new(1, 1);
    private DateTimeOffset _notBefore; // LRCLIB bans clients that ignore Retry-After

    /// <summary>The track's lyrics, best first: synced (LRC) ones, then plain; empty when LRCLIB has none. <paramref name="all"/> looks for
    /// others even when the exact track has synced ones. Call while holding <see cref="Turn"/>.</summary>
    public async Task<List<string>> Find(string title, string artist, string album, int seconds, bool all, GeneralSettings general, CancellationToken ct)
    {
        var timed = seconds is >= 1 and <= 3600;
        var found = new List<JsonElement>();
        if (await Get($"get?{Query(title, artist)}{(album.Length > 0 ? $"&album_name={Uri.EscapeDataString(album)}" : "")}{(timed ? $"&duration={seconds}" : "")}",
                general, ct) is { ValueKind: JsonValueKind.Object } exact)
            found.Add(exact);
        // Other albums and "(Remastered 2011)" titles: any recording of the same length. Without a length it could be another version.
        if (timed && (all || !found.Any(f => Str(f, "syncedLyrics").Length > 0))
            && await Get($"search?{Query(Suffix().Replace(title, ""), artist)}", general, ct) is { ValueKind: JsonValueKind.Array } others)
            found.AddRange(others.EnumerateArray().Where(o => o.ValueKind == JsonValueKind.Object
                && o.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number && Math.Abs(d.GetDouble() - seconds) <= 2.5));
        return found.Select(f => (Synced: Str(f, "syncedLyrics"), Plain: Str(f, "plainLyrics"))).OrderBy(f => f.Synced.Length == 0)
            .Select(f => f.Synced.Length > 0 ? f.Synced : f.Plain).Where(t => t.Length > 0).Distinct().ToList();
    }

    /// <summary>A friendly message for the UI.</summary>
    public static string Describe(Exception e) => ArrErrors.Describe(e, "LRCLIB");

    private async Task<JsonElement?> Get(string path, GeneralSettings general, CancellationToken ct)
    {
        if (clock.GetUtcNow() < _notBefore) throw new HttpRequestException("Rate limited.", null, HttpStatusCode.TooManyRequests);
        var http = factory.CreateClient(general.SslVerify ? ArrClientFactory.Verified : ArrClientFactory.Unverified);
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(general.ApiTimeout), clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        using var request = new HttpRequestMessage(HttpMethod.Get, Api + path);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                _notBefore = response.Headers.RetryAfter?.Date ?? clock.GetUtcNow() + (response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1));
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"{(int)response.StatusCode} {response.ReasonPhrase}", null, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>(linked.Token);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"No response within {general.ApiTimeout} s.");
        }
    }

    private static string Query(string title, string artist) => $"track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}";

    [GeneratedRegex(@"(?<=\S)\s*[(\[][^)\]]*[)\]]\s*$")]
    private static partial Regex Suffix();

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
}
