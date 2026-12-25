using System.Net.Http.Json;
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

/// <summary>MEDIA-78: a scene is found by what is said in it.</summary>
public sealed class SpokenLinesTests : IAsyncLifetime
{
    private sealed class FakeFfmpeg() : Ffmpeg(new ConfigurationBuilder().Build())
    {
        public int Read;
        public override Task<MediaProbe> Probe(string path, CancellationToken ct) => Task.FromResult(new MediaProbe(1000, [new(0, "video", "h264"), new(1, "audio", "aac"),
            new(2, "subtitle", "hdmv_pgs_subtitle", Language: "eng"), new(3, "subtitle", "subrip", Language: "fre"), new(4, "subtitle", "subrip", Language: "eng")]));
        public override async Task<string> WebVtt(string path, int stream, CancellationToken ct)
        {
            Read++;
            Assert.Equal(4, stream); // the English one that isn't pictures
            return await File.ReadAllTextAsync(path, ct);
        }
    }
    private const string Offer = "WEBVTT\n\n01:02.500 --> 01:04.000\n<i>- I'm gonna make him</i>\n\n01:04.100 --> 01:06.000\n{\\an8}an offer he can't refuse.\n\n01:00:00.000 --> 01:00:01.000\nNobody &amp; nothing\n\n01:00:02.000 --> 01:00:03.000\nleft here\n";

    private readonly FakeFfmpeg _ffmpeg = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("rnh-lines").FullName;
    private readonly TestApp _app;
    private HttpClient _http = null!;
    private Guid _radarr;

    public SpokenLinesTests() => _app = new(s => s.Replace(ServiceDescriptor.Singleton<Ffmpeg>(_ffmpeg)));

    public async Task InitializeAsync()
    {
        _app.Arr.Respond = (path, _) => Task.FromResult(path.Split('?')[0] == "movie" ? Json("""[{"id": 1, "title": "The Godfather", "year": 1972, "certification": "R", "hasFile": true, "images": []}, {"id": 2, "title": "Up", "certification": "PG", "hasFile": true}]""") : Json("[]"));
        _http = _app.Api();
        using var res = await _http.PostAsJsonAsync("/api/apps/radarr/instances", new { api_url = "http://radarr:1", api_key = "0123456789abcdef0123456789abcdef" });
        _radarr = (await res.Content.ReadFromJsonAsync<JsonNode>())!["id"]!.GetValue<Guid>();
        File.WriteAllText(Path.Combine(_dir, "1.mkv"), Offer);
        File.WriteAllText(Path.Combine(_dir, "2.mkv"), "WEBVTT\n\n00:05.000 --> 00:06.000\nHe can make an offer to him\n");
        await With(async db =>
        {
            foreach (var n in new[] { 1, 2 }) db.MediaFiles.Add(new() { InstanceId = _radarr, FileId = n, MediaId = n, Path = Path.Combine(_dir, $"{n}.mkv"), Size = n, SubtitleLanguages = "en/fr", ScannedAt = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        Directory.Delete(_dir, true);
    }

    private async Task<T> With<T>(Func<HuntarrDb, Task<T>> use)
    {
        using var scope = _app.Services.CreateScope();
        return await use(scope.ServiceProvider.GetRequiredService<HuntarrDb>());
    }
    private async Task<JsonArray> Find(string q, HttpClient? who = null) => (await (who ?? _http).GetFromJsonAsync<JsonArray>($"/api/media/lines?q={Uri.EscapeDataString(q)}"))!;

    [Fact]
    public async Task A_line_leads_to_its_film_and_moment()
    {
        var indexer = _app.Services.GetRequiredService<LineIndexer>();
        indexer.Pause = TimeSpan.Zero;
        Assert.Equal(0, await indexer.Pass(default)); // it is off
        await With(db => db.GeneralSettings.ExecuteUpdateAsync(s => s.SetProperty(g => g.FindLines, true)));
        Assert.Equal((2, 0, 2), (await indexer.Pass(default), await indexer.Pass(default), _ffmpeg.Read)); // each once

        var found = await Find("make him an off"); // over two lines, and half typed
        Assert.Equal(("The Godfather", 2), ((string)found[0]!["title"]!, found.Count));
        var moment = found[0]!["moments"]![0]!;
        Assert.Equal((60.5, true), ((double)moment["at"]!, ((string)moment["text"]!).StartsWith("- I'm gonna make him an offer he can't refuse.")));
        Assert.Equal(3598, (double)(await Find("NOBODY nothing"))[0]!["moments"]![0]!["at"]!);
        Assert.Empty(await Find("offer")); // one word alone is said everywhere
        Assert.Empty(await Find("\" OR lines *"));
        Assert.Equal(2, (await Find("he can")).Count);

        // not over an age limit
        await With(async db => { db.Users.Add(new() { Username = "kid", Role = UserRole.User, MaxAge = 10, PasswordHash = RnHuntarr.Auth.HashPassword(TestApp.Password), CreatedAt = DateTime.UtcNow }); return await db.SaveChangesAsync(); });
        var kid = _app.Api(signIn: false);
        (await kid.PostAsJsonAsync("/api/auth/login", new { username = "kid", password = TestApp.Password })).EnsureSuccessStatusCode();
        Assert.Equal("Up", (string)Assert.Single(await Find("he can", kid))!["title"]!);

        // a file that changed is read again, one that is gone is forgotten
        File.WriteAllText(Path.Combine(_dir, "2.mkv"), "WEBVTT\n\n00:05.000 --> 00:06.000\nSomething else\n");
        await With(db => db.MediaFiles.Where(f => f.FileId == 2).ExecuteUpdateAsync(s => s.SetProperty(f => f.Size, 99)));
        await With(db => db.MediaFiles.Where(f => f.FileId == 1).ExecuteDeleteAsync());
        Assert.Equal(1, await indexer.Pass(default));
        Assert.Empty(await Find("he can"));
        Assert.Single(await Find("something else"));

        // turned off
        await With(db => db.GeneralSettings.ExecuteUpdateAsync(s => s.SetProperty(g => g.FindLines, false)));
        Assert.Empty(await Find("something else"));
    }

    [Fact]
    public void A_damaged_file_is_made_again()
    {
        var dir = Directory.CreateTempSubdirectory("rnh-lines").FullName;
        File.WriteAllText(Path.Combine(dir, "lines.db"), new string('x', 5000));
        var lines = new SpokenLines(new(dir), Microsoft.Extensions.Logging.Abstractions.NullLogger<SpokenLines>.Instance);
        Assert.Empty(lines.Known());
        var cues = Enumerable.Range(0, 10).Select(i => new SpokenLines.Cue(i * 10, $"word{i} thing{i}")).ToList();
        lines.Put(Guid.Empty, 1, 1, "a", [("en", cues), ("fr", [])]);
        for (var i = 0; i < 9; i++) Assert.Single(lines.Search([$"thing{i}", $"word{i + 1}"], 10)); // any two that follow each other
        Assert.Equal(30, lines.Search(["word3", "thing3"], 10).Single().At);
        lines.Put(Guid.Empty, 1, 1, "b", []);
        Assert.Empty(lines.Search(["word3", "thing3"], 10));
        Assert.Equal("b", lines.Known().Single().Value);
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(dir, "lines.db")};Pooling=False"))
        {
            db.Open();
            using var left = db.CreateCommand();
            left.CommandText = "SELECT COUNT(*) FROM lines";
            Assert.Equal(0L, left.ExecuteScalar()); // nothing stays behind
        }
        Directory.Delete(dir, true);
    }
}
