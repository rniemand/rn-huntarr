using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Media;

/// <summary>MEDIA-41: a movie or show and how long it was watched; Episodes: how many different ones, 0 for a movie.</summary>
public sealed record ViewingTitle(string Kind, Guid InstanceId, int Id, string Title, string? Poster, double Seconds, int Episodes);
public sealed record ViewingGenre(string Name, double Seconds);
/// <summary>Streak: MEDIA-95: the most days in a row with something. Months: the seconds of each, January first; Movies and Episodes: how many different ones were watched. Years: those with something, the last first.</summary>
public sealed record ViewingYear(int Year, List<int> Years, double Seconds, int Movies, int Episodes, double[] Months, List<ViewingTitle> Titles, List<ViewingGenre> Genres, List<MediaUnreachable> Unreachable, int Streak = 0);

/// <summary>MEDIA-41: what an account watched in a year.</summary>
public static class Viewing
{
    private const int Most = 10;
    /// <summary>A place is saved every 10 seconds; one after a longer silence says nothing about the time between.</summary>
    private const double Silence = 60;

    /// <summary>How long was watched between two saved places: what went by on the clock, but no more than the video moved on, so a pause and a skip count for nothing extra.</summary>
    public static double Between(double before, DateTime at, double after, DateTime now) =>
        (now - at).TotalSeconds is > 0 and <= Silence and var passed && after > before ? Math.Min(passed, after - before) : 0;

    /// <summary>MEDIA-95: the most days in a row.</summary>
    public static int Streak(IEnumerable<DateOnly> days)
    {
        var (most, run, last) = (0, 0, -2);
        foreach (var day in days.Select(d => d.DayNumber).Distinct().Order())
        {
            run = day == last + 1 ? run + 1 : 1;
            (most, last) = (Math.Max(most, run), day);
        }
        return most;
    }

    /// <summary>What was timed, and of what never was (from before MEDIA-41, or watched in Plex) its length or place, on the day it was last watched. Marked by hand: neither.</summary>
    public static List<WatchedTime> All(IEnumerable<WatchedTime> timed, IEnumerable<WatchProgress> progress, IEnumerable<PastViewing> past, TimeZoneInfo zone)
    {
        var all = timed.ToList();
        var known = all.ToLookup(t => (t.InstanceId, t.ItemId), t => t.Day);
        // WATCH-56: each viewing by itself; timed are the days after the one before it, until its own (the last one: without end)
        foreach (var item in Rewatch.All(progress, past).Where(p => p.Watched || MediaPlan.HasPlace(p)).GroupBy(p => (p.InstanceId, p.ItemId)))
        {
            var (viewings, before) = (item.OrderBy(p => p.UpdatedAt).ToList(), DateOnly.MinValue);
            foreach (var p in viewings)
            {
                var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(p.UpdatedAt, DateTimeKind.Utc), zone));
                if (p.Duration > 0 && day != before && !known[item.Key].Any(d => d > before && (d <= day || p == viewings[^1])))
                    all.Add(new() { InstanceId = p.InstanceId, ItemId = p.ItemId, SeriesId = p.SeriesId, Seconds = p.Watched ? p.Duration : p.Position, Day = day });
                before = day;
            }
        }
        return all;
    }

    public static void MapViewingEndpoints(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/media/viewing", async (int? year, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TimeProvider clock, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            var all = All(await db.WatchedTimes.AsNoTracking().Where(t => t.UserId == user).ToListAsync(ct), await db.WatchProgress.AsNoTracking().Where(p => p.UserId == user).ToListAsync(ct),
                await db.PastViewings.AsNoTracking().Where(v => v.UserId == user).ToListAsync(ct), clock.LocalTimeZone);
            var years = all.Select(t => t.Day.Year).Distinct().OrderDescending().ToList();
            var shown = year ?? years.FirstOrDefault(clock.GetLocalNow().Year);
            var rows = all.Where(t => t.Day.Year == shown).ToLookup(t => t.InstanceId);
            // titles that are gone since count in the numbers, but have no name any more
            var read = await MediaEndpoints.Every<List<(ViewingTitle Title, List<string> Genres)>>(db, arr, ct, async (i, _, client) =>
            {
                if (!rows.Contains(i.Id)) return ([], []);
                var by = rows[i.Id].GroupBy(t => t.SeriesId > 0 ? t.SeriesId : t.ItemId).ToDictionary(g => g.Key, g => g.ToList());
                if (i.App == ArrApp.Radarr)
                {
                    var movies = await MediaEndpoints.Films(ctx, cache, i, client, false, ct);
                    return ([movies], [.. movies.Value.Where(m => by.ContainsKey(m.Id)).Select(m =>
                        (new ViewingTitle("movie", i.Id, m.Id, m.Title, SearchIndex.Cover(i.Id, m.Images, "poster"), by[m.Id].Sum(t => t.Seconds), 0), m.Genres ?? []))]);
                }
                var shows = await MediaEndpoints.Series(ctx, cache, i, client, false, ct);
                return ([shows], [.. shows.Value.Where(s => by.ContainsKey(s.Id)).Select(s =>
                    (new ViewingTitle("show", i.Id, s.Id, s.Title, SearchIndex.Cover(i.Id, s.Images, "poster"), by[s.Id].Sum(t => t.Seconds), by[s.Id].Select(t => t.ItemId).Distinct().Count()), s.Genres ?? []))]);
            });
            var titles = read.SelectMany(r => r.Value ?? []).ToList();
            var these = rows.SelectMany(g => g).ToList();
            var months = new double[12];
            foreach (var t in these) months[t.Day.Month - 1] += t.Seconds;
            return new ViewingYear(shown, years, these.Sum(t => t.Seconds), Different(these.Where(t => t.SeriesId == 0)), Different(these.Where(t => t.SeriesId > 0)), months,
                [.. titles.Select(t => t.Title).OrderByDescending(t => t.Seconds).Take(Most)],
                [.. titles.SelectMany(t => t.Genres.Distinct().Select(g => (Genre: g, t.Title.Seconds))).GroupBy(g => g.Genre).Select(g => new ViewingGenre(g.Key, g.Sum(x => x.Seconds)))
                    .OrderByDescending(g => g.Seconds).ThenBy(g => g.Name, StringComparer.Ordinal).Take(Most)],
                MediaEndpoints.Unreachable(ctx.Response, read), Streak(these.Select(t => t.Day)));

            static int Different(IEnumerable<WatchedTime> rows) => rows.Select(t => (t.InstanceId, t.ItemId)).Distinct().Count();
        });
}
