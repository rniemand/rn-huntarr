using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>PLAY-01: streaming a Lidarr track file from disk, by the path Lidarr reports.</summary>
public sealed class TrackStreamTests : IAsyncDisposable
{
    private const string Key = "0123456789abcdef0123456789abcdef";

    private readonly TestApp _app = new();
    private readonly HttpClient _http;
    private readonly string _dir = Directory.CreateTempSubdirectory("rnh-music-").FullName;

    public TrackStreamTests()
    {
        _http = _app.Api();
        File.WriteAllBytes(Path.Combine(_dir, "01 Song.flac"), "fLaC-audio-bytes"u8.ToArray());
        File.WriteAllText(Path.Combine(_dir, "notes.txt"), "secret");
        string TrackFile(string name) => JsonSerializer.Serialize(new { id = 1, path = Path.Combine(_dir, name) });
        _app.Arr.Respond = (path, _) => Task.FromResult(path switch
        {
            "trackfile/1" => Json(TrackFile("01 Song.flac")),
            "trackfile/2" => Json(TrackFile("notes.txt")),
            "trackfile/3" => Json(TrackFile("02 Gone.mp3")),
            "track?artistId=7" => Json("""
                [{"id": 1, "albumId": 20, "mediumNumber": 1, "absoluteTrackNumber": 2, "title": "B", "hasFile": true, "trackFileId": 12},
                 {"id": 2, "albumId": 10, "mediumNumber": 1, "absoluteTrackNumber": 1, "title": "Missing", "hasFile": false, "trackFileId": 0},
                 {"id": 3, "albumId": 20, "mediumNumber": 1, "absoluteTrackNumber": 1, "title": "A", "hasFile": true, "trackFileId": 11},
                 {"id": 4, "albumId": 10, "mediumNumber": 2, "absoluteTrackNumber": 1, "title": "C", "hasFile": true, "trackFileId": 13}]
                """),
            _ => Status(HttpStatusCode.NotFound),
        });
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        Directory.Delete(_dir, recursive: true);
    }

    private async Task<string> Create(string app)
    {
        using var res = await _http.PostAsync($"/api/apps/{app}/instances", JsonContent.Create(new { api_url = $"http://{app}:8686", api_key = Key }));
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }

    [Fact]
    public async Task Streams_the_file_with_its_type_and_ranges()
    {
        var id = await Create("lidarr");
        using var whole = await _http.GetAsync($"/api/instances/{id}/trackfiles/1/stream");
        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        Assert.Equal("audio/flac", whole.Content.Headers.ContentType?.MediaType);
        Assert.Equal("fLaC-audio-bytes", await whole.Content.ReadAsStringAsync());

        using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/instances/{id}/trackfiles/1/stream") { Headers = { Range = new RangeHeaderValue(0, 3) } };
        using var part = await _http.SendAsync(req);
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal("fLaC", await part.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Refuses_non_audio_missing_files_and_other_apps()
    {
        var id = await Create("lidarr");
        using var text = await _http.GetAsync($"/api/instances/{id}/trackfiles/2/stream");
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, text.StatusCode);
        Assert.DoesNotContain("secret", await text.Content.ReadAsStringAsync());
        using var missing = await _http.GetAsync($"/api/instances/{id}/trackfiles/3/stream");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("same path Lidarr uses", await missing.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/instances/{await Create("sonarr")}/trackfiles/1/stream")).StatusCode);
    }

    [Fact] // PLAY-03
    public async Task Lists_an_artists_downloaded_tracks_by_album_disc_and_number()
    {
        var id = await Create("lidarr");
        var tracks = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/artists/7/tracks"))!.AsArray();
        Assert.Equal(["C", "A", "B"], tracks.Select(t => t!["title"]!.GetValue<string>()));
        Assert.Equal([10, 20, 20], tracks.Select(t => t!["album_id"]!.GetValue<int>()));
        Assert.Equal(13, tracks[0]!["track_file_id"]!.GetValue<int>());
    }

    [Fact]
    public async Task Needs_a_signed_in_user()
    {
        var id = await Create("lidarr");
        using var anonymous = _app.Api(signIn: false);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/instances/{id}/trackfiles/1/stream")).StatusCode);
    }
}
