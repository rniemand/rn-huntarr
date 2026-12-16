using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RnHuntarr.Data;
using RnHuntarr.Transcode;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>VENC-01..08: encoding Sonarr and Radarr files to the video folder, the encoded badge, downloads, deleting, holding and reordering.</summary>
public sealed class VideoEncodingTests : IAsyncDisposable
{
    private const string Key = "0123456789abcdef0123456789abcdef";

    /// <summary>Stands in for HandBrakeCLI: writes "video:{preset}" to the output; a file whose content is "slow" encodes until cancelled.</summary>
    private sealed class FakeHandBrake() : HandBrake(new ConfigurationBuilder().Build())
    {
        public override Task<string?> Version(CancellationToken ct) => Task.FromResult<string?>("HandBrake test");
        public override Task<IReadOnlyList<HandBrakePreset>> Presets(CancellationToken ct) => Task.FromResult<IReadOnlyList<HandBrakePreset>>(
            [new("General", "Fast 1080p30", "H.264, AAC, MP4."), new("Matroska", "H.265 MKV 1080p30", "H.265, MKV.")]);
        public override async Task Encode(IReadOnlyList<string> args, Action<double>? progress, CancellationToken ct)
        {
            progress?.Invoke(0.5);
            if (File.ReadAllText(args[1]) == "slow") await Task.Delay(Timeout.Infinite, ct);
            File.WriteAllText(args[3], $"video:{args[5]}");
        }
    }

    private readonly string _media = Directory.CreateTempSubdirectory("rnh-media-").FullName;
    private readonly string _video = Directory.CreateTempSubdirectory("rnh-video-").FullName;
    private readonly TestApp _app;
    private readonly HttpClient _http;

    public VideoEncodingTests()
    {
        Directory.CreateDirectory(Path.Combine(_video, "tv", "Old"));
        File.WriteAllText(Path.Combine(_video, "tv", "Old", ".x.rnh-encoding.mp4"), "cut off"); // left by a stopped encode
        _app = new(s => s.Replace(ServiceDescriptor.Singleton<HandBrake>(new FakeHandBrake())), settings: new() { ["VIDEO_DIR"] = _video });
        _http = _app.Api();
        object[] files =
        [
            EpisodeFile(11, 1, "Season 1/Show - S01E01.mkv", "original"),
            EpisodeFile(12, 1, "Season 1/Show - S01E02.mkv", "original"),
            EpisodeFile(21, 2, "Season 2/Show - S02E01.mkv", "slow"),
        ];
        var movie = new { id = 31, movieId = 5, path = Write("movies/Film (2020)/Film (2020).mkv", "original"), relativePath = "Film (2020).mkv" };
        _app.Arr.Respond = (path, _) => Task.FromResult(path switch
        {
            "episodefile?seriesId=7" => Json(JsonSerializer.Serialize(files)),
            "episode?seriesId=7" => Json("""
                [{"id": 101, "seasonNumber": 1, "episodeNumber": 1, "hasFile": true, "monitored": true, "episodeFileId": 11},
                 {"id": 201, "seasonNumber": 2, "episodeNumber": 1, "hasFile": true, "monitored": true, "episodeFileId": 21}]
                """),
            _ when path.StartsWith("episodefile/", StringComparison.Ordinal) =>
                Json(JsonSerializer.Serialize(files.Single(f => JsonSerializer.SerializeToNode(f)!["id"]!.GetValue<int>() == int.Parse(path[12..])))),
            "moviefile/31" => Json(JsonSerializer.Serialize(movie)),
            "movie" => Json(JsonSerializer.Serialize(new[] { new { id = 5, title = "Film", year = 2020, hasFile = true, movieFile = movie } })),
            _ => Status(HttpStatusCode.NotFound),
        });
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        Directory.Delete(_media, recursive: true);
        if (Directory.Exists(_video)) Directory.Delete(_video, recursive: true);
    }

    private object EpisodeFile(int id, int season, string relative, string content) =>
        new { id, seriesId = 7, seasonNumber = season, size = 100, path = Write($"tv/Show/{relative}", content), relativePath = relative };

    private string Write(string relative, string content)
    {
        var path = Path.Combine(_media, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>VENC-04: a media file's copy: its whole path mirrored below the app's folder, in the given container.</summary>
    private string Encoded(string folder, string media, string container)
    {
        var full = Path.Combine(_media, media);
        return Path.ChangeExtension(Path.Combine(_video, folder, Path.GetRelativePath(Path.GetPathRoot(full)!, full)), container);
    }

    private string Tv(string relative, string container = "mp4") => Encoded("tv", $"tv/Show/{relative}", container);

    private async Task<string> Instance(string app, object settings)
    {
        using var put = await _http.PutAsync("/api/settings/general", JsonContent.Create(settings));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        using var res = await _http.PostAsync($"/api/apps/{app}/instances", JsonContent.Create(new { api_url = $"http://{app}:8989", api_key = Key }));
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }

    private async Task<JsonNode> Post(string url, HttpStatusCode expected = HttpStatusCode.OK, object? body = null)
    {
        using var res = await _http.PostAsync(url, body is null ? null : JsonContent.Create(body));
        Assert.Equal(expected, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync() is { Length: > 0 } text ? text : "{}")!;
    }

    private async Task<JsonNode> Queue() => JsonNode.Parse(await _http.GetStringAsync("/api/encoding/queue"))!;

    private async Task<JsonNode> Until(Func<JsonNode, bool> done)
    {
        for (var i = 0; i < 100; i++)
        {
            var q = await Queue();
            if (done(q)) return q;
            await Task.Delay(100);
        }
        throw new TimeoutException("The encoder didn't get there.");
    }

    private static string[] Files(JsonNode q, string list) =>
        q[list]!.AsArray().Select(j => Path.GetFileName(j!["source_path"]!.GetValue<string>())).ToArray();

    [Fact]
    public async Task Encodes_a_season_to_the_video_folder_keeping_its_place_and_offers_both_files()
    {
        var id = await Instance("sonarr", new { video_encoding_sonarr = true, video_preset_sonarr = "Fast 1080p30" });

        Assert.Equal(2, (await Post($"/api/instances/{id}/series/7/seasons/1/encode"))["queued"]!.GetValue<int>());
        var q = await Until(q => q["queued"]!.GetValue<int>() + q["running"]!.GetValue<int>() == 0);

        Assert.Equal("video:Fast 1080p30", File.ReadAllText(Tv("Season 1/Show - S01E01.mkv")));
        Assert.Equal("original", File.ReadAllText(Path.Combine(_media, "tv/Show/Season 1/Show - S01E01.mkv"))); // only read
        Assert.DoesNotContain(Directory.GetFiles(_video, "*", SearchOption.AllDirectories), f => f.Contains("rnh-encoding"));
        Assert.True(Directory.Exists(Path.Combine(_video, "movies"))); // VENC-04: made at start
        Assert.False(File.Exists(Path.Combine(_video, "tv", "Old", ".x.rnh-encoding.mp4"))); // old temp files cleared at start
        var job = q["recent"]![0]!;
        Assert.Equal("sonarr", job["app"]!.GetValue<string>());
        Assert.StartsWith("HandBrakeCLI -i ", job["command"]!.GetValue<string>());
        Assert.EndsWith(" --preset 'Fast 1080p30' -f av_mp4 --all-audio --all-subtitles --subtitle-burned=none", job["command"]!.GetValue<string>()); // VENC-09
        Assert.Equal(0, (await Post($"/api/instances/{id}/series/7/seasons/1/encode"))["queued"]!.GetValue<int>()); // already encoded

        // VENC-05: the episode list marks it; both files download.
        var episodes = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/series/7/episodes"))!.AsArray();
        Assert.True(episodes[0]!["encoded"]!.GetValue<bool>());
        Assert.False(episodes[1]!["encoded"]!.GetValue<bool>());
        Assert.Equal("video:Fast 1080p30", await _http.GetStringAsync($"/api/instances/{id}/videofiles/11/download?encoded=true"));
        Assert.Equal("original", await _http.GetStringAsync($"/api/instances/{id}/videofiles/11/download"));
        using (var none = await _http.GetAsync($"/api/instances/{id}/videofiles/21/download?encoded=true"))
            Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);

        // VENC-06: delete the encoded copy, never the original.
        using (var del = await _http.DeleteAsync($"/api/instances/{id}/videofiles/11/encoded"))
            Assert.Equal(HttpStatusCode.NoContent, del.StatusCode);
        Assert.False(File.Exists(Tv("Season 1/Show - S01E01.mkv")));
        Assert.True(File.Exists(Path.Combine(_media, "tv/Show/Season 1/Show - S01E01.mkv")));
        Assert.Equal(1, (await Post($"/api/instances/{id}/videofiles/11/encode"))["queued"]!.GetValue<int>());
    }

    [Fact]
    public async Task Encodes_a_radarr_movie_with_its_own_preset_and_marks_it_in_the_library()
    {
        var id = await Instance("radarr", new { video_encoding_radarr = true, video_preset_radarr = "H.265 MKV 1080p30" });

        Assert.Equal(1, (await Post($"/api/instances/{id}/videofiles/31/encode"))["queued"]!.GetValue<int>());
        await Until(q => q["queued"]!.GetValue<int>() + q["running"]!.GetValue<int>() == 0);

        Assert.Equal("video:H.265 MKV 1080p30", File.ReadAllText(Encoded("movies", "movies/Film (2020)/Film (2020).mkv", "mkv")));
        var movies = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/movies"))!.AsArray();
        Assert.True(movies[0]!["encoded"]!.GetValue<bool>());
        Assert.Equal(31, movies[0]!["movie_file_id"]!.GetValue<int>());
    }

    [Fact]
    public async Task Refuses_while_off_or_with_a_preset_HandBrake_lacks()
    {
        var id = await Instance("sonarr", new { });
        Assert.Contains("Sonarr encoding", (await Post($"/api/instances/{id}/videofiles/11/encode", HttpStatusCode.Conflict))["error"]!.GetValue<string>());

        using var put = await _http.PutAsync("/api/settings/general", JsonContent.Create(new { video_encoding_sonarr = true, video_preset_sonarr = "Nope" }));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Contains("no preset called Nope", (await Post($"/api/instances/{id}/videofiles/11/encode", HttpStatusCode.Conflict))["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task Refuses_without_a_video_folder_and_never_makes_a_second_copy_in_another_container()
    {
        var id = await Instance("sonarr", new { video_encoding_sonarr = true, video_preset_sonarr = "Fast 1080p30" });
        await Post("/api/encoding/pause", HttpStatusCode.NoContent);
        Assert.Equal(1, (await Post($"/api/instances/{id}/videofiles/11/encode"))["queued"]!.GetValue<int>());
        Directory.CreateDirectory(Path.GetDirectoryName(Tv("Season 1/Show - S01E01.mkv", "mkv"))!);
        File.WriteAllText(Tv("Season 1/Show - S01E01.mkv", "mkv"), "earlier"); // encoded with an MKV preset meanwhile
        await Post("/api/encoding/resume", HttpStatusCode.NoContent);

        var job = (await Until(q => q["queued"]!.GetValue<int>() + q["running"]!.GetValue<int>() == 0))["recent"]![0]!;
        Assert.Equal("failed", job["status"]!.GetValue<string>());
        Assert.Contains("already encoded", job["message"]!.GetValue<string>());
        Assert.False(File.Exists(Tv("Season 1/Show - S01E01.mkv")));
        Assert.Equal("earlier", File.ReadAllText(Tv("Season 1/Show - S01E01.mkv", "mkv")));

        Directory.Delete(_video, recursive: true); // VENC-04: no folder mounted
        Assert.Contains("isn't mounted", (await Post($"/api/instances/{id}/videofiles/12/encode", HttpStatusCode.Conflict))["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task Waiting_files_can_be_held_and_reordered_and_the_running_one_held()
    {
        var id = await Instance("sonarr", new { video_encoding_sonarr = true, video_preset_sonarr = "Fast 1080p30" });
        await Post("/api/encoding/pause", HttpStatusCode.NoContent);
        await Post($"/api/instances/{id}/series/7/seasons/1/encode");
        await Post($"/api/instances/{id}/series/7/seasons/2/encode");
        long Id(JsonNode q, string file) => q["active"]!.AsArray().Single(j => j!["source_path"]!.GetValue<string>().EndsWith(file))!["id"]!.GetValue<long>();

        // VENC-08: the season 2 episode to the top, then E01 to the bottom.
        var q = await Queue();
        await Post($"/api/encoding/jobs/{Id(q, "S02E01.mkv")}/move", HttpStatusCode.NoContent, new { index = 0 });
        await Post($"/api/encoding/jobs/{Id(q, "S01E01.mkv")}/move", HttpStatusCode.NoContent, new { index = 2 });
        Assert.Equal(["Show - S02E01.mkv", "Show - S01E02.mkv", "Show - S01E01.mkv"], Files(await Queue(), "active"));

        // VENC-07: a held file stays put while the rest encode.
        await Post($"/api/encoding/jobs/{Id(q, "S01E02.mkv")}/hold", HttpStatusCode.NoContent);
        Assert.Equal(1, (await Queue())["held"]!.GetValue<int>());
        await Post("/api/encoding/resume", HttpStatusCode.NoContent);
        q = await Until(q => q["running"]!.GetValue<int>() == 1); // S02E01 ("slow") encodes until stopped
        Assert.Equal("Show - S02E01.mkv", Files(q, "active")[0]);
        Assert.Equal(0.5, q["progress"]!.GetValue<double>());

        // Holding the running file stops it and puts it back, held; the encoder goes on to S01E01.
        await Post($"/api/encoding/jobs/{Id(q, "S02E01.mkv")}/hold", HttpStatusCode.NoContent);
        q = await Until(q => q["queued"]!.GetValue<int>() + q["running"]!.GetValue<int>() == 0);
        Assert.Equal(2, q["held"]!.GetValue<int>());
        Assert.Equal(["Show - S01E01.mkv"], Files(q, "recent"));
        Assert.False(File.Exists(Tv("Season 2/Show - S02E01.mkv")));
        Assert.DoesNotContain(Directory.GetFiles(_video, "*", SearchOption.AllDirectories), f => f.Contains("rnh-encoding"));
        var episodes = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/series/7/episodes"))!.AsArray();
        Assert.Equal("held", episodes[1]!["encoding"]!.GetValue<string>());

        await Post($"/api/encoding/jobs/{Id(q, "S01E02.mkv")}/release", HttpStatusCode.NoContent);
        await Until(q => q["queued"]!.GetValue<int>() + q["running"]!.GetValue<int>() == 0);
        Assert.True(File.Exists(Tv("Season 1/Show - S01E02.mkv")));
        Assert.Equal(1, (await Post("/api/encoding/cancel"))["cancelled"]!.GetValue<int>()); // the held one
    }

    [Fact]
    public void Reads_HandBrake_presets_and_progress()
    {
        var presets = HandBrake.ParsePresets("""
            [12:00:00] hb_init: starting libhb thread
            General/
                Fast 1080p30
                    H.264 video (up to 1080p30) and AAC stereo audio,
                    in an MP4 container.
            Matroska/
                H.265 MKV 1080p30
                    H.265 video, in an MKV container.
            """);
        Assert.Equal([("General", "Fast 1080p30", "mp4"), ("Matroska", "H.265 MKV 1080p30", "mkv")],
            presets.Select(p => (p.Category, p.Name, p.Container)));
        Assert.Equal("H.264 video (up to 1080p30) and AAC stereo audio, in an MP4 container.", presets[0].Description);

        Assert.Equal(0.75, HandBrake.Progress("Encoding: task 2 of 2, 50.00 % (120.0 fps, avg 110.0 fps, ETA 00h01m00s)"));
        Assert.Null(HandBrake.Progress("Muxing: this may take awhile..."));

        // --json progress: only the Working block counts, per pass.
        var json = new HandBrake.JsonProgress();
        string[] lines = ["Progress: {", "    \"Scanning\": {", "        \"Progress\": 0.9,", "    },", "    \"State\": \"WORKING\",",
            "    \"Working\": {", "        \"Pass\": 2,", "        \"PassCount\": 2,", "        \"Progress\": 0.5,", "    }", "}"];
        Assert.Equal([0.75], lines.Select(json.Read).OfType<double>());

        Assert.Equal("Invalid preset Nope", HandBrake.ErrorFrom("[12:00:00] hb_init: starting libhb thread\n[12:00:01] Invalid preset Nope\nHandBrake has exited.\n"));
        Assert.Equal("HandBrake has exited.", HandBrake.ErrorFrom("[12:00:00] hb_init: starting libhb thread\nHandBrake has exited.\n"));
    }

    [Fact]
    public void An_encoded_copy_mirrors_the_whole_path_and_never_leaves_the_video_folder()
    {
        var paths = new EncodePaths("/backup", Path.GetFullPath("/video"));
        Assert.Equal(Path.GetFullPath("/video/tv/tv/Show/Season 1/Show - S01E01"), paths.VideoBase(ArrApp.Sonarr, Path.GetFullPath("/tv/Show/Season 1/Show - S01E01.mkv")));
        Assert.Equal(Path.GetFullPath("/video/tv/anime/Show/x"), paths.VideoBase(ArrApp.Sonarr, Path.GetFullPath("/anime/Show/x.mkv"))); // another root: another copy
        Assert.Equal(Path.GetFullPath("/video/movies/movies/Film/Film"), paths.VideoBase(ArrApp.Radarr, Path.GetFullPath("/movies/Film/Film.mkv")));
        Assert.Equal(Path.GetFullPath("/video/tv/etc/passwd"), paths.VideoBase(ArrApp.Sonarr, "/tv/x/../../../etc/passwd")); // normalised, still inside
    }
}
