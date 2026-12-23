using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Media;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>CLEAN-01..06: what Clean up suggests, and what it leaves alone.</summary>
public sealed class CleanupTests : IAsyncDisposable
{
    private static readonly HashSet<int> None = [];
    private static readonly Instance I = new() { Id = Guid.NewGuid(), Name = "x" };
    private static DateTimeOffset Day(int day) => new(2026, 1, day, 0, 0, 0, TimeSpan.Zero);
    private static WatchProgress Row(int user, int item, bool watched, int day, int series = 0) =>
        new() { UserId = user, ItemId = item, SeriesId = series, Watched = watched, UpdatedAt = Day(day).UtcDateTime };
    private static RadarrMovieIn Movie(int id, bool file = true) =>
        new(id, $"m{id}", 2000, null, null, true, file, true, 1000, null, 0, file ? new(id, null, DateAdded: Day(2)) : null, null, Added: Day(1));
    private static SonarrSeries Show(int id, string status = "ended", int files = 2, DateTimeOffset? aired = null) =>
        new(id, $"s{id}", 2000, status, null, true, null, null, null, new(files, 3, 3, 5000), null, Added: Day(3), PreviousAiring: aired);

    [Fact]
    public void A_movie_is_watched_only_when_everyone_who_began_it_finished()
    {
        var found = CleanupPlan.Movies(I, null, [Movie(1), Movie(2), Movie(3), Movie(4, file: false), Movie(5)],
            [Row(1, 1, true, 10), Row(2, 1, true, 12), Row(1, 2, true, 10), Row(2, 2, false, 11), Row(1, 4, true, 9)], new HashSet<int> { 5 }, new HashSet<int> { 3 });
        Assert.Equal([("m1", "watched", Day(12), false), ("m2", "started", Day(11), false), ("m3", "unplayed", Day(2), true)],
            found.Select(t => (t.Title, t.Reason, t.Since!.Value, t.Kept)));
    }

    [Fact]
    public void A_show_is_watched_once_someone_saw_every_file_and_nobody_is_partway()
    {
        Dictionary<int, IReadOnlySet<int>> episodes = new() { [1] = new HashSet<int> { 10, 11 }, [2] = new HashSet<int> { 20, 21 }, [3] = new HashSet<int> { 30 } };
        var found = CleanupPlan.Shows(I, null, [Show(1), Show(2, "continuing"), Show(3), Show(4, aired: Day(20)), Show(5), Show(6, files: 0), Show(7)],
            [Row(1, 9, true, 5, 1), Row(1, 10, true, 6, 1), Row(1, 11, true, 7, 1), // 9's file is gone
             Row(1, 20, true, 6, 2), // a new episode came
             Row(1, 30, true, 6, 3), Row(2, 30, false, 8, 3),
             Row(1, 50, true, 6, 5)], // its episodes couldn't be read
            episodes, new HashSet<int> { 7 }, None);
        Assert.Equal([("s1", "watched", Day(7), false), ("s2", "started", Day(6), true), ("s3", "started", Day(8), false), ("s4", "unplayed", Day(20), false)],
            found.Select(t => (t.Title, t.Reason, t.Since!.Value, t.Continuing)));
        Assert.Equal((5000, 2), (found[0].Size, found[0].Files));
    }

    private readonly TestApp _app = new();
    public ValueTask DisposeAsync() => _app.DisposeAsync();

    [Fact] // CLEAN-02
    public async Task Says_how_many_shows_could_not_be_checked()
    {
        var http = _app.Api();
        _app.Arr.Respond = (path, _) => path.StartsWith("episode?seriesId=1", StringComparison.Ordinal) ? throw new HttpRequestException(HttpRequestError.ConnectionError)
            : Task.FromResult(Json(path.Split('?')[0] switch
            {
                "series" => """[{"id": 1, "title": "Broken", "statistics": {"episodeFileCount": 1}}, {"id": 2, "title": "Fine", "statistics": {"episodeFileCount": 1}}]""",
                "episode" => """[{"id": 20, "seriesId": 2, "hasFile": true}]""",
                _ => "[]",
            }));
        using var made = await http.PostAsync("/api/apps/sonarr/instances", JsonContent.Create(new { name = "shows", api_url = "http://shows:1", api_key = "0123456789abcdef0123456789abcdef" }));
        var id = JsonNode.Parse(await made.Content.ReadAsStringAsync())!["id"]!.GetValue<Guid>();
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            foreach (var show in new[] { 1, 2 }) db.WatchProgress.Add(new() { UserId = 1, InstanceId = id, SeriesId = show, ItemId = show * 10, Watched = true, UpdatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        var found = JsonNode.Parse(await http.GetStringAsync("/api/cleanup"))!;
        Assert.Equal(("Fine", "watched"), ((string)Assert.Single(found["titles"]!.AsArray())!["title"]!, (string)found["titles"]![0]!["reason"]!));
        Assert.Equal(1, (int)found["unchecked"]!);
    }

    [Fact]
    public async Task Leaves_out_favourites_and_every_My_List_and_remembers_what_to_keep()
    {
        var http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(path.Split('?')[0] switch
            {
                "movie" => Json("""
                    [{"id": 1, "title": "Dune", "hasFile": true, "sizeOnDisk": 7}, {"id": 2, "title": "Loved", "hasFile": true},
                     {"id": 3, "title": "Listed", "hasFile": true}, {"id": 4, "title": "Old", "hasFile": true}]
                    """),
                "qualityprofile" => Json("[]"),
                _ => Json("{}"),
            });
        using var made = await http.PostAsync("/api/apps/radarr/instances", JsonContent.Create(new { name = "movies", api_url = "http://movies:1", api_key = "0123456789abcdef0123456789abcdef" }));
        var id = JsonNode.Parse(await made.Content.ReadAsStringAsync())!["id"]!.GetValue<Guid>();
        async Task Change(Func<HuntarrDb, Task> change)
        {
            using var scope = _app.Services.CreateScope();
            await change(scope.ServiceProvider.GetRequiredService<HuntarrDb>());
        }
        await Change(async db =>
        {
            db.FavoriteMovies.Add(new() { InstanceId = id, MovieId = 2 });
            db.MediaList.Add(new() { UserId = 99, InstanceId = id, ItemId = 3 }); // someone else's
            db.WatchProgress.Add(new() { UserId = 99, InstanceId = id, ItemId = 1, Watched = true, UpdatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        });
        async Task<string> Titles() => string.Join(", ", JsonNode.Parse(await http.GetStringAsync("/api/cleanup"))!["titles"]!.AsArray()
            .Select(t => $"{t!["title"]} {t["reason"]}{((bool)t["kept"]! ? " kept" : "")}"));
        Assert.Equal("Dune watched, Old unplayed", await Titles());

        var keep = $"/api/cleanup/{id}/4/keep";
        for (var n = 0; n < 2; n++) Assert.Equal(HttpStatusCode.NoContent, (await http.PutAsync(keep, null)).StatusCode);
        Assert.Equal("Dune watched, Old unplayed kept", await Titles());
        for (var n = 0; n < 2; n++) Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync(keep)).StatusCode);
        Assert.Equal("Dune watched, Old unplayed", await Titles());
        Assert.Equal(HttpStatusCode.NotFound, (await http.PutAsync($"/api/cleanup/{Guid.NewGuid()}/4/keep", null)).StatusCode);

        await http.PutAsync(keep, null);
        Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync($"/api/instances/{id}/movies/4")).StatusCode);
        await Change(async db => Assert.False(await db.CleanupKeeps.AnyAsync()));
        Assert.StartsWith("movie/4?deleteFiles=true", Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Delete).Url["http://movies:1/api/v3/".Length..]);
    }
}
