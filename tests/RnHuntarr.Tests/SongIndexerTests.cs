using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>SONG-01/02: the songs table follows what Lidarr has downloaded.</summary>
public sealed class SongIndexerTests : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero));
    private readonly TestApp _app;
    private readonly HttpClient _http;
    /// <summary>What Lidarr answers, by path; a path that isn't here is a 503.</summary>
    private readonly Dictionary<string, string> _lidarr = new()
    {
        ["artist"] = Artists((2, "Portishead", 2), (3, "Massive Attack", 1), (4, "Nothing Yet", 0)),
        ["track?artistId=2"] = """
            [{"id": 1, "title": "Mysterons", "duration": 305000, "hasFile": true, "trackFileId": 301, "albumId": 20},
             {"id": 2, "title": "Sour Times", "duration": 254000, "hasFile": true, "trackFileId": 302, "albumId": 21},
             {"id": 3, "title": "Missing", "duration": 1000, "hasFile": false, "albumId": 20}]
            """,
        ["album?artistId=2"] = """
            [{"id": 20, "title": "Dummy", "releaseDate": "1994-08-22T00:00:00Z", "genres": ["Trip Hop", "Electronic"]},
             {"id": 21, "title": "Odds", "releaseDate": "0001-01-01T00:00:00Z", "genres": []}]
            """,
        ["track?artistId=3"] = """[{"id": 9, "title": "Teardrop", "duration": 330000, "hasFile": true, "trackFileId": 309, "albumId": 30}]""",
        ["album?artistId=3"] = """[{"id": 30, "title": "Mezzanine", "releaseDate": "1998-04-20T00:00:00Z"}]""",
    };

    public SongIndexerTests()
    {
        _app = new TestApp(clock: _clock);
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(_lidarr.TryGetValue(path, out var json) ? Json(json) : Status(HttpStatusCode.ServiceUnavailable));
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _app.DisposeAsync();

    private static string Artists(params (int Id, string Name, int Files)[] artists) => "[" + string.Join(',', artists.Select(a =>
        $$$"""{"id": {{{a.Id}}}, "artistName": "{{{a.Name}}}", "genres": ["Rock"], "statistics": {"trackFileCount": {{{a.Files}}}, "sizeOnDisk": {{{a.Files * 100}}}}}""")) + "]";

    private HuntarrDb Db() => _app.Services.CreateScope().ServiceProvider.GetRequiredService<HuntarrDb>();
    private List<Song> Songs() => [.. Db().Songs.OrderBy(s => s.TrackId)];
    private Task Check() => _app.Services.GetServices<IHostedService>().OfType<SongIndexer>().Single().Check(CancellationToken.None);
    /// <summary>The artists read since the last call.</summary>
    private int _asked;
    private List<string> Read()
    {
        var urls = _app.Arr.Requests.Select(r => r.Url).ToList();
        var fresh = urls.Skip(_asked).Where(u => u.Contains("/track?artistId=")).Select(u => u.Split('=')[1]).ToList();
        _asked = urls.Count;
        return fresh;
    }

    private async Task<string> Create()
    {
        using var res = await _http.PostAsync("/api/apps/lidarr/instances", JsonContent.Create(new { api_url = "http://lidarr:8686", api_key = "0123456789abcdef0123456789abcdef" }));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }

    [Fact]
    public async Task Records_every_downloaded_song()
    {
        var id = Guid.Parse(await Create());
        await Check();

        Assert.Equivalent(new[]
        {
            new { InstanceId = id, TrackId = 1, ArtistId = 2, AlbumId = 20, Title = "Mysterons", Artist = "Portishead", Album = "Dummy", Genres = "|Trip Hop|Electronic|", DurationMs = 305000, Year = (int?)1994 },
            new { InstanceId = id, TrackId = 2, ArtistId = 2, AlbumId = 21, Title = "Sour Times", Artist = "Portishead", Album = "Odds", Genres = "|Rock|", DurationMs = 254000, Year = (int?)null },
            new { InstanceId = id, TrackId = 9, ArtistId = 3, AlbumId = 30, Title = "Teardrop", Artist = "Massive Attack", Album = "Mezzanine", Genres = "|Rock|", DurationMs = 330000, Year = (int?)1998 },
        }, Songs());
        // What it's for: a whole genre, under a length.
        Assert.Equal([2], Db().Songs.Where(s => s.Genres.Contains("|Rock|") && s.DurationMs < 300000).Select(s => s.TrackId));
        Assert.Empty(Db().Songs.Where(s => s.Genres.Contains("|Hop|")));
    }

    [Fact]
    public async Task Later_passes_read_only_what_changed_and_everything_daily()
    {
        await Create();
        await Check();
        Assert.Equal(["2", "3"], Read());
        await Check();
        Assert.Empty(Read());

        // Portishead: one song in, one out, one renamed. Massive Attack is gone.
        _lidarr["artist"] = Artists((2, "Portishead", 3));
        _lidarr["track?artistId=2"] = """
            [{"id": 1, "title": "Mysterons (Live)", "duration": 1, "hasFile": true, "albumId": 20}, {"id": 2, "title": "Sour Times", "hasFile": false, "albumId": 21},
             {"id": 3, "title": "Found", "duration": 1000, "hasFile": true, "albumId": 20}]
            """;
        await Check();
        Assert.Equal(["2"], Read());
        Assert.Equal(["Mysterons (Live)", "Found"], Songs().Select(s => s.Title));

        _clock.Advance(SongIndexer.ReadAgain);
        await Check();
        Assert.Equal(["2"], Read());
    }

    [Fact]
    public async Task A_failed_read_keeps_the_songs_and_is_tried_again()
    {
        await Create();
        var albums = _lidarr["album?artistId=2"];
        _lidarr.Remove("album?artistId=2");
        await Check();
        Assert.Equal([9], Songs().Select(s => s.TrackId)); // the other artist's are recorded all the same
        Read();

        _lidarr["album?artistId=2"] = albums;
        await Check();
        Assert.Equal(["2"], Read());
        Assert.Equal(3, Songs().Count);

        _lidarr.Remove("artist"); // Lidarr is down
        await Check();
        Assert.Equal(3, Songs().Count);
    }

    [Fact]
    public async Task Another_lidarr_at_the_same_instance_replaces_the_songs_and_deleting_it_removes_them()
    {
        var id = await Create();
        await Check();

        // The new Lidarr numbers things differently: each artist has a track id the other one had.
        (_lidarr["track?artistId=2"], _lidarr["track?artistId=3"]) = (_lidarr["track?artistId=3"], _lidarr["track?artistId=2"]);
        using (var move = await _http.PutAsync($"/api/instances/{id}", JsonContent.Create(new { api_url = "http://elsewhere:8686" })))
            Assert.Equal(HttpStatusCode.OK, move.StatusCode);
        await Check();
        Assert.Equal([(1, 3), (2, 3), (9, 2)], Songs().Select(s => (s.TrackId, s.ArtistId)));

        using (var delete = await _http.DeleteAsync($"/api/instances/{id}"))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        await Check();
        Assert.Empty(Songs());
    }

    [Fact]
    public async Task Runs_in_the_background()
    {
        await using var app = new TestApp(settings: new() { ["SONGS_BACKGROUND"] = "true" }) { KeepConfigDir = true };
        using (var http = app.Api())
        using (var res = await http.PostAsync("/api/apps/lidarr/instances", JsonContent.Create(new { api_url = "http://lidarr:8686", api_key = "0123456789abcdef0123456789abcdef" })))
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        await app.DisposeAsync();

        // A restart with a Lidarr set up: the first pass runs by itself.
        await using var again = new TestApp(settings: new() { ["SONGS_BACKGROUND"] = "true" }, configDir: app.ConfigDir);
        again.Arr.Respond = _app.Arr.Respond;
        _ = again.Services;
        for (var i = 0; i < 200 && again.Services.CreateScope().ServiceProvider.GetRequiredService<HuntarrDb>().Songs.Count() < 3; i++) await Task.Delay(50);
        Assert.Equal(3, again.Services.CreateScope().ServiceProvider.GetRequiredService<HuntarrDb>().Songs.Count());
    }
}
