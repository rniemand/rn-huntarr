using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>LDISC-01/02/03: Lidarr's Discover list from ListenBrainz similar artists, and adding or ignoring an artist from it.</summary>
public sealed class ArtistDiscoverTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private const string Old = "aaaaaaaa-0000-0000-0000-000000000001", New = "aaaaaaaa-0000-0000-0000-000000000002";
    private const string Sim = "bbbbbbbb-0000-0000-0000-000000000001", Other = "bbbbbbbb-0000-0000-0000-000000000002";
    private const string Excluded = "cccccccc-0000-0000-0000-000000000001";

    private readonly TestApp _app = new();
    private readonly HttpClient _http;
    private Func<string, HttpResponseMessage?> _listenBrainz = _ => null;

    public ArtistDiscoverTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(
            path.StartsWith("/similar-artists/json?") ? _listenBrainz(path) ?? Similar(path)
            : path == "artist" ? Json($$"""
                [{"artistName": "Old Band", "foreignArtistId": "{{Old}}", "added": "2020-01-01T00:00:00Z"},
                 {"artistName": "New Band", "foreignArtistId": "{{New}}", "added": "2026-01-01T00:00:00Z"},
                 {"artistName": "No Id", "foreignArtistId": "", "added": "2026-06-01T00:00:00Z"}]
                """)
            : path == "importlistexclusion" ? Json($$"""[{"id": 1, "foreignId": "{{Excluded}}", "artistName": "Excluded"}]""")
            : path == "qualityprofile" ? Json("""[{"id": 1, "name": "Lossless"}, {"id": 3, "name": "MP3"}]""")
            : path == "rootfolder" ? Json("""[{"path": "/music", "defaultMetadataProfileId": 2}, {"path": "/kids", "defaultMetadataProfileId": 0}]""")
            : path == "metadataprofile" ? Json("""[{"id": 5, "name": "Standard"}]""")
            : path == $"artist/lookup?term=lidarr:{Sim}" ? Json($$"""[{"artistName": "Similar", "foreignArtistId": "{{Sim}}"}]""")
            : path.StartsWith("artist/lookup") ? Json("[]")
            : Status(HttpStatusCode.NotFound));
    }

    // ListenBrainz: raw scores (shared sessions), scaled per seed to its best; some are in Lidarr or excluded already.
    private static HttpResponseMessage Similar(string path) => Json(path.Contains($"artist_mbids={New}")
        ? $$"""
            [{"artist_mbid": "{{Sim}}", "name": "Similar", "comment": "US grunge band", "score": 900},
             {"artist_mbid": "{{Old}}", "name": "Old Band", "comment": "", "score": 800},
             {"artist_mbid": "{{Excluded}}", "name": "Excluded", "comment": "", "score": 700}]
            """
        : $$"""
            [{"artist_mbid": "{{Other}}", "name": "Other", "comment": "", "score": 50},
             {"artist_mbid": "{{Sim}}", "name": "Similar", "comment": "US grunge band", "score": 20}]
            """);

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<string> Lidarr()
    {
        using var res = await _http.PostAsync("/api/apps/lidarr/instances", JsonContent.Create(new { api_url = "http://lidarr:8686", api_key = Key }));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }

    [Fact] // LDISC-01
    public async Task Lists_similar_artists_not_in_lidarr_best_first()
    {
        var id = await Lidarr();
        var body = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/artist-discover"))!;
        var artists = body["artists"]!.AsArray();
        // Similar: 900/900 + 20/50 = 1.4; Other: 50/50 = 1
        Assert.Equal([Sim, Other], artists.Select(a => a!["mbid"]!.GetValue<string>()));
        Assert.Equal(1.4, artists[0]!["score"]!.GetValue<double>());
        Assert.Equal("US grunge band", artists[0]!["comment"]!.GetValue<string>());
        Assert.Null(artists[1]!["comment"]);
        Assert.Equal(["New Band", "Old Band"], artists[0]!["similar_to"]!.AsArray().Select(s => s!.GetValue<string>()));
        Assert.Equal($"https://musicbrainz.org/artist/{Sim}", artists[0]!["link"]!.GetValue<string>());
        Assert.Equal(["/music", "/kids"], body["root_folders"]!.AsArray().Select(p => p!.GetValue<string>()));
        // one call per seed with a MusicBrainz id, no key
        Assert.Equal(2, _app.Arr.Requests.Count(r => r.Url.StartsWith("https://labs.api.listenbrainz.org/similar-artists/json?artist_mbids=")));
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/instances/{await Radarr()}/artist-discover")).StatusCode);
    }

    private async Task<string> Radarr()
    {
        using var res = await _http.PostAsync("/api/apps/radarr/instances", JsonContent.Create(new { api_url = "http://radarr:7878", api_key = Key }));
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }

    [Fact] // LDISC-01
    public async Task Listenbrainz_failing_for_every_seed_is_a_bad_gateway()
    {
        var id = await Lidarr();
        _listenBrainz = _ => Status(HttpStatusCode.ServiceUnavailable);
        using var res = await _http.GetAsync($"/api/instances/{id}/artist-discover");
        Assert.Equal(HttpStatusCode.BadGateway, res.StatusCode);
        Assert.Contains("ListenBrainz", JsonNode.Parse(await res.Content.ReadAsStringAsync())!["error"]!.GetValue<string>());
    }
    [Fact] // LDISC-02
    public async Task Add_posts_the_looked_up_artist_with_the_profiles_and_folder()
    {
        var id = await Lidarr();
        using var res = await _http.PostAsJsonAsync($"/api/instances/{id}/artist-discover/{Sim}/add", new { quality_profile_id = 3 });
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        var post = JsonNode.Parse(Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Post).Body!)!;
        Assert.Equal("Similar", post["artistName"]!.GetValue<string>());
        Assert.Equal(3, post["qualityProfileId"]!.GetValue<int>());
        Assert.Equal(2, post["metadataProfileId"]!.GetValue<int>()); // the root folder's default
        Assert.Equal("/music", post["rootFolderPath"]!.GetValue<string>());
        Assert.True(post["monitored"]!.GetValue<bool>());
        Assert.True(post["addOptions"]!["searchForMissingAlbums"]!.GetValue<bool>());

        // a folder with no default metadata profile: Lidarr's first; unknown artist, folder or no profile: nothing sent
        using var kids = await _http.PostAsJsonAsync($"/api/instances/{id}/artist-discover/{Sim}/add", new { quality_profile_id = 3, root_folder = "/kids" });
        Assert.Equal(5, JsonNode.Parse(_app.Arr.Requests.Last(r => r.Method == HttpMethod.Post).Body!)!["metadataProfileId"]!.GetValue<int>());
        using var unknown = await _http.PostAsJsonAsync($"/api/instances/{id}/artist-discover/{Other}/add", new { quality_profile_id = 3 });
        using var badFolder = await _http.PostAsJsonAsync($"/api/instances/{id}/artist-discover/{Sim}/add", new { quality_profile_id = 3, root_folder = "/etc" });
        using var noProfile = await _http.PostAsJsonAsync($"/api/instances/{id}/artist-discover/{Sim}/add", new { });
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badFolder.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noProfile.StatusCode);
        Assert.Equal(2, _app.Arr.Requests.Count(r => r.Method == HttpMethod.Post));
    }

    [Fact] // LDISC-04
    public async Task Image_is_the_lookups_poster_fetched_once_without_the_key()
    {
        var id = await Lidarr();
        var (poster, type) = ("https://images.example/similar.jpg", "image/jpeg");
        _app.Arr.Respond = (path, _) => Task.FromResult(
            path == $"artist/lookup?term=lidarr:{Sim}" || path == $"artist/lookup?term=lidarr:{New}"
                ? Json($$"""[{"artistName": "Similar", "foreignArtistId": "{{path[^36..]}}", "images": [{"coverType": "fanart", "remoteUrl": "https://images.example/no.jpg"}, {"coverType": "poster", "remoteUrl": "{{poster}}"}]}]""")
            : path.StartsWith("artist/lookup") ? Json($$"""[{"artistName": "Other", "foreignArtistId": "{{path[^36..]}}", "images": []}]""")
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) { Headers = { ContentType = new(type) } } });
        Task<HttpResponseMessage> Image(string mbid) => _http.GetAsync($"/api/instances/{id}/artist-discover/{mbid}/image");

        for (var i = 0; i < 2; i++)
        {
            using var res = await Image(Sim);
            Assert.Equal("image/jpeg", res.Content.Headers.ContentType?.MediaType);
            Assert.Equal([1, 2, 3], await res.Content.ReadAsByteArrayAsync());
        }
        Assert.Null(Assert.Single(_app.Arr.Requests, r => r.Url == poster).ApiKey);

        // no poster, not an image, not https: no picture
        Assert.Equal(HttpStatusCode.NotFound, (await Image(Other)).StatusCode);
        type = "text/html";
        Assert.Equal(HttpStatusCode.NotFound, (await Image(New)).StatusCode);
        (poster, type) = ("http://images.example/plain.jpg", "image/jpeg");
        Assert.Equal(HttpStatusCode.NotFound, (await Image(New)).StatusCode);
        Assert.DoesNotContain(_app.Arr.Requests, r => r.Url == poster);
    }

    [Fact] // LDISC-03
    public async Task Ignore_adds_an_import_list_exclusion()
    {
        var id = await Lidarr();
        using var res = await _http.PostAsync($"/api/instances/{id}/artist-discover/{Sim}/ignore", null);
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        var post = Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Post);
        Assert.EndsWith("/api/v1/importlistexclusion", post.Url);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse($$"""{"foreignId": "{{Sim}}", "artistName": "Similar"}"""), JsonNode.Parse(post.Body!)), post.Body);
    }

    [Fact] // DISC-06
    public async Task Undoing_an_ignore_removes_only_its_exclusion()
    {
        var id = await Lidarr();
        var old = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path == "importlistexclusion" ? Task.FromResult(Json($$"""[{"id": 7, "foreignId": "{{Excluded}}"}, {"id": 8, "foreignId": "{{Sim}}"}]"""))
            : path == "importlistexclusion/8" ? Task.FromResult(Json("{}")) : old(path, ct);
        using var res = await _http.DeleteAsync($"/api/instances/{id}/artist-discover/{Sim}/ignore");
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.EndsWith("/importlistexclusion/8", Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Delete).Url);
    }
}
