using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using RnHuntarr.Data;
using RnHuntarr.Transcode;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>ENC-01..07: queuing an album, encoding with backups or without, skipping, failing safely, restoring, pausing and cancelling.</summary>
public sealed class EncodingTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";

    /// <summary>Stands in for ffmpeg: a file's content is its codec; encoding writes "encoded", and fails for "broken" files.</summary>
    private sealed class FakeFfmpeg() : Ffmpeg(new ConfigurationBuilder().Build())
    {
        public override Task<string?> Version(CancellationToken ct) => Task.FromResult<string?>("ffmpeg version test");
        public override Task<string> Codec(string path, CancellationToken ct) => Task.FromResult(File.ReadAllText(path).Split('-')[0]);
        public override Task<TimeSpan?> Duration(string path, CancellationToken ct) => Task.FromResult<TimeSpan?>(TimeSpan.FromSeconds(10));
        public override Task<(int Rate, int Channels)> AudioShape(string path, CancellationToken ct) => Task.FromResult((96000, 2));
        /// <summary>ENC-15: how long each encode takes, the encodes run and the most at once.</summary>
        public int DelayMs, Calls, Max;
        public string? Input; // ENC-26: what the last encode read
        private int _now;

        public override async Task Encode(IReadOnlyList<string> args, Action<TimeSpan>? progress, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            var now = Interlocked.Increment(ref _now);
            lock (this) Max = Math.Max(Max, now);
            try
            {
                progress?.Invoke(TimeSpan.FromSeconds(5));
                if (DelayMs > 0) await Task.Delay(DelayMs, ct);
                if (File.ReadAllText(args[args.ToList().IndexOf("-i") + 1]).Contains("broken")) throw new EncodeException("ffmpeg failed: broken file");
                Input = args[args.ToList().IndexOf("-i") + 1];
                File.WriteAllText(args[^1], "encoded");
            }
            finally
            {
                Interlocked.Decrement(ref _now);
            }
        }
    }

    private readonly FakeFfmpeg _ffmpeg = new();

    private readonly string _music = Directory.CreateTempSubdirectory("rnh-music-").FullName;
    private readonly string _backup = Directory.CreateTempSubdirectory("rnh-backup-").FullName;
    private readonly TestApp _app;
    private readonly HttpClient _http;
    private const string Band = """{"id": 2, "artistName": "Band", "monitored": true, "statistics": {"trackFileCount": 6}}""";
    private string _trackFiles = "[]"; // what Lidarr's trackfile?albumId=20 answers

    public EncodingTests()
    {
        _app = new(s => s.Replace(ServiceDescriptor.Singleton<Ffmpeg>(_ffmpeg)), settings: new() { ["BACKUP_DIR"] = _backup });
        _http = _app.Api();
        string[][] files = [["01 One.flac", "flac"], ["02 Two.flac", "flac"], ["03 Three.mp3", "mp3"], ["04 Four.m4a", "aac"],
            ["05 Five.m4a", "alac"], ["06 Six.flac", "flac-broken"]];
        foreach (var f in files) File.WriteAllText(Path.Combine(_music, f[0]), f[1]);
        _trackFiles = TrackFiles(files.Select(f => f[0]));
        _app.Arr.Respond = (path, _) => Task.FromResult(path switch
        {
            "trackfile?albumId=20" or "trackfile?artistId=2" => Json(_trackFiles),
            "artist" => Json($"[{Band}]"),
            "album" => Json("""[{"id": 20, "title": "Record", "artistId": 2, "monitored": true}]"""),
            "artist/2" => Json(Band), // asked when the history says the artist changed; a 404 would mean it was deleted
            _ when path.StartsWith("trackfile/", StringComparison.Ordinal) =>
                Json(JsonNode.Parse(_trackFiles)!.AsArray().First(f => $"trackfile/{f!["id"]}" == path)!.ToJsonString()),
            "track?albumId=20" => Json(JsonSerializer.Serialize(Enumerable.Range(1, 6).Select(i =>
                new { id = 100 + i, trackNumber = $"{i}", absoluteTrackNumber = i, mediumNumber = 1, title = $"T{i}", duration = 1000, hasFile = true, trackFileId = i, albumId = 20 }))),
            "command" => Json("""{"id": 1}"""),
            _ when path.StartsWith("history/since?", StringComparison.Ordinal) =>
                Json("""[{"eventType": "trackFileImported", "albumId": 20, "artistId": 2}, {"eventType": "grabbed", "albumId": 21, "artistId": 2}]"""),
            _ => Status(HttpStatusCode.NotFound),
        });
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        Directory.Delete(_music, recursive: true);
        Directory.Delete(_backup, recursive: true);
    }

    private string TrackFiles(IEnumerable<string> names) =>
        JsonSerializer.Serialize(names.Select((n, i) => new { id = i + 1, path = Music(n), albumId = 20, artistId = 2,
            quality = new { quality = new { name = n.StartsWith("04") ? "AAC-256" : n == "05 Five.m4a" ? "ALAC" : null } } }));

    private string Music(string name) => Path.Combine(_music, name);
    private string Backup(string name) => new EncodePaths(_backup).BackupFor(Music(name));

    private async Task<string> Lidarr(object settings)
    {
        using var put = await _http.PutAsync("/api/settings/general", JsonContent.Create(settings));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        using var res = await _http.PostAsync("/api/apps/lidarr/instances", JsonContent.Create(new { api_url = "http://lidarr:8686", api_key = Key }));
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }

    private async Task<JsonNode> Post(string url, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var res = await _http.PostAsync(url, null);
        Assert.Equal(expected, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync() is { Length: > 0 } body ? body : "{}")!;
    }

    private async Task<JsonNode> Queue() => JsonNode.Parse(await _http.GetStringAsync("/api/encoding/queue"))!;

    private async Task<JsonNode> Idle()
    {
        for (var i = 0; i < 100; i++)
        {
            var q = await Queue();
            if (q["queued"]!.GetValue<int>() + q["running"]!.GetValue<int>() == 0) return q;
            await Task.Delay(100);
        }
        throw new TimeoutException("The encoder didn't finish.");
    }

    /// <summary>Each file's latest outcome (the list is newest first).</summary>
    private static Dictionary<string, string> Outcomes(JsonNode q) => q["recent"]!.AsArray()
        .GroupBy(j => Path.GetFileName(j!["source_path"]!.GetValue<string>()))
        .ToDictionary(g => g.Key, g => g.First()!["status"]!.GetValue<string>());

    [Fact]
    public async Task Encodes_a_whole_artist()
    {
        var id = await Lidarr(new { encoding_enabled = true, encoding_backup = true, encoding_format = "mp3", encoding_quality = "320" });

        Assert.Equal(5, (await Post($"/api/instances/{id}/artists/2/encode"))["queued"]!.GetValue<int>()); // not the .mp3
        await Idle();
    }

    [Fact]
    public async Task Encodes_lossless_files_moving_originals_to_the_backup_folder_and_restores_them()
    {
        var id = await Lidarr(new { encoding_enabled = true, encoding_backup = true, encoding_format = "mp3", encoding_quality = "320" });

        Assert.Equal(5, (await Post($"/api/instances/{id}/albums/20/encode"))["queued"]!.GetValue<int>()); // not the .mp3
        var q = await Idle();

        Assert.Equal(new Dictionary<string, string>
        {
            ["01 One.flac"] = "done", ["02 Two.flac"] = "done", ["04 Four.m4a"] = "done", ["05 Five.m4a"] = "done", ["06 Six.flac"] = "failed",
        }, Outcomes(q));
        Assert.Equal("encoded", File.ReadAllText(Music("01 One.mp3")));
        Assert.False(File.Exists(Music("01 One.flac")));
        Assert.Equal("flac", File.ReadAllText(Backup("01 One.flac")));
        Assert.Equal("alac", File.ReadAllText(Backup("05 Five.m4a")));
        Assert.Equal("aac", File.ReadAllText(Backup("04 Four.m4a"))); // ENC-26: lossy files too, with a backup first
        Assert.Equal("flac-broken", File.ReadAllText(Music("06 Six.flac"))); // failed: the original stays
        Assert.False(File.Exists(Backup("06 Six.flac")));
        Assert.DoesNotContain(Directory.GetFiles(_music, "*", SearchOption.AllDirectories), f => f.Contains("rnh-encoding"));
        // the queue is idle once the last file is saved; the rescan goes out just after
        bool Rescanned() => _app.Arr.Requests.Any(r => r.Method == HttpMethod.Post && r.Body!.Contains("RescanFolders")
            && r.Body.Contains(JsonSerializer.Serialize(_music)[1..^1]));
        for (var i = 0; i < 100 && !Rescanned(); i++) await Task.Delay(100);
        Assert.True(Rescanned());

        // After Lidarr's rescan, queuing the album again finds only the failed file: the .mp3s are the encoder's own output.
        _trackFiles = TrackFiles(["01 One.mp3", "02 Two.mp3", "03 Three.mp3", "04 Four.mp3", "05 Five.mp3", "06 Six.flac"]);
        Assert.Equal(1, (await Post($"/api/instances/{id}/albums/20/encode"))["queued"]!.GetValue<int>());
        await Idle();

        Assert.Equal(4, JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/albums/20/encoding"))!["restorable"]!.GetValue<int>());

        // ENC-17: each encoded track carries its original, which can be downloaded or restored on its own.
        var tracks = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/albums/20/tracks"))!.AsArray();
        Assert.Equal(["01 One.flac", "02 Two.flac", null, "04 Four.m4a", "05 Five.m4a", null], tracks.Select(t => t!["backup"]?["name"]?.GetValue<string>()));
        var job = tracks[0]!["backup"]!["job_id"]!.GetValue<long>();
        Assert.Equal("flac", await _http.GetStringAsync($"/api/encoding/jobs/{job}/backup"));
        await Post($"/api/encoding/jobs/{job}/restore", HttpStatusCode.NoContent);
        Assert.Null(JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/albums/20/tracks"))![0]!["backup"]);
        using (var gone = await _http.GetAsync($"/api/encoding/jobs/{job}/backup")) Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);

        Assert.Equal(3, (await Post($"/api/instances/{id}/albums/20/restore"))["restored"]!.GetValue<int>());
        Assert.Equal("flac", File.ReadAllText(Music("01 One.flac")));
        Assert.Equal("alac", File.ReadAllText(Music("05 Five.m4a")));
        Assert.False(File.Exists(Music("01 One.mp3")));
        Assert.False(File.Exists(Backup("01 One.flac")));
        Assert.Equal("restored", Outcomes(await Queue())["01 One.flac"]);
    }

    [Fact]
    public async Task A_mixed_album_encodes_only_the_files_without_a_copy_in_the_format_and_lists_the_rest_as_candidates()
    {
        var id = await Lidarr(new { encoding_enabled = true, encoding_backup = false, encoding_format = "mp3", encoding_quality = "320" });
        File.WriteAllText(Music("01 One.mp3"), "mp3"); // already encoded outside RnHuntarr: 01 One.flac is left alone

        var candidates = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/encoding/candidates"))!.AsArray();
        Assert.Equal(["02 Two.flac", "04 Four.m4a", "05 Five.m4a", "06 Six.flac"], candidates.Select(c => Path.GetFileName(c!["path"]!.GetValue<string>())));
        Assert.Equal("Band", candidates[0]!["artist_name"]!.GetValue<string>());

        Assert.Equal(1, (await Post($"/api/instances/{id}/trackfiles/2/encode"))["queued"]!.GetValue<int>());
        await Idle();
        Assert.Equal("encoded", File.ReadAllText(Music("02 Two.mp3")));
        // ENC-34: only the files asked for; one that is no candidate stays out, and none asked for is none.
        async Task<int> Encode(params int[] ids)
        {
            using var res = await _http.PostAsJsonAsync($"/api/instances/{id}/encoding/candidates/encode", new { file_ids = ids });
            return JsonNode.Parse(await res.EnsureSuccessStatusCode().Content.ReadAsStringAsync())!["queued"]!.GetValue<int>();
        }
        Assert.Equal(0, await Encode());
        using (var bad = await _http.PostAsJsonAsync($"/api/instances/{id}/encoding/candidates/encode", new { ids = new[] { 4 } }))
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode); // not taken for all
        Assert.Equal(1, await Encode(1, 4));
        Assert.Equal(["02 Two.flac", "04 Four.m4a"], Outcomes(await Idle()).Keys.Order());
        Assert.Equal(2, (await Post($"/api/instances/{id}/encoding/candidates/encode"))["queued"]!.GetValue<int>()); // not 02 again
        var outcomes = Outcomes(await Idle());
        Assert.False(outcomes.ContainsKey("01 One.flac"));
        Assert.Equal("mp3", File.ReadAllText(Music("01 One.mp3")));
        Assert.Equal("flac", File.ReadAllText(Music("01 One.flac")));

        // A copy that appears after the file was queued: skipped when its turn comes, not failed.
        await Post("/api/encoding/pause", HttpStatusCode.NoContent);
        File.WriteAllText(Music("07 Seven.flac"), "flac");
        _trackFiles = TrackFiles(["07 Seven.flac"]);
        Assert.Equal(1, (await Post($"/api/instances/{id}/albums/20/encode"))["queued"]!.GetValue<int>());
        File.WriteAllText(Music("07 Seven.mp3"), "mp3");
        await Post("/api/encoding/resume", HttpStatusCode.NoContent);
        Assert.Equal("skipped", Outcomes(await Idle())["07 Seven.flac"]);
        Assert.Equal("flac", File.ReadAllText(Music("07 Seven.flac")));
    }

    [Fact] // ENC-47, SCHED-19
    public async Task Encodes_wait_while_someone_watches_or_a_schedule_paused_them()
    {
        _app.Services.GetRequiredService<RnHuntarr.Watch.WatchSessions>().Opened(1, Guid.Empty, 1, "Heat"); // before encoding is on: a lane that looked just before would still take a file
        var id = await Lidarr(new { encoding_enabled = true });
        await Post($"/api/instances/{id}/albums/20/encode");
        async Task<JsonNode> Queue() => JsonNode.Parse(await _http.GetStringAsync("/api/encoding/queue"))!;
        await Task.Delay(500);
        var q = await Queue();
        Assert.True(q["watching"]!.GetValue<bool>());
        Assert.True(q["queued"]!.GetValue<int>() > 0);
        Assert.Equal((0, 0), (q["running"]!.GetValue<int>(), _ffmpeg.Calls));

        async Task Run(string action)
        {
            using var made = await _http.PostAsJsonAsync("/api/schedules", new { hour = 1, minute = 0, action, target = "global" });
            var schedule = JsonNode.Parse(await made.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
            Assert.Equal("success", (await Post($"/api/schedules/{schedule}/run"))["status"]!.GetValue<string>());
        }
        await Run("encode-pause");
        (await _http.PutAsJsonAsync("/api/settings/general", new { encoding_hold_watching = false })).EnsureSuccessStatusCode(); // leaves the pause
        _app.Services.GetRequiredService<Encoder>().Wake();
        await Task.Delay(500);
        q = await Queue();
        Assert.Equal((true, false, 0), (q["paused"]!.GetValue<bool>(), q["watching"]!.GetValue<bool>(), _ffmpeg.Calls));

        await Run("encode-resume");
        Assert.Equal("done", Outcomes(await Idle())["01 One.flac"]);
    }

    [Fact]
    public async Task Without_backups_the_original_is_replaced_even_at_the_same_path()
    {
        var id = await Lidarr(new { encoding_enabled = true, encoding_format = "aac", encoding_quality = "256" });

        await Post($"/api/instances/{id}/albums/20/encode");
        var q = await Idle();

        Assert.Equal("encoded", File.ReadAllText(Music("01 One.m4a")));
        Assert.False(File.Exists(Music("01 One.flac")));
        Assert.Equal("encoded", File.ReadAllText(Music("05 Five.m4a"))); // ALAC to AAC: same name, replaced
        Assert.False(Outcomes(q).ContainsKey("04 Four.m4a")); // already AAC 256
        Assert.Empty(Directory.GetFiles(_backup, "*", SearchOption.AllDirectories));
        Assert.Equal(0, JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/albums/20/encoding"))!["restorable"]!.GetValue<int>());

        // ENC-09: the ffmpeg command each file ran with, quoted; none for a skipped file.
        var one = q["recent"]!.AsArray().Single(j => j!["source_path"]!.GetValue<string>() == Music("01 One.flac"))!;
        Assert.StartsWith($"ffmpeg -hide_banner -nostdin -loglevel error -y -i '{Music("01 One.flac")}' ", one["command"]!.GetValue<string>());
        Assert.EndsWith($" -c:a aac -b:a 256k '{Music(".01 One.rnh-encoding.m4a")}'", one["command"]!.GetValue<string>());
        Assert.Null(q["progress"]); // ENC-10: nothing encoding
        Assert.Equal("aac", q["format"]!.GetValue<string>()); // ENC-11

        // ENC-20: the History tab's list: filtered by result or name, sorted and paged.
        async Task<JsonNode> History(string query) => JsonNode.Parse(await _http.GetStringAsync("/api/encoding/history?" + query))!;
        string[] Names(JsonNode h) => h["items"]!.AsArray().Select(j => Path.GetFileName(j!["source_path"]!.GetValue<string>())).ToArray();
        Assert.Equal(q["finished"]!.GetValue<int>(), (await History(""))["total"]!.GetValue<int>());
        Assert.Equal(["06 Six.flac"], Names(await History("status=failed")));
        Assert.Equal(["02 Two.flac"], Names(await History("q=TWO")));
        Assert.Equal(["01 One.flac", "02 Two.flac"], Names(await History("sort=file&desc=false&size=2")));
        Assert.Equal(["03 Three.mp3", "05 Five.m4a"], Names(await History("sort=file&desc=false&size=2&page=2")));
        Assert.Equal(7L, (await History("sort=saved&desc=true&status=done"))["items"]![0]!["size_after"]!.GetValue<long>());
        Assert.NotNull((await History("q=one"))["items"]![0]!["command"]);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync("/api/encoding/history?sort=nope")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync("/api/encoding/history?status=queued")).StatusCode);

        // ENC-16: the report adds up the files' logged sizes ("flac"/"alac", 4 bytes, and "mp3", 3, to "encoded", 7), and keeps them
        // after Clear, which hides them from the list.
        async Task<JsonNode> Report() => JsonNode.Parse(await _http.GetStringAsync("/api/encoding/report"))!;
        var report = await Report();
        Assert.Equal("""{"kind":"music","files":4,"failed":1,"size_before":15,"size_after":28,"tracks":0}""", report["kinds"]!.AsArray().Single()!.ToJsonString());
        Assert.Equal((0, 0), (report["backups"]!.GetValue<int>(), report["biggest"]!.AsArray().Count)); // none was saved: "encoded" is bigger
        Assert.Equal(1, report["failures"]!.AsArray().Single()!["files"]!.GetValue<int>());
        using var clear = await _http.DeleteAsync("/api/encoding/finished");
        Assert.Equal(q["finished"]!.GetValue<int>(), JsonNode.Parse(await clear.Content.ReadAsStringAsync())!["deleted"]!.GetValue<int>());
        Assert.Empty((await Queue())["recent"]!.AsArray());
        Assert.Equal(0, (await Queue())["finished"]!.GetValue<int>());
        Assert.Equal("""{"kind":"music","files":4,"failed":0,"size_before":15,"size_after":28,"tracks":0}""", (await Report())["kinds"]!.AsArray().Single()!.ToJsonString()); // a failure goes
    }

    [Theory] // ENC-25
    [InlineData("rate=48000,16bit,stereo", 192000, 6, "rate=48000,16bit,stereo")]
    [InlineData("rate=48000", 88200, 2, "rate=44100")] // an exact fraction
    [InlineData("rate=44100", 48000, 2, "rate=44100")]
    [InlineData("rate=48000,stereo", 44100, 1, null)] // never raised
    [InlineData(null, 96000, 6, null)]
    public void Audio_limits_only_ever_lower_a_file(string? options, int rate, int channels, string? expected) =>
        Assert.Equal(expected, EncodeFormats.Fit(options, rate, channels));

    [Fact]
    public async Task Hi_res_limits_reach_the_ffmpeg_command()
    {
        var id = await Lidarr(new { encoding_enabled = true, encoding_format = "alac", encoding_quality = "lossless",
            encoding_max_rate = 48000, encoding_sixteen_bit = true, encoding_stereo = true });

        await Post($"/api/instances/{id}/albums/20/encode");
        var q = await Idle();

        Assert.Equal(["01 One.flac", "02 Two.flac", "06 Six.flac"], Outcomes(q).Keys.Order()); // not the ALAC file, nor lossy ones
        var one = q["recent"]!.AsArray().Single(j => j!["source_path"]!.GetValue<string>() == Music("01 One.flac"))!;
        Assert.Contains(" -c:a alac -af aresample=48000:osf=s16:dither_method=triangular ", one["command"]!.GetValue<string>());

        using var bad = await _http.PutAsync("/api/settings/general", JsonContent.Create(new { encoding_max_rate = 96000 }));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        // 16-bit is only for a lossless format
        Assert.Equal("stereo", EncodeFormats.Options(new() { EncodingFormat = "mp3", EncodingSixteenBit = true, EncodingStereo = true }));
    }

    [Theory]
    [InlineData("out_time_us=2500000", 2.5)]
    [InlineData("out_time_us=N/A", null)]
    [InlineData("progress=continue", null)]
    public void Reads_ffmpeg_progress_lines(string line, double? seconds) =>
        Assert.Equal(seconds, Ffmpeg.Progress(line)?.TotalSeconds);

    [Fact]
    public async Task A_folder_it_cannot_write_to_fails_with_a_clear_reason_and_keeps_the_original()
    {
        var id = await Lidarr(new { encoding_enabled = true, encoding_backup = true, encoding_format = "mp3", encoding_quality = "320" });
        Directory.CreateDirectory(Music(".01 One.rnh-encoding.mp3")); // a directory at the temp path: creating the file is refused
        _trackFiles = TrackFiles(["01 One.flac"]);

        await Post($"/api/instances/{id}/albums/20/encode");
        var job = (await Idle())["recent"]![0]!;

        Assert.Equal("failed", job["status"]!.GetValue<string>());
        Assert.Contains($"can't write to {_music}", job["message"]!.GetValue<string>());
        Assert.Equal("flac", File.ReadAllText(Music("01 One.flac")));
        Assert.False(File.Exists(Backup("01 One.flac")));
    }

    [Fact]
    public async Task A_backup_folder_it_cannot_write_to_fails_before_encoding()
    {
        var id = await Lidarr(new { encoding_enabled = true, encoding_backup = true, encoding_format = "mp3", encoding_quality = "320" });
        var folder = Path.GetDirectoryName(Backup("01 One.flac"))!;
        Directory.CreateDirectory(Path.Combine(folder, ".rnh-write-test")); // a directory at the probe path: creating the file is refused
        _trackFiles = TrackFiles(["01 One.flac"]);

        await Post($"/api/instances/{id}/albums/20/encode");
        var job = (await Idle())["recent"]![0]!;

        Assert.Equal("failed", job["status"]!.GetValue<string>());
        Assert.Contains($"can't write to {folder}", job["message"]!.GetValue<string>());
        Assert.Equal("flac", File.ReadAllText(Music("01 One.flac")));
        Assert.False(File.Exists(Music("01 One.mp3")));
    }

    [Fact]
    public async Task An_existing_backup_is_kept_and_the_library_copy_still_encoded()
    {
        var id = await Lidarr(new { encoding_enabled = true, encoding_backup = true, encoding_format = "mp3", encoding_quality = "320" });
        Directory.CreateDirectory(Path.GetDirectoryName(Backup("01 One.flac"))!);
        File.WriteAllText(Backup("01 One.flac"), "earlier"); // ENC-21: a backup from an earlier encode
        _trackFiles = TrackFiles(["01 One.flac"]);

        await Post($"/api/instances/{id}/albums/20/encode");
        var job = (await Idle())["recent"]![0]!;

        Assert.Equal("done", job["status"]!.GetValue<string>());
        Assert.Equal("Kept the existing backup.", job["message"]!.GetValue<string>());
        Assert.Equal("earlier", File.ReadAllText(Backup("01 One.flac"))); // not overwritten
        Assert.False(File.Exists(Music("01 One.flac")));
        Assert.True(File.Exists(Music("01 One.mp3")));
    }

    [Fact] // ENC-31
    public async Task Failed_jobs_can_be_queued_again_one_or_all_once_each()
    {
        var id = await Lidarr(new { encoding_enabled = true, encoding_format = "mp3", encoding_quality = "320" });
        File.WriteAllText(Music("02 Two.flac"), "flac-broken");
        await Post($"/api/instances/{id}/albums/20/encode");
        var q = await Idle();
        Assert.Equal(2, q["failed"]!.GetValue<int>());
        long Job(JsonNode queue, string name, string status) => queue["recent"]!.AsArray()
            .First(j => Path.GetFileName(j!["source_path"]!.GetValue<string>()) == name && j["status"]!.GetValue<string>() == status)!["id"]!.GetValue<long>();
        await Post($"/api/encoding/jobs/{Job(q, "01 One.flac", "done")}/retry", HttpStatusCode.Conflict); // it didn't fail
        await Post("/api/encoding/jobs/99999/retry", HttpStatusCode.NotFound);

        File.WriteAllText(Music("02 Two.flac"), "flac"); // the cause is gone
        await Post($"/api/encoding/jobs/{Job(q, "02 Two.flac", "failed")}/retry", HttpStatusCode.NoContent);
        q = await Idle();
        Assert.Equal(("done", 1), (Outcomes(q)["02 Two.flac"], q["failed"]!.GetValue<int>()));
        Assert.Single(q["recent"]!.AsArray(), j => j!["source_path"]!.GetValue<string>() == Music("02 Two.flac")); // in the failed one's place

        // Encoding off: left, and said so.
        await _http.PutAsync("/api/settings/general", JsonContent.Create(new { encoding_enabled = false }));
        var all = await Post("/api/encoding/retry");
        Assert.Equal((0, 1), (all["queued"]!.GetValue<int>(), all["off"]!.GetValue<int>()));
        await Post($"/api/encoding/jobs/{Job(q, "06 Six.flac", "failed")}/retry", HttpStatusCode.Conflict);

        await _http.PutAsync("/api/settings/general", JsonContent.Create(new { encoding_enabled = true }));
        await Post("/api/encoding/pause", HttpStatusCode.NoContent);
        async Task<(HttpStatusCode, int?)> Chosen(object body) // ENC-42
        {
            using var res = await _http.PostAsJsonAsync("/api/encoding/retry", body);
            return (res.StatusCode, JsonNode.Parse(await res.Content.ReadAsStringAsync())!["queued"]?.GetValue<int>());
        }
        Assert.Equal((HttpStatusCode.BadRequest, null), await Chosen(new { })); // not taken for all
        Assert.Equal((HttpStatusCode.OK, 0), await Chosen(new { job_ids = new[] { Job(q, "02 Two.flac", "done"), 99999 } }));
        Assert.Equal((HttpStatusCode.OK, 1), await Chosen(new { job_ids = new[] { Job(q, "02 Two.flac", "done"), Job(q, "06 Six.flac", "failed") } }));
        Assert.Equal(0, (await Post("/api/encoding/retry"))["queued"]!.GetValue<int>()); // it waits already
        await Post("/api/encoding/resume", HttpStatusCode.NoContent);
        Assert.Equal("failed", Outcomes(await Idle())["06 Six.flac"]); // still broken

        // A file encoded since from the album page: its old failure isn't tried again.
        File.WriteAllText(Music("06 Six.flac"), "flac");
        _trackFiles = TrackFiles(["-", "-", "-", "-", "-", "06 Six.flac"]);
        await Post($"/api/instances/{id}/trackfiles/6/encode");
        Assert.Equal("done", Outcomes(await Idle())["06 Six.flac"]);
        Assert.Equal(0, (await Post("/api/encoding/retry"))["queued"]!.GetValue<int>());
    }

    [Fact]
    public async Task Backups_are_listed_by_artist_and_album_and_deleting_one_keeps_the_encoded_file()
    {
        var id = await Lidarr(new { encoding_enabled = true, encoding_backup = true, encoding_format = "mp3", encoding_quality = "320" });
        _trackFiles = TrackFiles(["01 One.flac", "02 Two.flac"]);
        await Post($"/api/instances/{id}/albums/20/encode");
        await Idle();
        _trackFiles = TrackFiles(["01 One.mp3", "02 Two.mp3"]);
        await Quality("mp3", "v0"); // re-encoded from the backups: two jobs each, still one original
        await Post($"/api/instances/{id}/albums/20/encode");
        await Idle();

        async Task<JsonArray> Artists() => JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/backups"))!.AsArray();
        var artist = Assert.Single(await Artists())!;
        Assert.Equal("Band", artist["name"]!.GetValue<string>());
        var album = Assert.Single(artist["albums"]!.AsArray())!;
        Assert.Equal((20, "Record"), (album["id"]!.GetValue<int>(), album["title"]!.GetValue<string>()));
        var files = album["files"]!.AsArray();
        Assert.Equal([("01 One.flac", 4L), ("02 Two.flac", 4L)], files.Select(f => (f!["name"]!.GetValue<string>(), f["size"]!.GetValue<long>())));

        async Task<HttpStatusCode> Delete(int file)
        {
            using var res = await _http.DeleteAsync($"/api/encoding/jobs/{files[file]!["job_id"]!.GetValue<long>()}/backup");
            return res.StatusCode;
        }
        Assert.Equal(HttpStatusCode.NoContent, await Delete(0));
        Assert.False(File.Exists(Backup("01 One.flac")));
        Assert.Equal("encoded", File.ReadAllText(Music("01 One.mp3")));
        Assert.Equal("flac", File.ReadAllText(Backup("02 Two.flac")));
        Assert.Single((await Artists())[0]!["albums"]![0]!["files"]!.AsArray());
        Assert.Equal(1, JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/albums/20/encoding"))!["restorable"]!.GetValue<int>());
        Assert.Contains((await Queue())["recent"]!.AsArray(), j => j!["message"]?.GetValue<string>() == Encoder.FromBackup && j["command"] is null); // its input is gone
        Assert.Equal(HttpStatusCode.NotFound, await Delete(0));

        // While the album is being encoded: not now.
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            var running = new EncodeJob { InstanceId = Guid.Parse(id), ArtistId = 2, AlbumId = 20, SourcePath = "x", Status = EncodeStatus.Running };
            db.EncodeJobs.Add(running);
            await db.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.Conflict, await Delete(1));
            Assert.True(File.Exists(Backup("02 Two.flac")));
            db.EncodeJobs.Remove(running);
            await db.SaveChangesAsync();
        }

        // The last one takes its empty folders with it, but not the backup folder.
        Assert.Equal(HttpStatusCode.NoContent, await Delete(1));
        Assert.Empty(await Artists());
        Assert.Empty(Directory.GetFileSystemEntries(_backup));
    }

    // ENC-26
    private async Task<(string Name, bool Lossy, bool FromBackup)[]> Candidates(string id) =>
        [.. JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/encoding/candidates?refresh=true"))!.AsArray().Select(c =>
            (Path.GetFileName(c!["path"]!.GetValue<string>()), c["lossy"]!.GetValue<bool>(), c["from_backup"]!.GetValue<bool>()))];

    private async Task Quality(string format, string quality)
    {
        using var res = await _http.PutAsync("/api/settings/general", JsonContent.Create(new { encoding_format = format, encoding_quality = quality }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task Changing_the_quality_re_encodes_from_the_backup_which_stays_and_restores_once()
    {
        var id = await Lidarr(new { encoding_enabled = true, encoding_backup = true, encoding_format = "mp3", encoding_quality = "320" });
        _trackFiles = TrackFiles(["01 One.flac"]);
        await Post($"/api/instances/{id}/albums/20/encode");
        await Idle();
        _trackFiles = TrackFiles(["01 One.mp3"]);
        Assert.Empty(await Candidates(id));

        await Quality("mp3", "v0");
        Assert.Equal([("01 One.mp3", true, true)], await Candidates(id));
        Assert.Equal(1, (await Post($"/api/instances/{id}/encoding/candidates/encode"))["queued"]!.GetValue<int>());
        var job = (await Idle())["recent"]![0]!;
        Assert.Equal(("done", Encoder.FromBackup), (job["status"]!.GetValue<string>(), job["message"]!.GetValue<string>()));
        Assert.Equal(Backup("01 One.flac"), _ffmpeg.Input);
        Assert.Contains(Backup("01 One.flac"), job["command"]!.GetValue<string>());
        Assert.Equal("flac", File.ReadAllText(Backup("01 One.flac")));
        Assert.False(File.Exists(Backup("01 One.mp3"))); // the 320 file isn't backed up
        Assert.Empty(await Candidates(id));

        // To another extension, with backups off: still from the backup, and the MP3 goes.
        await _http.PutAsync("/api/settings/general", JsonContent.Create(new { encoding_backup = false }));
        await Quality("opus", "192");
        await Post($"/api/instances/{id}/albums/20/encode");
        await Idle();
        Assert.Equal(Backup("01 One.flac"), _ffmpeg.Input);
        Assert.Equal(["01 One.opus"], Directory.GetFiles(_music, "01*").Select(Path.GetFileName));

        Assert.Equal(1, JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/albums/20/encoding"))!["restorable"]!.GetValue<int>());
        Assert.Equal(1, (await Post($"/api/instances/{id}/albums/20/restore"))["restored"]!.GetValue<int>());
        Assert.Equal(["01 One.flac"], Directory.GetFiles(_music, "01*").Select(Path.GetFileName));
        Assert.Equal("flac", File.ReadAllText(Music("01 One.flac")));
        Assert.All((await Queue())["recent"]!.AsArray(), j => Assert.Equal("restored", j!["status"]!.GetValue<string>()));
    }

    [Fact]
    public async Task A_lossy_file_uses_a_lossless_backup_of_its_name_and_is_backed_up_itself_without_one()
    {
        var id = await Lidarr(new { encoding_enabled = true, encoding_backup = true, encoding_format = "mp3", encoding_quality = "v0" });
        _trackFiles = TrackFiles(["03 Three.mp3"]).Replace("\"name\":null", "\"name\":\"MP3-320\"");
        Assert.Equal([("03 Three.mp3", true, false)], await Candidates(id));
        await Quality("flac", "8");
        Assert.Empty(await Candidates(id)); // lossy to lossless gains nothing
        await Quality("mp3", "v0");
        await Post($"/api/instances/{id}/albums/20/encode");
        Assert.Equal("done", (await Idle())["recent"]![0]!["status"]!.GetValue<string>());
        Assert.Equal(Music("03 Three.mp3"), _ffmpeg.Input);
        Assert.Equal("mp3", File.ReadAllText(Backup("03 Three.mp3")));

        // Its original is the 320 file now; a FLAC backup RnHuntarr has no record of is used for another file.
        File.WriteAllText(Music("07 Seven.mp3"), "mp3");
        File.WriteAllText(Backup("07 Seven.flac"), "flac");
        _trackFiles = TrackFiles(["07 Seven.mp3"]).Replace("\"name\":null", "\"name\":\"MP3-320\"");
        Assert.Equal([("07 Seven.mp3", true, true)], await Candidates(id));
        await Post($"/api/instances/{id}/albums/20/encode");
        await Idle();
        Assert.Equal(Backup("07 Seven.flac"), _ffmpeg.Input);
        Assert.Equal("flac", File.ReadAllText(Backup("07 Seven.flac")));
    }

    [Theory]
    [InlineData("a.mp3", "MP3-320", "mp3", "v0", false)]
    [InlineData("a.mp3", "MP3-VBR-V0", "mp3", "v2", true)] // Lidarr calls every VBR file V0
    [InlineData("a.mp3", "MP3-VBR-V0", "mp3", "320", false)]
    [InlineData("a.mp3", "Unknown", "mp3", "320", true)]
    [InlineData("a.flac", "FLAC", "mp3", "320", false)]
    [InlineData("a.m4a", "AAC-320", "aac", "256", false)]
    [InlineData("a.m4a", "AAC-VBR", "aac", "256", true)]
    [InlineData("a.m4a", "ALAC", "aac", "256", false)]
    [InlineData("a.m4a", "ALAC", "alac", "lossless", true)]
    public void Lidarrs_quality_tells_whether_a_file_matches_the_settings(string path, string lidarr, string format, string quality, bool matches) =>
        Assert.Equal(matches, EncodeFormats.Matches(path, lidarr, format, quality));

    [Fact]
    public async Task Refuses_to_queue_while_encoding_is_off_and_validates_the_format()
    {
        var id = await Lidarr(new { });
        Assert.Contains("Settings", (await Post($"/api/instances/{id}/albums/20/encode", HttpStatusCode.Conflict))["error"]!.GetValue<string>());

        using var bad = await _http.PutAsync("/api/settings/general", JsonContent.Create(new { encoding_format = "mp3", encoding_quality = "q8" }));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("encoding_quality", await bad.Content.ReadAsStringAsync());

        using var many = await _http.PutAsync("/api/settings/general", JsonContent.Create(new { encoding_parallel = 15 })); // ENC-15: 1–14
        Assert.Equal(HttpStatusCode.BadRequest, many.StatusCode);
        Assert.Contains("encoding_parallel", await many.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Parallel_audio_encoders_share_the_queue_and_encode_each_file_once()
    {
        _ffmpeg.DelayMs = 500;
        var id = await Lidarr(new { encoding_enabled = true, encoding_format = "mp3", encoding_quality = "320", encoding_parallel = 3 });

        await Post($"/api/instances/{id}/albums/20/encode");
        var q = await Idle();

        Assert.Equal(5, _ffmpeg.Calls); // 01, 02, 04, 05 and the broken 06: none twice
        Assert.InRange(_ffmpeg.Max, 2, 3);
        var outcomes = Outcomes(q);
        Assert.All(new[] { "01 One.flac", "02 Two.flac", "05 Five.m4a" }, f => Assert.Equal("done", outcomes[f]));
        Assert.Equal("failed", outcomes["06 Six.flac"]);
    }

    [Fact]
    public async Task A_paused_queue_waits_and_cancel_empties_it_without_touching_files()
    {
        var id = await Lidarr(new { encoding_enabled = true, encoding_backup = true });
        await Post("/api/encoding/pause", HttpStatusCode.NoContent);
        await Post($"/api/instances/{id}/albums/20/encode");
        await Task.Delay(300);

        var q = await Queue();
        Assert.True(q["paused"]!.GetValue<bool>());
        Assert.Equal(5, q["queued"]!.GetValue<int>());
        // ENC-12: paged, 2 a page, in queue order
        string[] Page(JsonNode n, string list) => n[list]!.AsArray().Select(j => Path.GetFileName(j!["source_path"]!.GetValue<string>())).ToArray();
        var page2 = JsonNode.Parse(await _http.GetStringAsync("/api/encoding/queue?limit=2&active_page=2"))!;
        Assert.Equal(["04 Four.m4a", "05 Five.m4a"], Page(page2, "active")); // 01, 02 | 04, 05 | 06 (not the .mp3)
        Assert.Equal(5, page2["queued"]!.GetValue<int>());
        Assert.All(page2["active"]!.AsArray(), j => Assert.Equal(new FileInfo(j!["source_path"]!.GetValue<string>()).Length, j["size_before"]!.GetValue<long>())); // ENC-19
        Assert.Equal(5, (await Post("/api/encoding/cancel"))["cancelled"]!.GetValue<int>());
        await Post("/api/encoding/resume", HttpStatusCode.NoContent);

        Assert.All(Outcomes(await Idle()).Values, s => Assert.Equal("cancelled", s));
        Assert.Equal("flac", File.ReadAllText(Music("01 One.flac")));
        using var clear = await _http.DeleteAsync("/api/encoding/finished");
        Assert.Equal(5, JsonNode.Parse(await clear.Content.ReadAsStringAsync())!["deleted"]!.GetValue<int>());
    }

    [Fact] // ENC-42
    public async Task Originals_of_several_albums_are_restored_together_but_not_of_one_being_encoded()
    {
        var id = await Lidarr(new { encoding_enabled = true, encoding_backup = true, encoding_format = "mp3", encoding_quality = "320" });
        _trackFiles = TrackFiles(["01 One.flac", "02 Two.flac", "-", "-", "05 Five.m4a"]);
        await Post($"/api/instances/{id}/albums/20/encode");
        await Idle();
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var jobs = db.EncodeJobs.Where(j => j.BackupPath != null).ToList().ToDictionary(j => Path.GetFileName(j.SourcePath));
        jobs["02 Two.flac"].AlbumId = 21; // as if of another album, where something encodes
        db.EncodeJobs.Add(new() { InstanceId = Guid.Parse(id), ArtistId = 2, AlbumId = 21, SourcePath = "x", Status = EncodeStatus.Running });
        await db.SaveChangesAsync();
        async Task<(HttpStatusCode, JsonNode)> Restore(object body)
        {
            using var res = await _http.PostAsJsonAsync("/api/encoding/restore", body);
            return (res.StatusCode, JsonNode.Parse(await res.Content.ReadAsStringAsync())!);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await Restore(new { })).Item1);
        var (status, answer) = await Restore(new { job_ids = new[] { jobs["01 One.flac"].Id, jobs["02 Two.flac"].Id, 99999 } });
        Assert.Equal((HttpStatusCode.Conflict, 1), (status, answer["restored"]!.GetValue<int>()));
        Assert.StartsWith("Restored 1, but not the rest. This album is being encoded.", answer["error"]!.GetValue<string>());
        Assert.Equal("flac", File.ReadAllText(Music("01 One.flac")));
        Assert.False(File.Exists(Music("02 Two.flac")));
    }

    [Fact] // ENC-37
    public async Task Chosen_originals_of_an_album_are_restored_with_one_rescan()
    {
        var id = await Lidarr(new { encoding_enabled = true, encoding_backup = true, encoding_format = "mp3", encoding_quality = "320" });
        _trackFiles = TrackFiles(["01 One.flac", "02 Two.flac", "-", "-", "05 Five.m4a"]);
        await Post($"/api/instances/{id}/albums/20/encode");
        await Idle();
        var files = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/backups"))![0]!["albums"]![0]!["files"]!.AsArray()
            .ToDictionary(f => f!["name"]!.GetValue<string>(), f => f!["job_id"]!.GetValue<long>());
        async Task<(HttpStatusCode, int?)> Restore(object body)
        {
            using var res = await _http.PostAsJsonAsync($"/api/instances/{id}/albums/20/restore", body);
            return (res.StatusCode, JsonNode.Parse(await res.Content.ReadAsStringAsync())!["restored"]?.GetValue<int>());
        }
        int Rescans() => _app.Arr.Requests.Count(r => r.Method == HttpMethod.Post && r.Body!.Contains("RescanFolders"));
        for (var i = 0; i < 100 && Rescans() == 0; i++) await Task.Delay(50); // the encodes' own
        var before = Rescans();

        Assert.Equal((HttpStatusCode.BadRequest, null), await Restore(new { ids = new[] { 1 } })); // not taken for all
        Assert.Equal((HttpStatusCode.OK, 0), await Restore(new { job_ids = Array.Empty<long>() }));
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            var running = new EncodeJob { InstanceId = Guid.Parse(id), ArtistId = 2, AlbumId = 20, SourcePath = "x", Status = EncodeStatus.Running };
            db.EncodeJobs.Add(running);
            await db.SaveChangesAsync();
            Assert.Equal((HttpStatusCode.Conflict, 0), await Restore(new { job_ids = new[] { files["01 One.flac"] } }));
            db.EncodeJobs.Remove(running);
            await db.SaveChangesAsync();
        }
        Assert.Equal(before, Rescans());

        Assert.Equal((HttpStatusCode.OK, 2), await Restore(new { job_ids = new[] { files["01 One.flac"], files["02 Two.flac"] } }));
        Assert.Equal(before + 1, Rescans());
        Assert.Equal(["flac", "flac"], new[] { "01 One.flac", "02 Two.flac" }.Select(f => File.ReadAllText(Music(f))));
        Assert.False(File.Exists(Music("01 One.mp3")));
        Assert.True(File.Exists(Music("05 Five.mp3"))); // not asked for
        Assert.True(File.Exists(Backup("05 Five.m4a")));
    }

    [Fact] // ENC-36
    public async Task The_queue_is_filtered_by_name_kind_and_status_and_cancel_goes_by_the_same_filter()
    {
        var id = await Lidarr(new { encoding_enabled = true, encoding_backup = false });
        await Post("/api/encoding/pause", HttpStatusCode.NoContent);
        await Post($"/api/instances/{id}/albums/20/encode");
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            EncodeJob Job(ArrApp app, string path, string format) => new() { InstanceId = Guid.Parse(id), App = app, SourcePath = path, Format = format, Quality = "", Status = EncodeStatus.Held, CreatedAt = DateTime.UtcNow };
            db.EncodeJobs.AddRange(Job(ArrApp.Sonarr, "/tv/Show/a.mkv", "mp4"), Job(ArrApp.Sonarr, "/tv/Show/b.mkv", "subtitles"), Job(ArrApp.Radarr, "/movies/Film/c.mkv", "audio"));
            await db.SaveChangesAsync();
        }
        async Task<(int Matching, string Files)> Find(string query)
        {
            var q = JsonNode.Parse(await _http.GetStringAsync("/api/encoding/queue?" + query))!;
            Assert.Equal((5, 3), (q["queued"]!.GetValue<int>(), q["held"]!.GetValue<int>())); // the counts are of the whole queue
            return (q["matching"]!.GetValue<int>(), string.Join(" ", q["active"]!.AsArray().Select(j => Path.GetFileNameWithoutExtension(j!["source_path"]!.GetValue<string>()).Split(' ')[0])));
        }
        Assert.Equal((8, "01 02"), await Find("limit=2"));
        Assert.Equal((2, "05"), await Find("q=.M4A&limit=1&active_page=2"));
        Assert.Equal((2, "a b"), await Find("q=show"));
        Assert.Equal((5, "01 02 04 05 06"), await Find("kind=music"));
        Assert.Equal((1, "a"), await Find("kind=episodes")); // not the removal
        Assert.Equal((0, ""), await Find("kind=movies"));
        Assert.Equal((1, "c"), await Find("kind=audio&status=held"));
        foreach (var bad in new[] { "kind=nope", "status=done" })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync("/api/encoding/queue?" + bad)).StatusCode);
            await Post("/api/encoding/cancel?" + bad, HttpStatusCode.BadRequest);
        }

        Assert.Equal(1, (await Post("/api/encoding/cancel?q=show&kind=subtitles"))["cancelled"]!.GetValue<int>());
        Assert.Equal(7, (await Queue())["matching"]!.GetValue<int>());

        // the running one too, and only it
        _ffmpeg.DelayMs = 60_000;
        await Post("/api/encoding/resume", HttpStatusCode.NoContent);
        for (var i = 0; i < 100 && _ffmpeg.Calls == 0; i++) await Task.Delay(50);
        await Post("/api/encoding/pause", HttpStatusCode.NoContent);
        Assert.Equal(1, (await Post("/api/encoding/cancel?status=running"))["cancelled"]!.GetValue<int>());
        for (var i = 0; i < 100 && (await Queue())["running"]!.GetValue<int>() > 0; i++) await Task.Delay(50);
        Assert.Equal(6, (await Queue())["matching"]!.GetValue<int>());
        Assert.Equal("cancelled", Outcomes(await Queue())["01 One.flac"]);
    }

    [Fact] // ENC-33
    public async Task One_job_can_be_cancelled_waiting_held_or_running()
    {
        var id = await Lidarr(new { encoding_enabled = true, encoding_backup = false });
        await Post("/api/encoding/pause", HttpStatusCode.NoContent);
        await Post($"/api/instances/{id}/albums/20/encode");
        var jobs = (await Queue())["active"]!.AsArray().ToDictionary(j => Path.GetFileName(j!["source_path"]!.GetValue<string>()), j => j!["id"]!.GetValue<long>());
        await Post($"/api/encoding/jobs/{jobs["02 Two.flac"]}/cancel", HttpStatusCode.NoContent);
        await Post($"/api/encoding/jobs/{jobs["04 Four.m4a"]}/hold", HttpStatusCode.NoContent);
        await Post($"/api/encoding/jobs/{jobs["04 Four.m4a"]}/cancel", HttpStatusCode.NoContent);
        Assert.Equal((3, 0), ((await Queue())["queued"]!.GetValue<int>(), (await Queue())["held"]!.GetValue<int>()));
        await Post($"/api/encoding/jobs/{jobs["02 Two.flac"]}/cancel", HttpStatusCode.Conflict); // already is
        await Post("/api/encoding/jobs/99999/cancel", HttpStatusCode.NotFound);

        _ffmpeg.DelayMs = 60_000; // 01 is stopped while it runs, and the rest go on
        await Post("/api/encoding/resume", HttpStatusCode.NoContent);
        for (var i = 0; i < 100 && _ffmpeg.Calls == 0; i++) await Task.Delay(50);
        _ffmpeg.DelayMs = 0;
        await Post($"/api/encoding/jobs/{jobs["01 One.flac"]}/cancel", HttpStatusCode.NoContent);
        var outcomes = Outcomes(await Idle());
        Assert.Equal(["cancelled", "cancelled", "cancelled", "done"], new[] { "01 One.flac", "02 Two.flac", "04 Four.m4a", "05 Five.m4a" }.Select(f => outcomes[f]));
        Assert.Equal("flac", File.ReadAllText(Music("01 One.flac")));
    }

    [Fact]
    public async Task Auto_encode_queues_albums_lidarr_imported_since_it_was_turned_on()
    {
        var watcher = await _app.Stopped<RnHuntarr.Arr.HistoryWatcher>(); // only the test looks
        await Lidarr(new { encoding_enabled = true, encoding_auto = true });
        await Post("/api/encoding/pause", HttpStatusCode.NoContent);

        await watcher.Check(CancellationToken.None); // the first look only notes the time: the back catalogue isn't queued
        Assert.DoesNotContain(_app.Arr.Requests, r => r.Url.Contains("history/since"));
        await watcher.Check(CancellationToken.None);

        Assert.Contains(_app.Arr.Requests, r => r.Url.Contains("history/since"));
        Assert.DoesNotContain(_app.Arr.Requests, r => r.Url.Contains("albumId=21")); // a grab imports nothing
        Assert.Equal(4, (await Queue())["queued"]!.GetValue<int>());
    }
}
