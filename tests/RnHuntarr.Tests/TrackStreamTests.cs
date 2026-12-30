using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Data;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>PLAY-01: streaming a Lidarr track file from disk, by the path Lidarr reports; PLAY-03/04 track lists; LIKE-01/02 likes; LIKE-03 dislikes; QUEUE-01 saved queues.</summary>
public sealed class TrackStreamTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";

    private sealed class FakeFfmpeg() : Transcode.Ffmpeg(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build())
    {
        public Func<string, double> Says = _ => -9.6;
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Measured = new();
        public TimeSpan? Length;
        public readonly System.Collections.Concurrent.ConcurrentQueue<IReadOnlyList<string>> Encoded = new();
        public override Task<TimeSpan?> Duration(string path, CancellationToken ct) => Task.FromResult(Length);
        public override Task<(int Rate, int Channels)> AudioShape(string path, CancellationToken ct) => Task.FromResult((96000, 2));
        public override async Task Encode(IReadOnlyList<string> args, Action<TimeSpan>? progress, CancellationToken ct)
        {
            Encoded.Enqueue(args);
            await Task.Yield();
            await File.WriteAllTextAsync(args[^1]["file:".Length..], "smaller", CancellationToken.None);
            if (Path.GetFileName(args[5]).Contains("Other")) throw new Transcode.EncodeException("broken");
        }
        public override async Task<double> Loudness(string path, CancellationToken ct)
        {
            Measured.Enqueue(Path.GetFileName(path));
            await Task.Yield();
            return Says(path);
        }
    }
    private readonly FakeFfmpeg _ffmpeg = new();
    private readonly TestApp _app;
    private readonly HttpClient _http;
    private readonly string _dir = Directory.CreateTempSubdirectory("rnh-music-").FullName;

    public TrackStreamTests()
    {
        _app = new(s => Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.Replace(s, ServiceDescriptor.Singleton<Transcode.Ffmpeg>(_ffmpeg)));
        _http = _app.Api();
        File.WriteAllBytes(Path.Combine(_dir, "01 Song.flac"), "fLaC-audio-bytes"u8.ToArray());
        File.WriteAllText(Path.Combine(_dir, "notes.txt"), "secret");
        Directory.CreateDirectory(Path.Combine(_dir, "CD2"));
        File.WriteAllBytes(Path.Combine(_dir, "CD2", "01 Other.mp3"), "ID3-other"u8.ToArray());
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
            "artist" => Json("""
                [{"id": 7, "artistName": "Seven", "statistics": {"trackFileCount": 3}},
                 {"id": 8, "artistName": "Empty", "statistics": {"trackFileCount": 0}}]
                """),
            "album?artistId=7" => Json("""[{"id": 10, "title": "Ten"}, {"id": 20, "title": "Twenty", "images": [{"coverType": "cover", "url": "/MediaCover/Albums/20/cover.jpg"}]}]"""),
            "track?trackIds=2&trackIds=1" => Json("""
                [{"id": 1, "albumId": 20, "title": "B (remaster)", "hasFile": true, "trackFileId": 12},
                 {"id": 2, "albumId": 10, "title": "Missing", "hasFile": false, "trackFileId": 0}]
                """),
            "album?albumIds=10&albumIds=20" => Json("""[{"id": 10, "title": "Ten", "artistId": 7}, {"id": 20, "title": "Twenty", "artistId": 7, "images": [{"coverType": "cover", "url": "/MediaCover/Albums/20/cover.jpg"}]}]"""),
            "album/30" => Json("""{"id": 30, "title": "Thirty: Live", "artist": {"id": 7, "artistName": "Seven"}}"""),
            "trackfile?albumId=30" => Json(JsonSerializer.Serialize(new[]
            {
                new { id = 1, path = Path.Combine(_dir, "01 Song.flac") }, new { id = 2, path = Path.Combine(_dir, "notes.txt") },
                new { id = 4, path = Path.Combine(_dir, "CD2", "01 Other.mp3") },
            })),
            "album/31" => Json("""{"id": 31, "title": "Gone"}"""),
            "trackfile?albumId=31" => Json(JsonSerializer.Serialize(new[] { new { id = 3, path = Path.Combine(_dir, "02 Gone.mp3") } })),
            "album/32" => Json("""{"id": 32, "title": "Empty"}"""),
            "trackfile?albumId=32" => Json("[]"),
            _ => Status(HttpStatusCode.NotFound),
        });
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync()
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

    [Fact] // PLAY-45
    public async Task A_speaker_gets_a_song_without_a_sign_in()
    {
        var id = await Create("lidarr");
        var url = (string)(await (await _http.PostAsJsonAsync($"/api/instances/{id}/trackfiles/1/speaker", new { })).Content.ReadFromJsonAsync<JsonNode>())!["url"]!;
        Assert.Matches("^/api/tv/[0-9a-f]{64}/song$", url);
        var speaker = _app.Api(signIn: false);
        using var part = await speaker.SendAsync(new(HttpMethod.Get, url) { Headers = { Range = new RangeHeaderValue(2, 4) } });
        Assert.Equal((HttpStatusCode.PartialContent, "aC-", "audio/flac", "*"), (part.StatusCode, await part.Content.ReadAsStringAsync(), part.Content.Headers.ContentType!.MediaType, part.Headers.GetValues("Access-Control-Allow-Origin").Single()));
        Assert.Equal(HttpStatusCode.NotFound, (await speaker.GetAsync($"/api/tv/{new string('0', 64)}/song")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await speaker.PostAsJsonAsync($"/api/instances/{id}/trackfiles/1/speaker", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await _http.PostAsJsonAsync($"/api/instances/{id}/trackfiles/2/speaker", new { })).StatusCode);

        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var songs = new Arr.SpeakerSongs(clock);
        var key = songs.Add("a", "audio/mpeg");
        clock.Advance(TimeSpan.FromHours(2));
        Assert.NotNull(songs.Of(key));
        clock.Advance(TimeSpan.FromHours(2)); // since it was last asked for
        Assert.NotNull(songs.Of(key));
        clock.Advance(TimeSpan.FromHours(3.1));
        Assert.Null(songs.Of(key));
    }

    [Fact] // PLAY-43
    public async Task A_lighter_song_is_made_once_and_one_that_is_small_plays_as_it_is()
    {
        var id = await Create("lidarr");
        var respond = _app.Arr.Respond;
        _app.Arr.Respond = (path, m) => path == "trackfile/4" ? Task.FromResult(Json(JsonSerializer.Serialize(new { id = 4, path = Path.Combine(_dir, "CD2", "01 Other.mp3") }))) : respond(path, m);
        async Task<(string?, string)> Song(int file, string query = "?light=true")
        {
            using var res = await _http.GetAsync($"/api/instances/{id}/trackfiles/{file}/stream{query}");
            return (res.Content.Headers.ContentType?.MediaType, await res.Content.ReadAsStringAsync());
        }
        Assert.Equal([("audio/mp4", "smaller"), ("audio/mp4", "smaller")], await Task.WhenAll(Song(1), Song(1)));
        Assert.Equal(("audio/mp4", "smaller"), await Song(1));
        Assert.Equal(("audio/flac", "fLaC-audio-bytes"), await Song(1, ""));
        Assert.Equal("fLaC-audio-bytes", (await Song(1, "?light=true&download=true")).Item2);
        var args = Assert.Single(_ffmpeg.Encoded);
        Assert.Contains("48000", args); // a 96 kHz file
        using var part = new HttpRequestMessage(HttpMethod.Get, $"/api/instances/{id}/trackfiles/1/stream?light=true") { Headers = { Range = new RangeHeaderValue(2, 4) } };
        using (var res = await _http.SendAsync(part)) Assert.Equal((HttpStatusCode.PartialContent, "all"), (res.StatusCode, await res.Content.ReadAsStringAsync()));

        Assert.Equal("ID3-other", (await Song(4)).Item2); // ffmpeg can't read it
        Assert.Equal("ID3-other", (await Song(4)).Item2);
        Assert.Equal(2, _ffmpeg.Encoded.Count); // nor is it tried again
        File.AppendAllText(Path.Combine(_dir, "01 Song.flac"), "+"); // another file at that path, and a small one
        _ffmpeg.Length = TimeSpan.FromMinutes(3);
        Assert.Equal("fLaC-audio-bytes+", (await Song(1)).Item2);
        Assert.Equal(2, _ffmpeg.Encoded.Count);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await _http.GetAsync($"/api/instances/{id}/trackfiles/2/stream?light=true")).StatusCode);
    }

    [Fact] // PLAY-43
    public void The_lighter_songs_not_played_longest_go_first()
    {
        var day = new DateTime(2026, 1, 1);
        List<(string, long, DateTime)> files = [("new", 5, day.AddDays(3)), ("old", 5, day), ("older than new", 5, day.AddDays(1))];
        Assert.Equal(["old", "older than new"], Arr.LightSongs.Gone(files, 6));
        Assert.Empty(Arr.LightSongs.Gone(files, 0));
    }

    [Fact] // PLAY-44
    public async Task A_play_can_be_told_later()
    {
        var id = await Create("lidarr");
        Task<HttpResponseMessage> Play(DateTime at) => _http.PostAsync($"/api/instances/{id}/plays/1?at={Uri.EscapeDataString(at.ToString("O"))}", null);
        var now = DateTime.UtcNow;
        await _http.PostAsync($"/api/instances/{id}/plays/1", null);
        (await Play(now.AddDays(-2))).EnsureSuccessStatusCode();
        (await Play(now.AddDays(5))).EnsureSuccessStatusCode(); // a device whose clock is ahead: now
        Assert.Equal(HttpStatusCode.BadRequest, (await Play(now.AddDays(-400))).StatusCode);
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var play = db.TrackPlays.Single();
        Assert.Equal(3, play.Count);
        Assert.InRange(play.LastPlayedAt, now.AddSeconds(-1), now.AddMinutes(1)); // not back to the earlier one
        Assert.Equal([1, 2], db.ListenedDays.OrderBy(d => d.Day).Select(d => d.Count));
    }

    [Fact] // PLAY-40
    public async Task A_songs_loudness_is_measured_once()
    {
        var id = await Create("lidarr");
        async Task<double?> Loudness(int file) => (double?)JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/trackfiles/{file}/loudness"))!["lufs"];
        Assert.Equal([-9.6, -9.6], await Task.WhenAll(Loudness(1), Loudness(1)));
        _ffmpeg.Says = _ => throw new Transcode.EncodeException("no sound");
        Assert.Equal((-9.6, null), (await Loudness(1), await Loudness(2)));
        Assert.Null(await Loudness(3)); // the file isn't there: perhaps its disk is only away
        Assert.Equal(["01 Song.flac", "notes.txt"], _ffmpeg.Measured);
        using var scope = _app.Services.CreateScope();
        Assert.Equal([1, 2], scope.ServiceProvider.GetRequiredService<HuntarrDb>().SongLoudness.Select(l => l.FileId).Order());
    }

    [Theory]
    [InlineData("    I:         -9.6 LUFS\n    Threshold: -19.9 LUFS", -9.6)]
    [InlineData("  I: -23.0 LUFS\n...\n  Integrated loudness:\n    I:         -14 LUFS\n  Loudness range:\n    LRA:  3.2 LU", -14.0)]
    [InlineData("    I:         -inf LUFS", null)]
    [InlineData("Invalid data found", null)]
    public void Reads_ffmpegs_loudness(string output, double? lufs) => Assert.Equal(lufs, Transcode.Ffmpeg.ParseLoudness(output));

    [Fact] // DL-01
    public async Task Downloads_a_track_under_its_own_name()
    {
        var id = await Create("lidarr");
        using var res = await _http.GetAsync($"/api/instances/{id}/trackfiles/1/stream?download=true");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("attachment", res.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("01 Song.flac", res.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.Equal("fLaC-audio-bytes", await res.Content.ReadAsStringAsync());
    }

    [Fact] // DL-02
    public async Task Downloads_an_albums_audio_files_as_a_zip()
    {
        var id = await Create("lidarr");
        using var res = await _http.GetAsync($"/api/instances/{id}/albums/30/download");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("application/zip", res.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Seven - Thirty_ Live.zip", res.Content.Headers.ContentDisposition?.FileNameStar);
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(await res.Content.ReadAsByteArrayAsync()));
        Assert.Equal(["01 Song.flac", "CD2/01 Other.mp3"], zip.Entries.Select(e => e.FullName));
        using var other = new StreamReader(zip.GetEntry("CD2/01 Other.mp3")!.Open());
        Assert.Equal("ID3-other", await other.ReadToEndAsync());

        using var missing = await _http.GetAsync($"/api/instances/{id}/albums/31/download");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("same path Lidarr uses", await missing.Content.ReadAsStringAsync());
        using var empty = await _http.GetAsync($"/api/instances/{id}/albums/32/download");
        Assert.Equal(HttpStatusCode.NotFound, empty.StatusCode);
        Assert.Contains("no downloaded tracks", await empty.Content.ReadAsStringAsync());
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

    [Fact] // PLAY-04
    public async Task Shuffle_draws_downloaded_tracks_from_artists_with_files()
    {
        var id = await Create("lidarr");
        var three = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/shuffle?count=3"))!.AsArray();
        Assert.Equal(["A", "B", "C"], three.Select(t => t!["title"]!.GetValue<string>()).Order());
        Assert.All(three, t => Assert.Equal("Seven", t!["artist_name"]!.GetValue<string>()));
        var b = three.Single(t => t!["title"]!.GetValue<string>() == "B")!;
        Assert.Equal((1, 12, 20, "Twenty"), (b["track_id"]!.GetValue<int>(), b["track_file_id"]!.GetValue<int>(), b["album_id"]!.GetValue<int>(),
            b["album_title"]!.GetValue<string>()));
        Assert.Equal("cover", b["album_images"]![0]!["cover_type"]!.GetValue<string>());

        // More than the library has: each track once. Fewer: that many, distinct.
        Assert.Equal(3, JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/shuffle?count=50"))!.AsArray().Count);
        var one = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/shuffle?count=1"))!.AsArray();
        Assert.Single(one);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/instances/{await Create("sonarr")}/shuffle")).StatusCode);
    }

    [Fact] // LIKE-01
    public async Task Likes_are_saved_listed_and_removed()
    {
        var id = await Create("lidarr");
        var like = new { title = " Song ", artist = "Seven", album = "Twenty", artist_id = 7, album_id = 20 };
        Assert.Equal(HttpStatusCode.OK, (await _http.PutAsJsonAsync($"/api/instances/{id}/likes/1", like)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.PutAsJsonAsync($"/api/instances/{id}/likes/1", like)).StatusCode); // idempotent
        Assert.Equal(HttpStatusCode.OK, (await _http.PutAsJsonAsync($"/api/instances/{id}/likes/3", like with { title = "Other" })).StatusCode);

        var likes = JsonNode.Parse(await _http.GetStringAsync("/api/likes"))!.AsArray();
        Assert.Equal(2, likes.Count);
        var song = likes.Single(l => l!["track_id"]!.GetValue<int>() == 1)!;
        Assert.Equal((id, "Song", "Seven", "Twenty", 7, 20), (song["instance_id"]!.GetValue<string>(), song["title"]!.GetValue<string>(),
            song["artist"]!.GetValue<string>(), song["album"]!.GetValue<string>(), song["artist_id"]!.GetValue<int>(), song["album_id"]!.GetValue<int>()));

        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"/api/instances/{id}/likes/1")).StatusCode);
        Assert.Equal([3], JsonNode.Parse(await _http.GetStringAsync("/api/likes"))!.AsArray().Select(l => l!["track_id"]!.GetValue<int>()));

        Assert.Equal(HttpStatusCode.NotFound, (await _http.PutAsJsonAsync($"/api/instances/{await Create("sonarr")}/likes/1", like)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"/api/instances/{id}")).StatusCode);
        Assert.Empty(JsonNode.Parse(await _http.GetStringAsync("/api/likes"))!.AsArray()); // a deleted instance's likes are hidden
    }

    [Fact]
    public async Task Ratings_are_saved_changed_and_cleared()
    {
        var id = await Create("lidarr");
        Assert.Equal(HttpStatusCode.OK, (await _http.PutAsJsonAsync($"/api/instances/{id}/ratings/1", new { rating = 4 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.PutAsJsonAsync($"/api/instances/{id}/ratings/1", new { rating = 2 })).StatusCode); // changes it
        Assert.Equal(HttpStatusCode.OK, (await _http.PutAsJsonAsync($"/api/instances/{id}/ratings/3", new { rating = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PutAsJsonAsync($"/api/instances/{id}/ratings/4", new { rating = 6 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PutAsJsonAsync($"/api/instances/{id}/ratings/4", new { rating = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PutAsJsonAsync($"/api/instances/{Guid.NewGuid()}/ratings/1", new { rating = 3 })).StatusCode);

        string Ratings(JsonNode r) => string.Join(",", r.AsArray().OrderBy(x => x!["track_id"]!.GetValue<int>())
            .Select(x => $"{x!["track_id"]}={x["rating"]}"));
        Assert.Equal("1=2,3=5", Ratings(JsonNode.Parse(await _http.GetStringAsync("/api/ratings"))!));
        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"/api/instances/{id}/ratings/1")).StatusCode);
        Assert.Equal("3=5", Ratings(JsonNode.Parse(await _http.GetStringAsync("/api/ratings"))!));
    }

    [Fact] // RATE-03
    public async Task Top_rated_songs_are_looked_up_best_first()
    {
        var id = await Create("lidarr");
        await _http.PutAsJsonAsync($"/api/instances/{id}/ratings/2", new { rating = 5 });
        await _http.PutAsJsonAsync($"/api/instances/{id}/ratings/1", new { rating = 4 });
        await _http.PutAsJsonAsync($"/api/instances/{id}/ratings/3", new { rating = 2 });

        var list = JsonNode.Parse(await _http.GetStringAsync("/api/ratings/tracks"))!; // 4 and up by default
        Assert.Empty(list["errors"]!.AsArray());
        var tracks = list["tracks"]!.AsArray();
        Assert.Equal([2, 1], tracks.Select(t => t!["track_id"]!.GetValue<int>()));
        var b = tracks[1]!; // saved with no names: the title and album from Lidarr's track and album, the artist from its artist list
        Assert.Equal((12, "B (remaster)", "Twenty", "Seven", 7, 4), (b["track_file_id"]!.GetValue<int>(), b["title"]!.GetValue<string>(),
            b["album"]!.GetValue<string>(), b["artist"]!.GetValue<string>(), b["artist_id"]!.GetValue<int>(), b["rating"]!.GetValue<int>()));
        Assert.Single(JsonNode.Parse(await _http.GetStringAsync("/api/ratings/tracks?min=5"))!["tracks"]!.AsArray());
    }

    [Fact] // PLAY-29
    public async Task Plays_are_counted_per_user()
    {
        var id = await Create("lidarr");
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            db.TrackPlays.Add(new TrackPlay { UserId = 2, InstanceId = Guid.Parse(id), TrackId = 1, Count = 9 }); // someone else's
            db.SaveChanges();
        }
        Task<HttpResponseMessage> Play(string instance, int track) => _http.PostAsync($"/api/instances/{instance}/plays/{track}", null);
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Play(id, 1))); // at once: none is lost
        var sixth = JsonNode.Parse(await (await Play(id, 1)).Content.ReadAsStringAsync())!;
        Assert.Equal(6, sixth["count"]!.GetValue<int>());
        await Play(id, 3);
        Assert.Equal(HttpStatusCode.NotFound, (await Play(await Create("sonarr"), 1)).StatusCode);

        var plays = JsonNode.Parse(await _http.GetStringAsync("/api/plays"))!.AsArray();
        Assert.Equal(["1=6", "3=1"], plays.Select(p => $"{p!["track_id"]}={p["count"]}").Order());
    }

    [Fact] // UI-24
    public async Task Preferences_are_saved_per_user_and_removed_with_null()
    {
        var put = await _http.PutAsJsonAsync("/api/prefs", new Dictionary<string, string?> { ["rn-huntarr.a"] = "1", ["rn-huntarr.b"] = "x" });
        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
        await _http.PutAsJsonAsync("/api/prefs", new Dictionary<string, string?> { ["rn-huntarr.a"] = "2", ["rn-huntarr.b"] = null });
        var prefs = JsonNode.Parse(await _http.GetStringAsync("/api/prefs"))!;
        Assert.Equal(1, prefs["user"]!.GetValue<int>());
        Assert.Equal("{\"rn-huntarr.a\":\"2\"}", prefs["prefs"]!.ToJsonString());
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PutAsJsonAsync("/api/prefs", new Dictionary<string, string?> { ["other"] = "1" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PutAsJsonAsync("/api/prefs",
            new Dictionary<string, string?> { ["rn-huntarr.big"] = new string('x', PrefEndpoints.MaxValueLength + 1) })).StatusCode);
    }

    [Fact] // LIKE-03
    public async Task Dislikes_undo_likes_and_are_left_out_of_shuffle()
    {
        var id = await Create("lidarr");
        var song = new { title = "B", artist = "Seven", album = "Twenty", artist_id = 7, album_id = 20 };
        await _http.PutAsJsonAsync($"/api/instances/{id}/likes/1", song);
        Assert.Equal(HttpStatusCode.OK, (await _http.PutAsJsonAsync($"/api/instances/{id}/dislikes/1", song)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.PutAsJsonAsync($"/api/instances/{id}/dislikes/1", song)).StatusCode); // idempotent
        Assert.Empty(JsonNode.Parse(await _http.GetStringAsync("/api/likes"))!.AsArray()); // disliking unlikes
        var dislikes = JsonNode.Parse(await _http.GetStringAsync("/api/dislikes"))!.AsArray();
        Assert.Equal(("B", "Seven", 1), (dislikes.Single()!["title"]!.GetValue<string>(), dislikes[0]!["artist"]!.GetValue<string>(),
            dislikes[0]!["track_id"]!.GetValue<int>()));

        var shuffled = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/shuffle?count=50"))!.AsArray();
        Assert.Equal(["A", "C"], shuffled.Select(t => t!["title"]!.GetValue<string>()).Order());

        await _http.PutAsJsonAsync($"/api/instances/{id}/likes/1", song); // liking undoes the dislike
        Assert.Empty(JsonNode.Parse(await _http.GetStringAsync("/api/dislikes"))!.AsArray());
        await _http.PutAsJsonAsync($"/api/instances/{id}/dislikes/1", song);
        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"/api/instances/{id}/dislikes/1")).StatusCode);
        Assert.Empty(JsonNode.Parse(await _http.GetStringAsync("/api/dislikes"))!.AsArray());
        Assert.Equal(3, JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/shuffle?count=50"))!.AsArray().Count);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PutAsJsonAsync($"/api/instances/{await Create("sonarr")}/dislikes/1", song)).StatusCode);
    }

    [Fact] // USERS-16
    public async Task Each_account_has_its_own_songs_lists()
    {
        var id = await Create("lidarr");
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            db.Users.Add(new() { Username = "guest", PasswordHash = RnHuntarr.Auth.HashPassword(TestApp.Password) });
            db.Songs.Add(new() { InstanceId = Guid.Parse(id), TrackId = 1, ArtistId = 7, AlbumId = 20, Title = "B", Artist = "Seven", Album = "Twenty", Genres = "|Rock|" });
            db.SaveChanges();
        }
        var guest = _app.Api(signIn: false);
        (await guest.PostAsJsonAsync("/api/auth/login", new { username = "guest", password = TestApp.Password })).EnsureSuccessStatusCode();
        string[] lists = ["likes", "likes/tracks", "dislikes", "ratings", "ratings/tracks", "plays", "skipped-artists", "skipped-albums", "saved-queues", "prefs"];
        async Task<List<string>> All(HttpClient who)
        {
            var all = new List<string>();
            foreach (var list in lists) all.Add(await who.GetStringAsync($"/api/{list}"));
            return all;
        }
        async Task<int> Shuffled(HttpClient who, string filter = "count=50") => JsonNode.Parse(await who.GetStringAsync($"/api/instances/{id}/shuffle?{filter}"))!.AsArray().Count;
        async Task Put(HttpClient who, string path, object body) => (await who.PutAsJsonAsync($"/api/{path}", body)).EnsureSuccessStatusCode();
        var song = new { title = "B", artist = "Seven", album = "Twenty", artist_id = 7, album_id = 20 };
        object Queue(int track) => new { name = "Mix", tracks = new[] { new { instance_id = id, track_id = track, artist_id = 7, album_id = 20, title = "B", artist = "Seven", album = "Twenty" } } };
        var empty = await All(guest);

        await Put(_http, $"instances/{id}/likes/2", song);
        await Put(_http, $"instances/{id}/dislikes/1", song);
        await Put(_http, $"instances/{id}/ratings/1", new { rating = 5 });
        await Put(_http, $"instances/{id}/skipped-albums/10", new { album = "Ten", artist = "Seven", artist_id = 7 });
        await Put(_http, "prefs", new Dictionary<string, string> { ["rn-huntarr.x"] = "1" });
        (await _http.PostAsync($"/api/instances/{id}/plays/1", null)).EnsureSuccessStatusCode();
        var saved = await _http.PostAsJsonAsync("/api/saved-queues", Queue(1));
        var queue = $"/api/saved-queues/{JsonNode.Parse(await saved.Content.ReadAsStringAsync())!["id"]}";

        Assert.Equal(empty, await All(guest));
        Assert.Equal((1, 3), (await Shuffled(_http), await Shuffled(guest))); // only your own dislikes and skips count
        var owners = await All(_http);

        // The same song both ways, and a playlist of the same name: neither touches the other's.
        await Put(guest, $"instances/{id}/likes/1", song);
        await Put(guest, $"instances/{id}/dislikes/2", song);
        Assert.Equal(HttpStatusCode.Created, (await guest.PostAsJsonAsync("/api/saved-queues", Queue(3))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await guest.PostAsJsonAsync("/api/saved-queues", Queue(3))).StatusCode); // unique within an account
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(queue)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.PutAsJsonAsync(queue, Queue(3))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.PostAsJsonAsync($"{queue}/tracks", Array.Empty<object>())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.DeleteAsync(queue)).StatusCode);
        // QUEUE-25: shared, its songs are everyone's; its name, sharing and end stay its owner's
        JsonNode Of(string json) => JsonNode.Parse(json)!;
        object More(string name, bool shared, params int[] songs) => new { name, shared, tracks = songs.Select(n => new { instance_id = id, track_id = n, artist_id = 7, album_id = 20, title = "B", artist = "Seven", album = "Twenty" }) };
        (await _http.PutAsJsonAsync(queue, More("Mix", true, 1))).EnsureSuccessStatusCode();
        Assert.Equal([("Mix", null), ("Mix", "tester")], Of(await guest.GetStringAsync("/api/saved-queues")).AsArray().Select(q => ((string)q!["name"]!, (string?)q["owner"]))); // their own first
        (await guest.PostAsJsonAsync($"{queue}/tracks", new[] { new { instance_id = id, track_id = 2, artist_id = 7, album_id = 10, title = "Missing", artist = "Seven", album = "Ten" } })).EnsureSuccessStatusCode();
        (await guest.PutAsJsonAsync(queue, More("Mine now", false, 2, 1))).EnsureSuccessStatusCode();
        var both = Of(await _http.GetStringAsync(queue));
        Assert.Equal(("Mix", true, null, "2,1"), ((string)both["name"]!, (bool)both["shared"]!, (string?)both["owner"], string.Join(',', both["tracks"]!.AsArray().Select(s => (int)s!["track_id"]!))));
        Assert.Equal("tester", (string?)Of(await guest.GetStringAsync(queue))["owner"]);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.DeleteAsync(queue)).StatusCode);
        (await _http.PutAsJsonAsync(queue, More("Mix", false, 1))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(queue)).StatusCode);
        (await _http.PutAsJsonAsync("/api/prefs", new Dictionary<string, string> { ["rn-huntarr.y"] = "2" })).EnsureSuccessStatusCode();
        Assert.Equal("rn-huntarr.y", Assert.Single(Of(await _http.GetStringAsync("/api/prefs?only=rn-huntarr.y,rn-huntarr.z"))["prefs"]!.AsObject()).Key); // QUEUE-26
        owners = await All(_http);

        await guest.DeleteAsync($"/api/instances/{id}/likes/2");
        await guest.DeleteAsync($"/api/instances/{id}/dislikes/1");
        await guest.DeleteAsync($"/api/instances/{id}/ratings/1");
        Assert.Equal(owners, await All(_http));
        Assert.Single(JsonNode.Parse(await guest.GetStringAsync("/api/likes"))!.AsArray());

        // PLAY-30: picked by genre, from the songs table
        var lidarr = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path switch
        {
            "track?trackIds=1" => Task.FromResult(Json("""[{"id": 1, "albumId": 20, "title": "B", "hasFile": true, "trackFileId": 12}]""")),
            "album?albumIds=20" => Task.FromResult(Json("""[{"id": 20, "title": "Twenty", "artistId": 7}]""")),
            _ => lidarr(path, ct),
        };
        Assert.Equal((0, 1), (await Shuffled(_http, "genre=Rock"), await Shuffled(guest, "genre=Rock")));
    }

    [Fact] // SKIP-01
    public async Task Skipped_artists_are_per_user_and_left_out_of_shuffle()
    {
        var id = await Create("lidarr");
        async Task<int> Shuffled() => JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/shuffle?count=50"))!.AsArray().Count;
        async Task<JsonArray> Skipped() => JsonNode.Parse(await _http.GetStringAsync("/api/skipped-artists"))!.AsArray();
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            db.SkippedArtists.Add(new() { UserId = 99, InstanceId = Guid.Parse(id), ArtistId = 7, Artist = "Seven" }); // someone else's
            db.SaveChanges();
        }
        Assert.Empty(await Skipped());
        Assert.Equal(3, await Shuffled());

        Assert.Equal(HttpStatusCode.OK, (await _http.PutAsJsonAsync($"/api/instances/{id}/skipped-artists/7", new { artist = "Seven" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.PutAsJsonAsync($"/api/instances/{id}/skipped-artists/7", new { artist = "Seven" })).StatusCode); // idempotent
        var one = (await Skipped()).Single()!;
        Assert.Equal((id, 7, "Seven"), (one["instance_id"]!.GetValue<string>(), one["artist_id"]!.GetValue<int>(), one["artist"]!.GetValue<string>()));
        Assert.Equal(0, await Shuffled());

        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"/api/instances/{id}/skipped-artists/7")).StatusCode);
        Assert.Empty(await Skipped());
        Assert.Equal(3, await Shuffled());
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PutAsJsonAsync($"/api/instances/{await Create("sonarr")}/skipped-artists/7", new { artist = "x" })).StatusCode);
    }

    [Fact] // SKIP-02
    public async Task Skipped_albums_are_per_user_and_left_out_of_shuffle()
    {
        var id = await Create("lidarr");
        async Task<List<string>> Shuffled(int count = 50) => [.. JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/shuffle?count={count}"))!.AsArray()
            .Select(t => t!["title"]!.GetValue<string>()).Order()];
        async Task<JsonArray> Skipped() => JsonNode.Parse(await _http.GetStringAsync("/api/skipped-albums"))!.AsArray();
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            db.SkippedAlbums.Add(new() { UserId = 99, InstanceId = Guid.Parse(id), AlbumId = 10 }); // someone else's
            db.SaveChanges();
        }
        Assert.Empty(await Skipped());
        Assert.Equal(["A", "B", "C"], await Shuffled());

        var album = new { album = "Twenty", artist = "Seven", artist_id = 7 };
        Assert.Equal(HttpStatusCode.OK, (await _http.PutAsJsonAsync($"/api/instances/{id}/skipped-albums/20", album)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.PutAsJsonAsync($"/api/instances/{id}/skipped-albums/20", album)).StatusCode); // idempotent
        var one = (await Skipped()).Single()!;
        Assert.Equal((id, 20, 7, "Twenty", "Seven"), (one["instance_id"]!.GetValue<string>(), one["album_id"]!.GetValue<int>(), one["artist_id"]!.GetValue<int>(),
            one["album"]!.GetValue<string>(), one["artist"]!.GetValue<string>()));
        Assert.Equal(["C"], await Shuffled());

        // An artist with nothing but a skipped album: another one stands in, so one song is always found.
        var lidarr = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path switch
        {
            "artist" => Task.FromResult(Json("""[{"id": 7, "artistName": "Seven", "statistics": {"trackFileCount": 3}}, {"id": 9, "artistName": "Nine", "statistics": {"trackFileCount": 1}}]""")),
            "track?artistId=9" => Task.FromResult(Json("""[{"id": 90, "albumId": 20, "title": "Skipped", "hasFile": true, "trackFileId": 90}]""")),
            "album?artistId=9" => Task.FromResult(Json("""[{"id": 20, "title": "Twenty"}]""")),
            _ => lidarr(path, ct),
        };
        for (var i = 0; i < 20; i++) Assert.Equal(["C"], await Shuffled(1));

        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"/api/instances/{id}/skipped-albums/20")).StatusCode);
        Assert.Empty(await Skipped());
        Assert.Equal(4, (await Shuffled()).Count);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PutAsJsonAsync($"/api/instances/{await Create("sonarr")}/skipped-albums/20", album)).StatusCode);
    }

    [Fact] // PLAY-30
    public async Task Shuffle_can_pick_by_genre_artist_and_length()
    {
        var id = await Create("lidarr");
        async Task<JsonNode> Get(string path) => JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/{path}"))!;
        Assert.Equal("""{"genres":[],"artists":[]}""", (await Get("song-filters")).ToJsonString()); // nothing recorded yet

        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            Song Song(int track, int artist, string name, string genres, int seconds) => new() { InstanceId = Guid.Parse(id), TrackId = track, ArtistId = artist,
                Artist = name, AlbumId = 20, Album = "Twenty", Title = $"Song {track}", Genres = genres, DurationMs = seconds * 1000 };
            db.Songs.AddRange(Song(1, 7, "Seven", "|Rock|Trip Hop|", 200), Song(2, 7, "Seven", "|Rock|", 100), Song(3, 7, "Seven", "|Punk Rock|", 180),
                Song(4, 8, "Eight", "|Rock|", 0), Song(5, 8, "Eight", "", 400));
            db.Songs.Add(new() { InstanceId = Guid.NewGuid(), TrackId = 1, ArtistId = 7, Artist = "Elsewhere", Genres = "|Jazz|" });
            db.SaveChanges();
        }
        Assert.Equal("""{"genres":[{"name":"Punk Rock","songs":1},{"name":"Rock","songs":3},{"name":"Trip Hop","songs":1}],"artists":[{"id":8,"name":"Eight","songs":2},{"id":7,"name":"Seven","songs":3}]}""",
            (await Get("song-filters")).ToJsonString());
        Assert.Equal("[\"Rock\",\"Trip Hop\"]", (await Get("songs/1/genres")).ToJsonString()); // PLAY-33
        Assert.Equal("[]", (await Get("songs/5/genres")).ToJsonString());
        Assert.Equal("[]", (await Get("songs/99/genres")).ToJsonString()); // not recorded

        // Lidarr knows every track asked for, but track 2's file is gone since it was recorded.
        var lidarr = _app.Arr.Respond;
        var down = false;
        _app.Arr.Respond = (path, ct) => down ? Task.FromResult(Status(HttpStatusCode.ServiceUnavailable)) : path.StartsWith("track?trackIds=", StringComparison.Ordinal)
            ? Task.FromResult(Json("[" + string.Join(',', path["track?".Length..].Split('&').Select(p => int.Parse(p.Split('=')[1]))
                .Select(t => $$"""{"id": {{t}}, "albumId": 20, "title": "Now {{t}}", "hasFile": {{(t == 2 ? "false" : "true")}}, "trackFileId": {{t * 10}}}""")) + "]"))
            : path == "album?albumIds=20" ? Task.FromResult(Json("""[{"id": 20, "title": "Twenty", "artistId": 7}]""")) : lidarr(path, ct);
        async Task<List<int>> Pick(string filter) => [.. (await Get($"shuffle?{filter}")).AsArray().Select(t => t!["track_id"]!.GetValue<int>()).Order()];

        Assert.Equal([1, 4], await Pick("genre=Rock")); // the whole genre: not Punk Rock
        Assert.Equal([1], await Pick("genre=Trip%20Hop"));
        Assert.Equal([1, 3], await Pick("artist_id=7"));
        Assert.Equal([3], await Pick("max_seconds=200")); // under it, and never one of unknown length
        Assert.Equal([4], await Pick("genre=Rock&artist_id=8"));
        Assert.Empty(await Pick("genre=Polka"));
        Assert.Single(await Pick("count=1&genre=Rock&artist_id=8"));
        var song = (await Get("shuffle?genre=Trip%20Hop"))[0]!;
        Assert.Equal(("Now 1", 10, "Seven", 7, "Twenty"), (song["title"]!.GetValue<string>(), song["track_file_id"]!.GetValue<int>(),
            song["artist_name"]!.GetValue<string>(), song["artist_id"]!.GetValue<int>(), song["album_title"]!.GetValue<string>()));

        await _http.PutAsJsonAsync($"/api/instances/{id}/dislikes/1", new { title = "B", artist = "Seven", album = "Twenty", artist_id = 7, album_id = 20 });
        Assert.Equal([4], await Pick("genre=Rock")); // LIKE-03

        // SKIP-01: a skipped artist is left out, unless asked for by name.
        await _http.PutAsJsonAsync($"/api/instances/{id}/skipped-artists/8", new { artist = "Eight" });
        Assert.Empty(await Pick("genre=Rock"));
        Assert.Equal([4], await Pick("genre=Rock&artist_id=8"));
        await _http.PutAsJsonAsync($"/api/instances/{id}/skipped-albums/20", new { album = "Twenty", artist = "Seven", artist_id = 7 }); // SKIP-02
        Assert.Empty(await Pick("artist_id=7"));
        await _http.DeleteAsync($"/api/instances/{id}/skipped-albums/20");

        down = true;
        Assert.Equal(HttpStatusCode.BadGateway, (await _http.GetAsync($"/api/instances/{id}/shuffle?genre=Rock")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/instances/{await Create("sonarr")}/song-filters")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/instances/{await Create("radarr")}/songs/1/genres")).StatusCode);
    }

    [Fact] // LIKE-02
    public async Task Liked_songs_come_with_their_current_track_file_newest_first()
    {
        var id = await Create("lidarr");
        await _http.PutAsJsonAsync($"/api/instances/{id}/likes/1", new { title = "B", artist = "Seven", album = "Old name", artist_id = 7, album_id = 20 });
        await _http.PutAsJsonAsync($"/api/instances/{id}/likes/2", new { title = "Missing", artist = "Seven", album = "Ten", artist_id = 7, album_id = 10 });

        var list = JsonNode.Parse(await _http.GetStringAsync("/api/likes/tracks"))!;
        Assert.Empty(list["errors"]!.AsArray());
        var tracks = list["tracks"]!.AsArray();
        Assert.Equal([2, 1], tracks.Select(t => t!["track_id"]!.GetValue<int>()));
        Assert.Equal(0, tracks[0]!["track_file_id"]!.GetValue<int>()); // no file: listed, not playable
        var b = tracks[1]!;
        Assert.Equal((12, "B (remaster)", "Twenty", "Seven", id), (b["track_file_id"]!.GetValue<int>(), b["title"]!.GetValue<string>(),
            b["album"]!.GetValue<string>(), b["artist"]!.GetValue<string>(), b["instance_id"]!.GetValue<string>()));
        Assert.Equal("cover", b["album_images"]![0]!["cover_type"]!.GetValue<string>());

        // Lidarr not answering: the likes are still listed, unplayable, with the instance's error.
        _app.Arr.Respond = (_, _) => Task.FromResult(Status(HttpStatusCode.InternalServerError));
        list = JsonNode.Parse(await _http.GetStringAsync("/api/likes/tracks"))!;
        Assert.Single(list["errors"]!.AsArray());
        Assert.All(list["tracks"]!.AsArray(), t => Assert.Equal(0, t!["track_file_id"]!.GetValue<int>()));
        Assert.Equal("Old name", list["tracks"]![1]!["album"]!.GetValue<string>());
    }

    [Fact] // QUEUE-24
    public async Task A_playlist_that_fills_itself_has_the_songs_its_rules_say()
    {
        var id = Guid.Parse(await Create("lidarr"));
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            var user = db.Users.Single().Id;
            void Song(int track, string genres, int? year, int rating = 0, int playedDaysAgo = -1, int artist = 7)
            {
                db.Songs.Add(new() { InstanceId = id, TrackId = track, ArtistId = artist, AlbumId = 20, Title = $"{track}", Artist = "A", Album = "B", Genres = genres, Year = year });
                if (rating > 0) db.TrackRatings.Add(new() { UserId = user, InstanceId = id, TrackId = track, Rating = rating });
                if (playedDaysAgo >= 0) db.TrackPlays.Add(new() { UserId = user, InstanceId = id, TrackId = track, Count = 1, LastPlayedAt = DateTime.UtcNow.AddDays(-playedDaysAgo) });
            }
            Song(1, "|Rock|", 1990, 4, 60);
            Song(2, "|Pop|Rock|", 1995, 5);
            Song(3, "|Rock|", 1995, 5, 3);
            Song(4, "|Rock|", 1995, 3);
            Song(5, "|Hard Rock|", 1995, 5);
            Song(6, "|Rock|", 1995, 5, artist: 8);
            db.TrackRatings.Add(new() { UserId = user + 1, InstanceId = id, TrackId = 4, Rating = 5 }); // someone else's
            db.SkippedArtists.Add(new() { UserId = user, InstanceId = id, ArtistId = 8, Artist = "Skipped" });
            db.SaveChanges();
        }
        Task<HttpResponseMessage> Make(object rules, string name = "Mix", params object[] tracks) => _http.PostAsJsonAsync("/api/saved-queues", new { name, tracks, rules });
        Assert.Equal(HttpStatusCode.BadRequest, (await Make(new { limit = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Make(new { min_rating = 6 })).StatusCode);
        using var made = await Make(new { genre = "Rock", min_rating = 4, not_played_days = 30, order = "rating" });
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        var url = $"/api/saved-queues/{JsonNode.Parse(await made.Content.ReadAsStringAsync())!["id"]}";
        async Task<string> Tracks() => string.Join(",", JsonNode.Parse(await _http.GetStringAsync(url))!["tracks"]!.AsArray().Select(t => (int)t!["track_id"]!));
        Assert.Equal("2,1", await Tracks());
        var listed = JsonNode.Parse(await _http.GetStringAsync("/api/saved-queues"))![0]!;
        Assert.Equal((2, true), ((int)listed["track_count"]!, (bool)listed["auto"]!));

        var song = new { instance_id = id, track_id = 4, artist_id = 7, album_id = 20, title = "4", artist = "A", album = "B" };
        Assert.Equal(HttpStatusCode.Conflict, (await _http.PostAsJsonAsync($"{url}/tracks", new[] { song })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PutAsJsonAsync(url, new { name = "Mix", tracks = new[] { song } })).StatusCode); // it stays one that fills itself
        (await _http.PutAsJsonAsync(url, new { name = "Mix", tracks = Array.Empty<object>(), rules = new { from_year = 1991, to_year = 1995, limit = 1, order = "newest" } })).EnsureSuccessStatusCode();
        Assert.Equal("2", await Tracks());
    }

    [Fact] // QUEUE-16
    public async Task A_playlist_save_based_on_an_old_version_is_refused()
    {
        var id = await Create("lidarr");
        object Song(int track) => new { instance_id = id, track_id = track, artist_id = 7, album_id = 20, title = "T", artist = "Seven", album = "Twenty" };
        using var created = await _http.PostAsJsonAsync("/api/saved-queues", new { name = "Mix", tracks = new[] { Song(1) } });
        var url = $"/api/saved-queues/{JsonNode.Parse(await created.Content.ReadAsStringAsync())!["id"]}";
        async Task<string> Version() => JsonNode.Parse(await _http.GetStringAsync(url))!["updated_at"]!.GetValue<string>();
        Task<HttpResponseMessage> Save(string version, params int[] tracks) =>
            _http.PutAsJsonAsync(url, new { name = "Mix", tracks = tracks.Select(Song), updated_at = version });

        var opened = await Version();
        await _http.PostAsJsonAsync($"{url}/tracks", new[] { Song(3) }); // added elsewhere
        Assert.Equal(HttpStatusCode.Conflict, (await Save(opened, 1)).StatusCode);
        Assert.Equal(2, JsonNode.Parse(await _http.GetStringAsync(url))!["tracks"]!.AsArray().Count);

        // The version a save answers with is good for the next one.
        var saved = await Save(await Version(), 3, 1);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var next = JsonNode.Parse(await saved.Content.ReadAsStringAsync())!["updated_at"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.OK, (await Save(next, 3)).StatusCode);
    }

    [Fact] // QUEUE-01
    public async Task Saved_queues_are_created_opened_replaced_and_deleted()
    {
        var id = await Create("lidarr");
        object Song(int track, int album, string title) => new { instance_id = id, track_id = track, artist_id = 7, album_id = album, title, artist = "Seven", album = "Saved" };

        using var created = await _http.PostAsJsonAsync("/api/saved-queues", new { name = " Road trip ", tracks = new[] { Song(2, 10, "Missing"), Song(1, 20, "B") } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var queueId = JsonNode.Parse(await created.Content.ReadAsStringAsync())!["id"]!.GetValue<long>();

        var list = JsonNode.Parse(await _http.GetStringAsync("/api/saved-queues"))!.AsArray();
        Assert.Equal(("Road trip", 2), (list.Single()!["name"]!.GetValue<string>(), list.Single()!["track_count"]!.GetValue<int>()));

        // Opened: in order, each with its current file from Lidarr (none for track 2) and album.
        var open = JsonNode.Parse(await _http.GetStringAsync($"/api/saved-queues/{queueId}"))!;
        var tracks = open["tracks"]!.AsArray();
        Assert.Equal([2, 1], tracks.Select(t => t!["track_id"]!.GetValue<int>()));
        Assert.Equal([0, 12], tracks.Select(t => t!["track_file_id"]!.GetValue<int>()));
        Assert.Equal(("B (remaster)", "Twenty"), (tracks[1]!["title"]!.GetValue<string>(), tracks[1]!["album"]!.GetValue<string>()));

        // Bad input: no name, a taken name, a song from a Sonarr instance.
        await _http.PostAsJsonAsync("/api/saved-queues", new { name = "Other", tracks = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync("/api/saved-queues", new { name = "  ", tracks = Array.Empty<object>() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PutAsJsonAsync($"/api/saved-queues/{queueId}", new { name = "other", tracks = Array.Empty<object>() })).StatusCode);
        var sonarr = await Create("sonarr");
        var foreign = new { instance_id = sonarr, track_id = 1, artist_id = 0, album_id = 0, title = "x", artist = "x", album = "x" };
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync("/api/saved-queues", new { name = "Bad", tracks = new[] { foreign } })).StatusCode);

        // Replaced: renamed and reordered, one song dropped.
        Assert.Equal(HttpStatusCode.OK, (await _http.PutAsJsonAsync($"/api/saved-queues/{queueId}", new { name = "Drive", tracks = new[] { Song(1, 20, "B") } })).StatusCode);
        open = JsonNode.Parse(await _http.GetStringAsync($"/api/saved-queues/{queueId}"))!;
        Assert.Equal(("Drive", 1), (open["name"]!.GetValue<string>(), open["tracks"]!.AsArray().Count));

        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"/api/saved-queues/{queueId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/saved-queues/{queueId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.DeleteAsync($"/api/saved-queues/{queueId}")).StatusCode);
        Assert.Equal(["Other"], JsonNode.Parse(await _http.GetStringAsync("/api/saved-queues"))!.AsArray().Select(q => q!["name"]!.GetValue<string>()));
    }

    [Fact] // QUEUE-03
    public async Task Songs_are_added_to_the_end_of_a_playlist_skipping_ones_it_has()
    {
        var id = await Create("lidarr");
        object Song(int track) => new { instance_id = id, track_id = track, artist_id = 7, album_id = 20, title = $"T{track}", artist = "Seven", album = "Saved" };
        using var created = await _http.PostAsJsonAsync("/api/saved-queues", new { name = "Mix", tracks = new[] { Song(1) } });
        var queueId = JsonNode.Parse(await created.Content.ReadAsStringAsync())!["id"]!.GetValue<long>();

        using var added = await _http.PostAsJsonAsync($"/api/saved-queues/{queueId}/tracks", new[] { Song(2), Song(1), Song(3), Song(2) });
        var result = JsonNode.Parse(await added.Content.ReadAsStringAsync())!;
        Assert.Equal((2, 2), (result["added"]!.GetValue<int>(), result["skipped"]!.GetValue<int>()));
        var open = JsonNode.Parse(await _http.GetStringAsync($"/api/saved-queues/{queueId}"))!;
        Assert.Equal([1, 2, 3], open["tracks"]!.AsArray().Select(t => t!["track_id"]!.GetValue<int>()));
        Assert.Equal("Mix", open["name"]!.GetValue<string>());

        var sonarr = await Create("sonarr");
        var foreign = new { instance_id = sonarr, track_id = 9, artist_id = 0, album_id = 0, title = "x", artist = "x", album = "x" };
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync($"/api/saved-queues/{queueId}/tracks", new[] { foreign })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsJsonAsync("/api/saved-queues/999/tracks", new[] { Song(4) })).StatusCode);
    }

    [Fact]
    public async Task Needs_a_signed_in_user()
    {
        var id = await Create("lidarr");
        using var anonymous = _app.Api(signIn: false);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/instances/{id}/trackfiles/1/stream")).StatusCode);
    }

    [Fact] // PLAY-39
    public async Task First_plays_at_the_same_moment_count_once_each()
    {
        var id = Guid.Parse(await Create("lidarr"));
        using var together = new Barrier(4);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(device => Task.Factory.StartNew(() =>
        {
            for (var track = 1; track <= 60; track++)
            {
                using var own = _app.Services.CreateScope();
                var db = own.ServiceProvider.GetRequiredService<HuntarrDb>();
                db.Instances.Any(); // connected
                together.SignalAndWait(TimeSpan.FromSeconds(10));
                Thread.Sleep(device * (track % 6)); // each a little after the other
                RnHuntarr.Arr.LikeEndpoints.CountPlay(db, TimeProvider.System, 1, id, track, DateTime.UtcNow);
            }
        }, TaskCreationOptions.LongRunning)));
        using var scope = _app.Services.CreateScope();
        Assert.Equal(Enumerable.Repeat(4, 60), scope.ServiceProvider.GetRequiredService<HuntarrDb>().ListenedDays.Where(d => d.InstanceId == id).ToList().GroupBy(d => d.TrackId).Select(g => g.Sum(d => d.Count)));
    }

    [Fact] // PLAY-39
    public async Task Listening_adds_up_a_year()
    {
        var id = Guid.Parse(await Create("lidarr"));
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            Song Song(int track, string title, int album) => new() { InstanceId = id, TrackId = track, ArtistId = 4, AlbumId = album, Title = title, Artist = "Radiohead", Album = $"Album {album}", DurationMs = 100_000, Genres = "|Rock|" };
            db.Songs.AddRange(Song(1, "Airbag", 1), Song(2, "Lucky", 2));
            db.TrackPlays.Add(new() { UserId = 1, InstanceId = id, TrackId = 2, Count = 3, LastPlayedAt = new(2020, 5, 10, 12, 0, 0, DateTimeKind.Utc) }); // from before the days were kept
            db.ListenedDays.Add(new() { UserId = 99, InstanceId = id, TrackId = 1, Day = new(2020, 5, 1), Count = 50 }); // someone else's
            db.SaveChanges();
        }
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => _http.PostAsync($"/api/instances/{id}/plays/1", null)));
        async Task<JsonNode> Year(string q = "") => JsonNode.Parse(await _http.GetStringAsync($"/api/media/listening{q}"))!;
        var now = await Year();
        Assert.Equal((4, 1, 400), ((int)now["plays"]!, (int)now["songs"]!, (int)now["seconds"]!));
        Assert.Equal([DateTime.Now.Year, 2020], now["years"]!.AsArray().Select(y => (int)y!));
        await _http.PostAsync($"/api/instances/{id}/plays/2", null); // the earlier ones stay where they were
        var then = await Year("?year=2020");
        Assert.Equal((3, 300, "Lucky", "Radiohead", "Rock"), ((int)then["plays"]!, (int)then["months"]![4]!, (string)then["top"]![0]!["title"]!, (string)then["artists"]![0]!["title"]!, (string)then["genres"]![0]!["name"]!));
        Assert.Equal(["Airbag 4", "Lucky 1"], (await Year())["top"]!.AsArray().Select(s => $"{s!["title"]} {s["plays"]}"));
        // PLAY-52
        var respond = _app.Arr.Respond;
        _app.Arr.Respond = (path, m) => path.StartsWith("track?trackIds=") ? Task.FromResult(Json("""[{"id": 1, "albumId": 1, "title": "Airbag", "hasFile": true, "trackFileId": 11}, {"id": 2, "albumId": 2, "title": "Lucky", "hasFile": true, "trackFileId": 12}]"""))
            : path.StartsWith("album?albumIds=") ? Task.FromResult(Json("[]")) : respond(path, m);
        async Task<string> Songs(string q) { var r = JsonNode.Parse(await _http.GetStringAsync($"/api/media/listening/songs{q}"))!; return $"{r["name"]}: {string.Join(",", r["tracks"]!.AsArray().Select(t => (int)t!["track_id"]!))}"; }
        Assert.Equal((("Most played in " + DateTime.Now.Year + ": 1,2"), "Most played in 2020: 2"), (await Songs(""), await Songs("?year=2020")));
        // PLAY-53
        async Task<JsonNode> Days(string q = "") => JsonNode.Parse(await _http.GetStringAsync($"/api/media/listening/days{q}"))!;
        static string Line(JsonNode? d) => $"{d!["day"]} {d["plays"]}: {string.Join(", ", d["songs"]!.AsArray().Select(s => $"{s!["song"]!["title"]} {s["plays"]}"))}";
        var days = await Days();
        Assert.Equal([$"{DateTime.Now:yyyy-MM-dd} 5: Airbag 4, Lucky 1", "2020-05-10 3: Lucky 3"], days["days"]!.AsArray().Select(Line));
        Assert.Equal((false, "2020-05"), ((bool)days["more"]!, (string)days["months"]![1]!));
        Assert.Equal(["2020-05-10 3: Lucky 3"], (await Days("?before=2020-06-01"))["days"]!.AsArray().Select(Line));
        Assert.Empty((await Days("?before=2020-05-10"))["days"]!.AsArray());
    }
}
