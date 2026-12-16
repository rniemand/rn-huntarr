using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr;

/// <summary>LDISC-01: Last.fm's <c>artist.getSimilar</c>, the source of Lidarr's Discover tab.</summary>
public static class LastFm
{
    public const string Api = "https://ws.audioscrobbler.com/2.0/";

    /// <summary>One similar artist: its MusicBrainz id (Lidarr's foreign id; empty when Last.fm has none), name and match (0..1).</summary>
    public sealed record Similar(string Mbid, string Name, double Match);

    /// <summary>
    /// Up to <paramref name="limit"/> artists like <paramref name="artist"/>. Last.fm reports errors in the body
    /// (<c>{"error": 6, "message": …}</c>), often with a 4xx: an unknown artist gives an empty list, a bad key throws.
    /// </summary>
    public static async Task<List<Similar>> GetSimilar(IHttpClientFactory factory, string apiKey, string artist, int limit,
        GeneralSettings general, TimeProvider clock, CancellationToken ct)
    {
        var url = $"{Api}?method=artist.getsimilar&autocorrect=1&format=json&limit={limit}"
            + $"&artist={Uri.EscapeDataString(artist)}&api_key={Uri.EscapeDataString(apiKey)}";
        var http = factory.CreateClient(general.SslVerify ? ArrClientFactory.Verified : ArrClientFactory.Unverified);
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(general.ApiTimeout), clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        JsonElement json;
        HttpStatusCode status;
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, linked.Token);
            status = response.StatusCode;
            json = response.Content.Headers.ContentType?.MediaType?.Contains("json") == true
                ? await response.Content.ReadFromJsonAsync<JsonElement>(linked.Token) : default;
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"No response within {general.ApiTimeout} s.");
        }

        if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty("error", out var code) && code.TryGetInt32(out var error))
        {
            if (error == 6) return []; // artist not found
            var message = json.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
            throw new LastFmException($"Last.fm: {message ?? $"error {error}"}.");
        }
        if (!((int)status is >= 200 and < 300)) throw new HttpRequestException($"{(int)status} {status}", null, status);
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("similarartists", out var list)
            || !list.TryGetProperty("artist", out var artists) || artists.ValueKind != JsonValueKind.Array)
            throw new JsonException("Not a Last.fm similar artists answer.");

        return artists.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.Object).Select(a => new Similar(
            Str(a, "mbid"), Str(a, "name"),
            // match comes as a string ("0.83"), sometimes as a number
            a.TryGetProperty("match", out var x) && (x.ValueKind == JsonValueKind.Number ? x.TryGetDouble(out var d)
                : double.TryParse(x.GetString(), System.Globalization.CultureInfo.InvariantCulture, out d)) ? d : 0))
            .Where(s => s.Name.Length > 0).ToList();
    }

    /// <summary>A friendly, key-free message for the UI (SEC-09).</summary>
    public static string Describe(Exception e) => e is LastFmException ? e.Message : ArrErrors.Describe(e, "Last.fm");

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
}

/// <summary>An error Last.fm reported in its answer (bad key, rate limit…); the message is Last.fm's own.</summary>
public sealed class LastFmException(string message) : Exception(message);
