using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RnHuntarr.Data;
using RnHuntarr.Transcode;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>VENC-01..08: encoding Sonarr and Radarr files to the video folder, the encoded badge, downloads, deleting, holding and reordering.</summary>
public sealed class VideoEncodingTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";

    /// <summary>Stands in for HandBrakeCLI: writes "video:{preset}" to the output; a file whose content is "slow" encodes until cancelled.</summary>
    private sealed class FakeHandBrake() : HandBrake(new ConfigurationBuilder().Build())
    {
        public override Task<string?> Version(CancellationToken ct) => Task.FromResult<string?>("HandBrake test");
        public override Task<IReadOnlyList<HandBrakePreset>> Presets(CancellationToken ct) => Task.FromResult<IReadOnlyList<HandBrakePreset>>(
            [new("General", "Fast 1080p30", "H.264, AAC, MP4."), new("Matroska", "H.265 MKV 1080p30", "H.265, MKV."),
             new("Hardware", "H.265 NVENC 1080p", "NVENC, MP4.")]);
        public override Task<IReadOnlySet<string>> HardwareEncoders(CancellationToken ct) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(Gpu ? ["nvenc"] : []));
        public bool Gpu { get; set; } // none unless a test says so
        public override Task<bool> DecodesOnGpu(string preset, CancellationToken ct) => Task.FromResult(Gpu && preset.Contains("NVENC"));
        public List<IReadOnlyList<string>> Runs { get; } = [];
        public override async Task Encode(IReadOnlyList<string> args, Action<double>? progress, CancellationToken ct)
        {
            lock (Runs) Runs.Add(args);
            if (args.Contains("nvdec") && File.ReadAllText(args[1]).StartsWith("gpu-fails")) throw new EncodeException("HandBrake failed: decoder");
            if (File.ReadAllText(args[1]) == "grows") // writes more than its original, and would go on
            {
                progress?.Invoke(0.1);
                File.WriteAllText(args[3], "bigger than its original");
                progress?.Invoke(0.42);
                await Task.Delay(Timeout.Infinite, ct);
            }
            progress?.Invoke(0.5);
            if (File.ReadAllText(args[1]) == "slow") await Task.Delay(Timeout.Infinite, ct);
            File.WriteAllText(args[3], $"video:{args[5]}");
        }
    }

    /// <summary>For the audio lane (VENC-10): every file is FLAC; encoding writes "encoded".</summary>
    private sealed class FakeFfmpeg() : Ffmpeg(new ConfigurationBuilder().Build())
    {
        public override Task<string> Codec(string path, CancellationToken ct) => Task.FromResult("flac");
        public override Task<MediaDetails> Details(string path, CancellationToken ct) => File.ReadAllText(path) == "tiny" ? throw new EncodeException("ffprobe can't read the file: no")
            : Task.FromResult(new MediaDetails(Path.GetExtension(path), 60, 1000, []));
        public override Task<TimeSpan?> Duration(string path, CancellationToken ct) => Task.FromResult<TimeSpan?>(null);
        public override Task Encode(IReadOnlyList<string> args, Action<TimeSpan>? progress, CancellationToken ct)
        {
            File.WriteAllText(args[^1], "encoded");
            return Task.CompletedTask;
        }
    }

    /// <summary>VENC-21: as much memory as a test says; null: unknown.</summary>
    private sealed class FakeMemory() : EncodeMemory(TimeProvider.System)
    {
        public long? Bytes { get; set; }
        protected override long? Free() => Bytes;
        public long Used { get; set; } = 1L << 30;
        protected override long Own() => Used;
        public int? ThreadsLeft { get; set; }
        protected override int? FreeThreads() => ThreadsLeft;
        protected override int Cores => 16;
    }

    // Bigger than any encode the fake writes, so VENC-11 keeps the copies.
    private const string Original = "original-original-original-original-original-original-original-original";

    private readonly string _media = Directory.CreateTempSubdirectory("rnh-media-").FullName;
    private readonly string _video = Directory.CreateTempSubdirectory("rnh-video-").FullName;
    private readonly FakeHandBrake _handBrake = new();
    private readonly FakeMemory _memory = new();
    private readonly TestApp _app;
    private readonly HttpClient _http;

    public VideoEncodingTests()
    {
        Directory.CreateDirectory(Path.Combine(_video, "tv", "Old"));
        File.WriteAllText(Path.Combine(_video, "tv", "Old", ".x.rnh-encoding.mp4"), "cut off"); // left by a stopped encode
        _app = new(s =>
        {
            s.Replace(ServiceDescriptor.Singleton<HandBrake>(_handBrake));
            s.Replace(ServiceDescriptor.Singleton<EncodeMemory>(_memory));
            s.Replace(ServiceDescriptor.Singleton<Ffmpeg>(new FakeFfmpeg()));
        }, settings: new() { ["VIDEO_DIR"] = _video });
        _http = _app.Api();
        object[] files =
        [
            EpisodeFile(11, 1, "Season 1/Show - S01E01.mkv", Original),
            EpisodeFile(12, 1, "Season 1/Show - S01E02.mkv", Original),
            EpisodeFile(21, 2, "Season 2/Show - S02E01.mkv", "slow"),
            EpisodeFile(31, 3, "Season 3/Show - S03E01.mkv", "tiny"), // encodes bigger than itself
        ];
        var movie = new { id = 31, movieId = 5, path = Write("movies/Film (2020)/Film (2020).mkv", Original) };
        var track = Write("music/Artist/Album/01 One.flac", "flac");
        _app.Arr.Respond = (path, _) => Task.FromResult(path switch
        {
            // a folder with a dot, and a show with no copies (its episodes are never asked for: 404 here)
            "series" => Json(JsonSerializer.Serialize(new[] { new { id = 7, title = "Mr. Show", path = Path.Combine(_media, "tv/Mr. Show") },
                new { id = 8, title = "Other", path = Path.Combine(_media, "tv/Mr. Show 2") } })),
            "series/7" => Json("""{"id": 7, "title": "Mr. Show"}"""),
            "episodefile?seriesId=7" => Json(JsonSerializer.Serialize(files)),
            "episode?seriesId=7" => Json("""
                [{"id": 101, "seasonNumber": 1, "episodeNumber": 1, "hasFile": true, "monitored": true, "episodeFileId": 11},
                 {"id": 201, "seasonNumber": 2, "episodeNumber": 1, "hasFile": true, "monitored": true, "episodeFileId": 21}]
                """),
            _ when path.StartsWith("episodefile/", StringComparison.Ordinal) =>
                Json(JsonSerializer.Serialize(files.Single(f => JsonSerializer.SerializeToNode(f)!["id"]!.GetValue<int>() == int.Parse(path[12..])))),
            "moviefile/31" => Json(JsonSerializer.Serialize(movie)),
            "movie/5" => Json(JsonSerializer.Serialize(new { id = 5, title = "Film", year = 2020, hasFile = true, movieFile = movie })),
            "episode/101" => Json("""{"id": 101, "seasonNumber": 1, "episodeNumber": 1, "hasFile": true, "monitored": true, "episodeFileId": 11}"""),
            _ when path.StartsWith("history/since?", StringComparison.Ordinal) =>
                Json("""[{"eventType": "downloadFolderImported", "episodeId": 101, "movieId": 5}]"""),
            "trackfile?albumId=20" => Json(JsonSerializer.Serialize(new[] { new { id = 1, path = track, albumId = 20, artistId = 2 } })),
            "command" => Json("""{"id": 1}"""),
            "movie" => Json(JsonSerializer.Serialize(new[] { new { id = 5, title = "Film", year = 2020, hasFile = true, movieFile = movie } })),
            _ => Status(HttpStatusCode.NotFound),
        });
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        Directory.Delete(_media, recursive: true);
        if (Directory.Exists(_video)) Directory.Delete(_video, recursive: true);
    }

    private object EpisodeFile(int id, int season, string relative, string content) =>
        new { id, seriesId = 7, seasonNumber = season, size = 100, path = Write($"tv/Mr. Show/{relative}", content) };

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

    private string Tv(string relative, string container = "mp4") => Encoded("tv", $"tv/Mr. Show/{relative}", container);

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
    public async Task Encodes_a_whole_show_every_season()
    {
        var id = await Instance("sonarr", new { video_encoding_sonarr = true, video_preset_sonarr = "Fast 1080p30" });

        Assert.Equal(4, (await Post($"/api/instances/{id}/series/7/encode"))["queued"]!.GetValue<int>());
        Assert.Equal(0, (await Post($"/api/instances/{id}/series/7/encode"))["queued"]!.GetValue<int>()); // queued already
    }

    [Fact]
    public async Task Encodes_a_season_to_the_video_folder_keeping_its_place_and_offers_both_files()
    {
        var id = await Instance("sonarr", new { video_encoding_sonarr = true, video_preset_sonarr = "Fast 1080p30" });

        Assert.Equal(2, (await Post($"/api/instances/{id}/series/7/seasons/1/encode"))["queued"]!.GetValue<int>());
        var q = await Until(q => q["queued"]!.GetValue<int>() + q["running"]!.GetValue<int>() == 0);

        Assert.Equal("video:Fast 1080p30", File.ReadAllText(Tv("Season 1/Show - S01E01.mkv")));
        Assert.Equal(Original, File.ReadAllText(Path.Combine(_media, "tv/Mr. Show/Season 1/Show - S01E01.mkv"))); // only read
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
        Assert.Equal(Original, await _http.GetStringAsync($"/api/instances/{id}/videofiles/11/download"));
        using (var none = await _http.GetAsync($"/api/instances/{id}/videofiles/21/download?encoded=true"))
            Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);

        // LIB-79: media info of either file, with the subtitle files beside it.
        Write("tv/Mr. Show/Season 1/Show - S01E01.en.srt", "");
        async Task<JsonNode> Info(string file) => JsonNode.Parse(await (await _http.GetAsync($"/api/instances/{id}/videofiles/{file}")).Content.ReadAsStringAsync())!;
        var info = await Info("11/info");
        Assert.Equal(("Show - S01E01.mkv", Original.Length, ".mkv"), ((string)info["name"]!, (int)info["size"]!, (string)info["details"]!["container"]!));
        Assert.Equal(("Show - S01E01.en.srt", "en"), ((string)info["subtitle_files"]![0]!["name"]!, (string)info["subtitle_files"]![0]!["language"]!));
        Assert.Equal("Show - S01E01.mp4", (string)(await Info("11/info?encoded=true"))["name"]!);
        Assert.Equal("This file has no encoded copy.", (string)(await Info("21/info?encoded=true"))["error"]!);
        Assert.Equal("ffprobe can't read the file: no", (string)(await Info("31/info"))["error"]!);

        // LIB-56: the Encoded tab's tree has the show, season and episode with a copy, and nothing else.
        async Task<string> Tree() => await _http.GetStringAsync($"/api/instances/{id}/encoded-episodes");
        Assert.Equal("""[{"id":7,"title":"Mr. Show","seasons":[{"season_number":1,"episodes":[{"id":101,"episode_number":1,"title":null,"episode_file_id":11,"name":"Show - S01E01.mp4","size":18}]}]}]""", await Tree());

        // CACHE-14: the second ask reads the episodes only of shows whose files changed; Reload reads them all.
        int EpisodeReads() => _app.Arr.Requests.Count(r => r.Url.EndsWith("/episode?seriesId=7"));
        async Task<string> Again(string query)
        {
            using var res = await _http.GetAsync($"/api/instances/{id}/encoded-episodes?refresh=true{query}");
            Assert.Equal("live", res.Headers.GetValues("X-Cache").Single());
            return await res.Content.ReadAsStringAsync();
        }
        var tree = await Again("");
        var reads = EpisodeReads();
        Assert.Equal(tree, await Again("&changed=true"));
        Assert.Equal(reads, EpisodeReads());
        var before = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path == "series" ? Task.FromResult(Json(JsonSerializer.Serialize(new[] { new { id = 7, title = "Mr. Show",
            path = Path.Combine(_media, "tv/Mr. Show"), statistics = new { episodeFileCount = 9, sizeOnDisk = 5 } } }))) : before(path, ct);
        Assert.Equal(tree, await Again("&changed=true"));
        Assert.Equal(reads + 1, EpisodeReads());
        Assert.Equal(tree, await Again("&changed=true"));
        Assert.Equal(reads + 1, EpisodeReads());
        _app.Arr.Respond = before;

        // VENC-06: delete the encoded copy, never the original.
        using (var del = await _http.DeleteAsync($"/api/instances/{id}/videofiles/11/encoded"))
            Assert.Equal(HttpStatusCode.NoContent, del.StatusCode);
        Assert.Equal("[]", await Tree());
        Assert.False(File.Exists(Tv("Season 1/Show - S01E01.mkv")));
        Assert.True(File.Exists(Path.Combine(_media, "tv/Mr. Show/Season 1/Show - S01E01.mkv")));
        Assert.Equal(1, (await Post($"/api/instances/{id}/videofiles/11/encode"))["queued"]!.GetValue<int>());
    }

    [Fact]
    public async Task Encodes_a_radarr_movie_with_its_own_preset_and_marks_it_in_the_library()
    {
        var id = await Instance("radarr", new { video_encoding_radarr = true, video_preset_radarr = "H.265 MKV 1080p30" });

        (await _http.PostAsync("/api/encoding/pause", null)).Dispose();
        Assert.Equal(1, (await Post($"/api/instances/{id}/videofiles/31/encode"))["queued"]!.GetValue<int>());
        var waiting = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/movies"))!.AsArray(); // LIB-59
        Assert.Equal("queued", waiting[0]!["encoding"]!.GetValue<string>());
        (await _http.PostAsync("/api/encoding/resume", null)).Dispose();
        await Until(q => q["queued"]!.GetValue<int>() + q["running"]!.GetValue<int>() == 0);

        Assert.Equal("video:H.265 MKV 1080p30", File.ReadAllText(Encoded("movies", "movies/Film (2020)/Film (2020).mkv", "mkv")));
        var movies = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/movies"))!.AsArray();
        Assert.True(movies[0]!["encoded"]!.GetValue<bool>());
        Assert.Equal(31, movies[0]!["movie_file_id"]!.GetValue<int>());
    }

    /// <summary>VENC-18: versions sit beside the plain copy; each is queued, listed, downloaded, deleted and found left over on its own.</summary>
    [Fact]
    public async Task A_movie_can_have_several_encoded_versions()
    {
        var id = await Instance("radarr", new { video_encoding_radarr = true, video_preset_radarr = "Fast 1080p30" });
        var file = $"/api/instances/{id}/videofiles/31";
        async Task<int> Encode(string? preset) => (await Post($"{file}/encode{(preset is null ? "" : $"?preset={Uri.EscapeDataString(preset)}")}"))["queued"]!.GetValue<int>();
        async Task<JsonNode> Movie() => JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/movies/5"))!;
        static string[] Versions(JsonNode m) => [.. m["files"]!.AsArray().Where(f => f!["kind"]!.GetValue<string>() == "encoded").Select(f => f!["version"]?.GetValue<string>() ?? "plain")];
        string Copy(string name) => Encoded("movies", "movies/Film (2020)/x.mkv", "x")[..^3] + name;

        await Post("/api/encoding/pause", HttpStatusCode.NoContent);
        Assert.Equal(1, await Encode("H.265 MKV 1080p30"));
        Assert.Equal(0, await Encode("H.265 MKV 1080p30")); // queued already
        Assert.Equal(1, await Encode("Fast 1080p30"));
        Assert.Equal(1, await Encode(null)); // the plain copy is apart from the versions
        Assert.Equal(0, await Encode(null));
        Assert.Equal([true, true, false], (await Movie())["queue"]!.AsArray().Select(j => j!["version"]!.GetValue<bool>()));
        await Post("/api/encoding/resume", HttpStatusCode.NoContent);
        await Until(q => q["queued"]!.GetValue<int>() + q["running"]!.GetValue<int>() == 0);

        Assert.Equal("video:H.265 MKV 1080p30", File.ReadAllText(Copy("Film (2020) - [H.265 MKV 1080p30].mkv")));
        Assert.True(File.Exists(Copy("Film (2020) - [Fast 1080p30].mp4")));
        Assert.True(File.Exists(Copy("Film (2020).mp4")));
        var movie = await Movie();
        Assert.Equal(["plain", "Fast 1080p30", "H.265 MKV 1080p30"], Versions(movie));
        Assert.Equal("Fast 1080p30", movie["files"]![1]!["preset"]!.GetValue<string>()); // the plain copy's, from the history
        Assert.Empty(movie["queue"]!.AsArray());
        Assert.Equal(0, await Encode("Fast 1080p30")); // encoded already
        Assert.Empty(JsonNode.Parse(await _http.GetStringAsync("/api/encoding/leftovers"))!["files"]!.AsArray());

        Assert.Equal("video:H.265 MKV 1080p30", await _http.GetStringAsync($"{file}/download?encoded=true&version=H.265%20MKV%201080p30"));
        using (var none = await _http.GetAsync($"{file}/download?encoded=true&version=..%2F..%2Fx"))
            Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        using (var del = await _http.DeleteAsync($"{file}/encoded")) // the plain copy only
            Assert.Equal(HttpStatusCode.NoContent, del.StatusCode);
        using (var del = await _http.DeleteAsync($"{file}/encoded?version=Fast%201080p30"))
            Assert.Equal(HttpStatusCode.NoContent, del.StatusCode);
        var listed = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/movies"))![0]!;
        Assert.True(listed["encoded"]!.GetValue<bool>());
        Assert.Equal(["H.265 MKV 1080p30"], Versions(listed));

        // A version may be bigger than the original, which VENC-11 would discard: it's for a device that can't play the original.
        Write("movies/Film (2020)/Film (2020).mkv", "tiny");
        File.SetLastWriteTimeUtc(Path.Combine(_media, "movies/Film (2020)/Film (2020).mkv"), DateTime.UtcNow.AddHours(-1));
        Assert.Equal(1, await Encode("Fast 1080p30"));
        await Until(q => q["queued"]!.GetValue<int>() + q["running"]!.GetValue<int>() == 0);
        Assert.Equal(["Fast 1080p30", "H.265 MKV 1080p30"], Versions(await Movie()));

        File.Delete(Path.Combine(_media, "movies/Film (2020)/Film (2020).mkv"));
        Assert.Equal(2, JsonNode.Parse(await _http.GetStringAsync("/api/encoding/leftovers"))!["files"]!.AsArray().Count);
    }

    [Fact]
    public async Task Parallel_video_encoders_work_past_a_long_file()
    {
        using (var most = await _http.PutAsync("/api/settings/general", JsonContent.Create(new { video_parallel = 8 }))) // VENC-17: 1–8
            Assert.Equal(HttpStatusCode.OK, most.StatusCode);
        using (var many = await _http.PutAsync("/api/settings/general", JsonContent.Create(new { video_parallel = 9 })))
        {
            Assert.Equal(HttpStatusCode.BadRequest, many.StatusCode);
            Assert.Contains("video_parallel", await many.Content.ReadAsStringAsync());
        }
        var id = await Instance("sonarr", new { video_encoding_sonarr = true, video_preset_sonarr = "Fast 1080p30", video_parallel = 2 });

        await Post($"/api/instances/{id}/series/7/seasons/2/encode"); // "slow": holds one lane until cancelled
        await Post($"/api/instances/{id}/series/7/seasons/1/encode");
        // running too: it's read before recent, so a file finishing in between is in both
        await Until(q => q["queued"]!.GetValue<int>() == 0 && q["running"]!.GetValue<int>() == 1 && q["recent"]!.AsArray().Count == 2);

        Assert.True(File.Exists(Tv("Season 1/Show - S01E01.mkv")));
        Assert.True(File.Exists(Tv("Season 1/Show - S01E02.mkv")));
        await Post("/api/encoding/cancel");
        await Until(q => q["running"]!.GetValue<int>() == 0);
    }

    [Theory, InlineData(false), InlineData(true)] // VENC-21, 22
    public async Task Another_video_waits_for_free_memory_and_threads(bool threads)
    {
        if (threads) _memory.ThreadsLeft = 100; else _memory.Bytes = 100;
        var id = await Instance("sonarr", new { video_encoding_sonarr = true, video_preset_sonarr = "Fast 1080p30", video_parallel = 2 });
        await Post($"/api/instances/{id}/series/7/seasons/2/encode"); // "slow": started although memory is short, as nothing else encodes
        await Until(q => q["running"]!.GetValue<int>() == 1 && !q["low_memory"]!.GetValue<bool>());
        await Post($"/api/instances/{id}/series/7/seasons/1/encode");
        await Until(q => q["low_memory"]!.GetValue<bool>());
        Assert.Single(_handBrake.Runs);

        (_memory.Bytes, _memory.ThreadsLeft) = (64L << 30, 5000);
        await Post("/api/encoding/resume", HttpStatusCode.NoContent); // looks again at once
        await Until(q => q["queued"]!.GetValue<int>() == 0 && q["running"]!.GetValue<int>() == 1 && !q["low_memory"]!.GetValue<bool>());
        await Post("/api/encoding/cancel");
        await Until(q => q["running"]!.GetValue<int>() == 0);
    }

    [Fact] // VENC-21
    public void Memory_is_counted_per_encode_and_against_the_containers_limit()
    {
        const long gb = 1L << 30;
        Assert.Equal((gb * 3 / 2, gb * 2, gb * 5), (EncodeMemory.Need("/tv/Show 1080p.mkv", "Fast 1080p30"),
            EncodeMemory.Need("/movies/Film (2020)/Film.2160p.WEB.mkv", "Fast 1080p30"), EncodeMemory.Need("/movies/x.mkv", "H.265 MKV 2160p60 4K")));
        Assert.Null(EncodeMemory.Left("max\n", "5\n", "", "inactive_file"));
        Assert.Equal(60, EncodeMemory.Left("100\n", "70\n", "anon 40\ninactive_file 30\n", "inactive_file"));

        Assert.Equal(20, EncodeMemory.CoresOf("Name:\tdotnet\nCpus_allowed:\tf,0000ffff\nCpus_allowed_list:\t0-15,32-35\n"));
        Assert.Null(EncodeMemory.CoresOf(""));

        // Just started encodes count in full: 4.5 GB is enough for a second one, not for a third at the same moment.
        var memory = new FakeMemory { Bytes = gb * 9 / 2 };
        Assert.Equal((true, true, false), (memory.Enter(1, "a", "x"), memory.Enter(2, "b", "x"), memory.Enter(3, "c", "x")));
        memory.Leave(1, video: true);
        Assert.True(memory.Enter(3, "c", "x"));

        // RnHuntarr may still grow to 1.5 GB: the less it uses now, the more stays free, and never under 512 MB.
        Assert.Equal((gb * 3 / 2, gb / 2, gb / 2), (EncodeMemory.Spare(0), EncodeMemory.Spare(gb), EncodeMemory.Spare(2 * gb)));
        Assert.Equal((123456L * 1024, 0L), (EncodeMemory.OwnOf("VmRSS:\t 200000 kB\nRssAnon:\t  123456 kB\n"), EncodeMemory.OwnOf("")));
        var small = new FakeMemory { Bytes = gb * 4, Used = 0 };
        Assert.Equal((true, false), (small.Enter(1, "a", "x"), small.Enter(2, "b", "x")));

        // VENC-22: on 16 cores a video is 174 threads and 128 stay free: 500 are enough for a second one, not a third; the first song always starts.
        var threads = new FakeMemory { ThreadsLeft = 500 };
        Assert.Equal((true, true, false), (threads.Enter(1, "a", "x"), threads.Enter(2, "b", "x"), threads.Enter(3, "c", "x")));
        Assert.Equal((true, false), (threads.Enter(1, "a.flac", null), threads.Enter(2, "b.flac", null)));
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
        var id = await Instance("sonarr", new { video_encoding_sonarr = true, video_preset_sonarr = "Fast 1080p30",
            encoding_enabled = true, encoding_format = "mp3", encoding_quality = "320" });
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
        // S02E01 ("slow") encodes until stopped; its progress is 0 for a moment after it starts
        q = await Until(q => q["running"]!.GetValue<int>() == 1 && q["active"]![0]!["progress"]?.GetValue<double>() == 0.5);
        Assert.Equal("Show - S02E01.mkv", Files(q, "active")[0]);
        Assert.Equal(0.5, q["progress"]!.GetValue<double>());
        var load = JsonNode.Parse(await _http.GetStringAsync("/api/system/load"))!; // ENC-27
        Assert.Equal(0.5, Assert.Single(load["encodes"]!.AsArray())!.GetValue<double>());

        // VENC-10: albums encode beside it, not after it.
        using (var res = await _http.PostAsync("/api/apps/lidarr/instances", JsonContent.Create(new { api_url = "http://lidarr:8686", api_key = Key })))
        {
            var lidarr = JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
            Assert.Equal(1, (await Post($"/api/instances/{lidarr}/albums/20/encode"))["queued"]!.GetValue<int>());
        }
        q = await Until(q => q["recent"]!.AsArray().Any(j => j!["status"]!.GetValue<string>() == "done"));
        Assert.Equal("Show - S02E01.mkv", Files(q, "active")[0]); // still encoding
        Assert.True(File.Exists(Path.Combine(_media, "music/Artist/Album/01 One.mp3")));

        // Holding the running file stops it and puts it back, held; the encoder goes on to S01E01.
        await Post($"/api/encoding/jobs/{Id(q, "S02E01.mkv")}/hold", HttpStatusCode.NoContent);
        q = await Until(q => q["queued"]!.GetValue<int>() + q["running"]!.GetValue<int>() == 0);
        Assert.Equal(2, q["held"]!.GetValue<int>());
        Assert.Equal(["Show - S01E01.mkv", "01 One.flac"], Files(q, "recent"));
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
    public async Task Several_waiting_files_are_held_resumed_and_moved_together()
    {
        var id = await Instance("sonarr", new { video_encoding_sonarr = true, video_preset_sonarr = "Fast 1080p30" });
        await Post("/api/encoding/pause", HttpStatusCode.NoContent);
        await Post($"/api/instances/{id}/series/7/seasons/1/encode");
        await Post($"/api/instances/{id}/series/7/seasons/2/encode");
        var q = await Queue();
        Assert.Equal(["Show - S01E01.mkv", "Show - S01E02.mkv", "Show - S02E01.mkv"], Files(q, "active"));
        var ids = q["active"]!.AsArray().Select(j => j!["id"]!.GetValue<long>()).ToArray();
        async Task<int> Do(string what, object body) => (await Post($"/api/encoding/{what}", HttpStatusCode.OK, body))["jobs"]!.GetValue<int>();

        // together and in the order they had, whatever the order asked in; an unknown job is left out
        Assert.Equal(2, await Do("move", new { job_ids = new[] { ids[2], ids[1], 9999 }, index = 0 }));
        Assert.Equal(["Show - S01E02.mkv", "Show - S02E01.mkv", "Show - S01E01.mkv"], Files(await Queue(), "active"));
        Assert.Equal(2, await Do("move", new { job_ids = new[] { ids[1], ids[2] }, index = 3 }));
        Assert.Equal(["Show - S01E01.mkv", "Show - S01E02.mkv", "Show - S02E01.mkv"], Files(await Queue(), "active"));

        Assert.Equal(2, await Do("hold", new { job_ids = new[] { ids[0], ids[1] } }));
        Assert.Equal(1, await Do("hold", new { job_ids = ids })); // two are held already
        Assert.Equal(3, (await Queue())["held"]!.GetValue<int>());
        Assert.Equal(2, await Do("release", new { job_ids = new[] { ids[0], ids[2] } }));

        // one that is encoding isn't stopped, nor moved
        await Post("/api/encoding/resume", HttpStatusCode.NoContent);
        await Until(q => q["running"]!.GetValue<int>() == 1 && Files(q, "active")[0] == "Show - S02E01.mkv"); // "slow": it encodes until stopped
        Assert.Equal(0, await Do("hold", new { job_ids = new[] { ids[2] } }));
        Assert.Equal(1, await Do("move", new { job_ids = ids, index = 0 }));
        Assert.Equal(1, (await Queue())["running"]!.GetValue<int>());

        await Post("/api/encoding/hold", HttpStatusCode.BadRequest, new { });
        await Post("/api/encoding/move", HttpStatusCode.BadRequest, new { job_ids = ids });

        // ENC-41: cancelled, but for the one encoding; a body without ids never means all
        await Post("/api/encoding/hold", HttpStatusCode.OK, new { job_ids = ids });
        await Post("/api/encoding/cancel", HttpStatusCode.BadRequest, new { });
        Assert.Equal(1, (await Post("/api/encoding/cancel", HttpStatusCode.OK, new { job_ids = new[] { ids[1], ids[2] } }))["cancelled"]!.GetValue<int>());
        q = await Queue();
        Assert.Equal(1, q["running"]!.GetValue<int>());
        Assert.DoesNotContain("Show - S01E02.mkv", Files(q, "active"));
        await Post("/api/encoding/cancel");
    }

    [Fact]
    public async Task An_encode_no_smaller_than_its_original_is_discarded_and_not_queued_again()
    {
        var id = await Instance("sonarr", new { video_encoding_sonarr = true, video_preset_sonarr = "Fast 1080p30" });

        Assert.Equal(1, (await Post($"/api/instances/{id}/series/7/seasons/3/encode"))["queued"]!.GetValue<int>());
        var job = (await Until(q => q["queued"]!.GetValue<int>() + q["running"]!.GetValue<int>() == 0))["recent"]![0]!;

        Assert.Equal("skipped", job["status"]!.GetValue<string>());
        Assert.Contains("no smaller", job["message"]!.GetValue<string>());
        Assert.False(File.Exists(Tv("Season 3/Show - S03E01.mkv")));
        Assert.Equal(0, (await Post($"/api/instances/{id}/series/7/seasons/3/encode"))["queued"]!.GetValue<int>()); // same preset: same result
    }

    [Fact] // VENC-20
    public async Task An_encode_is_stopped_once_it_outgrows_its_original()
    {
        File.WriteAllText(Path.Combine(_media, "tv/Mr. Show/Season 3/Show - S03E01.mkv"), "grows");
        var id = await Instance("sonarr", new { video_encoding_sonarr = true, video_preset_sonarr = "Fast 1080p30" });

        await Post($"/api/instances/{id}/series/7/seasons/3/encode");
        var job = (await Until(q => q["queued"]!.GetValue<int>() + q["running"]!.GetValue<int>() == 0))["recent"]![0]!;

        Assert.Equal("skipped", job["status"]!.GetValue<string>());
        Assert.StartsWith("Stopped at 42%", job["message"]!.GetValue<string>());
        Assert.DoesNotContain(Directory.GetFiles(_video, "*", SearchOption.AllDirectories), f => f.Contains("S03E01"));
        Assert.Equal(0, (await Post($"/api/instances/{id}/series/7/seasons/3/encode"))["queued"]!.GetValue<int>());
    }

    [Theory] // VENC-19
    [InlineData("H.265 NVENC 1080p", false, new[] { true })]
    [InlineData("H.265 NVENC 1080p", true, new[] { true, false })] // tried again without
    [InlineData("Fast 1080p30", false, new[] { false })]
    public async Task An_NVENC_preset_decodes_on_the_GPU_too(string preset, bool fails, bool[] decodedOnGpu)
    {
        _handBrake.Gpu = true;
        if (fails) File.WriteAllText(Path.Combine(_media, "tv/Mr. Show/Season 1/Show - S01E01.mkv"), "gpu-fails" + Original);
        var id = await Instance("sonarr", new { video_encoding_sonarr = true, video_preset_sonarr = preset });

        await Post($"/api/instances/{id}/videofiles/11/encode");
        var job = (await Until(q => q["queued"]!.GetValue<int>() + q["running"]!.GetValue<int>() == 0))["recent"]![0]!;

        Assert.Equal("done", job["status"]!.GetValue<string>());
        Assert.Equal(decodedOnGpu, _handBrake.Runs.Select(a => a.Contains("--enable-hw-decoding")));
        Assert.Equal(decodedOnGpu[^1], job["command"]!.GetValue<string>().Contains("--enable-hw-decoding nvdec")); // what really ran
    }

    [Fact] // VENC-19
    public void Finds_GPU_decoding_in_HandBrakes_help()
    {
        Assert.True(HandBrake.NvdecIn("       --enable-hw-decoding <string>\n                               Use 'nvdec' to enable NVDec\n"));
        Assert.False(HandBrake.NvdecIn("       --enable-qsv-decoding\n")); // before 1.7
        Assert.Equal("all-audio,gpu-decode", HandBrake.WithGpuDecode("all-audio,gpu-decode", true));
        Assert.Null(HandBrake.WithGpuDecode("gpu-decode", false));
    }

    [Fact]
    public async Task Leftover_copies_whose_original_is_gone_are_found_and_deleted_with_their_empty_folders()
    {
        var id = await Instance("sonarr", new { video_encoding_sonarr = true, video_preset_sonarr = "Fast 1080p30" });
        await Post($"/api/instances/{id}/series/7/seasons/1/encode");
        await Until(q => q["queued"]!.GetValue<int>() + q["running"]!.GetValue<int>() == 0);
        File.Delete(Path.Combine(_media, "tv/Mr. Show/Season 1/Show - S01E01.mkv")); // Sonarr upgraded or deleted it

        var found = JsonNode.Parse(await _http.GetStringAsync("/api/encoding/leftovers"))!;
        Assert.Equal([Tv("Season 1/Show - S01E01.mkv")], found["files"]!.AsArray().Select(f => f!["path"]!.GetValue<string>()));
        using (var del = await _http.DeleteAsync("/api/encoding/leftovers"))
            Assert.Equal(1, JsonNode.Parse(await del.Content.ReadAsStringAsync())!["deleted"]!.GetValue<int>());
        Assert.False(File.Exists(Tv("Season 1/Show - S01E01.mkv")));
        Assert.True(File.Exists(Tv("Season 1/Show - S01E02.mkv"))); // its original is still there

        // VENC-14: deleting the last copy of a folder takes the emptied folders with it.
        using (var del = await _http.DeleteAsync($"/api/instances/{id}/videofiles/12/encoded"))
            Assert.Equal(HttpStatusCode.NoContent, del.StatusCode);
        Assert.False(Directory.Exists(Path.GetDirectoryName(Tv("Season 1/Show - S01E02.mkv"))));
        Assert.True(Directory.Exists(Path.Combine(_video, "tv")));
    }

    [Fact]
    public async Task An_upgraded_file_is_encoded_again_and_the_old_copies_beside_it_are_deleted()
    {
        var id = await Instance("sonarr", new { video_encoding_sonarr = true, video_preset_sonarr = "Fast 1080p30" });
        await Post($"/api/instances/{id}/series/7/seasons/1/encode");
        await Until(q => q["queued"]!.GetValue<int>() + q["running"]!.GetValue<int>() == 0);
        var e01 = Path.Combine(_media, "tv/Mr. Show/Season 1/Show - S01E01.mkv");
        var e02 = Path.Combine(_media, "tv/Mr. Show/Season 1/Show - S01E02.mkv");
        Assert.Equal(0, (await Post($"/api/instances/{id}/videofiles/11/encode"))["queued"]!.GetValue<int>()); // already encoded

        // VENC-15: Sonarr replaced E01 under the same name, and E02 under a new one.
        File.SetLastWriteTimeUtc(Tv("Season 1/Show - S01E01.mkv"), File.GetLastWriteTimeUtc(e01).AddMinutes(-1)); // made before this file
        File.Move(e02, Path.Combine(_media, "tv/Mr. Show/Season 1/Show - S01E02 Bluray.mkv"));
        Assert.Equal([Tv("Season 1/Show - S01E01.mkv"), Tv("Season 1/Show - S01E02.mkv")],
            JsonNode.Parse(await _http.GetStringAsync("/api/encoding/leftovers"))!["files"]!.AsArray().Select(f => f!["path"]!.GetValue<string>()).Order());

        Assert.Equal(1, (await Post($"/api/instances/{id}/videofiles/11/encode"))["queued"]!.GetValue<int>());
        var q = await Until(q => q["queued"]!.GetValue<int>() + q["running"]!.GetValue<int>() == 0);
        Assert.Equal("done", q["recent"]![0]!["status"]!.GetValue<string>());
        Assert.True(File.GetLastWriteTimeUtc(Tv("Season 1/Show - S01E01.mkv")) >= File.GetLastWriteTimeUtc(e01));
        Assert.False(File.Exists(Tv("Season 1/Show - S01E02.mkv"))); // its original is gone
        Assert.Empty(JsonNode.Parse(await _http.GetStringAsync("/api/encoding/leftovers"))!["files"]!.AsArray());
    }

    [Fact]
    public async Task Sonarr_paths_are_translated_to_where_RnHuntarr_has_the_folder()
    {
        // VENC-16: Sonarr sees the TV folder at /media/tv; RnHuntarr has it at <media>/tv.
        var tv = Path.Combine(_media, "tv");
        var inner = _app.Arr.Respond;
        _app.Arr.Respond = async (path, ct) =>
        {
            var res = await inner(path, ct);
            return res.IsSuccessStatusCode ? Json((await res.Content.ReadAsStringAsync(ct)).Replace(JsonSerializer.Serialize(tv)[1..^1], "/media/tv")) : res;
        };
        var id = await Instance("sonarr", new { video_encoding_sonarr = true, video_preset_sonarr = "Fast 1080p30" });

        using (var res = await _http.GetAsync($"/api/instances/{id}/videofiles/11/download"))
            Assert.Contains("set Sonarr's folder", JsonNode.Parse(await res.Content.ReadAsStringAsync())!["error"]!.GetValue<string>());

        using (var res = await _http.PutAsync("/api/settings/general", JsonContent.Create(new { video_encoding_sonarr = true, video_preset_sonarr = "Fast 1080p30", video_arr_path_sonarr = "/media/tv/", video_local_path_sonarr = "tv" })))
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode); // not a full path
        using (var res = await _http.PutAsync("/api/settings/general", JsonContent.Create(new { video_encoding_sonarr = true, video_preset_sonarr = "Fast 1080p30", video_arr_path_sonarr = "/media/tv/", video_local_path_sonarr = tv })))
            res.EnsureSuccessStatusCode();
        Assert.Equal(Original, await _http.GetStringAsync($"/api/instances/{id}/videofiles/11/download"));
        await Post($"/api/instances/{id}/series/7/seasons/1/encode");
        var q = await Until(q => q["queued"]!.GetValue<int>() + q["running"]!.GetValue<int>() == 0);
        Assert.All(q["recent"]!.AsArray(), j => Assert.Equal("done", j!["status"]!.GetValue<string>()));
        Assert.True(File.Exists(Tv("Season 1/Show - S01E01.mkv")));
        var episodes = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/series/7/episodes"))!.AsArray();
        Assert.True(episodes[0]!["encoded"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("/media/tv/Show/a.mkv", "/media/tv", "/tv", "/tv/Show/a.mkv")]
    [InlineData("/media/tv/Show/a.mkv", "/media/tv/", "/tv/", "/tv/Show/a.mkv")]
    [InlineData("/media/tvshows/a.mkv", "/media/tv", "/tv", "/media/tvshows/a.mkv")] // not under it
    [InlineData("/media/tv/a.mkv", "", "/tv", "/media/tv/a.mkv")] // off
    [InlineData(@"D:\TV\Show\a.mkv", @"d:\tv", "/tv", "/tv/Show/a.mkv")] // a Windows Sonarr
    public void Maps_an_arr_path_to_the_local_one(string path, string from, string to, string expected) =>
        Assert.Equal(expected, EncodePaths.Map(path, from, to));

    [Fact]
    public async Task New_imports_are_queued_automatically_once_turned_on()
    {
        await Instance("sonarr", new { video_encoding_sonarr = true, video_preset_sonarr = "Fast 1080p30", video_auto_sonarr = true,
            video_encoding_radarr = true, video_preset_radarr = "Fast 1080p30", video_auto_radarr = true });
        using (await _http.PostAsync("/api/apps/radarr/instances", JsonContent.Create(new { api_url = "http://radarr:7878", api_key = Key }))) { }
        await Post("/api/encoding/pause", HttpStatusCode.NoContent);
        var watcher = _app.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<RnHuntarr.Arr.HistoryWatcher>().Single();

        await watcher.Check(CancellationToken.None); // the first look only notes the time
        Assert.DoesNotContain(_app.Arr.Requests, r => r.Url.Contains("history/since"));
        await watcher.Check(CancellationToken.None);

        var q = await Queue();
        Assert.Equal(["Show - S01E01.mkv", "Film (2020).mkv"], Files(q, "active").Order().Reverse());
    }

    [Fact]
    public async Task Hardware_presets_need_their_GPU()
    {
        var status = JsonNode.Parse(await _http.GetStringAsync("/api/encoding/status"))!["presets"]!.AsArray();
        Assert.False(status.Single(p => p!["name"]!.GetValue<string>() == "H.265 NVENC 1080p")!["available"]!.GetValue<bool>());
        Assert.True(status.Single(p => p!["name"]!.GetValue<string>() == "Fast 1080p30")!["available"]!.GetValue<bool>());

        var id = await Instance("sonarr", new { video_encoding_sonarr = true, video_preset_sonarr = "H.265 NVENC 1080p" });
        Assert.Contains("NVENC hardware encoder", (await Post($"/api/instances/{id}/videofiles/11/encode", HttpStatusCode.Conflict))["error"]!.GetValue<string>());

        Assert.Equal(["nvenc", "qsv"], HandBrake.HardwareIn("   -e, --encoder <string>  Select video encoder:\n                               x264\n" +
            "                               nvenc_h265\n                               qsv_h264\n       --encoder-preset <string>\n").Order());
        Assert.Equal("vce", new HandBrakePreset("Hardware", "H.265 VCN 1080p", "").Hardware);
        Assert.Null(new HandBrakePreset("General", "Fast 1080p30", "").Hardware);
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
        // As a real HandBrakeCLI 1.7 logs a write failure, around its every-run noise.
        Assert.Equal("ERROR: avio_open2 failed, errno -2: Could not write to indicated output file. Encode failed (error 3).", HandBrake.ErrorFrom(
            "Cannot load libnvidia-encode.so.1\n[19:14:10] qsv: not available on this system\nERROR: avio_open2 failed, errno -2: Could not write to indicated output file.\n" +
            "[19:14:10] h264-decoder done: 0 frames, 0 decoder errors\nEncode failed (error 3).\n"));
    }

    [Fact]
    public void An_encoded_copy_mirrors_the_whole_path_and_never_leaves_the_video_folder()
    {
        var paths = new EncodePaths("/backup", Path.GetFullPath("/video"));
        Assert.Equal(Path.GetFullPath("/video/tv/tv/Mr. Show/Season 1/Show - S01E01"), paths.VideoBase(ArrApp.Sonarr, Path.GetFullPath("/tv/Mr. Show/Season 1/Show - S01E01.mkv")));
        Assert.Equal(Path.GetFullPath("/video/tv/anime/Show/x"), paths.VideoBase(ArrApp.Sonarr, Path.GetFullPath("/anime/Show/x.mkv"))); // another root: another copy
        Assert.Equal(Path.GetFullPath("/video/movies/movies/Film/Film"), paths.VideoBase(ArrApp.Radarr, Path.GetFullPath("/movies/Film/Film.mkv")));
        Assert.Equal(Path.GetFullPath("/video/tv/etc/passwd"), paths.VideoBase(ArrApp.Sonarr, "/tv/x/../../../etc/passwd")); // normalised, still inside
    }

    [Fact] // MEDIA-42
    public async Task A_season_downloads_as_one_zip()
    {
        var id = await Instance("sonarr", new { });
        using var res = await _http.GetAsync($"/api/instances/{id}/series/7/seasons/1/download");
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        Assert.Equal("application/zip", res.Content.Headers.ContentType!.MediaType);
        Assert.EndsWith("Season 1.zip", res.Content.Headers.ContentDisposition!.FileNameStar);
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(await res.Content.ReadAsByteArrayAsync()));
        Assert.Equal(2, zip.Entries.Count);
        Assert.All(zip.Entries, e => Assert.DoesNotContain('/', e.FullName));
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/instances/{id}/series/7/seasons/9/download")).StatusCode);
    }

    [Fact] // SUBS-21
    public async Task A_file_waits_with_encoding_until_its_removal_is_done()
    {
        await Instance("radarr", new { video_encoding_radarr = true, video_preset_radarr = "Fast 1080p30" });
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var held = new EncodeJob { InstanceId = Guid.NewGuid(), App = ArrApp.Radarr, SourcePath = "/x/a.mkv", Format = EncodeJob.Audio, Status = EncodeStatus.Running, CreatedAt = DateTime.UtcNow };
        var waits = new EncodeJob { InstanceId = held.InstanceId, App = ArrApp.Radarr, SourcePath = "/x/a.mkv", Format = "Fast 1080p30", Status = EncodeStatus.Queued, CreatedAt = DateTime.UtcNow };
        db.EncodeJobs.AddRange(held, waits);
        await db.SaveChangesAsync();
        await _http.PostAsync("/api/encoding/pause", null);
        await _http.PostAsync("/api/encoding/resume", null);
        await Task.Delay(300);
        EncodeStatus Now() { db.ChangeTracker.Clear(); return db.EncodeJobs.Single(j => j.Id == waits.Id).Status; }
        Assert.Equal(EncodeStatus.Queued, Now());
        await db.EncodeJobs.Where(j => j.Id == held.Id).ExecuteDeleteAsync();
        await _http.PostAsync("/api/encoding/pause", null);
        await _http.PostAsync("/api/encoding/resume", null);
        for (var i = 0; i < 200 && Now() == EncodeStatus.Queued; i++) await Task.Delay(25);
        Assert.NotEqual(EncodeStatus.Queued, Now()); // it fails, as there is no such file
    }
}
