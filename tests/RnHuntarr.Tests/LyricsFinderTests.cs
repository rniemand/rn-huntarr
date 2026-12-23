using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>LYR-05: missing lyrics, looked up slowly in the background.</summary>
public sealed class LyricsFinderTests : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero));
    private readonly TestApp _app;
    private readonly LyricsFinder _finder;
    private readonly Instance _lidarr = AppDefaults.BuiltIn(ArrApp.Lidarr).NewInstance("Lidarr 1");
    private Func<string, HttpResponseMessage> _lrclib = _ => Status(HttpStatusCode.NotFound);

    public LyricsFinderTests()
    {
        _app = new TestApp(clock: _clock);
        _app.Arr.Respond = (path, _) => Task.FromResult(_lrclib(path));
        _finder = _app.Services.GetRequiredService<LyricsFinder>();
        _finder.Pause = TimeSpan.Zero;
        var db = Db();
        db.Instances.Add(_lidarr);
        for (var i = 1; i <= 5; i++) db.Songs.Add(new Song { InstanceId = _lidarr.Id, TrackId = i, Title = $"Song{i}", Artist = "Band", Album = "Album", DurationMs = 200_400 });
        db.SaveChanges();
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _app.DisposeAsync();

    private HuntarrDb Db() => _app.Services.CreateScope().ServiceProvider.GetRequiredService<HuntarrDb>();
    private Dictionary<int, string> Stored() => Db().TrackLyrics.ToDictionary(l => l.TrackId, l => l.Text);
    /// <summary>The songs LRCLIB was asked for since the last call, by exact track.</summary>
    private List<string> Asked()
    {
        var all = _app.Arr.Requests.Where(r => r.Url.StartsWith(LrcLib.Api + "get?")).Select(r => r.Url.Split("track_name=")[1].Split('&')[0]).ToList();
        var asked = all[_seen..];
        _seen = all.Count;
        return asked;
    }
    private int _seen;

    [Fact]
    public async Task Fills_in_what_is_missing_and_leaves_the_rest()
    {
        var db = Db();
        db.TrackLyrics.AddRange(
            new TrackLyrics { InstanceId = _lidarr.Id, TrackId = 1, Text = "Mine", UpdatedAt = _clock.GetUtcNow().UtcDateTime },
            new TrackLyrics { InstanceId = _lidarr.Id, TrackId = 2, Removed = true, UpdatedAt = new(2020, 1, 1) });
        db.SaveChanges();
        _lrclib = path => path.Contains("Song3") && path.StartsWith("/api/get?") && path.EndsWith("&duration=200") ? Json("""{"syncedLyrics": "[00:01.00] Hi"}""") : Status(HttpStatusCode.NotFound);

        await _finder.Pass(default);
        Assert.Equal(["Song3", "Song4", "Song5"], Asked());
        Assert.Equal(new() { [1] = "Mine", [2] = "", [3] = "[00:01.00] Hi", [4] = "", [5] = "" }, Stored());

        await _finder.Pass(default);
        Assert.Empty(Asked());
        _clock.Advance(LyricsFinder.Retry + TimeSpan.FromDays(1)); // LRCLIB may have them by now
        await _finder.Pass(default);
        Assert.Equal(["Song4", "Song5"], Asked());
    }

    [Fact]
    public async Task Stops_when_told_to_slow_down_and_goes_on_from_there()
    {
        _lrclib = path =>
        {
            if (!path.Contains("Song2")) return Status(HttpStatusCode.NotFound);
            var res = Status(HttpStatusCode.TooManyRequests);
            res.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(2));
            return res;
        };
        await _finder.Pass(default);
        Assert.Equal(["Song1", "Song2"], Asked());
        Assert.Equal([1], Stored().Keys);

        _lrclib = _ => Status(HttpStatusCode.NotFound);
        await _finder.Pass(default); // too early: nothing is sent
        Assert.Empty(Asked());
        _clock.Advance(TimeSpan.FromHours(3));
        await _finder.Pass(default);
        Assert.Equal(["Song2", "Song3", "Song4", "Song5"], Asked());
    }

    [Fact]
    public async Task Songs_that_fail_do_not_hold_up_the_rest()
    {
        _lrclib = path => Status(path.Contains("Song4") || path.Contains("Song5") ? HttpStatusCode.NotFound : HttpStatusCode.InternalServerError);
        await _finder.Pass(default);
        Assert.Equal(["Song1", "Song2", "Song3"], Asked()); // three in a row
        await _finder.Pass(default);
        Assert.Equal(["Song3", "Song4", "Song5"], Asked());
        await _finder.Pass(default);
        Assert.Equal(["Song1", "Song2", "Song3"], Asked());
        Assert.Equal([4, 5], Stored().Keys.Order());
    }

    [Fact]
    public async Task Waits_between_songs()
    {
        _finder.Pause = TimeSpan.FromSeconds(30);
        var pass = _finder.Pass(default);
        for (var i = 0; i < 200 && Stored().Count < 1; i++) await Task.Delay(25);
        await Task.Delay(100);
        Assert.Equal(["Song1"], Asked());
        for (var i = 0; i < 1000 && !pass.IsCompleted; i++) { _clock.Advance(TimeSpan.FromSeconds(30)); await Task.Delay(10); }
        await pass;
        Assert.Equal(4, Asked().Count);
    }
}
