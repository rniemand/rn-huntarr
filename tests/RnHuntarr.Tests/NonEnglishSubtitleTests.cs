using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Subtitles;
using RnHuntarr.Transcode;
using RnHuntarr.Watch;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>SUBS-07..12: which files have non-English subtitles or audio, and removing those without harming the file.</summary>
public sealed class NonEnglishSubtitleTests : IAsyncLifetime
{
    /// <summary>A "video" is a text: its subtitle languages, comma separated, after a | its audio ones ("eng*": a commentary), else English. "short" in the name: the tool leaves an unfinished file. "ita": a subtitle that runs on after the film.</summary>
    private sealed class FakeFfmpeg() : Ffmpeg(new ConfigurationBuilder().Build())
    {
        public override Task<MediaProbe> Probe(string path, CancellationToken ct)
        {
            var text = File.ReadAllText(path);
            var parts = text.TrimStart('!').Split('|');
            return Task.FromResult(new MediaProbe(text.StartsWith('!') ? 100 : text.Contains("ita") ? 1300 : 1000, [new(0, "video", "h264"),
                .. parts[0].Split(',', StringSplitOptions.RemoveEmptyEntries).Select((l, i) => new MediaStream(i + 2, "subtitle", "subrip", Language: l == "-" ? null : l)),
                .. (parts.Length > 1 ? parts[1] : "eng").Split(',').Select((l, i) => new MediaStream(i + 20, "audio", "aac", Language: l == "-" ? null : l.TrimEnd('*'), Extra: l.EndsWith('*')))]));
        }
        public override async Task<MediaDetails> Details(string path, CancellationToken ct) => new(null, 60, 1000, [.. (await Probe(path, ct)).Streams
            .Select(s => new TrackDetails(s.Type, s.Codec ?? "", null, s.Language, null, false, false, false, s.Extra, 0, 0, 0, 0, "", 2, null, 48000, 0))]);
        public override Task<double?> VideoEnd(string path, double from, CancellationToken ct) => Task.FromResult<double?>(File.ReadAllText(path).StartsWith('!') ? 99 : 999);
        public int Started; // SUBS-13
        public TaskCompletionSource Go = Done();
        private static TaskCompletionSource Done() { var t = new TaskCompletionSource(); t.SetResult(); return t; }
        public override async Task RemoveTracks(string path, string output, bool mkv, bool audio, MediaProbe probe, IReadOnlyList<int> tracks, Action<double> progress, CancellationToken ct)
        {
            var parts = File.ReadAllText(path).Split('|');
            var part = audio ? 1 : 0;
            parts[part] = string.Join(',', parts[part].Split(',').Where((_, i) => !tracks.Contains(i + (audio ? 20 : 2))));
            Interlocked.Increment(ref Started);
            await Go.Task.WaitAsync(ct);
            File.WriteAllText(output, (path.Contains("short") ? "!" : "") + string.Join('|', parts));
        }
    }

    private readonly string _media = Directory.CreateTempSubdirectory("rnh-nonen-").FullName;
    private readonly FakeFfmpeg _ffmpeg = new();
    private readonly TestApp _app;
    private readonly HttpClient _http;
    private readonly Dictionary<int, (string Path, string Subtitles)> _movies;
    private readonly Dictionary<int, string> _audio = new() { [1] = "eng" };
    private string _radarr = "";

    public NonEnglishSubtitleTests()
    {
        _app = new(s => s.Replace(ServiceDescriptor.Singleton<Ffmpeg>(_ffmpeg)));
        _http = _app.Api();
        _movies = new()
        {
            [1] = (Write("Many/Many.mkv", "fre,eng,-,ger"), "fre/eng/ger"),
            [2] = (Write("English/English.mkv", "eng,-"), "eng/und"),
            [3] = (Write("Beside/Beside.avi", ""), ""),
            [4] = (Write("short/short.mkv", "fre,eng"), "fre/eng"),
            [5] = (Write("Old/Old.avi", "fre"), "fre"),
        };
        foreach (var file in new[] { "Beside.fr.forced.srt", "Beside.en.srt", "Beside.srt", "Beside.hi.srt", "Beside.de.sub", "Beside.de.idx", "Beside.Extended.fr.srt", "Beside.Extended.mkv" })
            Write($"Beside/{file}", "x");
        object Movie(int id) => new { id, title = $"M{id}", year = 2020, tmdbId = 600 + id, hasFile = true, movieFile = Item(id) };
        object Item(int id) => new { id = id * 10, movieId = id, path = _movies[id].Path, size = 5, mediaInfo = new { subtitles = _movies[id].Subtitles, audioLanguages = _audio.GetValueOrDefault(id) } };
        _app.Arr.Respond = (path, _) => Task.FromResult(path switch
        {
            "movie" => Json(JsonSerializer.Serialize(_movies.Keys.Select(Movie))),
            "command" => Json("""{"id": 9, "status": "queued"}"""),
            "command/9" => Json("""{"id": 9, "status": "completed"}"""),
            _ when path.StartsWith("movie/") => Json(JsonSerializer.Serialize(Movie(int.Parse(path[6..])))),
            _ when path.StartsWith("moviefile/") && _movies.ContainsKey(int.Parse(path[10..]) / 10) => Json(JsonSerializer.Serialize(Item(int.Parse(path[10..]) / 10))),
            _ => Status(HttpStatusCode.NotFound),
        });
    }

    public async Task InitializeAsync()
    {
        using var res = await _http.PostAsync("/api/apps/radarr/instances", JsonContent.Create(new { api_url = "http://arr:1", api_key = "0123456789abcdef0123456789abcdef" }));
        _radarr = $"/api/instances/{JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]}";
    }
    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        Directory.Delete(_media, true);
    }

    private string Write(string path, string text)
    {
        var full = Path.Combine(_media, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    private async Task<string> Listed(string kind = "subtitles") => string.Join(' ', (await _http.GetFromJsonAsync<JsonNode>($"{_radarr}/non-english-{kind}"))!["files"]!.AsArray()
        .Select(f => $"{f!["title"]}:{string.Join('+', f["remove"]!.AsArray())}"));

    private Task<int> Queue(params int[] files) => Queue("subtitles", files);
    private async Task<int> Queue(string kind, int[] files)
    {
        using var res = await _http.PostAsJsonAsync($"{_radarr}/non-english-{kind}/remove", new { file_ids = files });
        return (int)JsonNode.Parse(await res.Content.ReadAsStringAsync())!["queued"]!;
    }

    private async Task<string> Statuses() => string.Join(' ', (await _http.GetFromJsonAsync<JsonArray>($"{_radarr}/non-english-subtitles/removals"))!
        .OrderBy(r => (int)r!["file_id"]!).Select(r => $"{r!["file_id"]}:{r["status"]}"));

    private async Task<(string Status, string? Error)> Remove(int file, string kind = "subtitles")
    {
        Assert.Equal(1, await Queue(kind, [file]));
        for (var i = 0; i < 200; i++)
        {
            var removal = (await _http.GetFromJsonAsync<JsonArray>($"{_radarr}/non-english-{kind}/removals"))!.Single(r => (int)r!["file_id"]! == file)!;
            if ((string)removal["status"]! is var status and ("done" or "failed")) return (status, (string?)removal["error"]);
            await Task.Delay(25);
        }
        throw new TimeoutException();
    }

    [Fact]
    public async Task Only_the_non_english_ones_go_and_the_file_leaves_the_list()
    {
        Assert.Equal("M1:fr+de M3:de+fr M4:fr M5:fr", await Listed());

        Assert.Equal(("done", null), await Remove(10));
        Assert.Equal("eng,-", File.ReadAllText(_movies[1].Path)); // the one without a language stays
        Assert.Equal("M3:de+fr M4:fr M5:fr", await Listed());

        Assert.Equal(("done", null), await Remove(30)); // beside an .avi: the video itself isn't written
        Assert.Equal(["Beside.Extended.fr.srt", "Beside.Extended.mkv", "Beside.avi", "Beside.en.srt", "Beside.hi.srt", "Beside.srt"],
            Directory.GetFiles(Path.Combine(_media, "Beside")).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        for (var i = 0; i < 200 && !_app.Arr.Requests.Any(r => r.Url.EndsWith("/command")); i++) await Task.Delay(25);
        Assert.Contains("RescanMovie", _app.Arr.Requests.First(r => r.Url.EndsWith("/command")).Body);
    }

    [Fact]
    public async Task Several_are_jobs_that_can_be_paused_held_and_cancelled_also_with_encoding_off()
    {
        await _http.PostAsync("/api/encoding/pause", null);
        Assert.Equal(3, await Queue(10, 40, 50, 990, 10)); // 990: gone from Radarr
        Assert.Equal(0, await Queue(10)); // already waiting
        Assert.Equal("10:queued 40:queued 50:queued", await Statuses());
        var queue = (await _http.GetFromJsonAsync<JsonNode>("/api/encoding/queue"))!;
        Assert.Null(queue["active"]![0]!["command"]); // not known before it looks in the file
        Assert.Equal((3, "subtitles", _movies[1].Path), ((int)queue["queued"]!, (string)queue["active"]![0]!["format"]!, (string)queue["active"]![0]!["source_path"]!));
        var movies = (await _http.GetFromJsonAsync<JsonArray>($"{_radarr}/movies"))!;
        Assert.All(movies, m => Assert.Null(m!["encoding"])); // the library doesn't say it's being encoded

        using var hold = await _http.PostAsync($"/api/encoding/jobs/{queue["active"]![0]!["id"]}/hold", null);
        Assert.Equal(HttpStatusCode.NoContent, hold.StatusCode);
        await _http.PostAsync("/api/encoding/resume", null);
        for (var i = 0; i < 200 && await Statuses() != "10:held 40:failed 50:failed"; i++) await Task.Delay(25);
        Assert.Equal("10:held 40:failed 50:failed", await Statuses());
        Assert.Equal("fre,eng,-,ger", File.ReadAllText(_movies[1].Path));

        await _http.PostAsync("/api/encoding/cancel", null);
        Assert.Equal("40:failed 50:failed", await Statuses());
        Assert.Equal(("done", null), await Remove(10)); // and can be asked for again
        var last = (await _http.GetFromJsonAsync<JsonNode>("/api/encoding/history?status=done"))!["items"]![0]!;
        Assert.Equal("2 non-English subtitles removed.", (string)last["message"]!);
        var temp = Path.Combine(Path.GetDirectoryName(_movies[1].Path)!, ".Many.mkv.rnh-subs.tmp");
        Assert.Equal(EncodeFormats.CommandLine("mkvmerge", ["--output", temp, "--subtitle-tracks", "!2,5", _movies[1].Path]), (string)last["command"]!);

        // ENC-16: the report has them by kind, also once cleared from History; the failures only until then.
        async Task<JsonNode> Report(string query = "") => (await _http.GetFromJsonAsync<JsonNode>("/api/encoding/report" + query))!;
        var report = await Report("?days=7");
        var kind = report["kinds"]!.AsArray().Single()!;
        Assert.Equal(("subtitles", 1, 2, 2), ((string)kind["kind"]!, (int)kind["files"]!, (int)kind["failed"]!, (int)kind["tracks"]!));
        Assert.Equal(_movies[1].Path, (string)report["biggest"]!.AsArray().Single()!["source_path"]!);
        Assert.Equal(2, report["failures"]!.AsArray().Sum(f => (int)f!["files"]!));
        await _http.DeleteAsync("/api/encoding/finished");
        Assert.Equal(0, (int)(await _http.GetFromJsonAsync<JsonNode>("/api/encoding/history"))!["total"]!);
        kind = (await Report())["kinds"]!.AsArray().Single()!;
        Assert.Equal((1, 0, 2), ((int)kind["files"]!, (int)kind["failed"]!, (int)kind["tracks"]!));
    }

    [Fact] // SUBS-13
    public async Task Several_run_at_once_but_never_two_on_one_file()
    {
        using (var many = await _http.PutAsJsonAsync("/api/settings/general", new { removal_subtitles_parallel = 5 }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, many.StatusCode);
            Assert.Contains("removal_subtitles_parallel", await many.Content.ReadAsStringAsync());
        }
        using (var four = await _http.PutAsJsonAsync("/api/settings/general", new { removal_subtitles_parallel = 2, removal_audio_parallel = 2 })) Assert.Equal(HttpStatusCode.OK, four.StatusCode);
        foreach (var id in new[] { 6, 7, 8 }) (_movies[id], _audio[id]) = ((Write($"P{id}/P{id}.mkv", "eng,fre|jpn,eng"), "eng/fre"), "jpn/eng");
        (_movies[9], _audio[9]) = ((Write("P9/P9.mkv", "eng|jpn,eng"), "eng"), "jpn/eng");
        await Listed();
        await Listed("audio");
        _ffmpeg.Go = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await _http.PostAsync("/api/encoding/pause", null);
        Assert.Equal(3, await Queue(60, 70, 80));
        Assert.Equal(2, await Queue("audio", [60, 90])); // 60 has to wait for its subtitles, and doesn't hold up 90
        await _http.PostAsync("/api/encoding/resume", null);

        for (var i = 0; i < 200 && Volatile.Read(ref _ffmpeg.Started) < 3; i++) await Task.Delay(25);
        await Task.Delay(300); // long enough for a third of a kind, or 60's audio, to have started
        Assert.Equal(3, _ffmpeg.Started);
        Assert.Equal("60:running 70:running 80:queued", await Statuses()); // each kind has its own number

        _ffmpeg.Go.SetResult();
        for (var i = 0; i < 400 && (await _http.GetFromJsonAsync<JsonNode>("/api/encoding/queue"))!["active"]!.AsArray().Count > 0; i++) await Task.Delay(25); // reading the file meanwhile would be in the way of its replacement
        Assert.Equal("eng|eng", File.ReadAllText(_movies[6].Path));
        for (var i = 0; i < 200 && await Statuses() != "60:done 70:done 80:done"; i++) await Task.Delay(25);
        Assert.Equal("60:done 70:done 80:done", await Statuses());
        Assert.Equal("M1:fr+de M3:de+fr M4:fr M5:fr", await Listed()); // none came back to the list
    }

    [Fact]
    public async Task The_original_stays_when_the_new_file_is_not_right_or_cannot_be_made()
    {
        var (status, error) = await Remove(40);
        Assert.Equal("failed", status);
        Assert.Contains("the original was kept", error);
        Assert.Equal("fre,eng", File.ReadAllText(_movies[4].Path));
        Assert.Single(Directory.GetFiles(Path.Combine(_media, "short"))); // nothing left behind

        (status, error) = await Remove(50);
        Assert.Equal("failed", status);
        Assert.Contains(".avi", error);
        Assert.Equal("fre", File.ReadAllText(_movies[5].Path));
        Assert.Contains("M4:fr M5:fr", await Listed());
    }

    [Fact]
    public async Task Audio_goes_only_where_the_film_can_also_be_heard_in_english()
    {
        void Movie(int id, string tracks, string audio) => (_movies[id], _audio[id]) = ((Write($"A{id}/A{id}.mkv", tracks), "eng"), audio);
        Movie(6, "eng,fre|jpn,eng,-,eng*", "jpn/eng/und");
        Movie(7, "eng|jpn", "jpn");
        Movie(8, "eng|jpn,eng*", "jpn/eng"); // Radarr can't tell that the English is a commentary
        Movie(9, "eng|eng,-", "eng/und");
        Assert.Equal("M6:ja M8:ja", await Listed("audio"));

        Assert.Equal(("done", null), await Remove(60, "audio"));
        Assert.Equal("eng,fre|eng,-,eng*", File.ReadAllText(_movies[6].Path)); // its subtitles stay
        Assert.Equal("M8:ja", await Listed("audio"));
        Assert.Equal("[]", (await _http.GetFromJsonAsync<JsonArray>($"{_radarr}/non-english-subtitles/removals"))!.ToJsonString());

        foreach (var id in new[] { 7, 8 })
        {
            var (status, error) = await Remove(id * 10, "audio");
            Assert.Equal("failed", status);
            Assert.Contains("no English audio", error);
        }
        Assert.Equal("eng|jpn,eng*", File.ReadAllText(_movies[8].Path));
    }

    private async Task Set(object settings) => (await _http.PutAsJsonAsync("/api/settings/general", settings)).EnsureSuccessStatusCode();
    private async Task<HttpStatusCode> Restore(int job) => (await _http.PostAsync($"/api/encoding/jobs/{job}/restore", null)).StatusCode;
    private string[] Hidden(string folder) => [.. Directory.GetFiles(Path.Combine(_media, folder), "*.rnh-original").Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal)];

    [Fact] // SUBS-17
    public async Task The_languages_to_keep_are_a_setting_and_what_was_confirmed_counts()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PutAsJsonAsync("/api/settings/general", new { keep_languages = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PutAsJsonAsync("/api/settings/general", new { keep_languages = "English, Klingonese" })).StatusCode);
        await Set(new { keep_languages = "English, French" });
        (_movies[6], _audio[6]) = ((Write("A6/A6.mkv", "|jpn,fre"), ""), "jpn/fre");
        Assert.Equal("M1:de M3:de", await Listed());
        Assert.Equal("M6:ja", await Listed("audio"));

        await _http.PostAsync("/api/encoding/pause", null);
        Assert.Equal(1, await Queue(10));
        await Set(new { keep_languages = "English" }); // French was to stay when this was asked
        await _http.PostAsync("/api/encoding/resume", null);
        for (var i = 0; i < 200 && Now() != "fre,eng,-"; i++) await Task.Delay(25);
        Assert.Equal("fre,eng,-", File.ReadAllText(_movies[1].Path));

        string? Now() { try { return File.ReadAllText(_movies[1].Path); } catch (IOException) { return null; } } // for a moment there is no file: the old one moves away before the new one comes
    }

    [Fact] // SUBS-20
    public async Task Originals_are_kept_for_a_while_and_can_be_put_back_the_last_first()
    {
        await Set(new { removal_keep_days = 3 });
        Write("Many/Many.fr.srt", "beside");
        _audio[1] = "eng/jpn";
        File.WriteAllText(_movies[1].Path, "fre,eng|eng,jpn");
        Assert.Equal("done", (await Remove(10)).Status);
        Assert.Equal("done", (await Remove(10, "audio")).Status);
        Assert.Equal("eng|eng", File.ReadAllText(_movies[1].Path));
        Assert.False(File.Exists(Path.Combine(_media, "Many/Many.fr.srt")));
        Assert.Equal([".Many.fr.srt.1.rnh-original", ".Many.mkv.1.rnh-original", ".Many.mkv.2.rnh-original"], Hidden("Many"));

        Assert.Equal(HttpStatusCode.Conflict, await Restore(1)); // the audio went after it
        Assert.Equal(HttpStatusCode.NoContent, await Restore(2));
        Assert.Equal("eng|eng,jpn", File.ReadAllText(_movies[1].Path));
        Assert.Equal(HttpStatusCode.NoContent, await Restore(1));
        Assert.Equal("fre,eng|eng,jpn", File.ReadAllText(_movies[1].Path));
        Assert.Equal("beside", File.ReadAllText(Path.Combine(_media, "Many/Many.fr.srt")));
        Assert.Empty(Hidden("Many"));
        Assert.Equal(HttpStatusCode.Conflict, await Restore(1)); // once

        // both at once, in the right order
        Assert.Equal("done", (await Remove(10)).Status);
        Assert.Equal("done", (await Remove(10, "audio")).Status);
        (await _http.PostAsJsonAsync("/api/encoding/restore", new { job_ids = new[] { 3, 4 } })).EnsureSuccessStatusCode();
        Assert.Equal("fre,eng|eng,jpn", File.ReadAllText(_movies[1].Path));

        // replaced since: the new file stays
        Assert.Equal("done", (await Remove(10)).Status);
        File.WriteAllText(_movies[1].Path, "an upgrade");
        Assert.Equal(HttpStatusCode.Conflict, await Restore(5));
        Assert.Equal("an upgrade", File.ReadAllText(_movies[1].Path));

        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<RnHuntarr.Data.HuntarrDb>();
        Task<int> Prune(int days) => TrackRemover.Prune(db, new FakeTimeProvider(DateTimeOffset.UtcNow.AddDays(days)), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, default);
        Assert.Equal(0, await Prune(2));
        Assert.NotEmpty(Hidden("Many"));
        Assert.Equal(1, await Prune(4));
        Assert.Empty(Hidden("Many"));
        Assert.Equal("an upgrade", File.ReadAllText(_movies[1].Path));
    }

    [Fact]
    public void A_commentary_is_told_by_its_flag_or_name()
    {
        var probe = Ffmpeg.ParseProbe("""
            {"streams": [{"index": 0, "codec_type": "audio", "tags": {"title": "Surround 5.1"}, "disposition": {"comment": 0}},
              {"index": 1, "codec_type": "audio", "disposition": {"comment": 1}}, {"index": 2, "codec_type": "audio", "tags": {"title": "Director's Commentary"}},
              {"index": 3, "codec_type": "audio", "disposition": {"visual_impaired": 1}}]}
            """);
        Assert.Equal([false, true, true, true], probe.Streams.Select(s => s.Extra));
    }

    [Fact]
    public async Task A_subtitle_that_runs_on_after_the_film_can_be_removed()
    {
        _movies[6] = (Write("Late/Late.mkv", "ita,eng"), "ita/eng");
        _movies[7] = (Write("Late/short.mkv", "ita,eng"), "ita/eng");
        Assert.Equal("done", (await Remove(60)).Status);
        Assert.Equal("eng", File.ReadAllText(_movies[6].Path));
        Assert.Equal("failed", (await Remove(70)).Status); // still told from an unfinished file
        Assert.Equal("ita,eng", File.ReadAllText(_movies[7].Path));
    }

    [Fact]
    public void A_new_file_must_have_everything_else()
    {
        MediaStream sub = new(3, "subtitle", "subrip", Language: "fre"), english = new(4, "subtitle", "subrip", Language: "eng");
        MediaStream video = new(0, "video", "hevc", Default: true, DolbyVision: 1), one = new(1, "audio", "aac", Language: "eng"), two = new(2, "audio", "ac3", Language: "fre");
        MediaStream cover = new(5, "video", "mjpeg", Picture: true), font = new(6, "attachment", "ttf");
        MediaProbe before = new(1000, [video, one, two, sub, english, cover, font]);
        string? Lost(params MediaStream[] left) => TrackRemover.Lost(before, [sub], new(1000.4, [.. left]), mkv: true);
        Assert.Null(Lost(video, one, two, english with { Index = 3 }, font, cover));
        Assert.Equal("its audio", Lost(video, one, english, cover, font));
        Assert.Equal("its subtitle", Lost(video, one, two, cover, font));
        Assert.Equal("its subtitle", Lost(video, one, two, english with { Default = true }, cover, font));
        Assert.Equal("its video", Lost(video with { DolbyVision = null }, one, two, english, cover, font));
        Assert.Equal("its video", Lost(video, one, two, english, cover with { Picture = false }, font));
        Assert.Equal("its attachment", Lost(video, one, two, english, cover));
        // audio removed: mkvmerge's own word for a subtitle's language is no loss, a subtitle less is, and so is the wrong audio gone
        MediaStream chinese = sub with { Language = "cmn" };
        MediaProbe both = new(1000, [video, one, two, chinese, english]);
        string? Without(params MediaStream[] left) => TrackRemover.Lost(both, [two], new(1000, [.. left]), mkv: true);
        Assert.Null(Without(video, one, chinese with { Language = "chi" }, english with { Language = "spa" }));
        Assert.Equal("its subtitle", Without(video, one, english));
        Assert.Equal("its audio", Without(video, one with { Language = "fre" }, chinese, english));
        Assert.Equal("its length: 0:15:00 instead of 0:16:40", TrackRemover.Lost(before, [sub], new(900, [video, one, two, english, cover, font]), mkv: true));
    }

    [Theory]
    [InlineData("eng", false), InlineData("en-GB", false), InlineData("und", false), InlineData("", false), InlineData(null, false), InlineData("fre", true), InlineData("pt-BR", true), InlineData("fil", true)]
    public void Only_a_known_other_language_counts(string? language, bool foreign) => Assert.Equal(foreign, SubtitleFiles.Unwanted(language, ["en"]));

    [Fact] // SUBS-22
    public async Task Kept_originals_are_listed_and_can_go_sooner()
    {
        await Set(new { removal_keep_days = 3 });
        Write("Many/Many.fr.srt", "beside");
        Assert.Equal("done", (await Remove(10)).Status);
        var kept = (await _http.GetFromJsonAsync<JsonArray>("/api/encoding/originals"))!.First(k => (string)k!["name"]! == "Many.mkv")!;
        Assert.Equal(("subtitles", 13 + 6), ((string)kept["kind"]!, (int)kept["size"]!)); // the video and the file beside it
        Assert.InRange(DateTimeOffset.Parse((string)kept["until"]!), DateTimeOffset.UtcNow.AddDays(2.9), DateTimeOffset.UtcNow.AddDays(3.1));

        Assert.Equal(HttpStatusCode.Conflict, (await _http.DeleteAsync($"/api/encoding/jobs/{kept["id"]}/backup")).StatusCode);
        async Task<HttpStatusCode> Delete() => (await _http.PostAsJsonAsync("/api/encoding/originals/delete", new { job_ids = new[] { (long)kept["id"]! } })).StatusCode;
        File.Move(_movies[1].Path, _movies[1].Path + ".away");
        Assert.Equal(HttpStatusCode.Conflict, await Delete()); // perhaps the only copy
        Assert.Equal(2, Hidden("Many").Count());
        File.Move(_movies[1].Path + ".away", _movies[1].Path);
        Assert.Equal(HttpStatusCode.OK, await Delete());
        Assert.Empty(Hidden("Many"));
        Assert.DoesNotContain((await _http.GetFromJsonAsync<JsonArray>("/api/encoding/originals"))!, k => (string)k!["name"]! == "Many.mkv");
        Assert.Equal(HttpStatusCode.Conflict, await Restore((int)kept["id"]!));
    }

    [Theory] // SUBS-21
    [InlineData("eng jpn", "English", false, true)]
    [InlineData("eng jpn", "Japanese", false, false)] // the original would go
    [InlineData("eng jpn", "Japanese", true, true)]
    [InlineData("eng fra", "Japanese", false, true)] // it isn't in the file
    [InlineData("eng jpn", null, false, false)]
    [InlineData("eng jpn", "Klingon", false, false)]
    [InlineData("eng* jpn", "English", true, false)] // only a commentary is kept
    [InlineData("jpn", "Japanese", true, false)]
    [InlineData("eng -", "English", true, false)] // not labelled: it stays
    [InlineData("eng", "English", true, false)]
    public void Audio_goes_by_itself_only_from_what_stays_whole(string audio, string? original, bool dub, bool goes) =>
        Assert.Equal(goes, TrackRemover.AudioMayGo(audio.Split(' ').Select(l => new TrackDetails("audio", "aac", null, l == "-" ? null : l.TrimEnd('*'), null, false, false, false, l.EndsWith('*'), 0, 0, 0, 0, "", 2, null, 48000, 0)), ["en"], original, dub));

    [Fact] // SUBS-21
    public async Task New_imports_are_cleaned_once_that_is_on()
    {
        var watcher = await _app.Stopped<RnHuntarr.Arr.HistoryWatcher>(); // only the test looks
        (_movies[6], _movies[7]) = ((Write("A6/A6.mkv", "fre,eng|eng,jpn"), ""), (Write("A7/A7.mkv", "eng|eng,jpn"), ""));
        var respond = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path switch
        {
            _ when path.StartsWith("history/since") => Task.FromResult(Json("""[{"eventType": "downloadFolderImported", "movieId": 6}, {"eventType": "downloadFolderImported", "movieId": 7}, {"eventType": "movieFileDeleted", "movieId": 1}]""")),
            "movie/6" or "movie/7" => Task.FromResult(Json($$"""{"id": {{path[^1]}}, "title": "A", "hasFile": true, "originalLanguage": {"name": "{{(path[^1] == '6' ? "English" : "Japanese")}}"}, "movieFile": {"id": {{path[^1]}}0, "movieId": {{path[^1]}}, "path": {{JsonSerializer.Serialize(_movies[path[^1] - '0'].Path)}} } }""")),
            _ => respond(path, ct),
        };
        await _http.PostAsync("/api/encoding/pause", null);
        await watcher.Check(default);
        await watcher.Check(default);
        async Task<string> Queued() => string.Join(' ', (await _http.GetFromJsonAsync<JsonNode>("/api/encoding/queue"))!["active"]!.AsArray().Select(j => $"{Path.GetFileNameWithoutExtension((string)j!["source_path"]!)}:{j["format"]}").Order());
        Assert.Equal("", await Queued()); // off
        await Set(new { removal_auto_audio = true, removal_auto_subtitles = true });
        await watcher.Check(default);
        await watcher.Check(default);
        Assert.Equal("A6:audio A6:subtitles", await Queued()); // of the other only a dub would remain
        await _http.PostAsync("/api/encoding/resume", null);
        for (var i = 0; i < 200 && ((await Statuses()).Contains("queued") || (await Statuses()).Contains("running")); i++) await Task.Delay(25);
        Assert.Equal(("eng|eng", "eng|eng,jpn"), (File.ReadAllText(_movies[6].Path), File.ReadAllText(_movies[7].Path)));
    }
}
