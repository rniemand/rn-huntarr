using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RnHuntarr.Subtitles;
using RnHuntarr.Transcode;
using RnHuntarr.Watch;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>SUBS-07..10: which files have non-English subtitles, and removing those without harming the file.</summary>
public sealed class NonEnglishSubtitleTests : IAsyncLifetime
{
    /// <summary>A "video" is a text: its subtitle languages, comma separated. "short" in the name: the tool leaves an unfinished file.</summary>
    private sealed class FakeFfmpeg() : Ffmpeg(new ConfigurationBuilder().Build())
    {
        public override Task<MediaProbe> Probe(string path, CancellationToken ct)
        {
            var text = File.ReadAllText(path);
            return Task.FromResult(new MediaProbe(text.StartsWith('!') ? 100 : 1000, [new(0, "video", "h264"), new(1, "audio", "aac"),
                .. text.TrimStart('!').Split(',', StringSplitOptions.RemoveEmptyEntries).Select((l, i) => new MediaStream(i + 2, "subtitle", "subrip", Language: l == "-" ? null : l))]));
        }
        public override Task RemoveSubtitles(string path, string output, bool mkv, MediaProbe probe, IReadOnlyList<int> tracks, Action<double> progress, CancellationToken ct)
        {
            File.WriteAllText(output, (path.Contains("short") ? "!" : "") + string.Join(',', File.ReadAllText(path).Split(',').Where((_, i) => !tracks.Contains(i + 2))));
            return Task.CompletedTask;
        }
    }

    private readonly string _media = Directory.CreateTempSubdirectory("rnh-nonen-").FullName;
    private readonly TestApp _app = new(s => s.Replace(ServiceDescriptor.Singleton<Ffmpeg>(new FakeFfmpeg())));
    private readonly HttpClient _http;
    private readonly Dictionary<int, (string Path, string Subtitles)> _movies;
    private string _radarr = "";

    public NonEnglishSubtitleTests()
    {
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
        object Item(int id) => new { id = id * 10, movieId = id, path = _movies[id].Path, size = 5, mediaInfo = new { subtitles = _movies[id].Subtitles } };
        _app.Arr.Respond = (path, _) => Task.FromResult(path switch
        {
            "movie" => Json(JsonSerializer.Serialize(_movies.Keys.Select(Movie))),
            "command" => Json("""{"id": 9, "status": "queued"}"""),
            "command/9" => Json("""{"id": 9, "status": "completed"}"""),
            _ when path.StartsWith("movie/") => Json(JsonSerializer.Serialize(Movie(int.Parse(path[6..])))),
            _ when path.StartsWith("moviefile/") => Json(JsonSerializer.Serialize(Item(int.Parse(path[10..]) / 10))),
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

    private async Task<string> Listed() => string.Join(' ', (await _http.GetFromJsonAsync<JsonNode>($"{_radarr}/non-english-subtitles"))!["files"]!.AsArray()
        .Select(f => $"{f!["title"]}:{string.Join('+', f["remove"]!.AsArray())}"));

    private async Task<(string Status, string? Error)> Remove(int file)
    {
        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"{_radarr}/videofiles/{file}/non-english-subtitles")).StatusCode);
        for (var i = 0; i < 200; i++)
        {
            var removal = (await _http.GetFromJsonAsync<JsonArray>($"{_radarr}/non-english-subtitles/removals"))!.Single(r => (int)r!["file_id"]! == file)!;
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
    public void A_new_file_must_have_everything_else()
    {
        MediaStream sub = new(3, "subtitle", "subrip", Language: "fre"), english = new(4, "subtitle", "subrip", Language: "eng");
        MediaStream video = new(0, "video", "hevc", Default: true, DolbyVision: 1), one = new(1, "audio", "aac", Language: "eng"), two = new(2, "audio", "ac3", Language: "fre");
        MediaStream cover = new(5, "video", "mjpeg", Picture: true), font = new(6, "attachment", "ttf");
        MediaProbe before = new(1000, [video, one, two, sub, english, cover, font]);
        string? Lost(params MediaStream[] left) => SubtitleRemover.Lost(before, [sub], new(1000.4, [.. left]), mkv: true);
        Assert.Null(Lost(video, one, two, english with { Index = 3 }, font, cover));
        Assert.Equal("its audio", Lost(video, one, english, cover, font));
        Assert.Equal("its subtitle", Lost(video, one, two, cover, font));
        Assert.Equal("its subtitle", Lost(video, one, two, english with { Default = true }, cover, font));
        Assert.Equal("its video", Lost(video with { DolbyVision = null }, one, two, english, cover, font));
        Assert.Equal("its video", Lost(video, one, two, english, cover with { Picture = false }, font));
        Assert.Equal("its attachment", Lost(video, one, two, english, cover));
        Assert.Equal("its length", SubtitleRemover.Lost(before, [sub], new(900, [video, one, two, english, cover, font]), mkv: true));
    }

    [Theory]
    [InlineData("eng", false), InlineData("en-GB", false), InlineData("und", false), InlineData("", false), InlineData(null, false), InlineData("fre", true), InlineData("pt-BR", true), InlineData("fil", true)]
    public void Only_a_known_other_language_counts(string? language, bool foreign) => Assert.Equal(foreign, SubtitleFiles.Foreign(language));
}
