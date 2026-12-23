using System.Net;
using System.Text.Json;
using System.Xml.Linq;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Plex;

/// <summary>One title as an account left it. Id is the movie's TMDB or the show's TVDB number, null when Plex has none.</summary>
public sealed record PlexPlay(long Key, bool Movie, int? Id, int Season, int Episode, string Title, long At, bool Watched, double Position, double Duration);

/// <summary>PLEX-07: a movie, show or episode in Plex, as the account left it. Id as in <see cref="PlexPlay"/>; an episode has none.</summary>
public sealed record PlexItem(long Key, bool Movie, int? Id, int Season, int Episode, long At, bool Watched);

/// <summary>An account that can use the server; Token opens the server as that account.</summary>
public sealed record PlexUser(long Id, string Name, string Token);

/// <summary>PLEX-01..04: reads a Plex server and marks what was watched, and from plex.tv who else uses it.</summary>
public sealed class PlexApi(IHttpClientFactory http, TimeProvider clock)
{
    /// <summary>The owner's account number on their own server.</summary>
    public const long Owner = 1;
    private const int Page = 500;

    public sealed record Server(string Id, string Version, string OwnerName);

    public async Task<Server> GetServer(PlexSettings plex, GeneralSettings general, CancellationToken ct)
    {
        var json = await GetJson(plex, plex.ApiKey, "/", general, ct);
        return Str(json, "machineIdentifier") is { Length: > 0 } id ? new(id, Str(json, "version"), Str(json, "myPlexUsername"))
            : throw new JsonException("No machineIdentifier.");
    }

    /// <summary>PLEX-02: friends and home members the server is shared with. Only the owner's token may ask.</summary>
    public async Task<List<PlexUser>> GetShared(PlexSettings plex, Server server, GeneralSettings general, CancellationToken ct)
    {
        // always verified: this sends the owner's token over the internet
        var xml = await Send(ArrClientFactory.Verified, $"https://plex.tv/api/servers/{Uri.EscapeDataString(server.Id)}/shared_servers", plex.ApiKey, general, ct);
        return [.. XDocument.Parse(xml).Descendants("SharedServer")
            .Select(s => (Id: (long?)s.Attribute("userID") ?? 0, Name: (string?)s.Attribute("username"), Token: (string?)s.Attribute("accessToken")))
            .Where(s => s.Id > 0 && !string.IsNullOrEmpty(s.Token))
            .Select(s => new PlexUser(s.Id, string.IsNullOrEmpty(s.Name) ? $"Account {s.Id}" : s.Name, s.Token!))];
    }

    /// <summary>PLEX-02: the server's own names for its accounts. Home members without a plex.tv account have a name only here.</summary>
    public async Task<Dictionary<long, string>> GetNames(PlexSettings plex, GeneralSettings general, CancellationToken ct) =>
        Items(await GetJson(plex, plex.ApiKey, "/accounts", general, ct), "Account").Where(a => Str(a, "name").Length > 0)
            .GroupBy(a => Num(a, "id")).ToDictionary(g => g.Key, g => Str(g.First(), "name"));

    /// <summary>PLEX-03: what the token's account played or marked as watched after <paramref name="since"/>, oldest first. The play history
    /// (/status/sessions/history) isn't used: it also lists what was only started.</summary>
    public async Task<List<PlexPlay>> GetPlays(PlexSettings plex, string token, long since, GeneralSettings general, CancellationToken ct)
    {
        var plays = new List<PlexPlay>();
        foreach (var section in Items(await GetJson(plex, token, "/library/sections", general, ct), "Directory"))
        {
            var (key, movies) = (Uri.EscapeDataString(Str(section, "key")), Str(section, "type") == "movie");
            if (!movies && Str(section, "type") != "show") continue;
            var found = await Read(plex, token, $"/library/sections/{key}/all?type={(movies ? 1 : 4)}&includeGuids=1&sort=lastViewedAt:desc", general, ct,
                i => Num(i, "lastViewedAt") > since && (Num(i, "viewCount") > 0 || Num(i, "viewOffset") > 0));
            if (found.Count == 0) continue;
            // an episode's own ids aren't its show's
            var shows = movies ? [] : (await Read(plex, token, $"/library/sections/{key}/all?type=2&includeGuids=1", general, ct))
                .GroupBy(s => Str(s, "ratingKey")).ToDictionary(g => g.Key, g => ExternalId(g.First(), "tvdb://"));
            plays.AddRange(found.Select(i => new PlexPlay(Key(i), movies, movies ? ExternalId(i, "tmdb://") : shows.GetValueOrDefault(Str(i, "grandparentRatingKey")),
                (int)Num(i, "parentIndex"), (int)Num(i, "index"), Str(i, movies ? "title" : "grandparentTitle"), Num(i, "lastViewedAt"),
                Num(i, "viewCount") > 0, Num(i, "viewOffset") / 1000.0, Num(i, "duration") / 1000.0)));
        }
        return [.. plays.OrderBy(p => p.At)];
    }

    /// <summary>PLEX-07: every movie or show the token's account can see.</summary>
    public async Task<List<PlexItem>> GetTitles(PlexSettings plex, string token, bool movies, GeneralSettings general, CancellationToken ct)
    {
        var titles = new List<PlexItem>();
        foreach (var section in Items(await GetJson(plex, token, "/library/sections", general, ct), "Directory").Where(s => Str(s, "type") == (movies ? "movie" : "show")))
            titles.AddRange((await Read(plex, token, $"/library/sections/{Uri.EscapeDataString(Str(section, "key"))}/all?type={(movies ? 1 : 2)}&includeGuids=1", general, ct))
                .Select(i => Item(i, movies, ExternalId(i, movies ? "tmdb://" : "tvdb://"))));
        return titles;
    }

    public async Task<List<PlexItem>> GetEpisodes(PlexSettings plex, string token, long show, GeneralSettings general, CancellationToken ct) =>
        [.. (await Read(plex, token, $"/library/metadata/{show}/allLeaves?", general, ct)).Select(i => Item(i, false, null))];

    /// <summary>PLEX-09: every movie and show in Plex with its artwork and description.</summary>
    public async Task<(List<PlexTitle> Movies, List<PlexTitle> Shows)> GetArt(PlexSettings plex, GeneralSettings general, CancellationToken ct)
    {
        var (all, shown) = (new List<PlexTitle>(), new List<PlexTitle>());
        foreach (var section in Items(await GetJson(plex, plex.ApiKey, "/library/sections", general, ct), "Directory"))
        {
            var (path, movies) = ($"/library/sections/{Uri.EscapeDataString(Str(section, "key"))}/all?type=", Str(section, "type") == "movie");
            if (!movies && Str(section, "type") != "show") continue;
            var seasons = movies ? null : (await Read(plex, plex.ApiKey, $"{path}3", general, ct)).ToLookup(s => Str(s, "parentRatingKey"));
            (movies ? all : shown).AddRange((await Read(plex, plex.ApiKey, $"{path}{(movies ? 1 : 2)}&includeGuids=1", general, ct)).Select(i => new PlexTitle(Key(i),
                ExternalId(i, movies ? "tmdb://" : "tvdb://"), Str(i, "thumb"), Str(i, "art"), Str(i, "summary"), Num(i, "updatedAt"),
                seasons?[Str(i, "ratingKey")].DistinctBy(s => Num(s, "index")).ToDictionary(s => (int)Num(s, "index"), s => Str(s, "thumb")) ?? [])));
        }
        return (all, shown);
    }

    /// <summary>PLEX-10</summary>
    public async Task<List<PlexEpisode>> GetEpisodeArt(PlexSettings plex, long show, GeneralSettings general, CancellationToken ct) =>
        [.. (await Read(plex, plex.ApiKey, $"/library/metadata/{show}/allLeaves?", general, ct))
            .Select(i => new PlexEpisode((int)Num(i, "parentIndex"), (int)Num(i, "index"), Str(i, "thumb"), Str(i, "summary")))];

    /// <summary>PLEX-11: a picture, made smaller by Plex: the originals are often a few MB.</summary>
    public async Task<(byte[] Bytes, string? ContentType)> GetPicture(PlexSettings plex, string path, int width, int height, TimeSpan patience, GeneralSettings general, CancellationToken ct)
    {
        Task<(byte[], string?)> Get(string url) => Send(Client(general), plex.ApiUrl + url, plex.ApiKey, patience, async (c, t) => (await c.ReadAsByteArrayAsync(t), c.Headers.ContentType?.MediaType), ct);
        try { return await Get($"/photo/:/transcode?width={width}&height={height}&minSize=1&url={Uri.EscapeDataString(path)}"); }
        catch (HttpRequestException e) when (e.StatusCode is not null) { return await Get(path); } // it can't; the original then
    }

    /// <summary>PLEX-07: marks the item as watched, or saves the place in it. Returns the time Plex gave that.</summary>
    public async Task<long> SendPlay(PlexSettings plex, string token, long key, double? position, GeneralSettings general, CancellationToken ct)
    {
        await Send(Client(general), position is { } seconds
            ? $"{plex.ApiUrl}/:/progress?key={key}&identifier=com.plexapp.plugins.library&time={(long)(seconds * 1000)}&state=stopped"
            : $"{plex.ApiUrl}/:/scrobble?key={key}&identifier=com.plexapp.plugins.library", token, general, ct);
        return Items(await GetJson(plex, token, $"/library/metadata/{key}", general, ct), "Metadata").Select(i => Num(i, "lastViewedAt")).FirstOrDefault();
    }

    /// <summary>SUBS-06/10: has Plex look at a movie or episode again: "refresh" for the subtitle files beside it, "analyze" for the tracks inside.</summary>
    public Task Reread(PlexSettings plex, long key, string what, GeneralSettings general, CancellationToken ct) => Send(Client(general), $"{plex.ApiUrl}/library/metadata/{key}/{what}",
        plex.ApiKey, TimeSpan.FromSeconds(general.ApiTimeout), (c, t) => c.ReadAsStringAsync(t), ct, HttpMethod.Put);

    private static PlexItem Item(JsonElement i, bool movie, int? id) =>
        new(Key(i), movie, id, (int)Num(i, "parentIndex"), (int)Num(i, "index"), Num(i, "lastViewedAt"), Num(i, "viewCount") > 0);

    /// <summary>Every page of a list. With <paramref name="wanted"/>, only those, which come first: a page without any is the last worth reading.</summary>
    private async Task<List<JsonElement>> Read(PlexSettings plex, string token, string path, GeneralSettings general, CancellationToken ct, Func<JsonElement, bool>? wanted = null)
    {
        var all = new List<JsonElement>();
        for (var start = 0; ; start += Page)
        {
            var page = Items(await GetJson(plex, token, $"{path}&X-Plex-Container-Start={start}&X-Plex-Container-Size={Page}", general, ct), "Metadata").ToList();
            var kept = wanted is null ? page : page.Where(wanted).ToList();
            all.AddRange(kept);
            if (page.Count != Page || kept.Count == 0) return all;
        }
    }

    /// <summary>A friendly, token-free message for the UI (SEC-09).</summary>
    public static string Describe(Exception e) => e is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized }
        ? "Unauthorized (401): the Plex token is wrong or isn't the server owner's." : ArrErrors.Describe(e, "Plex");

    private async Task<JsonElement> GetJson(PlexSettings plex, string token, string path, GeneralSettings general, CancellationToken ct)
    {
        using var json = JsonDocument.Parse(await Send(Client(general), plex.ApiUrl + path, token, general, ct));
        return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("MediaContainer", out var c) && c.ValueKind == JsonValueKind.Object
            ? c.Clone() : throw new JsonException("No MediaContainer.");
    }

    private static string Client(GeneralSettings general) => general.SslVerify ? ArrClientFactory.Verified : ArrClientFactory.Unverified;

    private Task<string> Send(string client, string url, string token, GeneralSettings general, CancellationToken ct) =>
        Send(client, url, token, TimeSpan.FromSeconds(general.ApiTimeout), (c, t) => c.ReadAsStringAsync(t), ct);

    private async Task<T> Send<T>(string client, string url, string token, TimeSpan timeout, Func<HttpContent, CancellationToken, Task<T>> read, CancellationToken ct,
        HttpMethod? method = null)
    {
        using var timeoutCts = new CancellationTokenSource(timeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        using var req = new HttpRequestMessage(method ?? HttpMethod.Get, url);
        req.Headers.Add("X-Plex-Token", token); // a header, so it's in no log or address
        req.Headers.Add("X-Plex-Client-Identifier", "rn-huntarr");
        req.Headers.Add("Accept", "application/json"); // plex.tv's shared_servers answers in XML all the same
        try
        {
            using var response = await http.CreateClient(client).SendAsync(req, HttpCompletionOption.ResponseHeadersRead, linked.Token);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"{(int)response.StatusCode} {response.ReasonPhrase}", null, response.StatusCode);
            return await read(response.Content, linked.Token);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"No response within {timeout.TotalSeconds} s.");
        }
    }

    private static long Key(JsonElement item) => long.TryParse(Str(item, "ratingKey"), out var key) ? key : 0;

    private static int? ExternalId(JsonElement item, string scheme) =>
        Items(item, "Guid").Select(g => Str(g, "id")).Where(g => g.StartsWith(scheme, StringComparison.Ordinal))
            .Select(g => int.TryParse(g[scheme.Length..], out var id) ? id : (int?)null).FirstOrDefault();

    private static IEnumerable<JsonElement> Items(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object) : [];

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    private static long Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
}
