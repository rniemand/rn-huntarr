using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;
using RnHuntarr.Media;

namespace RnHuntarr.Arr;

/// <summary>CAL-01: a release in the calendar feed. End null: all day.</summary>
public sealed record FeedEvent(string Id, DateTimeOffset Start, TimeSpan? Length, string Title, string? About);

/// <summary>CAL: the Calendar page's releases as a link that a phone's or computer's calendar subscribes to. Whoever has the link can read it, so it is off until
/// an admin makes one, and a new one ends the last.</summary>
public static class CalendarFeed
{
    /// <summary>Whole days, so the *arrs are asked once a day at most (CACHE-01).</summary>
    public const int DaysBack = 30, DaysAhead = 90;

    public static void MapCalendarFeed(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/calendar-link", async (HuntarrDb db, CancellationToken ct) =>
            Results.Ok(new { path = Path(await db.GeneralSettings.AsNoTracking().SingleAsync(ct)) }));
        app.MapPost("/api/calendar-link", async (HuntarrDb db, CancellationToken ct) =>
        {
            var key = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            await db.GeneralSettings.ExecuteUpdateAsync(s => s.SetProperty(g => g.CalendarKey, key), ct);
            return Results.Ok(new { path = Path(await db.GeneralSettings.AsNoTracking().SingleAsync(ct)) });
        });
        app.MapDelete("/api/calendar-link", async (HuntarrDb db, CancellationToken ct) =>
        {
            await db.GeneralSettings.ExecuteUpdateAsync(s => s.SetProperty(g => g.CalendarKey, ""), ct);
            return Results.NoContent();
        });

        // Without a sign-in: a calendar app can't. The key in the address is the permission.
        app.MapGet("/api/calendar/{key}/releases.ics", async (string key, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TimeProvider clock, CancellationToken ct) =>
        {
            var real = await db.GeneralSettings.Select(s => s.CalendarKey).SingleAsync(ct);
            if (real.Length == 0 || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(real), Encoding.UTF8.GetBytes(key))) return Results.NotFound();
            var now = clock.GetUtcNow();
            var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
            var (from, to) = ($"{today.AddDays(-DaysBack):yyyy-MM-ddTHH:mm:ssZ}", $"{today.AddDays(DaysAhead):yyyy-MM-ddTHH:mm:ssZ}");
            async Task<List<FeedEvent>> Read<T>(Instance i, ArrClient client, string more, Func<T, IEnumerable<FeedEvent>> of) =>
                [.. (await cache.Get(i, $"calendar/{from}/{to}", false, t => client.Get<List<T>>($"calendar?start={from}&end={to}&unmonitored=true{more}", t), ct)).Value.SelectMany(of)];
            var videos = await MediaEndpoints.Every<List<FeedEvent>>(db, arr, ct, async (i, _, client) => ([], i.App == ArrApp.Sonarr
                ? await Read<SonarrCalendarIn>(i, client, "&includeSeries=true", e => Episode(i, e)) : await Read<RadarrCalendarMovie>(i, client, "", m => Movie(i, m))));
            var read = videos.Concat(await MediaEndpoints.Every<List<FeedEvent>>(db, arr, ct, async (i, _, client) => ([], await Read<LidarrCalendarIn>(i, client, "&includeArtist=true", a => Album(i, a))), music: true)).ToList();
            // An app that doesn't answer must not empty the calendar: the subscriber keeps what it has and asks again.
            if (read.Exists(r => r.Error is not null)) return Results.Json(new { error = "Not every app answers." }, statusCode: StatusCodes.Status503ServiceUnavailable);
            ctx.Response.Headers.CacheControl = "private, no-store";
            return Results.Text(Text(read.SelectMany(r => r.Value ?? []).OrderBy(e => e.Start), now), "text/calendar; charset=utf-8");
        }).AllowAnonymous();
    }

    /// <summary>With RnHuntarr's own address in front when it is known (NOTIFY-06).</summary>
    private static string? Path(GeneralSettings s) => s.CalendarKey.Length == 0 ? null : $"{s.PublicUrl.TrimEnd('/')}/api/calendar/{s.CalendarKey}/releases.ics";

    private static IEnumerable<FeedEvent> Episode(Instance i, SonarrCalendarIn e) => e is { Monitored: true, AirDateUtc: { } at }
        ? [new($"{i.Id}-episode-{e.Id}", at, TimeSpan.FromMinutes(30), $"{e.Series?.Title ?? "Unknown show"} S{e.SeasonNumber:00}E{e.EpisodeNumber:00}", e.Title)] : [];

    private static IEnumerable<FeedEvent> Movie(Instance i, RadarrCalendarMovie m) => m.Monitored
        ? new[] { (m.InCinemas, "In cinemas"), (m.DigitalRelease, "Digital release"), (m.PhysicalRelease, "Disc release") }.Where(r => r.Item1 is not null)
            .Select(r => new FeedEvent($"{i.Id}-movie-{m.Id}-{r.Item2[0]}{r.Item2[3]}", r.Item1!.Value, null, $"{m.Title}{(m.Year > 0 ? $" ({m.Year})" : "")}", r.Item2)) : [];

    private static IEnumerable<FeedEvent> Album(Instance i, LidarrCalendarIn a) => a is { Monitored: true, ReleaseDate: { } at }
        ? [new($"{i.Id}-album-{a.Id}", at, null, $"{a.Artist?.ArtistName ?? "Unknown artist"} – {a.Title}", a.AlbumType)] : [];

    /// <summary>RFC 5545.</summary>
    public static string Text(IEnumerable<FeedEvent> events, DateTimeOffset now)
    {
        var text = new StringBuilder();
        void Line(string s)
        {
            // folded at 75 bytes, never inside a character
            var used = 0;
            foreach (var rune in s.EnumerateRunes())
            {
                if (used + rune.Utf8SequenceLength > 75) { text.Append("\r\n "); used = 1; }
                text.Append(rune.ToString());
                used += rune.Utf8SequenceLength;
            }
            text.Append("\r\n");
        }
        static string Escape(string s) => string.Concat(s.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").ReplaceLineEndings("\\n").Where(c => !char.IsControl(c)));
        static string Stamp(DateTimeOffset t) => t.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        static string Day(DateTimeOffset t) => t.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        foreach (var s in new[] { "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//RnHuntarr//Calendar//EN", "METHOD:PUBLISH", "X-WR-CALNAME:RnHuntarr", "REFRESH-INTERVAL;VALUE=DURATION:PT6H", "X-PUBLISHED-TTL:PT6H" }) Line(s);
        foreach (var e in events)
        {
            Line("BEGIN:VEVENT");
            Line($"UID:{e.Id}@rn-huntarr");
            Line($"DTSTAMP:{Stamp(now)}");
            if (e.Length is { } length)
            {
                Line($"DTSTART:{Stamp(e.Start)}");
                Line($"DTEND:{Stamp(e.Start + length)}");
            }
            else
            {
                Line($"DTSTART;VALUE=DATE:{Day(e.Start)}");
                Line($"DTEND;VALUE=DATE:{Day(e.Start.AddDays(1))}");
            }
            Line($"SUMMARY:{Escape(e.Title)}");
            if (!string.IsNullOrWhiteSpace(e.About)) Line($"DESCRIPTION:{Escape(e.About)}");
            Line("TRANSP:TRANSPARENT");
            Line("END:VEVENT");
        }
        Line("END:VCALENDAR");
        return text.ToString();
    }
}
