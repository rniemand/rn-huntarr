using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr;

/// <summary>SDISC-01: TMDB's TV recommendations, the source of Sonarr's Discover tab.</summary>
public static class Tmdb
{
    public const string Api = "https://api.themoviedb.org/3/";

    /// <summary>A recommended show; <paramref name="PosterPath"/> is TMDB's ("/x.jpg"), or empty.</summary>
    public sealed record Show(int Id, string Name, int Year, string? Overview, string PosterPath, List<int> GenreIds);

    /// <summary>TMDB's recommendations for a show (its first page, 20); an unknown show gives an empty list.</summary>
    public static async Task<List<Show>> GetRecommendations(IHttpClientFactory factory, string apiKey, int tmdbId, GeneralSettings general,
        TimeProvider clock, CancellationToken ct)
    {
        if (await GetJson(factory, apiKey, $"tv/{tmdbId}/recommendations?page=1", general, clock, ct) is not { } json) return [];
        if (!json.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            throw new JsonException("Not a TMDB recommendations answer.");
        return results.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object && Int(r, "id") > 0).Select(r => new Show(
            Int(r, "id"), Str(r, "name"), int.TryParse(Str(r, "first_air_date").Split('-')[0], out var y) ? y : 0,
            Str(r, "overview") is { Length: > 0 } o ? o : null, Str(r, "poster_path"),
            r.TryGetProperty("genre_ids", out var g) && g.ValueKind == JsonValueKind.Array
                ? g.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32()).ToList() : []))
            .Where(s => s.Name.Length > 0).ToList();
    }

    /// <summary>TMDB's TV genre names by id.</summary>
    public static async Task<Dictionary<int, string>> GetGenres(IHttpClientFactory factory, string apiKey, GeneralSettings general,
        TimeProvider clock, CancellationToken ct) =>
        await GetJson(factory, apiKey, "genre/tv/list", general, clock, ct) is { } json
            && json.TryGetProperty("genres", out var genres) && genres.ValueKind == JsonValueKind.Array
            ? genres.EnumerateArray().Where(g => g.ValueKind == JsonValueKind.Object && Int(g, "id") > 0)
                .GroupBy(g => Int(g, "id")).ToDictionary(g => g.Key, g => Str(g.First(), "name"))
            : [];

    /// <summary>SDISC-02/03: the show's TVDB id (how Sonarr knows it), or null when TMDB has none.</summary>
    public static async Task<int?> GetTvdbId(IHttpClientFactory factory, string apiKey, int tmdbId, GeneralSettings general,
        TimeProvider clock, CancellationToken ct) =>
        await GetJson(factory, apiKey, $"tv/{tmdbId}/external_ids", general, clock, ct) is { } json && Int(json, "tvdb_id") is > 0 and var id
            ? id : null;

    /// <summary>MEDIA-32: a movie's or show's trailer on YouTube, its cast, who directed or created it (MEDIA-65) and the ids of what TMDB recommends with it, best first.</summary>
    public sealed record More(string? Trailer, List<Media.MediaPerson> Cast, List<int> Similar, List<Media.MediaPerson> Makers);

    public static async Task<More> GetMore(IHttpClientFactory factory, string apiKey, bool movie, int tmdbId, GeneralSettings general, TimeProvider clock, CancellationToken ct)
    {
        if (await GetJson(factory, apiKey, $"{(movie ? "movie" : "tv")}/{tmdbId}?append_to_response=credits,videos,recommendations", general, clock, ct) is not { } json) return new(null, [], [], []);
        static IEnumerable<JsonElement> List(JsonElement of, string part, string list) =>
            of.TryGetProperty(part, out var p) && p.ValueKind == JsonValueKind.Object && p.TryGetProperty(list, out var l) && l.ValueKind == JsonValueKind.Array
                ? l.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object) : [];
        return new(List(json, "videos", "results").Where(v => Str(v, "site") == "YouTube" && Str(v, "type") is "Trailer" or "Teaser")
                .OrderBy(v => Str(v, "type") == "Trailer" ? 0 : 1).Select(v => Str(v, "key")).FirstOrDefault(),
            [.. List(json, "credits", "cast").Where(c => Str(c, "name").Length > 0).OrderBy(c => Int(c, "order")).Take(Media.MediaPlan.Most)
                .Select(c => new Media.MediaPerson(Str(c, "name"), Str(c, "character"), Str(c, "profile_path") is { Length: > 0 } p ? $"https://image.tmdb.org/t/p/original{p}" : null, Int(c, "id")))],
            [.. List(json, "recommendations", "results").Select(r => Int(r, "id")).Where(id => id > 0)],
            [.. (movie ? List(json, "credits", "crew").Where(c => Str(c, "job") == "Director")
                : json.TryGetProperty("created_by", out var by) && by.ValueKind == JsonValueKind.Array ? by.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object) : [])
                .Where(c => Str(c, "name").Length > 0).Select(c => new Media.MediaPerson(Str(c, "name"), null, null, Int(c, "id")))]);
    }

    /// <summary>MEDIA-44: someone, with the TMDB ids of the movies and shows they play in or directed.</summary>
    /// <param name="Films">MEDIA-46: the best known of the movies, as they may not be here.</param>
    public sealed record Person(string Name, string? Picture, List<int> Movies, List<int> Shows, List<Film> Films);
    public sealed record Film(int Id, string Title, int Year, string? Poster);

    public static async Task<Person> GetPerson(IHttpClientFactory factory, string apiKey, int id, GeneralSettings general, TimeProvider clock, CancellationToken ct)
    {
        if (await GetJson(factory, apiKey, $"person/{id}?append_to_response=combined_credits", general, clock, ct) is not { } json) return new("", null, [], [], []);
        List<JsonElement> Credits(string part) => json.TryGetProperty("combined_credits", out var c) && c.ValueKind == JsonValueKind.Object && c.TryGetProperty(part, out var l) && l.ValueKind == JsonValueKind.Array
            ? l.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).ToList() : [];
        List<JsonElement> cast = [.. Credits("cast"), .. Credits("crew").Where(x => Str(x, "job") is "Director" or "Creator")]; // MEDIA-60
        List<int> Of(string kind) => [.. cast.Where(x => Str(x, "media_type") == kind).Select(x => Int(x, "id")).Where(x => x > 0).Distinct()];
        return new(Str(json, "name"), Str(json, "profile_path") is { Length: > 0 } p ? $"https://image.tmdb.org/t/p/original{p}" : null, Of("movie"), Of("tv"),
            [.. cast.Where(x => Str(x, "media_type") == "movie" && Int(x, "id") > 0 && Str(x, "title").Length > 0 && !(x.TryGetProperty("adult", out var a) && a.ValueKind == JsonValueKind.True)
                    && !Str(x, "character").StartsWith("Self", StringComparison.Ordinal) // interviews and award shows
                    && DateOnly.TryParseExact(Str(x, "release_date"), "yyyy-MM-dd", out var day) && day.ToDateTime(default) <= clock.GetUtcNow().UtcDateTime)
                .OrderByDescending(x => Int(x, "vote_count")).DistinctBy(x => Int(x, "id")).Take(60)
                .Select(x => new Film(Int(x, "id"), Str(x, "title"), int.Parse(Str(x, "release_date")[..4]), Str(x, "poster_path") is { Length: > 0 } poster ? $"https://image.tmdb.org/t/p/w185{poster}" : null))]);
    }

    /// <summary>MEDIA-60: people by name, the best known first. Known: what for, "Acting" or "Directing".</summary>
    public sealed record Found(int Id, string Name, string? Picture, string? Known);

    public static async Task<List<Found>> FindPeople(IHttpClientFactory factory, string apiKey, string name, GeneralSettings general, TimeProvider clock, CancellationToken ct) =>
        await GetJson(factory, apiKey, $"search/person?include_adult=false&query={Uri.EscapeDataString(name)}", general, clock, ct) is { } json && json.TryGetProperty("results", out var l) && l.ValueKind == JsonValueKind.Array
            ? [.. l.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Object && Int(p, "id") > 0 && Str(p, "name").Length > 0)
                .Select(p => new Found(Int(p, "id"), Str(p, "name"), Str(p, "profile_path") is { Length: > 0 } at ? $"https://image.tmdb.org/t/p/original{at}" : null, Str(p, "known_for_department") is { Length: > 0 } k ? k : null))] : [];

    /// <summary>A friendly, key-free message for the UI (SEC-09).</summary>
    public static string Describe(Exception e) => e is TmdbException ? e.Message : ArrErrors.Describe(e, "TMDB");

    /// <summary>
    /// A GET to TMDB; null when it doesn't know the item (404). A v4 read access token (a JWT, "eyJ…") goes in the
    /// Authorization header, a v3 key in the query. TMDB reports errors as <c>{"status_code": 7, "status_message": …}</c>.
    /// </summary>
    private static async Task<JsonElement?> GetJson(IHttpClientFactory factory, string apiKey, string path, GeneralSettings general,
        TimeProvider clock, CancellationToken ct)
    {
        var bearer = apiKey.StartsWith("eyJ", StringComparison.Ordinal);
        var url = Api + path + (bearer ? "" : $"{(path.Contains('?') ? '&' : '?')}api_key={Uri.EscapeDataString(apiKey)}");
        var http = factory.CreateClient(general.SslVerify ? ArrClientFactory.Verified : ArrClientFactory.Unverified);
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(general.ApiTimeout), clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (bearer) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        try
        {
            using var response = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, linked.Token);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            var json = response.Content.Headers.ContentType?.MediaType?.Contains("json") == true
                ? await response.Content.ReadFromJsonAsync<JsonElement>(linked.Token) : default;
            if (!response.IsSuccessStatusCode)
                throw json.ValueKind == JsonValueKind.Object && Str(json, "status_message") is { Length: > 0 } m
                    ? new TmdbException($"TMDB: {m}")
                    : new HttpRequestException($"{(int)response.StatusCode} {response.ReasonPhrase}", null, response.StatusCode);
            return json.ValueKind == JsonValueKind.Object ? json : throw new JsonException("Not a JSON object.");
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"No response within {general.ApiTimeout} s.");
        }
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    private static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;
}

/// <summary>An error TMDB reported in its answer (bad key, rate limit…); the message is TMDB's own.</summary>
public sealed class TmdbException(string message) : Exception(message);
