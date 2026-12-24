using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Media;
using RnHuntarr.Transcode;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>SCAN-01..05: the table of what is in every Sonarr and Radarr file.</summary>
public sealed class MediaScannerTests : IAsyncLifetime
{
    /// <summary>A "video" is a text: its audio languages ("en*": a commentary), comma separated. "broken": ffprobe can't read it.</summary>
    private sealed class FakeFfmpeg() : Ffmpeg(new ConfigurationBuilder().Build())
    {
        public List<string> Read { get; } = [];
        public override Task<MediaDetails> Details(string path, CancellationToken ct)
        {
            Read.Add(Path.GetFileName(path));
            var text = File.ReadAllText(path);
            if (text == "broken") throw new EncodeException("ffprobe can't read the file: no");
            return Task.FromResult(new MediaDetails("Matroska", 60, 1000, [Track("video", null, false), Track("subtitle", "fr", false),
                .. text.Split(',').Select(l => Track("audio", l == "-" ? null : l.TrimEnd('*'), l.EndsWith('*')))]));
        }
        private static TrackDetails Track(string type, string? language, bool extra) => new(type, "x", null, language, null, false, false, false, extra, 0, 0, 0, 0, "", 0, null, 0, 0);
    }

    private readonly string _media = Directory.CreateTempSubdirectory("rnh-scan-").FullName;
    private readonly FakeFfmpeg _ffmpeg = new();
    private readonly TestApp _app;
    private readonly HttpClient _http;
    private readonly MediaScanner _scanner;
    private readonly Dictionary<int, string> _movies = [];
    private readonly Dictionary<int, string> _episodes = [];
    private Guid _radarr, _sonarr;

    public MediaScannerTests()
    {
        _app = new(s => s.Replace(ServiceDescriptor.Singleton<Ffmpeg>(_ffmpeg)));
        _http = _app.Api();
        _scanner = _app.Services.GetRequiredService<MediaScanner>();
        _scanner.Pause = TimeSpan.Zero;
        // turned off for the tests, so it doesn't listen by itself
        _app.Services.GetRequiredService<ArrCache>().FilesChanged += (id, media) => _touched.Add((id, media));
        object Movie(int id) => new { id, title = $"M{id}", hasFile = _movies.ContainsKey(id), movieFile = _movies.ContainsKey(id) ? MovieFile(id) : null };
        object MovieFile(int id) => new { id = id * 10, movieId = id, path = _movies[id] };
        _app.Arr.Respond = (path, _) => Task.FromResult(path switch
        {
            "movie" => Json(JsonSerializer.Serialize(_movies.Keys.Select(Movie))),
            "series" => Json("""[{"id": 7, "title": "Show"}]"""),
            "episodefile?seriesId=7" => Json(JsonSerializer.Serialize(_episodes.Select(e => new { id = e.Key, seriesId = 7, seasonNumber = 2, path = e.Value }))),
            _ when path.StartsWith("movie/") && _movies.ContainsKey(int.Parse(path[6..])) => Json(JsonSerializer.Serialize(Movie(int.Parse(path[6..])))),
            _ when path.StartsWith("moviefile/") => Json(JsonSerializer.Serialize(MovieFile(int.Parse(path[10..]) / 10))),
            _ => Status(HttpStatusCode.NotFound),
        });
        _movies[1] = Write("One/One.mkv", "ja,en*,-");
        _movies[2] = Write("Two/Two.mkv", "broken");
        _episodes[70] = Write("Show/S02/a.mkv", "en");
        _episodes[71] = Write("Show/S02/b.mkv", "en,ja");
        Write("Show/S02/a.de.srt", "x");
    }
    private readonly List<(Guid, int)> _touched = [];

    public async Task InitializeAsync()
    {
        async Task<Guid> Add(string app)
        {
            using var res = await _http.PostAsync($"/api/apps/{app}/instances", JsonContent.Create(new { api_url = $"http://{app}:1", api_key = "0123456789abcdef0123456789abcdef" }));
            return Guid.Parse((string)JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!);
        }
        (_radarr, _sonarr) = (await Add("radarr"), await Add("sonarr"));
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

    private async Task<List<MediaFile>> Rows()
    {
        using var scope = _app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<HuntarrDb>().MediaFiles.AsNoTracking().OrderBy(f => f.FileId).ToListAsync();
    }

    private async Task<string[]> ReadBy(Func<Task> scan)
    {
        _ffmpeg.Read.Clear();
        await scan();
        return [.. _ffmpeg.Read.Order()];
    }
    private Task<string[]> Pass() => ReadBy(() => _scanner.Pass(CancellationToken.None));

    [Fact]
    public async Task A_pass_records_every_file_and_then_reads_only_what_changed()
    {
        Assert.Equal(["One.mkv", "Two.mkv", "a.mkv", "b.mkv"], (await Pass()).Order(StringComparer.Ordinal));
        var rows = await Rows();
        Assert.Equal([(10, 1, 0, "ja/und", "fr"), (20, 2, 0, "", ""), (70, 7, 2, "en", "fr"), (71, 7, 2, "en/ja", "fr")],
            rows.Select(r => (r.FileId, r.MediaId, r.Season, r.AudioLanguages, r.SubtitleLanguages)));
        Assert.Equal(("ffprobe can't read the file: no", null), (rows[1].Error, rows[1].Details));
        Assert.Contains("a.de.srt", rows[2].SubtitleFiles);
        Assert.Equal("[]", rows[3].SubtitleFiles);

        Assert.Empty(await Pass()); // nor the one that can't be read
        var state = (await _http.GetFromJsonAsync<JsonNode>("/api/media-scan"))!;
        Assert.Equal((false, 3, 3, 0, 4, 1), ((bool)state["running"]!, (int)state["done"]!, (int)state["total"]!, (int)state["unseen"]!, (int)state["files"]!, (int)state["unreadable"]!));

        Write("Two/Two.mkv", "en"); // changed: read again
        Write("Show/S02/b.fr.srt", "x"); // beside it: only listed
        File.Move(_episodes[70], _episodes[70] + ".away"); // a disk that isn't there: what is known stays
        _movies.Remove(1); // left the library
        Assert.Equal(["Two.mkv"], await Pass());
        rows = await Rows();
        Assert.Equal([20, 70, 71], rows.Select(r => r.FileId));
        Assert.Equal((null, "en"), (rows[0].Error, rows[0].AudioLanguages));
        Assert.Contains("b.fr.srt", rows[2].SubtitleFiles);
        Assert.Equal(1, _scanner.Status.Unseen);
    }

    [Fact]
    public async Task What_changes_files_has_them_scanned_again()
    {
        await using var app = new TestApp(s => s.Replace(ServiceDescriptor.Singleton<Ffmpeg>(_ffmpeg)), settings: new() { ["MEDIA_SCAN_BACKGROUND"] = "true" });
        app.Arr.Respond = _app.Arr.Respond;
        using var res = await app.Api().PostAsync("/api/apps/radarr/instances", JsonContent.Create(new { api_url = "http://radarr:1", api_key = "0123456789abcdef0123456789abcdef" }));
        var id = Guid.Parse((string)JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!);
        var (scanner, cache) = (app.Services.GetRequiredService<MediaScanner>(), app.Services.GetRequiredService<ArrCache>());
        scanner.Pause = TimeSpan.Zero;
        await scanner.Pass(CancellationToken.None);

        async Task<int> Known()
        {
            using var scope = app.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<HuntarrDb>().MediaFiles.CountAsync(f => f.InstanceId == id);
        }
        Assert.Equal(2, await Known());
        Assert.Empty(await ReadBy(() => scanner.ScanChanged(CancellationToken.None))); // nothing changed
        Write("One/One.mkv", "en,fr,de");
        await LibraryEndpoints.MovieChanged(cache, id, 1);
        await LibraryEndpoints.MovieChanged(cache, id, 9, gone: true); // not in the table
        Assert.Equal(["One.mkv"], await ReadBy(() => scanner.ScanChanged(CancellationToken.None)));
        _movies.Remove(1); // Radarr answers 404: its entry goes, and nothing else
        await LibraryEndpoints.MovieChanged(cache, id, 1, gone: true);
        await scanner.ScanChanged(CancellationToken.None);
        Assert.Equal(1, await Known());
    }

    [Fact]
    public async Task Changes_are_told_for_files_and_not_for_a_show_only_monitored()
    {
        var cache = _app.Services.GetRequiredService<ArrCache>();
        await LibraryEndpoints.SeriesChanged(cache, _sonarr, 7);
        Assert.Empty(_touched);
        await LibraryEndpoints.SeriesChanged(cache, _sonarr, 7, episodes: true);
        await LibraryEndpoints.MovieChanged(cache, _radarr, 1);
        Assert.Equal([(_sonarr, 7), (_radarr, 1)], _touched);
    }

    [Fact] // SCAN-06
    public async Task The_subtitle_and_audio_lists_read_the_table()
    {
        await using var app = new TestApp(s => s.Replace(ServiceDescriptor.Singleton<Ffmpeg>(_ffmpeg)), settings: new() { ["MEDIA_SCAN_BACKGROUND"] = "true" });
        var http = app.Api();
        Dictionary<int, string> movies = new()
        {
            [1] = Write("L1/L1.mkv", "ja,en"), [2] = Write("L2/L2.mkv", "ja,en*"), [3] = Write("L3/L3.mkv", "en,ja*"), [4] = Write("L4/L4.mkv", "broken"),
        };
        long Size(string path) => new FileInfo(path).Length;
        var (quiet, listed) = (Write("Quiet/a.mkv", "en"), Write("Listed/b.mkv", "en,ja"));
        object Media() => new { audioLanguages = "ger", subtitles = "eng" }; // the *arr is wrong about all of them
        app.Arr.Respond = (path, _) => Task.FromResult(path switch
        {
            "movie" => Json(JsonSerializer.Serialize(movies.Select(m => new { id = m.Key, title = $"L{m.Key}", hasFile = true, movieFile = new { id = m.Key * 10, movieId = m.Key, path = m.Value, size = 999, mediaInfo = Media() } }))),
            "series" => Json(JsonSerializer.Serialize(new (int Id, string File)[] { (7, quiet), (8, listed) }.Select(s => new { id = s.Id, title = $"S{s.Id}", statistics = new { episodeFileCount = 1, sizeOnDisk = Size(s.File) } }))),
            "episodefile?seriesId=7" => Json(JsonSerializer.Serialize(new[] { new { id = 70, seriesId = 7, seasonNumber = 1, path = quiet, size = Size(quiet), mediaInfo = Media() } })),
            "episodefile?seriesId=8" => Json(JsonSerializer.Serialize(new[] { new { id = 80, seriesId = 8, seasonNumber = 1, path = listed, size = Size(listed), mediaInfo = Media() } })),
            "episode?seriesId=7" => Json("""[{"id": 1, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 3, "title": "Quiet", "hasFile": true, "episodeFileId": 70}]"""),
            "episode?seriesId=8" => Json("""[{"id": 2, "seriesId": 8, "seasonNumber": 1, "episodeNumber": 4, "title": "Listed", "hasFile": true, "episodeFileId": 80}]"""),
            _ => Status(HttpStatusCode.NotFound),
        });
        async Task<string> Add(string kind)
        {
            using var res = await http.PostAsync($"/api/apps/{kind}/instances", JsonContent.Create(new { api_url = $"http://{kind}:1", api_key = "0123456789abcdef0123456789abcdef" }));
            return $"/api/instances/{JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]}";
        }
        var (radarr, sonarr) = (await Add("radarr"), await Add("sonarr"));
        async Task<JsonNode> List(string url, string more = "refresh=true&changed=true") => (await http.GetFromJsonAsync<JsonNode>($"{url}{(url.Contains('?') ? '&' : '?')}{more}"))!;
        async Task<string> Titles(string url, string more = "refresh=true&changed=true") => string.Join(' ', (await List(url, more))["files"]!.AsArray().Select(f => $"{f!["title"]}:{string.Join('+', f["remove"]?.AsArray() ?? [])}"));

        Assert.Equal("", await Titles($"{radarr}/non-english-audio")); // not scanned yet: as the *arr says
        Assert.Equal("", await Titles($"{radarr}/missing-subtitles?language=en"));
        var scanner = app.Services.GetRequiredService<MediaScanner>();
        scanner.Pause = TimeSpan.Zero;
        await scanner.Pass(CancellationToken.None);

        Assert.Equal("L1:ja L3:ja", await Titles($"{radarr}/non-english-audio")); // L2's English is a commentary, L3's Japanese one still goes; L4 can't be read
        // SUBS-16: every track is told, the English one too
        Assert.Equal(["ja", "en"], (await List($"{radarr}/non-english-audio"))["files"]![0]!["tracks"]!.AsArray().Select(t => (string?)t!["language"]));
        Assert.Equal("L1:fr L2:fr L3:fr", await Titles($"{radarr}/non-english-subtitles"));
        Assert.Equal("L1: L2: L3:", await Titles($"{radarr}/missing-subtitles?language=en"));

        // Episodes are read only of the show that's listed; both count as checked.
        var asked = app.Arr.Requests.Count(r => r.Url.Contains("episode?seriesId=7"));
        var report = await List($"{sonarr}/non-english-audio");
        Assert.Equal((2, "S8", 4), ((int)report["checked"]!, (string)report["files"]!.AsArray().Single()!["title"]!, (int)report["files"]![0]!["episodes"]![0]!));
        Assert.Equal(asked, app.Arr.Requests.Count(r => r.Url.Contains("episode?seriesId=7")));

        // A subtitle something else put there: found by Reload, and kept.
        Write("L1/L1.en.srt", "x");
        Assert.Equal("L1: L2: L3:", await Titles($"{radarr}/missing-subtitles?language=en"));
        Assert.Equal("L2: L3:", await Titles($"{radarr}/missing-subtitles?language=en", "refresh=true"));
        Assert.Equal("L2: L3:", await Titles($"{radarr}/missing-subtitles?language=en"));

        // RnHuntarr's own changes are in it at once.
        Write("L2/L2.en.srt", "x");
        await scanner.Rescan(Guid.Parse(radarr[^36..]), new(20, 2, 0, movies[2]));
        Assert.Equal("L3:", await Titles($"{radarr}/missing-subtitles?language=en"));
        Write("L1/L1.mkv", "en");
        await scanner.Rescan(Guid.Parse(radarr[^36..]), new(10, 1, 0, movies[1]));
        Assert.Equal("L3:ja", await Titles($"{radarr}/non-english-audio"));
    }

    [Theory] // a language without a two-letter code stays what the file calls it
    [InlineData("FIL", "fil"), InlineData("pt-BR", "pt"), InlineData("und", null), InlineData(null, null)]
    public void Languages_are_named(string? language, string? named) => Assert.Equal(named, Subtitles.SubtitleFiles.Named(language));

    [Fact]
    public async Task Media_info_comes_from_the_table_while_the_file_is_the_same()
    {
        async Task<string?> Audio() => (string?)(await _http.GetFromJsonAsync<JsonNode>($"/api/instances/{_radarr}/videofiles/10/info"))!["details"]!["tracks"]![2]!["language"];
        Assert.Equal("ja", await Audio()); // not scanned yet: read, and recorded
        Assert.Equal("ja", await Audio());
        Assert.Equal(["One.mkv"], _ffmpeg.Read);
        Assert.Equal([10], (await Rows()).Select(r => r.FileId));

        Write("One/One.mkv", "en");
        Assert.Equal("en", await Audio());
        Assert.Equal(["One.mkv", "One.mkv"], _ffmpeg.Read);
        Assert.Equal("en", (await Rows()).Single().AudioLanguages);
    }
}
