using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Data;
using RnHuntarr.Transcode;
using RnHuntarr.Watch;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>MEDIA-74: movies and episodes as smaller MP4s.</summary>
public sealed class PhoneVideoTests : IAsyncLifetime
{
    private sealed class FakeFfmpeg() : Ffmpeg(new ConfigurationBuilder().Build())
    {
        public readonly List<string> Made = [];
        public Func<IReadOnlyList<string>, string?> Fails = _ => null;
        public TaskCompletionSource Go = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override Task<MediaProbe> Probe(string path, CancellationToken ct) =>
            path.EndsWith(".mp4", StringComparison.Ordinal) ? Task.FromResult(new MediaProbe(6000, [new(0, "video", "h264"), new(1, "audio", "aac"), new(2, "subtitle", "mov_text", Language: "ara"), new(3, "subtitle", "mov_text", Language: "eng")]))
            : File.ReadAllText(path) == "broken" ? throw new EncodeException($"can't read {path}") : Task.FromResult(Film());
        public override async Task Encode(IReadOnlyList<string> args, Action<TimeSpan>? progress, CancellationToken ct)
        {
            if (args.Contains("lavfi")) throw new EncodeException("no GPU");
            if (args.Contains("webvtt"))
            {
                foreach (var (a, i) in args.Select((a, i) => (a, i)).Where(x => x.a == "-map")) await File.WriteAllTextAsync(args[i + 4]["file:".Length..], $"WEBVTT {args[i + 1]}", ct);
                return;
            }
            if (Fails(args) is { } error) throw new EncodeException(error);
            progress?.Invoke(TimeSpan.FromSeconds(3000));
            await Go.Task.WaitAsync(ct);
            lock (Made) Made.Add(string.Join(' ', args));
            await File.WriteAllTextAsync(args[^1]["file:".Length..], "smaller", ct);
        }
    }

    private static MediaProbe Film(int height = 1080, string codec = "hevc") =>
        new(6000, [new(0, "video", codec, "yuv420p", Width: height * 16 / 9, Height: height), new(1, "audio", "dts", Default: true, Language: "eng"), new(2, "audio", "ac3", Language: "fre"),
            new(3, "subtitle", "subrip", Language: "eng"), new(4, "subtitle", "hdmv_pgs_subtitle", Language: "eng")]);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 24, 18, 0, 0, TimeSpan.Zero));
    private readonly FakeFfmpeg _ffmpeg = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("rnh-phone-").FullName;
    private readonly TestApp _app;
    private HttpClient _admin = null!, _kid = null!;
    private Guid _radarr, _sonarr;

    public PhoneVideoTests() => _app = new(s => s.Replace(ServiceDescriptor.Singleton<Ffmpeg>(_ffmpeg)), _clock);

    public async Task InitializeAsync()
    {
        string At(string name) => System.Text.Json.JsonSerializer.Serialize(Path.Combine(_dir, name));
        foreach (var name in new[] { "alien.mkv", "bluey.mkv" }) await File.WriteAllTextAsync(Path.Combine(_dir, name), "film");
        await File.WriteAllTextAsync(Path.Combine(_dir, "broken.mkv"), "broken");
        await File.WriteAllTextAsync(Path.Combine(_dir, "alien.nl.srt"), "1\n00:00:01,000 --> 00:00:02,000\nHallo\n");
        _app.Arr.Respond = (path, _) => Task.FromResult(path switch
        {
            "movie" => Json("""[{"id": 1, "title": "Alien", "year": 1979, "certification": "R", "hasFile": true}]"""),
            "movie/1" => Json("""{"id": 1, "title": "Alien", "year": 1979}"""),
            "moviefile/11" => Json($$"""{"id": 11, "movieId": 1, "path": {{At("alien.mkv")}} }"""),
            "moviefile/12" => Json($$"""{"id": 12, "movieId": 1, "path": {{At("broken.mkv")}} }"""),
            "series" => Json("""[{"id": 7, "title": "Bluey", "certification": "TV-Y", "statistics": {"episodeFileCount": 1}}]"""),
            "series/7" => Json("""{"id": 7, "title": "Bluey"}"""),
            "episodefile/71" => Json($$"""{"id": 71, "seriesId": 7, "seasonNumber": 1, "path": {{At("bluey.mkv")}} }"""),
            "episode/1" => Json("""{"id": 1, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 2, "title": "Hospital", "hasFile": true, "episodeFileId": 71}"""),
            "episode?seriesId=7" => Json("""[{"id": 1, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 2, "title": "Hospital", "hasFile": true, "episodeFileId": 71}]"""),
            _ => Json("[]"),
        });
        _admin = _app.Api();
        async Task<Guid> Create(string app) => (await (await _admin.PostAsJsonAsync($"/api/apps/{app}/instances", new { api_url = $"http://{app}:1", api_key = "0123456789abcdef0123456789abcdef" })).Content.ReadFromJsonAsync<JsonNode>())!["id"]!.GetValue<Guid>();
        (_radarr, _sonarr) = (await Create("radarr"), await Create("sonarr"));
        await Db(async db =>
        {
            db.Users.Add(new() { Username = "kid", MaxAge = 10, PasswordHash = RnHuntarr.Auth.HashPassword(TestApp.Password), CreatedAt = _clock.GetUtcNow().UtcDateTime });
            return await db.SaveChangesAsync();
        });
        _kid = _app.Api(signIn: false);
        (await _kid.PostAsJsonAsync("/api/auth/login", new { username = "kid", password = TestApp.Password })).EnsureSuccessStatusCode();
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        Directory.Delete(_dir, recursive: true);
    }

    private async Task<T> Db<T>(Func<HuntarrDb, Task<T>> use)
    {
        using var scope = _app.Services.CreateScope();
        return await use(scope.ServiceProvider.GetRequiredService<HuntarrDb>());
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> Ask(HttpClient who, bool movie = true, int height = 720, string? language = null, int? file = null)
    {
        using var res = await who.PostAsJsonAsync($"/api/instances/{(movie ? _radarr : _sonarr)}/videofiles/{file ?? (movie ? 11 : 71)}/phone", new { height, audio_language = language });
        return (res.StatusCode, await res.Content.ReadFromJsonAsync<JsonNode>());
    }
    private static async Task<JsonArray> List(HttpClient who) => (await who.GetFromJsonAsync<JsonArray>("/api/phone-videos"))!;
    private static string States(JsonArray list) => string.Join(",", list.Select(v => (string)v!["state"]!));
    private static async Task Until(Func<Task<bool>> so)
    {
        for (var i = 0; i < 500 && !await so(); i++) await Task.Delay(20);
        Assert.True(await so());
    }
    private Task Until(HttpClient who, string states) => Until(async () => States(await List(who)) == states);
    private string[] Files => Directory.Exists(Path.Combine(_app.ConfigDir, "phone-videos")) ? Directory.GetFiles(Path.Combine(_app.ConfigDir, "phone-videos")) : [];

    [Fact]
    public async Task A_film_is_made_smaller_once_told_and_saved_and_goes_after_three_days()
    {
        var (status, asked) = await Ask(_admin, language: "fr");
        Assert.Equal((HttpStatusCode.OK, "Alien (1979)", 1_971_000_000L, null), (status, (string)asked!["title"]!, (long)asked["size"]!, (string?)asked["file"]));
        await Until(_admin, "making");
        await Until(async () => (double?)(await List(_admin))[0]!["progress"] == 0.5);
        await Ask(_admin, language: "fr"); // pressed twice
        Assert.Single(await List(_admin));
        _ffmpeg.Go.SetResult();
        await Until(_admin, "ready");
        var args = Assert.Single(_ffmpeg.Made);
        Assert.Contains("-map 0:0 -map 0:2 -map 1:0 -map 0:3 -vf", args); // French, and both texts; not the picture subtitle
        Assert.Contains("-maxrate 2500k", args);
        Assert.Contains("language=nld", args);
        Assert.Single(Files); // nothing left beside it

        using (var saved = await _admin.GetAsync((string)(await List(_admin))[0]!["file"]!))
            Assert.Equal(("smaller", "Alien (1979) 720p.mp4", "video/mp4"), (await saved.Content.ReadAsStringAsync(), saved.Content.Headers.ContentDisposition!.FileNameStar, saved.Content.Headers.ContentType!.MediaType));
        await Until(async () => (await _admin.GetFromJsonAsync<JsonArray>("/api/messages"))!.Count == 1);
        Assert.Equal("Alien (1979) is ready to save", (string)(await _admin.GetFromJsonAsync<JsonArray>("/api/messages"))![0]!["title"]!);

        await Ask(_admin, height: 480);
        await Until(_admin, "ready,ready");
        _clock.Advance(PhoneVideos.Kept + TimeSpan.FromMinutes(1));
        await Db(async db => { await _app.Services.GetRequiredService<PhoneVideos>().Tidy(db, default); return 0; });
        Assert.Empty(Files);
        Assert.Equal(0, await Db(db => db.PhoneVideos.CountAsync()));
    }

    [Fact]
    public async Task Accounts_share_a_file_but_not_a_list_and_limits_hold()
    {
        _ffmpeg.Go.SetResult();
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.OK), ((await Ask(_kid)).Status, (await Ask(_kid, movie: false)).Status)); // USERS-36
        await Until(_kid, "ready");
        Assert.Empty(await List(_admin));
        var link = (string)(await List(_kid))[0]!["file"]!;
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.GetAsync(link)).StatusCode); // not theirs

        var second = (await Ask(_admin, movie: false)).Body!;
        Assert.Equal(("ready", "Bluey S01E02 · Hospital"), ((string)second["state"]!, (string)second["title"]!));
        Assert.Single(_ffmpeg.Made);
        await _kid.DeleteAsync($"/api/phone-videos/{second["id"]}"); // not theirs either
        Assert.Single(await List(_admin));
        await _kid.DeleteAsync($"/api/phone-videos/{(await List(_kid))[0]!["id"]}");
        Assert.Equal((0, 1), ((await List(_kid)).Count, Files.Length)); // the other account still has it
        await _admin.DeleteAsync($"/api/phone-videos/{second["id"]}");
        Assert.Empty(Files);

        await Db(db => db.Users.Where(u => u.Username == "kid").ExecuteUpdateAsync(u => u.SetProperty(x => x.DailyMinutes, 60)));
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), ((await Ask(_kid, movie: false)).Status, (await _kid.GetAsync(link)).StatusCode)); // USERS-38
    }

    [Fact]
    public async Task A_device_gets_the_subtitles_too_and_tells_later_how_far_it_was_watched()
    {
        _ffmpeg.Go.SetResult();
        await Ask(_kid, movie: false);
        await Until(_kid, "ready");
        var video = (await List(_kid))[0]!;
        Assert.Equal((_sonarr, 1), ((Guid)video["instance_id"]!, (int)video["item_id"]!));
        var subtitles = (await _kid.GetFromJsonAsync<JsonArray>($"{video["file"]}/subtitles"))!;
        Assert.Equal(["Arabic WEBVTT 0:2", "English WEBVTT 0:3"], subtitles.Select(s => $"{s!["label"]} {s["text"]}"));
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.GetAsync($"{video["file"]}/subtitles")).StatusCode);

        // MEDIA-75: only what is later than what the server has counts
        var now = _clock.GetUtcNow();
        async Task<HttpStatusCode> Tell(double place, DateTimeOffset? at) => (await _kid.PutAsJsonAsync($"/api/instances/{_sonarr}/watch/1/progress", new { position = place, duration = 6000, at })).StatusCode;
        async Task<(double, DateTimeOffset)> Place() { var p = (await _kid.GetFromJsonAsync<JsonArray>($"/api/instances/{_sonarr}/watch"))![0]!; return ((double)p["position"]!, DateTimeOffset.Parse((string)p["updated_at"]!, System.Globalization.CultureInfo.InvariantCulture)); }
        Assert.Equal(HttpStatusCode.NoContent, await Tell(100, now.AddHours(-3)));
        Assert.Equal((100, now.AddHours(-3)), await Place());
        await Tell(50, now.AddHours(-4));
        Assert.Equal(100, (await Place()).Item1);
        await Tell(200, now.AddHours(2)); // the device's clock is ahead
        Assert.Equal((200, now), await Place());
        Assert.Equal(HttpStatusCode.BadRequest, await Tell(300, now.AddYears(-2)));
    }

    [Fact]
    public async Task One_that_nobody_wants_any_more_stops_and_the_next_begins()
    {
        await Ask(_admin);
        await Ask(_admin, movie: false);
        await Until(_admin, "making,waiting");
        await _admin.DeleteAsync($"/api/phone-videos/{(await List(_admin))[0]!["id"]}");
        await Until(_admin, "making");
        _ffmpeg.Go.SetResult();
        await Until(_admin, "ready");
        Assert.Contains("bluey", Assert.Single(_ffmpeg.Made));
    }

    [Fact]
    public async Task A_subtitle_ffmpeg_does_not_take_is_left_out_and_a_video_it_does_not_take_can_be_tried_again()
    {
        _ffmpeg.Go.SetResult();
        _ffmpeg.Fails = args => args.Contains("mov_text") ? "bad subtitle" : null;
        await Ask(_admin);
        await Until(_admin, "ready");
        Assert.DoesNotContain("mov_text", Assert.Single(_ffmpeg.Made));

        _ffmpeg.Fails = _ => "/secret/folder is broken";
        await Ask(_admin, movie: false);
        await Until(_admin, "ready,failed");
        Assert.Equal("The server couldn't convert this video.", (string)(await List(_admin))[1]!["error"]!);
        _ffmpeg.Fails = _ => null;
        Assert.Equal(71, (int)(await List(_admin))[1]!["file_id"]!); // MEDIA-80: what Try again asks for
        await Ask(_admin, movie: false);
        await Until(_admin, "ready,ready");
        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.Conflict), ((await Ask(_admin, height: 1080)).Status, (await Ask(_admin, file: 12)).Status));
    }

    [Fact]
    public void A_picture_that_is_small_enough_already_stays_as_it_is()
    {
        var size = PhoneVideos.Sizes[0];
        const long small = 1_500_000_000; // 2 Mbit/s
        Assert.True(PhoneVideos.KeepsPicture(Film(720, "h264"), small, size));
        Assert.Equal(small, PhoneVideos.Estimate(Film(720, "h264"), small, size));
        Assert.False(PhoneVideos.KeepsPicture(Film(720, "hevc"), small, size));
        Assert.False(PhoneVideos.KeepsPicture(Film(1080, "h264"), small, size));
        Assert.False(PhoneVideos.KeepsPicture(Film(720, "h264"), 5 * small, size));
        Assert.Contains("-c:v copy", string.Join(' ', PhoneVideos.Arguments("/a.mkv", Film(720, "h264"), "/b.mp4", size, null, [], 2)));
    }

    [Fact]
    public void Only_the_subtitles_of_an_mp4_are_switched_off()
    {
        static byte[] Box(string type, params byte[][] parts)
        {
            var body = parts.SelectMany(p => p).ToArray();
            var length = BitConverter.GetBytes(body.Length + 8);
            Array.Reverse(length);
            return [.. length, .. Encoding.ASCII.GetBytes(type), .. body];
        }
        static byte[] Track(string kind) => Box("trak", Box("tkhd", [0, 0, 0, 3, 9, 9]), Box("mdia", Box("mdhd", [1]), Box("hdlr", [0, 0, 0, 0, 0, 0, 0, 0], Encoding.ASCII.GetBytes(kind))));
        byte[] File(byte subtitles) => [.. Box("ftyp", [1, 2]), .. Box("moov", Box("mvhd", [3]), Track("vide"), Swap(Track("sbtl"), subtitles)), .. Box("mdat", Encoding.ASCII.GetBytes("trak sbtl"))];
        static byte[] Swap(byte[] track, byte flags) { track[8 + 8 + 3] = flags; return track; }
        using var file = new MemoryStream();
        file.Write(File(3));
        PhoneVideos.SubtitlesOff(file);
        Assert.Equal(File(2), file.ToArray());
        PhoneVideos.SubtitlesOff(new MemoryStream("not an mp4 at all"u8.ToArray()));
    }
}
