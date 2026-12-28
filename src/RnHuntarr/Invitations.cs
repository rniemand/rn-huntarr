using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr;

public sealed record NewInvitation(string? Name, int? MaxAge, int Days = 7);
public sealed record InvitationDto(int Id, string Name, int? MaxAge, string By, DateTime CreatedAt, DateTime ExpiresAt);
/// <summary>Token: told this once. PublicUrl: the address others reach RnHuntarr at, when it is set.</summary>
public sealed record MadeInvitation(string Token, string? PublicUrl, DateTime ExpiresAt);
public sealed record InvitationToken(string? Token);
public sealed record NewPassword(string? Token, string? Password);
public sealed record AcceptInvitation(string? Token, string? Username, string? Password);

/// <summary>USERS-39: one-time links to make an account with. They only make users: whoever holds a link gets in, so an admin is made by an admin.</summary>
public static class Invitations
{
    public const int Most = 20;
    public const int MostDays = 30;
    /// <summary>AUTH-13: how long a password link works.</summary>
    public static readonly TimeSpan LinkWorks = TimeSpan.FromDays(1);
    private const string LinkGone = "This link is no longer valid. It may have been used, replaced or have run out. Ask for a new one.";
    private const string Gone = "This invitation is no longer valid. It may have been used, withdrawn or have run out. Ask for a new one.";

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>Those that still work: not run out, and by someone who is still an admin.</summary>
    private static IQueryable<Invitation> Valid(HuntarrDb db, DateTime now) =>
        db.Invitations.AsNoTracking().Where(i => i.ExpiresAt > now && db.Users.Any(u => u.Id == i.UserId && u.Role == UserRole.Admin));

    private static async Task<Invitation?> Find(HuntarrDb db, string? token, TimeProvider clock, bool password = false)
    {
        if (token is not { Length: > 0 and <= 100 } || await db.GeneralSettings.Select(g => g.AuthMode).SingleAsync() != "login") return null;
        var hash = Hash(token);
        return await Valid(db, clock.GetUtcNow().UtcDateTime).SingleOrDefaultAsync(i => i.TokenHash == hash && i.ResetFor != null == password);
    }

    private static IResult NotValid(string why = Gone) => Results.Json(new { error = why }, statusCode: StatusCodes.Status404NotFound);
    private static IResult Wrong(Dictionary<string, string[]> errors) => Results.ValidationProblem(errors);
    private static ILogger Log(ILoggerFactory logs) => logs.CreateLogger("RnHuntarr.Auth");
    private static DateTime Utc(DateTime at) => DateTime.SpecifyKind(at, DateTimeKind.Utc);

    /// <summary>For admins, on the Users page; the group needs a real session.</summary>
    public static void MapInvitations(RouteGroupBuilder users)
    {
        users.MapGet("/invitations", async (HuntarrDb db, TimeProvider clock) =>
            (await Valid(db, clock.GetUtcNow().UtcDateTime).Where(i => i.ResetFor == null).Join(db.Users, i => i.UserId, u => u.Id, (i, u) => new { i, u.Username }).ToListAsync())
                .OrderBy(x => x.i.ExpiresAt).Select(x => new InvitationDto(x.i.Id, x.i.Name, x.i.MaxAge, x.Username, Utc(x.i.CreatedAt), Utc(x.i.ExpiresAt))).ToList());

        users.MapPost("/invitations", async (NewInvitation body, HttpContext ctx, HuntarrDb db, TimeProvider clock, ILoggerFactory logs) =>
        {
            var settings = await db.GeneralSettings.AsNoTracking().SingleAsync();
            if (settings.AuthMode != "login") return Results.Conflict(new { error = UsersEndpoints.NeedsLogin }); // USERS-06
            var errors = new Dictionary<string, string[]>();
            var name = body.Name?.Trim() ?? "";
            if (name.Length > 0 && await Auth.NameProblem(db, name, 0) is { } problem) errors["name"] = [problem];
            if (body.MaxAge is < 0 or > AgeLimit.Highest) errors["max_age"] = [UsersEndpoints.AgeRule];
            if (body.Days is < 1 or > MostDays) errors["days"] = [$"From 1 to {MostDays} days."];
            if (errors.Count > 0) return Wrong(errors);
            var now = clock.GetUtcNow().UtcDateTime;
            if (await Valid(db, now).CountAsync(i => i.ResetFor == null) >= Most) return Results.Conflict(new { error = $"There are {Most} open invitations already. Withdraw one first." });

            var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
            var made = new Invitation { UserId = Auth.Account(ctx)!.Id, TokenHash = Hash(token), Name = name, MaxAge = body.MaxAge, CreatedAt = now, ExpiresAt = now.AddDays(body.Days) };
            db.Invitations.Add(made);
            await db.SaveChangesAsync();
            Log(logs).LogInformation("{Admin} made an invitation {For}", Auth.Account(ctx)!.Username, name.Length > 0 ? $"for {name}" : "without a name");
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new MadeInvitation(token, settings.PublicUrl.Length > 0 ? settings.PublicUrl.TrimEnd('/') : null, made.ExpiresAt));
        });

        users.MapDelete("/invitations/{invitationId:int}", async (int invitationId, HttpContext ctx, HuntarrDb db, ILoggerFactory logs) =>
        {
            if (await db.Invitations.Where(i => i.Id == invitationId).ExecuteDeleteAsync() == 0)
                return Results.NotFound(new { error = "This invitation is gone: used, or withdrawn already." });
            Log(logs).LogInformation("{Admin} withdrew an invitation", Auth.Account(ctx)!.Username);
            return Results.NoContent();
        });
    }

    /// <summary>AUTH-13: the link for an account that forgot its password; the one before it ends. The old password works until it is used.</summary>
    internal static async Task<IResult> PasswordLink(User user, HttpContext ctx, HuntarrDb db, TimeProvider clock, ILoggerFactory logs)
    {
        var settings = await db.GeneralSettings.AsNoTracking().SingleAsync();
        if (settings.AuthMode != "login") return Results.Conflict(new { error = UsersEndpoints.NeedsLogin });
        var (token, now) = (Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)), clock.GetUtcNow().UtcDateTime);
        await NoLink(db, user.Id);
        db.Invitations.Add(new() { UserId = Auth.Account(ctx)!.Id, ResetFor = user.Id, TokenHash = Hash(token), Name = user.Username, CreatedAt = now, ExpiresAt = now + LinkWorks });
        await db.SaveChangesAsync();
        Log(logs).LogInformation("{Admin} made a link for a new password of {Username}", Auth.Account(ctx)!.Username, user.Username);
        ctx.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new MadeInvitation(token, settings.PublicUrl.Length > 0 ? settings.PublicUrl.TrimEnd('/') : null, now + LinkWorks));
    }

    /// <summary>With a new password, or the account gone, a link for it is over.</summary>
    internal static Task NoLink(HuntarrDb db, int user) => db.Invitations.Where(i => i.ResetFor == user).ExecuteDeleteAsync();

    /// <summary>For whoever has the link. As many tries as signing in (SEC-08).</summary>
    public static void MapInvited(RouteGroupBuilder auth)
    {
        // a POST, so the token isn't in an address that gets logged
        auth.MapPost("/invitation", async (InvitationToken body, HuntarrDb db, TimeProvider clock) =>
            await Find(db, body.Token, clock) is { } found ? Results.Ok(new { name = found.Name, expires_at = Utc(found.ExpiresAt) }) : NotValid())
            .RequireRateLimiting(Auth.LoginLimit);

        auth.MapPost("/invitation/accept", async (AcceptInvitation body, HttpContext ctx, HuntarrDb db, TimeProvider clock, ILoggerFactory logs) =>
        {
            if (Auth.Account(ctx) is not null) return Results.Conflict(new { error = "Someone is signed in here. Sign out first." });
            if (await Find(db, body.Token, clock) is not { } found) return NotValid();
            var errors = new Dictionary<string, string[]>();
            var username = body.Username?.Trim() ?? "";
            if (await Auth.NameProblem(db, username, 0) is { } problem) errors["username"] = [problem];
            if (!Auth.IsPassword(body.Password)) errors["password"] = [Auth.PasswordRule];
            if (errors.Count > 0) return Wrong(errors);

            var user = new User { Username = username, Role = UserRole.User, PasswordHash = Auth.HashPassword(body.Password!), MaxAge = found.MaxAge, CreatedAt = clock.GetUtcNow().UtcDateTime };
            await using (var all = await db.Database.BeginTransactionAsync())
            {
                // deleting it comes first: of two at once only one finds it
                if (await db.Invitations.Where(i => i.Id == found.Id).ExecuteDeleteAsync() == 0) return NotValid();
                db.Users.Add(user);
                try
                {
                    await db.SaveChangesAsync();
                }
                catch (DbUpdateException) // the name was taken meanwhile; the invitation stays
                {
                    await all.RollbackAsync();
                    if (await Auth.NameProblem(db, username, 0) is not { } taken) throw;
                    return Wrong(new() { ["username"] = [taken] });
                }
                await all.CommitAsync();
            }
            Log(logs).LogInformation("{Username} made an account with an invitation", username);
            await Auth.SignIn(ctx, user, clock);
            return Results.Ok(new { username });
        }).RequireRateLimiting(Auth.LoginLimit);

        // AUTH-13
        auth.MapPost("/password-link", async (InvitationToken body, HuntarrDb db, TimeProvider clock) =>
            await Find(db, body.Token, clock, true) is { } found && await db.Users.Where(u => u.Id == found.ResetFor).Select(u => u.Username).SingleOrDefaultAsync() is { } name
                ? Results.Ok(new { name, expires_at = Utc(found.ExpiresAt) }) : NotValid(LinkGone)).RequireRateLimiting(Auth.LoginLimit);
        auth.MapPost("/password-link/accept", async (NewPassword body, HttpContext ctx, HuntarrDb db, TimeProvider clock, ILoggerFactory logs) =>
        {
            if (Auth.Account(ctx) is not null) return Results.Conflict(new { error = "Someone is signed in here. Sign out first." });
            if (await Find(db, body.Token, clock, true) is not { } found || await db.Users.SingleOrDefaultAsync(u => u.Id == found.ResetFor) is not { } user) return NotValid(LinkGone);
            if (!Auth.IsPassword(body.Password)) return Wrong(new() { ["password"] = [Auth.PasswordRule] });
            await using (var all = await db.Database.BeginTransactionAsync())
            {
                if (await db.Invitations.Where(i => i.Id == found.Id).ExecuteDeleteAsync() == 0) return NotValid(LinkGone);
                // as when an admin sets one: signed out everywhere, also by passkey (AUTH-09)
                (user.PasswordHash, user.MustChangePassword, user.SecurityStamp) = (Auth.HashPassword(body.Password!), false, Guid.NewGuid().ToString("N"));
                await db.SaveChangesAsync();
                await db.Passkeys.Where(p => p.UserId == user.Id).ExecuteDeleteAsync();
                await all.CommitAsync();
            }
            Log(logs).LogInformation("{Username} chose a new password with a link", user.Username);
            var code = user.TotpSecret is not null; // the link says nothing about their second factor: the sign-in page asks for it
            if (!code) await Auth.SignIn(ctx, user, clock);
            return Results.Ok(new { username = user.Username, signed_in = !code });
        }).RequireRateLimiting(Auth.LoginLimit);
    }
}
