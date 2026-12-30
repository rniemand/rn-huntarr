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
using RnHuntarr.Watch;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>VENC-24..27: files in another container than the wanted one, and converting those without harming them.</summary>
public sealed class ContainerTests : IAsyncLifetime
{
    /// <summary>A "video" is a text: its tracks, "video:h264 audio:dts". "short" in its name: the tool leaves an unfinished file.</summary>
    private sealed class FakeFfmpeg() : Ffmpeg(new ConfigurationBuilder().Build())
    {
        public override Task<MediaProbe> Probe(string path, CancellationToken ct) => Task.FromResult(new MediaProbe(File.ReadAllText(path).StartsWith('!') ? 100 : 1000,
            [.. File.ReadAllText(path).TrimStart('!').Split(' ').Select((t, i) => new MediaStream(i, t.Split(':')[0], t.Split(':')[1]))]));
        public override Task Rewrap(string path, string output, string target, MediaProbe probe, Action<double> progress, CancellationToken ct) =>
            File.WriteAllTextAsync(output, (path.Contains("short") ? "!" : "") + File.ReadAllText(path).Replace("audio:dts", "audio:aac"), ct);
    }

    private readonly string _media = Directory.CreateTempSubdirectory("rnh-container-").FullName;
    private readonly TestApp _app = new(s => s.Replace(ServiceDescriptor.Singleton<Ffmpeg>(new FakeFfmpeg())));
    private readonly HttpClient _http;
    /// <summary>What Radarr has: a movie's file, its number and quality.</summary>
    private readonly Dictionary<int, (int File, string Path, string Quality)> _movies;
    private string _radarr = "";

    public ContainerTests()
    {
        _http = _app.Api();
        _movies = new()
        {
            [1] = (10, Write("A/A.avi", "video:mpeg4 audio:mp3"), "Bluray-480p"),
            [2] = (20, Write("B/B.mkv", "video:hevc audio:dts subtitle:ass"), "Bluray-1080p"),
            [3] = (30, Write("short/short.mp4", "video:h264 audio:aac"), "WEBDL-720p"),
            [4] = (40, Write("P/P.mkv", "video:h264 audio:aac subtitle:hdmv_pgs_subtitle"), "Bluray-1080p"),
        };
        object Item(int id) => new { id = _movies[id].File, movieId = id, path = _movies[id].Path, size = 5, quality = new { quality = new { id = 1, name = _movies[id].Quality } }, releaseGroup = "GRP" };
        object Movie(int id) => new { id, title = $"M{id}", year = 2020, tmdbId = 600 + id, hasFile = true, movieFile = Item(id) };
        _app.Arr.Respond = (path, _) =>
        {
            lock (_movies)
            {
                if (path == "command") // a rescan: a file that's gone is dropped, and the one there instead taken as a new one
                    foreach (var (id, m) in _movies.ToList())
                        if (!File.Exists(m.Path) && Directory.GetFiles(Path.GetDirectoryName(m.Path)!).FirstOrDefault(f => !Path.GetFileName(f).StartsWith('.')) is { } now) _movies[id] = (m.File + 1, now, "Unknown");
                return Task.FromResult(path switch
                {
                    "movie" => Json(JsonSerializer.Serialize(_movies.Keys.Select(Movie))),
                    "command" => Json("""{"id": 9, "status": "queued"}"""),
                    "command/9" => Json("""{"id": 9, "status": "completed"}"""),
                    "moviefile/editor" => Json("{}"),
                    _ when path.StartsWith("moviefile?movieId=") => Json(JsonSerializer.Serialize(new[] { Item(int.Parse(path[18..])) })),
                    _ when path.StartsWith("moviefile/") && _movies.FirstOrDefault(m => m.Value.File == int.Parse(path[10..])) is { Key: > 0 } found => Json(JsonSerializer.Serialize(Item(found.Key))),
                    _ when path.StartsWith("movie/") => Json(JsonSerializer.Serialize(Movie(int.Parse(path[6..])))),
                    _ => Status(HttpStatusCode.NotFound),
                });
            }
        };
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
        var full = Path.GetFullPath(Path.Combine(_media, path)); // as the fake Radarr lists it
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    private string[] In(string folder) => [.. Directory.GetFiles(Path.Combine(_media, folder)).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal)];
    private async Task Set(object settings) => (await _http.PutAsJsonAsync("/api/settings/general", settings)).EnsureSuccessStatusCode();
    private async Task<string> Listed()
    {
        var list = (await _http.GetFromJsonAsync<JsonNode>($"{_radarr}/containers?refresh=true"))!;
        return $"{list["target"]} {list["checked"]}: {string.Join(' ', list["files"]!.AsArray().Select(f => $"{f!["title"]}={f["container"]}"))}";
    }
    private async Task<int> Queue(params int[] files) =>
        (int)(await (await _http.PostAsJsonAsync($"{_radarr}/containers/convert", new { file_ids = files })).Content.ReadFromJsonAsync<JsonNode>())!["queued"]!;
    private async Task<(string Status, string? Message)> Convert(int file)
    {
        Assert.Equal(1, await Queue(file));
        JsonNode? job = null;
        await Until(async () => (job = (await _http.GetFromJsonAsync<JsonNode>("/api/encoding/history"))!["items"]!.AsArray().FirstOrDefault(j => (int)j!["track_file_id"]! == file)) is not null);
        return ((string)job!["status"]!, (string?)job["message"]);
    }
    private static async Task Until(Func<Task<bool>> done)
    {
        for (var i = 0; i < 400; i++)
        {
            if (await done()) return;
            await Task.Delay(25);
        }
        throw new TimeoutException();
    }

    [Fact]
    public async Task A_file_gets_the_wanted_container_and_Radarr_keeps_what_it_knew()
    {
        Assert.Equal("mkv 4: M1=avi M3=mp4", await Listed());
        Assert.Equal(0, await Queue(20)); // an .mkv already
        Assert.Equal(("done", "Converted from AVI to MKV."), await Convert(10));
        Assert.Equal(["A.mkv"], In("A"));
        await Until(() => Task.FromResult(_app.Arr.Requests.Any(r => r.Url.EndsWith("moviefile/editor"))));
        var given = JsonNode.Parse(_app.Arr.Requests.Single(r => r.Url.EndsWith("moviefile/editor")).Body!)!;
        Assert.Equal(("[11]", "Bluray-480p", "GRP"), (given["movieFileIds"]!.ToJsonString(), (string)given["quality"]!["quality"]!["name"]!, (string)given["releaseGroup"]!));
        Assert.Equal("mkv 4: M3=mp4", await Listed());
        Assert.Equal("done", (string)(await _http.GetFromJsonAsync<JsonArray>($"{_radarr}/containers/jobs"))!.Single()!["status"]!);
    }

    [Fact]
    public async Task The_original_stays_when_the_new_file_is_not_right_or_cannot_be_made()
    {
        var (status, message) = await Convert(30);
        Assert.Equal("failed", status);
        Assert.Contains("its length", message);
        Assert.Equal(["short.mp4"], In("short"));

        Write("A/A.mkv", "another"); // never written over
        (status, message) = await Convert(10);
        Assert.Equal("failed", status);
        Assert.Contains("already there", message);
        Assert.Equal(["A.avi", "A.mkv"], In("A"));
        Assert.Equal("another", File.ReadAllText(Path.Combine(_media, "A/A.mkv")));

        await Set(new { video_container = "mp4" });
        Assert.Equal("mp4 4: M1=avi M2=mkv M4=mkv", await Listed());
        (status, message) = await Convert(40);
        Assert.Equal("failed", status);
        Assert.Contains("picture subtitles", message);
        Assert.Equal(["P.mkv"], In("P"));
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PutAsJsonAsync("/api/settings/general", new { video_container = "avi" })).StatusCode);
    }

    [Fact]
    public async Task What_else_waits_for_the_file_follows_it_to_its_new_name()
    {
        await _http.PostAsync("/api/encoding/pause", null);
        Assert.Equal(1, await Queue(10));
        Assert.Equal(0, await Queue(10)); // once
        (await _http.PostAsJsonAsync($"{_radarr}/non-english-subtitles/remove", new { file_ids = new[] { 10 } })).EnsureSuccessStatusCode();
        await _http.PostAsync("/api/encoding/resume", null);
        JsonArray jobs = [];
        await Until(async () => (jobs = (await _http.GetFromJsonAsync<JsonNode>("/api/encoding/history?sort=finished"))!["items"]!.AsArray()).Count == 2);
        Assert.Equal("done A.avi container, done A.mkv subtitles", string.Join(", ", jobs.OrderBy(j => (int)j!["id"]!).Select(j => $"{j!["status"]} {Path.GetFileName((string)j["source_path"]!)} {j["format"]}")));
    }

    [Theory] // RnHuntarr was stopped after the new file got its name: before the original went, or after
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_conversion_that_was_interrupted_is_finished(bool original)
    {
        await _http.PostAsync("/api/encoding/pause", null);
        Assert.Equal(1, await Queue(10));
        var made = Write("A/A.mkv", "video:mpeg4 audio:mp3");
        if (!original) File.Delete(_movies[1].Path);
        using (var scope = _app.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<HuntarrDb>().EncodeJobs.ExecuteUpdateAsync(u => u.SetProperty(j => j.SizeAfter, new FileInfo(made).Length));
        await _http.PostAsync("/api/encoding/resume", null);
        await Until(async () => (int)(await _http.GetFromJsonAsync<JsonNode>("/api/encoding/history?status=done"))!["total"]! == 1);
        Assert.Equal(["A.mkv"], In("A"));
        Assert.Equal("video:mpeg4 audio:mp3", File.ReadAllText(made));
    }

    [Fact]
    public async Task The_original_is_kept_for_its_days_and_can_be_put_back()
    {
        await Set(new { removal_keep_days = 3, video_container = "mp4" });
        var (status, message) = await Convert(20);
        Assert.Equal(("done", "Converted from MKV to MP4. MP4 can't hold DTS sound, so 1 audio track is AAC now."), (status, message));
        Assert.Equal([".B.mkv.1.rnh-original", "B.mp4"], In("B"));
        Assert.Single((await _http.GetFromJsonAsync<JsonArray>("/api/encoding/originals"))!);
        await Until(() => Task.FromResult(_app.Arr.Requests.Any(r => r.Url.EndsWith("moviefile/editor"))));

        Assert.Equal(HttpStatusCode.NoContent, (await _http.PostAsync("/api/encoding/jobs/1/restore", null)).StatusCode);
        Assert.Equal(["B.mkv"], In("B"));
        Assert.Equal("video:hevc audio:dts subtitle:ass", File.ReadAllText(Path.Combine(_media, "B/B.mkv")));
        Assert.Equal(HttpStatusCode.Conflict, (await _http.PostAsync("/api/encoding/jobs/1/restore", null)).StatusCode); // once
        await Until(() => Task.FromResult(_app.Arr.Requests.Count(r => r.Url.EndsWith("moviefile/editor")) == 2));
    }

    [Fact]
    public void Tracks_are_copied_and_only_what_MP4_cannot_hold_is_encoded()
    {
        var probe = new MediaProbe(10, [new(0, "video", "hevc"), new(1, "audio", "truehd", Default: true), new(2, "audio", "ac3"), new(3, "subtitle", "ass"), new(4, "video", "mjpeg", Picture: true), new(5, "attachment", "ttf")]);
        Assert.Equal("-v error -nostdin -y -fflags +genpts -i file:a.mkv -map 0:0 -map 0:1 -map 0:2 -map 0:3 -c copy -c:s mov_text -c:a:0 aac -tag:v hvc1 -disposition:v:0 default -strict unofficial -movflags +faststart -f mp4 file:o",
            string.Join(' ', Ffmpeg.RewrapArgs("a.mkv", "o", "mp4", probe)));
        Assert.Equal("--output o --default-track-flag 2:0 a.mp4", string.Join(' ', Ffmpeg.RewrapArgs("a.mp4", "o", "mkv", probe)));
        Assert.StartsWith("-v error", string.Join(' ', Ffmpeg.RewrapArgs("a.wmv", "o", "mkv", probe))); // mkvmerge can't read it
        Assert.Contains("vc1", ContainerChanger.Unfit(new(10, [new(0, "video", "vc1")]), "mp4"));
        Assert.Null(ContainerChanger.Unfit(new(10, [new(0, "video", "vc1")]), "mkv"));
        Assert.Equal("its audio tracks", ContainerChanger.Lost(probe, probe with { Streams = [.. probe.Streams.Where(s => s.Index != 2)] }));
        Assert.True(ContainerChanger.Is("/x/a.M4V", "mp4") && !ContainerChanger.Is("/x/a.webm", "mkv"));
    }
}
