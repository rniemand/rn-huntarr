using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using RnHuntarr.Data;

namespace RnHuntarr;

public sealed record AccountDto(int Id, string Username, UserRole Role, bool TwoFactorEnabled, bool MustChangePassword, DateTime CreatedAt,
    DateTimeOffset? LastSeenAt = null, List<PlayingNow>? Playing = null, int? MaxAge = null, int? AutoMovieProfile = null, int? AutoShowProfile = null, int? RequestsPerMonth = null,
    int? DailyMinutes = null, TimeOnly? BedStart = null, TimeOnly? BedEnd = null, int WatchedToday = 0, int ExtraToday = 0, bool AskedForTime = false, // USERS-38, 40; minutes
    WeekendTime? Weekend = null);
/// <summary>USERS-35: a video being played, with its place in seconds; or, Song, the last one played, in the last 10 minutes.</summary>
public sealed record PlayingNow(string Title, double Position, double Duration, bool Song = false);

/// <summary>USERS-42: null: as every day.</summary>
public sealed record WeekendTime(int? DailyMinutes, TimeOnly? BedStart, TimeOnly? BedEnd);
public sealed record ScreenTimeChange(int? DailyMinutes, TimeOnly? BedStart, TimeOnly? BedEnd, WeekendTime? Weekend = null);

/// <summary>Role: a user unless given (USERS-13).</summary>
public sealed record NewAccount(string? Username, string? Password, UserRole? Role, int? MaxAge = null);

public sealed record RoleChange(UserRole? Role);

/// <summary>USERS-36: null: no limit.</summary>
public sealed record AgeChange(int? MaxAge);

/// <summary>REQ-14: the profiles are the first Radarr's and Sonarr's; null: an admin answers. PerMonth: null: no limit.</summary>
public sealed record RequestRulesChange(int? AutoMovieProfile, int? AutoShowProfile, int? RequestsPerMonth);

public sealed record FirstPassword(string? Password);

/// <summary>USERS-12..17: an admin's care of the other accounts. The routes are admin-only by default (USERS-07) and need a real session, not a bypass.</summary>
public static class UsersEndpoints
{
    public static void MapUsersEndpoints(this WebApplication app)
    {
        var users = app.MapGroup("/api/users").AddEndpointFilter(UserEndpoints.NeedsSession);
        Invitations.MapInvitations(users);

        users.MapGet("", async (HuntarrDb db, Watch.WatchSessions sessions, TimeProvider clock) =>
        {
            var watching = sessions.Now();
            var lately = clock.GetUtcNow().UtcDateTime.AddMinutes(-10);
            var songs = (await db.TrackPlays.AsNoTracking().Where(p => p.LastPlayedAt > lately)
                .Join(db.Songs, p => new { p.InstanceId, p.TrackId }, s => new { s.InstanceId, s.TrackId }, (p, s) => new { p.UserId, p.LastPlayedAt, s.Artist, s.Title }).ToListAsync())
                .ToLookup(p => p.UserId);
            var day = ScreenTime.Day(clock);
            var today = await db.ScreenDays.AsNoTracking().Where(d => d.Day == day).ToDictionaryAsync(d => d.UserId);
            return (await db.Users.AsNoTracking().ToListAsync()).OrderBy(u => u.Username, StringComparer.OrdinalIgnoreCase).Select(u => Dto(u) with
            {
                WatchedToday = (int)((today.GetValueOrDefault(u.Id)?.Seconds ?? 0) / 60),
                ExtraToday = today.GetValueOrDefault(u.Id)?.ExtraMinutes ?? 0,
                AskedForTime = ScreenTime.Has(u) && today.GetValueOrDefault(u.Id)?.AskedAt is not null,
                Playing = [.. watching[u.Id].Select(p => new PlayingNow(p.Title, p.Position, p.Duration)),
                    .. songs[u.Id].OrderByDescending(p => p.LastPlayedAt).Take(1).Select(p => new PlayingNow($"{p.Artist} – {p.Title}", 0, 0, Song: true))],
            }).ToList();
        });

        users.MapPost("", async (NewAccount body, HttpContext ctx, HuntarrDb db, TimeProvider clock, ILoggerFactory logs) =>
        {
            if (await db.GeneralSettings.Select(g => g.AuthMode).SingleAsync() != "login") // USERS-06
                return Results.Conflict(new { error = NeedsLogin });
            var errors = new Dictionary<string, string[]>();
            var username = body.Username?.Trim() ?? "";
            var role = body.Role ?? UserRole.User;
            if (await Auth.NameProblem(db, username, 0) is { } problem) errors["username"] = [problem];
            if (!Auth.IsPassword(body.Password)) errors["password"] = [Auth.PasswordRule];
            if (!Enum.IsDefined(role)) errors["role"] = [RoleRule];
            if (body.MaxAge is < 0 or > AgeLimit.Highest) errors["max_age"] = [AgeRule];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var user = new User
            {
                Username = username, Role = role, PasswordHash = Auth.HashPassword(body.Password!), MustChangePassword = true, MaxAge = body.MaxAge, CreatedAt = clock.GetUtcNow().UtcDateTime,
            };
            db.Users.Add(user);
            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException) when (db.Users.Any(u => u.Username == username)) // added twice at once
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["username"] = ["Another account has this name."] });
            }
            Log(logs).LogInformation("{Admin} added the account {Username} ({Role})", Admin(ctx), username, role);
            return Results.Created($"/api/users/{user.Id}", Dto(user));
        }).RequireRateLimiting(Auth.LoginLimit);

        users.MapPut("/{id:int}/role", (int id, RoleChange body, HttpContext ctx, HuntarrDb db, ILoggerFactory logs) => Change(id, ctx, db, async user =>
        {
            if (body.Role is not { } role || !Enum.IsDefined(role)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["role"] = [RoleRule] });
            if (user.Role == role) return Results.NoContent();
            (user.Role, user.SecurityStamp) = (role, NewStamp()); // USERS-04
            await db.SaveChangesAsync();
            Log(logs).LogInformation("{Admin} changed the role of {Username} to {Role}", Admin(ctx), user.Username, role);
            return Results.NoContent();
        }));

        users.MapPut("/{id:int}/max-age", (int id, AgeChange body, HttpContext ctx, HuntarrDb db, ILoggerFactory logs) => Change(id, ctx, db, async user =>
        {
            if (body.MaxAge is < 0 or > AgeLimit.Highest) return Results.ValidationProblem(new Dictionary<string, string[]> { ["max_age"] = [AgeRule] });
            user.MaxAge = body.MaxAge;
            await db.SaveChangesAsync();
            Log(logs).LogInformation("{Admin} set the age limit of {Username} to {Age}", Admin(ctx), user.Username, body.MaxAge?.ToString() ?? "none");
            return Results.NoContent();
        }));

        users.MapPut("/{id:int}/screen-time", (int id, ScreenTimeChange body, HttpContext ctx, HuntarrDb db, ILoggerFactory logs) => Change(id, ctx, db, async user => // USERS-38
        {
            var week = new WeekendTime(body.DailyMinutes, body.BedStart, body.BedEnd);
            foreach (var (of, time) in new[] { ("", week), ("weekend.", body.Weekend ?? week) })
            {
                if (time.DailyMinutes is < 0 or > ScreenTime.MostMinutes) return Results.ValidationProblem(new Dictionary<string, string[]> { [$"{of}daily_minutes"] = [$"From 0 to {ScreenTime.MostMinutes} minutes, or none."] });
                if (time.BedStart.HasValue != time.BedEnd.HasValue) return Results.ValidationProblem(new Dictionary<string, string[]> { [$"{of}bed_end"] = ["Set both the start and the end, or neither."] });
                if (time.BedStart is { } start && start == time.BedEnd) return Results.ValidationProblem(new Dictionary<string, string[]> { [$"{of}bed_end"] = ["The end must differ from the start."] });
            }
            var weekend = body.Weekend == week ? null : body.Weekend; // the same is no weekend of its own
            (user.DailyMinutes, user.BedStart, user.BedEnd) = (body.DailyMinutes, body.BedStart, body.BedEnd);
            (user.OwnWeekend, user.WeekendMinutes, user.WeekendBedStart, user.WeekendBedEnd) = (weekend is not null, weekend?.DailyMinutes, weekend?.BedStart, weekend?.BedEnd);
            await db.SaveChangesAsync();
            Log(logs).LogInformation("{Admin} changed the screen time of {Username}", Admin(ctx), user.Username);
            return Results.NoContent();
        }));

        // USERS-43: of an account that is looked after only; its own history page says so.
        users.MapGet("/{id:int}/history", async (int id, int? page, string? q, string? kind, string? month, HttpContext ctx, HuntarrDb db, Arr.ArrClientFactory arr, Arr.ArrCache cache, CancellationToken ct) =>
            await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, ct) is not { } user ? Results.NotFound()
            : !Accounts.Limited(user) ? Results.Conflict(new { error = "Only the history of an account with an age limit or a screen time can be seen." })
            : Results.Ok(await Media.MediaEndpoints.History(id, page, q, kind, month, ctx, db, arr, cache, ct) with { Username = user.Username }));

        users.MapPost("/{id:int}/screen-time/more", (int id, MoreTime body, HttpContext ctx, HuntarrDb db, Notify.WebPush push, TimeProvider clock, ILoggerFactory logs) => Change(id, ctx, db, async user => // USERS-40
        {
            if (!ScreenTime.Steps.Contains(body.Minutes)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["minutes"] = ["Choose 15, 30 or 60."] });
            if (!ScreenTime.Has(user)) return Results.Conflict(new { error = "This account has no screen time." });
            if (body.Asked && !await ScreenTime.Waits(db, id, clock, default)) return Results.Conflict(new { error = "Somebody answered already." });
            var until = await ScreenTime.Give(db, id, body.Minutes, clock, default);
            await db.SaveChangesAsync();
            push.Send(Notify.PushKinds.Requests, id, $"You have {body.Minutes} more minutes", (user.BedStart ?? user.WeekendBedStart) is null ? "For today." : $"For today. At bedtime they are over at {until:HH\\:mm}.", "/media");
            Log(logs).LogInformation("{Admin} gave {Username} {Minutes} minutes of screen time", Admin(ctx), user.Username, body.Minutes);
            return Results.NoContent();
        }));

        users.MapPut("/{id:int}/requests", (int id, RequestRulesChange body, HttpContext ctx, HuntarrDb db, ILoggerFactory logs) => Change(id, ctx, db, async user =>
        {
            if (body.RequestsPerMonth is < 0 or > 1000) return Results.ValidationProblem(new Dictionary<string, string[]> { ["requests_per_month"] = ["From 0 to 1000, or none."] });
            if (body.AutoMovieProfile is <= 0) return Results.ValidationProblem(new Dictionary<string, string[]> { ["auto_movie_profile"] = ["Not a quality profile."] });
            if (body.AutoShowProfile is <= 0) return Results.ValidationProblem(new Dictionary<string, string[]> { ["auto_show_profile"] = ["Not a quality profile."] });
            (user.AutoMovieProfile, user.AutoShowProfile, user.RequestsPerMonth) = (body.AutoMovieProfile, body.AutoShowProfile, body.RequestsPerMonth);
            await db.SaveChangesAsync();
            Log(logs).LogInformation("{Admin} changed what {Username} can ask for", Admin(ctx), user.Username);
            return Results.NoContent();
        }));

        users.MapPut("/{id:int}/password", (int id, FirstPassword body, HttpContext ctx, HuntarrDb db, ILoggerFactory logs) => Change(id, ctx, db, async user =>
        {
            if (!Auth.IsPassword(body.Password)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["password"] = [Auth.PasswordRule] });
            (user.PasswordHash, user.MustChangePassword, user.SecurityStamp) = (Auth.HashPassword(body.Password!), true, NewStamp());
            await db.SaveChangesAsync();
            await db.Passkeys.Where(p => p.UserId == id).ExecuteDeleteAsync(); // AUTH-09: they would still sign in, without the new password
            await Invitations.NoLink(db, id);
            Log(logs).LogInformation("{Admin} reset the password of {Username}", Admin(ctx), user.Username);
            return Results.NoContent();
        })).RequireRateLimiting(Auth.LoginLimit);

        users.MapPost("/{id:int}/password-link", (int id, HttpContext ctx, HuntarrDb db, TimeProvider clock, ILoggerFactory logs) =>
            Change(id, ctx, db, user => Invitations.PasswordLink(user, ctx, db, clock, logs)));

        users.MapDelete("/{id:int}/two-factor", (int id, HttpContext ctx, HuntarrDb db, ILoggerFactory logs) => Change(id, ctx, db, async user =>
        {
            (user.TotpSecret, user.TotpPendingSecret, user.TotpLastStep, user.RecoveryCodes) = (null, null, 0, null);
            await db.SaveChangesAsync();
            Log(logs).LogInformation("{Admin} turned off two-factor sign-in for {Username}", Admin(ctx), user.Username);
            return Results.NoContent();
        }));

        users.MapDelete("/{id:int}", (int id, HttpContext ctx, HuntarrDb db, ILoggerFactory logs) => Change(id, ctx, db, async user =>
        {
            await using (var all = await db.Database.BeginTransactionAsync())
            {
                await db.Users.Where(u => u.Id == id).ExecuteDeleteAsync();
                await DeleteData(db, id);
                await all.CommitAsync();
            }
            Log(logs).LogInformation("{Admin} removed the account {Username}", Admin(ctx), user.Username);
            return Results.NoContent();
        }));
    }

    internal const string NeedsLogin = "Set Sign-in to Login first (Settings, Security): otherwise people get in without an account.";
    internal static readonly string AgeRule = $"An age from 0 to {AgeLimit.Highest}, or none.";
    private const string RoleRule = "Choose admin or user.";
    private static AccountDto Dto(User u) => new(u.Id, u.Username, u.Role, u.TotpSecret is not null, u.MustChangePassword, u.CreatedAt,
        u.LastSeenAt is { } seen ? new DateTimeOffset(DateTime.SpecifyKind(seen, DateTimeKind.Utc)) : null, MaxAge: u.MaxAge, AutoMovieProfile: u.AutoMovieProfile, AutoShowProfile: u.AutoShowProfile, RequestsPerMonth: u.RequestsPerMonth,
        DailyMinutes: u.DailyMinutes, BedStart: u.BedStart, BedEnd: u.BedEnd, Weekend: u.OwnWeekend ? new(u.WeekendMinutes, u.WeekendBedStart, u.WeekendBedEnd) : null);
    private static string NewStamp() => Guid.NewGuid().ToString("N");
    private static string Admin(HttpContext ctx) => ctx.User.FindFirstValue(ClaimTypes.Name)!;
    private static ILogger Log(ILoggerFactory logs) => logs.CreateLogger("RnHuntarr.Auth");

    /// <summary>USERS-02, USERS-14: any account but the first and your own.</summary>
    private static async Task<IResult> Change(int id, HttpContext ctx, HuntarrDb db, Func<User, Task<IResult>> change)
    {
        if (id == User.FirstId) return Results.Conflict(new { error = "The first account can't be changed by others." });
        if (id == Auth.Account(ctx)!.Id) return Results.Conflict(new { error = "Use the Account page for your own account." });
        return await db.Users.SingleOrDefaultAsync(u => u.Id == id) is { } user ? await change(user) : Results.NotFound(new { error = "This account is gone." });
    }

    /// <summary>USERS-15: the rows of every table with a <c>UserId</c>, found in the model, so a new one can't be forgotten.</summary>
    private static async Task DeleteData(HuntarrDb db, int id)
    {
        await db.NamedListItems.Where(i => db.NamedLists.Any(l => l.Id == i.ListId && l.UserId == id)).ExecuteDeleteAsync(); // what is on a list has no user of its own
        await db.ProblemMessages.Where(m => db.ProblemReports.Any(p => p.Id == m.ReportId && p.UserId == id)).ExecuteDeleteAsync(); // what others say about its reports
        await db.MovieNightGuests.Where(g => db.MovieNights.Any(n => n.Id == g.NightId && n.UserId == id)).ExecuteDeleteAsync(); // who else was asked
        await Invitations.NoLink(db, id);
        var sql = db.GetService<ISqlGenerationHelper>();
        foreach (var type in db.Model.GetEntityTypes())
            if (type.FindProperty("UserId") is { } user)
#pragma warning disable EF1002, EF1003 // the names come from the model
                await db.Database.ExecuteSqlRawAsync($"DELETE FROM {sql.DelimitIdentifier(type.GetTableName()!)} WHERE {sql.DelimitIdentifier(user.GetColumnName())} = {{0}}", id);
#pragma warning restore EF1002, EF1003
    }
}
