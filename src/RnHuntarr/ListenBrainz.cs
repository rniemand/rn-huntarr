using System.Net.Http.Json;
using System.Text.Json;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr;

/// <summary>LDISC-01: ListenBrainz's similar artists (by MusicBrainz id, no key needed), the source of Lidarr's Discover tab.</summary>
public static class ListenBrainz
{
    // shortcut: a ListenBrainz Labs endpoint, with the algorithm its own site uses; if Labs drops or renames it, this breaks.
    public const string Api = "https://labs.api.listenbrainz.org/similar-artists/json";
    public const string Algorithm = "session_based_days_7500_session_300_contribution_5_threshold_10_limit_100_filter_True_skip_30";

    /// <summary>One similar artist: its MusicBrainz id, name, MusicBrainz disambiguation (may be empty) and score (0..1, best = 1).</summary>
    public sealed record Similar(string Mbid, string Name, string Comment, double Score);

    /// <summary>The <paramref name="limit"/> artists most like the one with MusicBrainz id <paramref name="mbid"/>; unknown → empty.</summary>
    public static async Task<List<Similar>> GetSimilar(IHttpClientFactory factory, Guid mbid, int limit, GeneralSettings general,
        TimeProvider clock, CancellationToken ct)
    {
        var http = factory.CreateClient(general.SslVerify ? ArrClientFactory.Verified : ArrClientFactory.Unverified);
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(general.ApiTimeout), clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        JsonElement json;
        try
        {
            using var response = await http.GetAsync($"{Api}?artist_mbids={mbid}&algorithm={Algorithm}", HttpCompletionOption.ResponseHeadersRead, linked.Token);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"{(int)response.StatusCode} {response.ReasonPhrase}", null, response.StatusCode);
            json = await response.Content.ReadFromJsonAsync<JsonElement>(linked.Token);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"No response within {general.ApiTimeout} s.");
        }
        if (json.ValueKind != JsonValueKind.Array) throw new JsonException("Not a ListenBrainz similar artists answer.");

        // Scores are shared listening sessions, so they're scaled to the seed's best before seeds are compared.
        var found = json.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.Object)
            .Select(a => (Mbid: Str(a, "artist_mbid"), Name: Str(a, "name"), Comment: Str(a, "comment"),
                Raw: a.TryGetProperty("score", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetDouble() : 0))
            .Where(a => a.Name.Length > 0 && Guid.TryParse(a.Mbid, out _))
            .OrderByDescending(a => a.Raw).Take(limit).ToList();
        var best = found.Count > 0 ? Math.Max(found[0].Raw, 1) : 1;
        return found.Select(a => new Similar(a.Mbid.ToLowerInvariant(), a.Name, a.Comment, a.Raw / best)).ToList();
    }

    /// <summary>A friendly message for the UI.</summary>
    public static string Describe(Exception e) => ArrErrors.Describe(e, "ListenBrainz");

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
}
