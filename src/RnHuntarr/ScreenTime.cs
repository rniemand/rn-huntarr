using System.Globalization;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr;

/// <summary>USERS-38: SecondsLeft: how much video can still be watched now; null: no limit. Why: what to say once there is none left.</summary>
public sealed record ScreenTimeOut(int? SecondsLeft, string? Why);

/// <summary>USERS-38: how much video a user may watch in a day, and when none. By the server's clock and calendar; music doesn't count.</summary>
public static class ScreenTime
{
    public const int MostMinutes = 24 * 60;

    public static bool Has(User? user) => user is { Role: UserRole.User } && (user.DailyMinutes is not null || user.BedStart is not null);

    /// <param name="watched">Seconds, today.</param>
    public static ScreenTimeOut Of(User? user, double watched, DateTime local)
    {
        if (!Has(user)) return new(null, null);
        if (NotificationTarget.QuietLeft(user!.BedStart, user.BedEnd, local) is not null) return new(0, $"It is bedtime. Videos play again from {user.BedEnd!.Value.ToString("HH:mm", CultureInfo.InvariantCulture)}.");
        double? left = user.DailyMinutes is { } most ? most * 60 - watched : null;
        if (left <= 0) return new(0, user.DailyMinutes == 0 ? "This account can't watch videos." : $"You watched for {Length(user.DailyMinutes!.Value)} today, which is as much as this account can. Tomorrow there is more.");
        if (user.BedStart is { } bed && user.BedEnd is not null)
        {
            var until = (bed.ToTimeSpan() - TimeOnly.FromDateTime(local).ToTimeSpan() + TimeSpan.FromDays(1)).TotalSeconds % TimeSpan.FromDays(1).TotalSeconds;
            if (left is null || until < left) left = until;
        }
        return new((int?)left, null);
    }

    private static string Length(int minutes) => string.Join(" ", new[] { minutes >= 60 ? $"{minutes / 60} {(minutes / 60 == 1 ? "hour" : "hours")}" : "", minutes % 60 > 0 ? $"{minutes % 60} {(minutes % 60 == 1 ? "minute" : "minutes")}" : "" }.Where(t => t.Length > 0));

    public static Task<ScreenTimeOut> Now(HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) => Now(Auth.Account(ctx), db, clock, ct);

    public static async Task<ScreenTimeOut> Now(User? user, HuntarrDb db, TimeProvider clock, CancellationToken ct)
    {
        if (!Has(user)) return new(null, null);
        return Of(user, await Today(db, user!.Id, clock, ct), clock.GetLocalNow().DateTime);
    }

    public static DateOnly Day(TimeProvider clock) => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
    private static Task<double> Today(HuntarrDb db, int user, TimeProvider clock, CancellationToken ct)
    {
        var day = Day(clock);
        return db.ScreenDays.Where(d => d.UserId == user && d.Day == day).Select(d => d.Seconds).SingleOrDefaultAsync(ct);
    }

    /// <summary>Adds to today's; the caller saves.</summary>
    public static async Task Add(HuntarrDb db, int user, double seconds, TimeProvider clock, CancellationToken ct)
    {
        var day = Day(clock);
        if (await db.ScreenDays.SingleOrDefaultAsync(d => d.UserId == user && d.Day == day, ct) is not { } today) db.ScreenDays.Add(today = new() { UserId = user, Day = day });
        today.Seconds += seconds;
    }

    /// <summary>A file that is downloaded plays without RnHuntarr, so without the limit too; null: go on.</summary>
    public static IResult? NoDownload(HttpContext ctx) => Has(Auth.Account(ctx)) ? Results.Json(new { error = "This account has a screen time, so it can't download videos." }, statusCode: StatusCodes.Status403Forbidden) : null;

    public static void MapScreenTimeEndpoints(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/media/screen-time", (HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) => Now(ctx, db, clock, ct));
}
