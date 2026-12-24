using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Transcode;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>CACHE-01..07 for Lidarr: artists, albums and tracks come from the cache; every Lidarr write, and an encode's or restore's
/// rescan once Lidarr has finished it, invalidates what it touched.</summary>
public sealed class LidarrCacheTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private const string Mbid = "a74b1b7f-71a5-4011-9441-d0b5e4122711";
    private readonly TestApp _app = new();
    private readonly HttpClient _http;
    private string _command = "started";

    public LidarrCacheTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(path switch
        {
            "artist" => Json("""[{"id": 2, "artistName": "Portishead", "monitored": true, "qualityProfileId": 4, "statistics": {"trackFileCount": 2}}, {"id": 3, "artistName": "Massive Attack", "monitored": true, "statistics": {"trackFileCount": 0}}]"""),
            "artist/2" => Json("""{"id": 2, "artistName": "Portishead", "monitored": true}"""),
            "album?artistId=2" => Json("""[{"id": 20, "title": "Dummy", "monitored": true, "artistId": 2}]"""),
            "album" => Json("""[{"id": 20, "title": "Dummy", "monitored": true, "artistId": 2, "added": "2026-12-01T10:00:00Z"}]"""),
            "album/20" => Json("""{"id": 20, "title": "Dummy", "monitored": true, "artistId": 2}"""),
            "album/99" => Status(HttpStatusCode.NotFound), // Lidarr can't say whose album
            "trackfile?artistId=2" or "trackfile?albumId=20" => Json("""[{"id": 301, "albumId": 20, "artistId": 2, "path": "/music/P/Dummy/01.flac", "size": 10}]"""),
            "track?albumId=20" => Json("""[{"id": 1, "title": "Mysterons", "hasFile": true, "trackFileId": 301, "albumId": 20}]"""),
            "track?artistId=2" => Json("""[{"id": 1, "title": "Mysterons", "hasFile": true, "trackFileId": 301, "albumId": 20}]"""),
            "rootfolder" => Json("""[{"path": "/music", "defaultMetadataProfileId": 1}]"""),
            "artist/lookup?term=lidarr:" + Mbid => Json($$"""[{"foreignArtistId": "{{Mbid}}", "artistName": "Tricky"}]"""),
            "command" => Json("""{"id": 7, "name": "RescanFolders", "status": "queued"}"""),
            "command/7" => Json($$"""{"id": 7, "name": "RescanFolders", "status": "{{_command}}"}"""),
            "importlistexclusion" => Json("[]"),
            _ => Json("{}"), // the writes
        });
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<string> Create()
    {
        using var res = await _http.PostAsync("/api/apps/lidarr/instances", JsonContent.Create(new { api_url = "http://lidarr:8686", api_key = Key }));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }

    private int Reads(string pathAndQuery) => _app.Arr.Requests.Count(r => r.Method == HttpMethod.Get && r.Url.EndsWith("/api/v1/" + pathAndQuery));

    private async Task<string?> State(string url)
    {
        using var res = await _http.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return res.Headers.TryGetValues("X-Cache", out var v) ? v.Single() : null;
    }

    private HuntarrDb Db() => _app.Services.CreateScope().ServiceProvider.GetRequiredService<HuntarrDb>();

    private static readonly string[] Primed =
        ["artists", "albums", "artist/2", "artist/3", "albums/2", "albums/3", "tracks/20", "tracks/artist/2", "trackfiles/artist/2", "calendar/x", "discover", "other"];

    private async Task<Instance> Prime(string id)
    {
        var instance = await Db().Instances.AsNoTracking().SingleAsync(i => i.Id == Guid.Parse(id));
        var cache = _app.Services.GetRequiredService<ArrCache>();
        foreach (var key in Primed) await cache.Get(instance, key, false, _ => Task.FromResult(0), CancellationToken.None);
        return instance;
    }

    private IEnumerable<string> Invalid() => Db().ArrCache.Where(e => e.Invalid).Select(e => e.Key).AsEnumerable().Order();

    [Fact]
    public async Task Artists_albums_and_tracks_are_served_from_the_cache()
    {
        var id = await Create();
        foreach (var url in new[] { "artists", "artists/formats", "artists/2", "artists/2/albums", "albums/20/tracks", "artists/2/tracks", "albums" })
        {
            Assert.Contains(await State($"/api/instances/{id}/{url}"), new[] { "live", "fresh" }); // fresh where it shares an entry read earlier
            Assert.Equal("fresh", await State($"/api/instances/{id}/{url}"));
        }
        // The formats and the albums share the artist's track files; the album's tracks and files are one row.
        Assert.Equal((1, 1, 1, 1, 1, 1, 1, 1), (Reads("artist"), Reads("artist/2"), Reads("album?artistId=2"), Reads("trackfile?artistId=2"),
            Reads("track?albumId=20"), Reads("trackfile?albumId=20"), Reads("track?artistId=2"), Reads("album")));
        // LIB-37, 62: the whole library's albums name their artist, with its quality profile.
        var album = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/albums"))![0]!;
        Assert.Equal(("Portishead", 4), (album["artist_name"]!.GetValue<string>(), album["artist_quality_profile_id"]!.GetValue<int>()));
    }

    [Fact] // CACHE-13
    public async Task After_a_change_only_that_artist_is_read_again_for_the_whole_lists()
    {
        var id = await Create();
        await State($"/api/instances/{id}/albums");
        var inner = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path switch
        {
            "album?artistId=2" => Task.FromResult(Json("""[{"id": 20, "title": "Dummy", "monitored": false, "artistId": 2}, {"id": 21, "title": "Third", "artistId": 2}]""")),
            "artist/2" => Task.FromResult(Json("""{"id": 2, "artistName": "Portishead (UK)", "monitored": true}""")),
            _ => inner(path, ct),
        };
        var cache = _app.Services.GetRequiredService<ArrCache>();
        Task Portishead() => cache.Invalidate(Guid.Parse(id), [2], ["artists", "albums"], ["artist/2", "albums/2"]);
        await Portishead();

        var albums = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/albums"))!.AsArray();
        Assert.Equal([("Dummy", false, "Portishead (UK)"), ("Third", false, "Portishead (UK)")], albums.Select(a =>
            (a!["title"]!.GetValue<string>(), a["monitored"]!.GetValue<bool>(), a["artist_name"]!.GetValue<string>())));
        Assert.Equal((1, 1), (Reads("album"), Reads("artist"))); // the whole lists weren't asked for again
        Assert.Empty(Invalid().Intersect(["albums", "artists"]));

        // Deleted: gone from both lists.
        _app.Arr.Respond = (path, ct) => path is "artist/2" or "album?artistId=2" ? Task.FromResult(Status(HttpStatusCode.NotFound)) : inner(path, ct);
        await Portishead();
        Assert.Equal("[]", await _http.GetStringAsync($"/api/instances/{id}/albums"));
        Assert.DoesNotContain("Portishead", await _http.GetStringAsync($"/api/instances/{id}/artists"));

        // Any artist may have changed: the whole list.
        await cache.Invalidate(Guid.Parse(id), "artists", "albums");
        Assert.Contains("Dummy", await _http.GetStringAsync($"/api/instances/{id}/albums"));
        Assert.Equal(2, Reads("album"));
        // A known artist after that doesn't narrow it down again.
        await cache.Invalidate(Guid.Parse(id), "artists", "albums");
        await Portishead();
        await State($"/api/instances/{id}/albums");
        Assert.Equal(3, Reads("album"));
    }

    [Fact] // CACHE-14
    public async Task The_second_ask_reads_only_the_files_of_artists_that_changed()
    {
        var id = await Create();
        var url = $"/api/instances/{id}/artists/formats";
        await State(url);
        Assert.Equal("live", await State(url + "?refresh=true&changed=true"));
        Assert.Equal((2, 1), (Reads("artist"), Reads("trackfile?artistId=2"))); // nothing changed

        var inner = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path == "artist"
            ? Task.FromResult(Json("""[{"id": 2, "artistName": "Portishead", "statistics": {"trackFileCount": 3}}]""")) : inner(path, ct);
        await State(url + "?refresh=true&changed=true");
        Assert.Equal(2, Reads("trackfile?artistId=2"));
        await State(url + "?refresh=true&changed=true");
        Assert.Equal(2, Reads("trackfile?artistId=2"));
        await State(url + "?refresh=true"); // Reload
        Assert.Equal(3, Reads("trackfile?artistId=2"));

        await Db().ArrCache.Where(e => e.Key == "trackfiles/artist/2").ExecuteUpdateAsync(u => u.SetProperty(e => e.FetchedAt, DateTime.UtcNow.AddHours(-25)));
        await State(url + "?refresh=true&changed=true");
        Assert.Equal(4, Reads("trackfile?artistId=2")); // a day old
    }

    [Fact] // CACHE-14: the stored files are gone through 25 artists at a time
    public async Task Every_artist_is_there_when_the_files_come_in_parts()
    {
        var id = await Create();
        using (var res = await _http.PutAsync("/api/settings/general", JsonContent.Create(new { encoding_enabled = true, encoding_format = "mp3" }))) Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var artists = Enumerable.Range(1, 60).ToList();
        _app.Arr.Respond = (path, _) => Task.FromResult(path == "artist"
            ? Json($"[{string.Join(',', artists.Select(a => $$$"""{"id": {{{a}}}, "artistName": "Artist {{{a:00}}}", "statistics": {"trackFileCount": 1}}"""))}]")
            : int.TryParse(path.Replace("trackfile?artistId=", ""), out var n)
                ? Json($$"""[{"id": {{n}}, "albumId": {{n}}, "artistId": {{n}}, "path": "/music/{{n}}/01.{{(n % 2 == 0 ? "mp3" : "flac")}}", "quality": {"quality": {"name": "{{(n % 2 == 0 ? "MP3-320" : "FLAC")}}"} } }]""")
                : Json("[]"));
        foreach (var state in new[] { "from Lidarr", "stored" })
        {
            var formats = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/artists/formats"))!.AsObject();
            Assert.Equal(artists.Select(a => (a.ToString(), a % 2 == 0)), formats.Select(f => (f.Key, f.Value!.GetValue<bool>())));
            var todo = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/encoding/candidates"))!.AsArray();
            Assert.Equal(artists.Where(a => a % 2 == 1).Select(a => ($"Artist {a:00}", "FLAC")),
                todo.Where(t => t!["path"]!.GetValue<string>().EndsWith("flac")).Select(t => (t!["artist_name"]!.GetValue<string>(), t["quality"]!.GetValue<string>())));
            Assert.True(artists.All(a => Reads($"trackfile?artistId={a}") == 1), state); // each asked for once
        }
    }

    [Fact] // CACHE-14, UI-54
    public async Task Only_the_long_lists_are_compressed()
    {
        var id = await Create();
        foreach (var (url, compressed) in new[] { ("albums", true), ("artists", false), ("artists/2/albums", false) })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/instances/{id}/{url}");
            request.Headers.Add("Accept-Encoding", "br");
            using var res = await _http.SendAsync(request);
            Assert.Equal((HttpStatusCode.OK, compressed), (res.StatusCode, res.Content.Headers.ContentEncoding.Contains("br")));
        }
    }

    [Fact] // CACHE-15
    public async Task The_lists_are_loaded_ahead()
    {
        var id = await Create();
        using (var res = await _http.PutAsync("/api/settings/general", JsonContent.Create(new { encoding_enabled = true }))) Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var warmer = ActivatorUtilities.CreateInstance<LibraryWarmer>(_app.Services);
        await warmer.Check(CancellationToken.None);
        foreach (var url in new[] { "albums", "encoding/candidates" }) Assert.Equal("fresh", await State($"/api/instances/{id}/{url}"));
        Assert.Equal((1, 1), (Reads("album"), Reads("trackfile?artistId=2")));
    }

    public static TheoryData<string, string, string[]> Writes => new()
    {
        { "PUT", "artists/2/monitored", ["artists", "albums", "artist/2", "albums/2", "calendar/x"] },
        { "PUT", "artists/2/quality-profile", ["artists", "albums", "artist/2", "albums/2", "calendar/x"] },
        { "PUT", "artists/edit", ["artists", "albums", "artist/2", "artist/3", "albums/2", "albums/3", "calendar/x"] }, // LIB-68
        { "PUT", "albums/20/monitored", ["artists", "albums", "artist/2", "albums/2", "calendar/x"] },
        { "DELETE", "albums/20/files", ["artists", "albums", "artist/2", "albums/2", "trackfiles/artist/2", "tracks/artist/2", "tracks/20", "calendar/x"] },
        { "POST", $"artist-discover/{Mbid}/add", ["artists", "albums", "discover", "calendar/x"] },
        { "POST", $"artist-discover/{Mbid}/ignore", ["discover"] },
        { "DELETE", $"artist-discover/{Mbid}/ignore", ["discover"] }, // DISC-06
        { "POST", "upgrades/20/ignore", ["artists", "albums", "artist/2", "albums/2", "tracks/20", "calendar/x"] },
        { "POST", "missing/20/ignore", ["artists", "albums", "artist/2", "albums/2", "tracks/20", "calendar/x"] },
        { "POST", "missing/99/ignore", ["artists", "albums", "artist/2", "artist/3", "albums/2", "albums/3", "tracks/20", "tracks/artist/2", "trackfiles/artist/2", "calendar/x"] },
    };

    [Theory, MemberData(nameof(Writes))] // CACHE-04: §6, Lidarr rows
    public async Task Each_lidarr_write_invalidates_exactly_what_it_touched(string method, string path, string[] invalid)
    {
        var id = await Create();
        await Prime(id);

        using var request = new HttpRequestMessage(new HttpMethod(method), $"/api/instances/{id}/{path}")
        {
            Content = JsonContent.Create<object>(path.EndsWith("monitored") ? new { monitored = false }
                : path.EndsWith("/edit") ? new { ids = new[] { 2, 3 }, monitored = false } : new { quality_profile_id = 1 }),
        };
        using var res = await _http.SendAsync(request);
        Assert.True(res.IsSuccessStatusCode, $"{method} {path}: {res.StatusCode} {await res.Content.ReadAsStringAsync()}");

        Assert.Equal(invalid.Order(), Invalid());
    }

    [Fact] // CACHE-04: an encode's or restore's rescan invalidates the album once Lidarr has finished it, not before
    public async Task Rescan_after_encoding_invalidates_the_album_once_lidarr_has_finished()
    {
        var id = await Create();
        await Prime(id);
        var encoder = _app.Services.GetRequiredService<Encoder>();

        await encoder.Rescan(Db(), Guid.Parse(id), 20, ["/music/P/Dummy"], CancellationToken.None);
        await Task.Delay(1500);
        Assert.Empty(Invalid()); // still rescanning
        _command = "completed";

        string[] expected = ["artists", "albums", "artist/2", "albums/2", "trackfiles/artist/2", "tracks/artist/2", "tracks/20", "calendar/x"];
        for (var i = 0; i < 50 && Invalid().Count() < expected.Length; i++) await Task.Delay(100);
        Assert.Equal(expected.Order(), Invalid());
    }
}
