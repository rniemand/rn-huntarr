using System.Globalization;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;
using RnHuntarr.Notify;

namespace RnHuntarr;

/// <summary>USERS-38: SecondsLeft: how much video can still be watched now; null: no limit. Why: what to say once there is none left. Asked: for more, and nobody answered yet (USERS-40).</summary>
public sealed record ScreenTimeOut(int? SecondsLeft, string? Why, bool Asked = false);
/// <summary>Asked: only while the account waits for an answer (USERS-41): another admin may have been first.</summary>
public sealed record MoreTime(int Minutes, bool Asked = false);

/// <summary>USERS-38: how much video a user may watch in a day, and when none. By the server's clock and calendar; music doesn't count.</summary>
public static class ScreenTime
{
    public const int MostMinutes = 24 * 60;

    public static bool Has(User? user) => user is { Role: UserRole.User } && (user.DailyMinutes is not null || user.BedStart is not null || user.OwnWeekend);

    /// <summary>USERS-40: what an admin can give at a time, and how long asking again waits.</summary>
    public static readonly int[] Steps = [15, 30, 60];
    public static readonly TimeSpan AskAgain = TimeSpan.FromMinutes(30);

    /// <param name="watched">Seconds, today.</param>
    /// <param name="extra">Minutes an admin gave today.</param>
    /// <param name="open">Seconds for which it is no bedtime, whatever the clock says.</param>
    public static ScreenTimeOut Of(User? user, double watched, DateTime local, int extra = 0, double open = 0)
    {
        if (!Has(user)) return new(null, null);
        var today = DateOnly.FromDateTime(local);
        var nights = Enumerable.Range(-2, 5).Select(n => Night(user!, today.AddDays(n))).OfType<(DateTime From, DateTime Until)>().ToList();
        var ends = nights.Where(n => n.From <= local && local < n.Until).Select(n => (DateTime?)n.Until).Max();
        if (ends is { } again && open <= 0) return new(0, $"It is bedtime. Videos play again from {again.ToString("HH:mm", CultureInfo.InvariantCulture)}.");
        var most = Minutes(user!, today) + extra;
        double? left = most * 60 - watched;
        if (left <= 0) return new(0, most > 0 ? $"You watched for {Length(most.Value)} today, which is as much as this account can.{(Minutes(user!, today.AddDays(1)) == 0 ? "" : " Tomorrow there is more.")}"
            : user!.OwnWeekend ? "This account can't watch videos today." : "This account can't watch videos.");
        var bed = ends is not null ? open : nights.Where(n => n.From > local && n.From <= local.AddDays(1)).Select(n => (double?)Math.Max(open, (n.From - local).TotalSeconds)).Min();
        if (left is null || bed < left) left = bed;
        return new((int?)left, null);
    }

    private static int? Minutes(User user, DateOnly day) => user.OwnWeekend && day.DayOfWeek is (DayOfWeek.Saturday or DayOfWeek.Sunday) ? user.WeekendMinutes : user.DailyMinutes;

    /// <summary>The bedtime of the evening of <paramref name="day"/>; one that starts before noon is after midnight. USERS-42: Friday's and Saturday's are the weekend's.</summary>
    private static (DateTime From, DateTime Until)? Night(User user, DateOnly day)
    {
        var (start, end) = user.OwnWeekend && day.DayOfWeek is (DayOfWeek.Friday or DayOfWeek.Saturday) ? (user.WeekendBedStart, user.WeekendBedEnd) : (user.BedStart, user.BedEnd);
        if (start is not { } from || end is not { } until || from == until) return null;
        var begins = (from.Hour < 12 ? day.AddDays(1) : day).ToDateTime(from);
        return (begins, begins.Date.Add(until.ToTimeSpan()).AddDays(until < from ? 1 : 0));
    }

    private static string Length(int minutes) => string.Join(" ", new[] { minutes >= 60 ? $"{minutes / 60} {(minutes / 60 == 1 ? "hour" : "hours")}" : "", minutes % 60 > 0 ? $"{minutes % 60} {(minutes % 60 == 1 ? "minute" : "minutes")}" : "" }.Where(t => t.Length > 0));

    public static Task<ScreenTimeOut> Now(HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) => Now(Auth.Account(ctx), db, clock, ct);

    public static async Task<ScreenTimeOut> Now(User? user, HuntarrDb db, TimeProvider clock, CancellationToken ct)
    {
        if (!Has(user)) return new(null, null);
        var (day, now) = (Day(clock), clock.GetUtcNow().UtcDateTime);
        var rows = await db.ScreenDays.AsNoTracking().Where(d => d.UserId == user!.Id && (d.Day == day || d.OpenUntil > now)).ToListAsync(ct); // given before midnight, it goes on after it
        var today = rows.Find(d => d.Day == day);
        return Of(user, today?.Seconds ?? 0, clock.GetLocalNow().DateTime, today?.ExtraMinutes ?? 0, rows.Max(d => d.OpenUntil) is { } open ? (open - now).TotalSeconds : 0)
            with { Asked = today?.AskedAt > now - AskAgain };
    }

    public static DateOnly Day(TimeProvider clock) => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
    private static async Task<ScreenDay> Today(HuntarrDb db, int user, TimeProvider clock, CancellationToken ct)
    {
        var day = Day(clock);
        if (await db.ScreenDays.SingleOrDefaultAsync(d => d.UserId == user && d.Day == day, ct) is not { } today) db.ScreenDays.Add(today = new() { UserId = user, Day = day });
        return today;
    }

    /// <summary>Adds to today's; the caller saves.</summary>
    public static async Task Add(HuntarrDb db, int user, double seconds, TimeProvider clock, CancellationToken ct) => (await Today(db, user, clock, ct)).Seconds += seconds;

    /// <summary>USERS-41</summary>
    public static async Task<bool> Waits(HuntarrDb db, int user, TimeProvider clock, CancellationToken ct) => (await Today(db, user, clock, ct)).AskedAt is not null;

    /// <summary>USERS-40: for today, and from now on when it is bedtime by then. The caller saves. Returns until when, by the server's clock.</summary>
    public static async Task<DateTime> Give(HuntarrDb db, int user, int minutes, TimeProvider clock, CancellationToken ct)
    {
        var today = await Today(db, user, clock, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        today.ExtraMinutes = Math.Min(today.ExtraMinutes + minutes, MostMinutes);
        today.OpenUntil = (today.OpenUntil > now ? today.OpenUntil.Value : now).AddMinutes(minutes);
        today.AskedAt = null;
        return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(today.OpenUntil.Value, DateTimeKind.Utc), clock.LocalTimeZone);
    }

    /// <summary>A file that is downloaded plays without RnHuntarr, so without the limit too; null: go on.</summary>
    public static IResult? NoDownload(HttpContext ctx) => Has(Auth.Account(ctx)) ? Results.Json(new { error = "This account has a screen time, so it can't download videos." }, statusCode: StatusCodes.Status403Forbidden) : null;

    public static void MapScreenTimeEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/media/screen-time", (HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) => Now(ctx, db, clock, ct));

        // USERS-40
        app.MapPost("/api/media/screen-time/ask", async (HttpContext ctx, HuntarrDb db, WebPush push, TimeProvider clock, CancellationToken ct) =>
        {
            if (Auth.Account(ctx) is not { } user || !Has(user)) return Results.Conflict(new { error = "This account has no screen time." });
            var (today, now) = (await Today(db, user.Id, clock, ct), clock.GetUtcNow().UtcDateTime);
            if (today.AskedAt > now - AskAgain) return Results.NoContent(); // they know
            today.AskedAt = now;
            await db.SaveChangesAsync(ct);
            push.SendAdmins(PushKinds.NewRequests, user.Id, $"{user.Username} asks for more screen time", "Give 15, 30 or 60 minutes for today under Users.", "/users", time: user.Id);
            return Results.NoContent();
        });
    }
}
