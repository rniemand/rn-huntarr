using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>LDISC-01/02/03: Lidarr's Discover list from Last.fm similar artists, and adding or ignoring an artist from it.</summary>
public sealed class ArtistDiscoverTests : IAsyncDisposable
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private const string Old = "aaaaaaaa-0000-0000-0000-000000000001", New = "aaaaaaaa-0000-0000-0000-000000000002";
    private const string Sim = "bbbbbbbb-0000-0000-0000-000000000001", Other = "bbbbbbbb-0000-0000-0000-000000000002";
    private const string Excluded = "cccccccc-0000-0000-0000-000000000001";

    private readonly TestApp _app = new();
    private readonly HttpClient _http;
    private Func<string, HttpResponseMessage?> _lastfm = _ => null;

    public ArtistDiscoverTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(
            path.StartsWith("/2.0/?method=artist.getsimilar") ? _lastfm(path) ?? Similar(path)
            : path == "artist" ? Json($$"""
                [{"artistName": "Old Band", "foreignArtistId": "{{Old}}", "added": "2020-01-01T00:00:00Z"},
                 {"artistName": "New Band", "foreignArtistId": "{{New}}", "added": "2026-01-01T00:00:00Z"}]
                """)
            : path == "importlistexclusion" ? Json($$"""[{"id": 1, "foreignId": "{{Excluded}}", "artistName": "Excluded"}]""")
            : path == "qualityprofile" ? Json("""[{"id": 1, "name": "Lossless"}, {"id": 3, "name": "MP3"}]""")
            : path == "rootfolder" ? Json("""[{"path": "/music", "defaultMetadataProfileId": 2}, {"path": "/kids", "defaultMetadataProfileId": 0}]""")
            : path == "metadataprofile" ? Json("""[{"id": 5, "name": "Standard"}]""")
            : path == $"artist/lookup?term=lidarr:{Sim}" ? Json($$"""[{"artistName": "Similar", "foreignArtistId": "{{Sim}}"}]""")
            : path.StartsWith("artist/lookup") ? Json("[]")
            : Status(HttpStatusCode.NotFound));
    }

    // Last.fm: matches come as strings; one has no MusicBrainz id, others are in Lidarr or excluded already.
    private static HttpResponseMessage Similar(string path) => Json(path.Contains("artist=New%20Band")
        ? $$"""
            {"similarartists": {"artist": [{"name": "Similar", "mbid": "{{Sim}}", "match": "0.9"},
              {"name": "Old Band", "mbid": "{{Old}}", "match": "0.8"}, {"name": "Excluded", "mbid": "{{Excluded}}", "match": "0.7"},
              {"name": "No Id", "mbid": "", "match": "0.6"}]} }
            """
        : $$"""
            {"similarartists": {"artist": [{"name": "Similar", "mbid": "{{Sim}}", "match": "0.5"},
              {"name": "Other", "mbid": "{{Other}}", "match": 0.2}]} }
            """);

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private async Task<string> Lidarr()
    {
        using var res = await _http.PostAsync("/api/apps/lidarr/instances", JsonContent.Create(new { api_url = "http://lidarr:8686", api_key = Key }));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }

    private async Task SetLastfmKey(string key) =>
        (await _http.PutAsJsonAsync("/api/settings/general", new { lastfm_api_key = key })).EnsureSuccessStatusCode();

    [Fact] // LDISC-01
    public async Task Lists_similar_artists_not_in_lidarr_best_first()
    {
        var id = await Lidarr();
        await SetLastfmKey("lfm-key");
        var body = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/artist-discover"))!;
        Assert.True(body["configured"]!.GetValue<bool>());
        var artists = body["artists"]!.AsArray();
        Assert.Equal([Sim, Other], artists.Select(a => a!["mbid"]!.GetValue<string>()));
        Assert.Equal(1.4, artists[0]!["score"]!.GetValue<double>());
        Assert.Equal(["New Band", "Old Band"], artists[0]!["similar_to"]!.AsArray().Select(s => s!.GetValue<string>()));
        Assert.Equal($"https://musicbrainz.org/artist/{Sim}", artists[0]!["link"]!.GetValue<string>());
        Assert.Equal(["/music", "/kids"], body["root_folders"]!.AsArray().Select(p => p!.GetValue<string>()));
        Assert.Contains(_app.Arr.Requests, r => r.Url.StartsWith("https://ws.audioscrobbler.com/2.0/?") && r.Url.Contains("api_key=lfm-key"));
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/instances/{await Radarr()}/artist-discover")).StatusCode);
    }

    private async Task<string> Radarr()
    {
        using var res = await _http.PostAsync("/api/apps/radarr/instances", JsonContent.Create(new { api_url = "http://radarr:7878", api_key = Key }));
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }

    [Fact] // LDISC-01
    public async Task Without_a_key_it_is_not_configured_and_asks_last_fm_nothing()
    {
        var id = await Lidarr();
        var body = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/artist-discover"))!;
        Assert.False(body["configured"]!.GetValue<bool>());
        Assert.Empty(body["artists"]!.AsArray());
        Assert.DoesNotContain(_app.Arr.Requests, r => r.Url.Contains("audioscrobbler"));
    }

    [Fact] // LDISC-01
    public async Task The_key_is_write_only_and_kept_by_a_save_without_it()
    {
        await SetLastfmKey("lfm-key");
        (await _http.PutAsJsonAsync("/api/settings/general", new { debug_mode = false })).EnsureSuccessStatusCode();
        var general = JsonNode.Parse(await _http.GetStringAsync("/api/settings/general"))!.AsObject();
        Assert.True(general["has_lastfm_api_key"]!.GetValue<bool>());
        Assert.DoesNotContain("lfm-key", general.ToJsonString());
        await SetLastfmKey("");
        Assert.False(JsonNode.Parse(await _http.GetStringAsync("/api/settings/general"))!["has_lastfm_api_key"]!.GetValue<bool>());
    }

    [Fact] // LDISC-01
    public async Task A_bad_key_shows_last_fms_message()
    {
        var id = await Lidarr();
        await SetLastfmKey("bad");
        _lastfm = _ => Json("""{"error": 10, "message": "Invalid API key - You must be granted a valid key by last.fm"}""", HttpStatusCode.Forbidden);
        using var res = await _http.GetAsync($"/api/instances/{id}/artist-discover");
        Assert.Equal(HttpStatusCode.BadGateway, res.StatusCode);
        Assert.Contains("Invalid API key", JsonNode.Parse(await res.Content.ReadAsStringAsync())!["error"]!.GetValue<string>());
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
}
