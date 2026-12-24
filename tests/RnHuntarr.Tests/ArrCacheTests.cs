using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Tests;

/// <summary>CACHE-01..08: the cache service on a real (throw-away) database and a fake clock.</summary>
public sealed class ArrCacheTests : IAsyncLifetime
{
    private readonly TestApp _app = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero));
    private readonly ArrCache _cache;
    private readonly Instance _radarr = new() { Id = Guid.NewGuid(), App = ArrApp.Radarr, Name = "Radarr" };
    private int _calls;

    public ArrCacheTests() => _cache = new ArrCache(_app.Services.GetRequiredService<IServiceScopeFactory>(), _clock);

    public Task InitializeAsync() => Task.CompletedTask;


    public Task DisposeAsync() => _app.DisposeAsync().AsTask();

    private Func<CancellationToken, Task<List<string>>> Answer(params string[] titles) => _ =>
    {
        _calls++;
        return Task.FromResult(titles.ToList());
    };

    private Task<CacheResult<List<string>>> Get(string key = "movies", bool refresh = false, Func<CancellationToken, Task<List<string>>>? fetch = null) =>
        _cache.Get(_radarr, key, refresh, fetch ?? Answer("A"), CancellationToken.None);

    private HuntarrDb Db() => _app.Services.CreateScope().ServiceProvider.GetRequiredService<HuntarrDb>();

    [Fact]
    public async Task Miss_goes_live_then_serves_fresh_then_stale()
    {
        Assert.Equal(CacheState.Live, (await Get()).State);
        var fresh = await Get(fetch: Answer("B"));
        Assert.Equal((CacheState.Fresh, "A", 1), (fresh.State, fresh.Value.Single(), _calls));

        _clock.Advance(ArrCache.FreshFor + TimeSpan.FromSeconds(1));
        var stale = await Get(fetch: Answer("B"));
        Assert.Equal((CacheState.Stale, "A", 1), (stale.State, stale.Value.Single(), _calls));
    }

    [Fact]
    public async Task Refresh_always_asks_the_arr_and_stores_the_answer()
    {
        await Get();
        var live = await Get(refresh: true, fetch: Answer("B"));
        Assert.Equal((CacheState.Live, "B"), (live.State, live.Value.Single()));
        Assert.Equal(["B"], (await Get(fetch: Answer("C"))).Value);
    }

    [Fact]
    public async Task Invalidated_key_goes_live_others_stay_cached()
    {
        await Get("movies");
        await Get("movie/1");
        await _cache.Invalidate(_radarr.Id, "movies");

        var live = await Get("movies", fetch: Answer("B"));
        Assert.Equal((CacheState.Live, "B"), (live.State, live.Value.Single()));
        Assert.Equal(CacheState.Fresh, (await Get("movie/1")).State);
    }

    [Fact] // CACHE-16
    public async Task Answers_stored_at_the_same_time_are_all_kept()
    {
        await Get("episodes/3", fetch: Answer("old"));
        var go = new TaskCompletionSource();
        Task<CacheResult<List<string>>> Read(int i) => Get($"episodes/{i}", refresh: true, fetch: async _ => { await go.Task; return [$"{i}"]; });
        var reads = Enumerable.Range(1, 60).Select(Read).ToList();
        var late = Read(61);
        await _cache.Invalidate(_radarr.Id, "episodes/61"); // while it's being read
        go.SetResult();
        await Task.WhenAll([.. reads, late]);

        for (var i = 1; i <= 60; i++)
        {
            var read = await Get($"episodes/{i}", fetch: Answer("again"));
            Assert.Equal((CacheState.Fresh, $"{i}"), (read.State, read.Value.Single()));
        }
        Assert.Equal("again", (await Get("episodes/61", fetch: Answer("again"))).Value.Single());
    }

    [Fact]
    public async Task Prefix_invalidates_every_matching_key()
    {
        await Get("calendar/a");
        await Get("calendar/b");
        await Get("movies");
        await _cache.InvalidatePrefix(_radarr.Id, "calendar/");

        Assert.Equal(CacheState.Live, (await Get("calendar/a")).State);
        Assert.Equal(CacheState.Live, (await Get("calendar/b")).State);
        Assert.Equal(CacheState.Fresh, (await Get("movies")).State);
    }

    [Fact]
    public async Task Concurrent_callers_share_one_fetch()
    {
        var gate = new TaskCompletionSource<List<string>>();
        Func<CancellationToken, Task<List<string>>> slow = _ => { _calls++; return gate.Task; };
        var first = Get(fetch: slow);
        var second = Get(refresh: true, fetch: slow);
        gate.SetResult(["A"]);

        Assert.Equal(["A"], (await first).Value);
        Assert.Equal(["A"], (await second).Value);
        Assert.Equal(1, _calls);
    }

    [Fact]
    public async Task Fetch_started_before_an_invalidation_is_neither_stored_nor_joined()
    {
        var (gate, fetching) = (new TaskCompletionSource<List<string>>(), new TaskCompletionSource());
        var old = Get(fetch: _ => { fetching.SetResult(); return gate.Task; });
        await fetching.Task; // the cache is read first: on MariaDB that takes a while
        await _cache.Invalidate(_radarr.Id, "movies");

        var after = await Get(fetch: Answer("new")); // rule 1: not the fetch already in flight
        gate.SetResult(["old"]);
        Assert.Equal(["old"], (await old).Value); // its own caller still gets an answer
        Assert.Equal(["new"], after.Value);
        var stored = await Get();
        Assert.Equal((CacheState.Fresh, "new"), (stored.State, stored.Value.Single()));
    }

    [Fact]
    public async Task Drop_during_fetch_discards_its_answer()
    {
        var (gate, fetching) = (new TaskCompletionSource<List<string>>(), new TaskCompletionSource());
        var old = Get(fetch: _ => { fetching.SetResult(); return gate.Task; });
        await fetching.Task;
        await _cache.Drop(null);
        gate.SetResult(["old"]);
        await old;

        Assert.Empty(Db().ArrCache);
    }

    [Fact]
    public async Task Unreachable_arr_serves_last_known_data_even_if_invalid()
    {
        await Get();
        await _cache.Invalidate(_radarr.Id, "movies");
        var result = await Get(fetch: _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "down"));

        Assert.Equal((CacheState.Offline, "A"), (result.State, result.Value.Single()));
        Assert.Equal("Connection refused or host unreachable.", result.Error);
        Assert.Equal(CacheState.Offline, (await Get(fetch: _ => throw new HttpRequestException("bad", null, HttpStatusCode.BadGateway))).State);
    }

    [Fact]
    public async Task Unreachable_arr_without_an_entry_and_a_404_still_fail()
    {
        await Assert.ThrowsAsync<HttpRequestException>(() => Get(fetch: _ => throw new HttpRequestException(HttpRequestError.ConnectionError)));

        await Get();
        await _cache.Invalidate(_radarr.Id, "movies");
        await Assert.ThrowsAsync<HttpRequestException>(() => Get(fetch: _ => throw new HttpRequestException("gone", null, HttpStatusCode.NotFound)));
    }

    [Fact]
    public async Task Older_shape_or_unreadable_json_reads_as_a_miss()
    {
        await Get("movies");
        await Get("movie/1");
        var db = Db();
        await db.ArrCache.Where(e => e.Key == "movies").ExecuteUpdateAsync(u => u.SetProperty(e => e.Shape, ArrCache.Shape - 1));
        await db.ArrCache.Where(e => e.Key == "movie/1").ExecuteUpdateAsync(u => u.SetProperty(e => e.Json, "{not json"));

        Assert.Equal(CacheState.Live, (await Get("movies")).State);
        Assert.Equal(CacheState.Live, (await Get("movie/1")).State);
    }

    [Fact]
    public async Task Drop_removes_one_instance_or_all()
    {
        var sonarr = new Instance { Id = Guid.NewGuid(), App = ArrApp.Sonarr, Name = "Sonarr" };
        await Get();
        await _cache.Get(sonarr, "series", false, Answer("S"), CancellationToken.None);

        await _cache.Drop(_radarr.Id);
        Assert.Equal([sonarr.Id], Db().ArrCache.Select(e => e.InstanceId).ToList());
        await _cache.Drop(null);
        Assert.Empty(Db().ArrCache);
    }

    [Fact]
    public async Task Reads_touch_read_at_at_most_daily()
    {
        await Get();
        var stored = Db().ArrCache.Single().ReadAt;
        _clock.Advance(TimeSpan.FromHours(1));
        await Get();
        Assert.Equal(stored, Db().ArrCache.Single().ReadAt);

        _clock.Advance(TimeSpan.FromDays(1));
        await _cache.Get(_radarr, "movies", false, Answer("A"), CancellationToken.None, freshFor: TimeSpan.FromDays(7));
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, Db().ArrCache.Single().ReadAt);
    }

    /// <summary>CACHE-08: the record types stored in the cache. Changing one without bumping <see cref="ArrCache.Shape"/> would
    /// deserialise old rows with the new fields missing.</summary>
    [Fact]
    public void Cached_shapes_change_only_with_a_shape_bump()
    {
        Type[] cached = [typeof(List<RadarrMovieIn>), typeof(List<SonarrSeries>), typeof(SonarrEpisodesIn),
            typeof(List<LidarrArtist>), typeof(List<LidarrAlbum>), typeof(List<LidarrTrackFile>), typeof(LidarrTracksIn),
            typeof(List<SonarrCalendarIn>), typeof(List<RadarrCalendarMovie>), typeof(List<LidarrCalendarIn>), typeof(Discover), typeof(ArtistDiscover),
            typeof(SeriesDiscover), typeof(SonarrImportsIn), typeof(RadarrCollectionsIn), typeof(List<RnHuntarr.Plex.PlexEpisode>),
            typeof(RnHuntarr.Subtitles.MissingSubtitles), typeof(List<RadarrCredit>), typeof(Tmdb.More), typeof(Tmdb.Person)];
        var signature = string.Join("\n", cached.Select(t => Signature(t, [])));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signature)))[..16];
        Assert.True(Shapes.GetValueOrDefault(ArrCache.Shape) == hash,
            $"A cached record changed shape. Bump ArrCache.Shape and record {ArrCache.Shape + 1} => \"{hash}\" here.\n{signature}");
    }

    private static readonly Dictionary<int, string> Shapes = new() { [25] = "3830AA84A4A84589", [26] = "61117CA936B9C05F", [27] = "2F1016D49C16FFAB", [28] = "E83DD9B2D9EE73CF", [29] = "EEE0627966F99AE5" };

    private static string Signature(Type t, HashSet<Type> seen)
    {
        if (t.IsGenericType) return $"{t.Name}<{string.Join(",", t.GetGenericArguments().Select(a => Signature(a, seen)))}>";
        if (t.Namespace?.StartsWith("RnHuntarr") != true || !seen.Add(t)) return t.Name;
        return $"{t.Name}{{{string.Join(";", t.GetProperties().OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => $"{p.Name}:{Signature(p.PropertyType, seen)}"))}}}";
    }
}
