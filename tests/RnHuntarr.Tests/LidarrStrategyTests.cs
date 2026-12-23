using System.Text.Json.Nodes;
using RnHuntarr.Data;
using RnHuntarr.Engine;
using RnHuntarr.Engine.Strategies;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>
/// S18 Lidarr strategies against <c>wanted/missing</c> recorded from Lidarr 3.1.6: Portishead (artist 1) misses albums
/// 1, 2, 3; Massive Attack (artist 2) misses 4–8. <c>wanted/cutoff</c> is hand-made in the same shape (albums 1, 2, 6).
/// </summary>
public sealed class LidarrStrategyTests : IDisposable
{
    private readonly HuntHarness _h = new(ArrApp.Lidarr);
    private readonly LidarrStrategy _lidarr = new();
    private readonly Dictionary<string, string> _fixtures = new()
    {
        ["wanted/missing"] = Fixture("lidarr/wanted-missing.json"),
        ["wanted/cutoff"] = Fixture("lidarr/wanted-cutoff.json"),
    };

    public LidarrStrategyTests()
    {
        (_h.Instance.MissingCount, _h.Instance.UpgradeCount) = (10, 10);
        _h.Route = path => _fixtures.TryGetValue(path.Split('?')[0], out var json) ? Json(json) : null;
    }

    public void Dispose() => _h.Dispose();

    private async Task Run(Func<HuntContext, CancellationToken, Task> step)
    {
        async Task<bool> Wrapped() { await step(_h.Hunt(), default); return true; }
        await Drive(_h.Clock, Wrapped(), TimeSpan.FromMilliseconds(50)); // the 0.1 s gap between artist searches
    }

    private Task Missing() => Run(_lidarr.HuntMissing);
    private Task Upgrade() => Run(_lidarr.HuntUpgrade);

    private List<int> ArtistSearches => _h.Commands.Select(c =>
    {
        Assert.Equal("ArtistSearch", c["name"]!.GetValue<string>());
        return c["artistId"]!.GetValue<int>();
    }).ToList();

    private int[] AlbumSearch => Assert.Single(_h.Commands, c => c["name"]!.GetValue<string>() == "AlbumSearch")["albumIds"]!
        .AsArray().Select(i => i!.GetValue<int>()).Order().ToArray();

    private List<string> Keys => _h.Db().SearchedEntities.AsEnumerable().Select(s => $"{s.EntityType}:{s.EntityKey}").Order().ToList();

    private void EditAlbums(Func<JsonObject, bool> which, Action<JsonObject> edit)
    {
        var root = JsonNode.Parse(_fixtures["wanted/missing"])!;
        foreach (var album in root["records"]!.AsArray().Select(a => a!.AsObject()).Where(which)) edit(album);
        _fixtures["wanted/missing"] = root.ToJsonString();
    }

    private static Func<JsonObject, bool> Id(params int[] ids) => a => ids.Contains(a["id"]!.GetValue<int>());

    private static Func<JsonObject, bool> OfArtist(int id) => a => a["artistId"]!.GetValue<int>() == id;

    // --- missing, artist mode (HUNT-LI-1) ---------------------------------------------------------------------------

    [Fact]
    public async Task Artist_mode_searches_each_artist_and_counts_its_albums()
    {
        await Missing();

        Assert.Equal(["wanted/missing?includeArtist=true&monitored=true&page=1&pageSize=1000"], _h.Gets);
        Assert.Equal([1, 2], ArtistSearches.Order());
        var db = _h.Db();
        Assert.Equal(["Massive Attack", "Portishead"], db.History.Select(h => h.DisplayName).Order());
        Assert.Equal(["/artist/10adbe5e-a2c0-4bf3-8249-2b4cbf6e6ca8", null], db.History.OrderBy(h => h.DisplayName).Select(h => h.LinkPath)); // HIST-07
        Assert.Equal([3, 5], db.History.OrderBy(h => h.DisplayName).Select(h => h.ItemsInCommand).Reverse()); // Portishead 3, Massive Attack 5
        Assert.Equal(8, db.Stats.Single().Hunted); // STAT-01: + albums covered
        Assert.Equal(2, db.HourlyCaps.Single().Commands);
        Assert.Equal(["album:1", "album:2", "album:3", "album:4", "album:5", "album:6", "album:7", "album:8", "artist:1", "artist:2"], Keys);
    }

    [Fact]
    public async Task Artist_mode_samples_artists_and_skips_recently_searched_ones()
    {
        _h.Instance.MissingCount = 1;
        await Missing();
        await Missing();
        await Missing(); // both artists in cool-down now

        Assert.Equal([1, 2], ArtistSearches.Order());
    }

    [Theory] // HUNT-29
    [InlineData("artist")]
    [InlineData("album")]
    public async Task Hunts_keep_to_the_tag_settings(string mode)
    {
        EditAlbums(OfArtist(1), a => a["artist"]!["tags"] = new JsonArray(5));
        EditAlbums(OfArtist(2), a => a["artist"]!["tags"] = new JsonArray(6));
        (_h.Instance.MissingMode, _h.Instance.OnlyTagId) = (mode, 5);
        await Missing();
        if (mode == "artist") Assert.Equal([1], ArtistSearches);
        else Assert.Equal([1, 2, 3], AlbumSearch);
    }

    [Theory] // HUNT-30: album 2 (artist 1) or 6 (artist 2) came out last
    [InlineData("artist", 2, 1)]
    [InlineData("artist", 6, 2)]
    [InlineData("album", 2, 2)]
    [InlineData("album", 6, 6)]
    public async Task Newest_first_searches_the_latest_release(string mode, int latest, int searched)
    {
        EditAlbums(_ => true, a => a["releaseDate"] = "2000-01-01T00:00:00Z");
        EditAlbums(Id(latest), a => a["releaseDate"] = "2026-01-01T00:00:00Z");
        (_h.Instance.NewestFirst, _h.Instance.MissingMode, _h.Instance.MissingCount) = (true, mode, 1);
        await Missing();
        Assert.Equal([searched], mode == "artist" ? ArtistSearches : AlbumSearch);
    }

    [Theory] // STATE-11: an ArtistSearch would take the skipped album along, also one that isn't missing
    [InlineData(2, new[] { 1, 3 })]
    [InlineData(99, new[] { 1, 2, 3 })]
    public async Task Artist_mode_searches_the_other_albums_of_an_artist_with_a_skipped_one(int skip, int[] searched)
    {
        _h.Skip("album", skip);
        var serve = _h.Route;
        _h.Route = path => path == "album?artistId=1" ? Json($$"""[{"id":{{skip}},"artistId":1}]""") : path == "album?artistId=2" ? Json("[]") : serve(path);

        await Missing();
        await Missing(); // all wait now

        Assert.Equal(searched, AlbumSearch);
        Assert.Equal(2, Assert.Single(_h.Commands, c => c["name"]!.GetValue<string>() == "ArtistSearch")["artistId"]!.GetValue<int>());
    }

    [Fact] // STATE-09
    public async Task Artist_mode_skips_an_artist_until_one_of_its_albums_is_due()
    {
        _h.Instance.MissingCount = 5;
        await Missing();
        _h.Clock.Advance(TimeSpan.FromHours(_h.General.ResearchAfterHours));
        await Missing(); // the second search: they wait twice as long now
        Assert.Equal([1, 1, 2, 2], ArtistSearches.Order());
        _h.Clock.Advance(TimeSpan.FromHours(_h.General.ResearchAfterHours));
        await Missing();
        Assert.Equal(4, ArtistSearches.Count);
    }

    [Fact]
    public async Task Artist_mode_drops_unmonitored_artists_unless_monitored_only_is_off()
    {
        EditAlbums(OfArtist(2), a => a["artist"]!["monitored"] = false);
        await Missing();
        Assert.Equal([1], ArtistSearches);

        _h.Instance.MonitoredOnly = false;
        _h.Clock.Advance(TimeSpan.FromDays(30)); // past the cool-down
        await Missing();
        Assert.Equal([1, 1, 2], ArtistSearches.Order());
        Assert.EndsWith("wanted/missing?includeArtist=true&page=1&pageSize=1000", _h.Gets[^1]);
    }

    [Fact]
    public async Task Artist_mode_counts_only_released_albums_and_skips_artists_with_none()
    {
        EditAlbums(Id(3), a => a["releaseDate"] = "2027-03-01T00:00:00Z");
        EditAlbums(Id(1), a => a.Remove("releaseDate")); // undated counts as future (D-6)
        EditAlbums(OfArtist(2), a => a["releaseDate"] = "2027-01-01T00:00:00Z");

        await Missing();

        Assert.Equal([1], ArtistSearches);
        Assert.Equal(1, _h.Db().Stats.Single().Hunted); // Dummy only
        Assert.Equal(["album:2", "artist:1"], Keys);
    }

    [Fact]
    public async Task Artist_mode_stops_when_the_hourly_cap_runs_out()
    {
        _h.Instance.HourlyCap = 1;
        await Missing();
        Assert.Single(ArtistSearches);
    }

    // --- the quality profile for searches (LPROF-01) ----------------------------------------------------------------

    private List<JsonNode> ProfileChanges => _h.Arr.Requests.Where(r => r.Method == HttpMethod.Put && r.Url.EndsWith("/artist/editor"))
        .Select(r => JsonNode.Parse(r.Body!)!).ToList();

    private void UseProfile(int id)
    {
        _h.Instance.QualityProfileId = id;
        _fixtures["qualityprofile"] = """[{"id": 1, "name": "Any"}, {"id": 7, "name": "MP3"}]""";
        _fixtures["artist/editor"] = "[]";
        EditAlbums(OfArtist(1), a => a["artist"]!["qualityProfileId"] = 7); // already on it
        EditAlbums(OfArtist(2), a => a["artist"]!["qualityProfileId"] = 1);
    }

    [Theory]
    [InlineData("artist")]
    [InlineData("album")]
    public async Task Artists_on_another_profile_are_moved_to_the_chosen_one_before_the_search(string mode)
    {
        _h.Instance.MissingMode = mode;
        UseProfile(7);
        await Missing();

        var change = Assert.Single(ProfileChanges);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"artistIds": [2], "qualityProfileId": 7}"""), change), change.ToJsonString());
        var sent = _h.Arr.Requests.ToList();
        var search = sent.FindIndex(r => r.Url.EndsWith("/command") && (mode == "album" || r.Body!.Contains("\"artistId\":2")));
        Assert.InRange(sent.FindIndex(r => r.Method == HttpMethod.Put), 0, search - 1);
    }

    [Fact]
    public async Task No_profile_chosen_changes_no_artist_and_a_deleted_one_stops_the_search()
    {
        UseProfile(7);
        _h.Instance.QualityProfileId = null;
        await Missing();
        Assert.Empty(ProfileChanges);

        _h.Clock.Advance(TimeSpan.FromDays(30)); // past the cool-down
        var before = _h.Commands.Count;
        _h.Instance.MissingMode = "album";
        _h.Instance.QualityProfileId = 99;
        var e = await Assert.ThrowsAsync<MissingQualityProfile>(Missing);
        Assert.Contains("no longer in Lidarr", Arr.ArrErrors.Describe(e, ArrApp.Lidarr));
        Assert.Empty(ProfileChanges);
        Assert.Equal(before, _h.Commands.Count);
    }

    // --- missing, album mode (HUNT-LI-2) ----------------------------------------------------------------------------

    [Fact]
    public async Task Album_mode_sends_one_album_search_and_counts_each_album()
    {
        (_h.Instance.MissingMode, _h.Instance.MissingCount) = ("album", 3);
        await Missing();

        Assert.Equal(3, AlbumSearch.Length);
        var db = _h.Db();
        Assert.Equal(3, db.Stats.Single().Hunted); // DEF-04: +1 per album, not per batch
        Assert.Equal(1, db.HourlyCaps.Single().Commands);
        Assert.All(db.History, h => Assert.Matches("^(Portishead|Massive Attack) - ", h.DisplayName));
        Assert.Equal(3, db.History.Count());
        Assert.All(Keys, k => Assert.StartsWith("album:", k));
    }

    [Fact]
    public async Task Album_mode_skips_recently_searched_and_future_albums()
    {
        (_h.Instance.MissingMode, _h.Instance.MissingCount) = ("album", 5);
        EditAlbums(Id(8), a => a["releaseDate"] = "2027-03-01T00:00:00Z");
        await Missing();
        await Missing();

        var searched = _h.Commands.SelectMany(c => c["albumIds"]!.AsArray().Select(i => i!.GetValue<int>())).Order();
        Assert.Equal([1, 2, 3, 4, 5, 6, 7], searched); // 7 eligible, none twice, 8 never
        Assert.Contains("Portishead - Dummy", _h.Db().History.Select(h => h.DisplayName));
    }

    // --- upgrade (HUNT-LI-3) ----------------------------------------------------------------------------------------

    [Fact]
    public async Task Upgrade_sends_one_album_search_for_the_cutoff_unmet_albums()
    {
        await Upgrade();

        Assert.Equal(["wanted/cutoff?includeArtist=true&monitored=true&page=1&pageSize=1000"], _h.Gets);
        Assert.Equal([1, 2, 6], AlbumSearch);
        var db = _h.Db();
        Assert.Equal(3, db.Stats.Single().Upgraded);
        Assert.Equal(["Massive Attack - Blue Lines", "Portishead - Dummy", "Portishead - Portishead"], db.History.Select(h => h.DisplayName).Order());
        Assert.Equal("/artist/10adbe5e-a2c0-4bf3-8249-2b4cbf6e6ca8", db.History.Single(h => h.DisplayName == "Massive Attack - Blue Lines").LinkPath); // albums link to the artist
        Assert.All(db.History, h => Assert.Equal("upgrade", h.Operation));
    }

    [Fact]
    public async Task Nothing_eligible_sends_nothing()
    {
        _h.Instance.MissingMode = "album";
        EditAlbums(_ => true, a => a["monitored"] = false);
        await Missing();
        Assert.Empty(_h.Commands);
    }
}
