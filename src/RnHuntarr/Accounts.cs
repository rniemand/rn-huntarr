using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr;

/// <summary>AUTH-11: an account that is also signed in in this browser. Password: switching to it asks for that; Pin: for its PIN (AUTH-15).</summary>
public sealed record OtherAccount(int Id, string Username, bool Password, bool Pin = false);
public sealed record SwitchBody(int UserId, string? Pin = null);
/// <summary>AUTH-15: Pin null: none any more.</summary>
public sealed record PinBody(string? Pin, string? Password);

/// <summary>AUTH-11: several accounts signed in in one browser, as on a tablet or TV that a family shares. The sessions of those that aren't used now are
/// named in a cookie of their own, which only RnHuntarr can read or make. Each stays a session like any other: listed on its Account page, and over when it would be.</summary>
public static class Accounts
{
    public const string Cookie = "rnh-accounts";
    public const int Most = 8;
    /// <summary>AUTH-15: wrong PINs before the account is signed out here, so that it takes the password. In memory, by session.</summary>
    public const int MostTries = 5;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> Tries = new();
    public static bool IsPin(string? pin) => pin is { Length: >= 4 and <= 8 } && pin.All(char.IsAsciiDigit);

    private static IDataProtector Protector(HttpContext ctx) => ctx.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector("RnHuntarr.Accounts");

    private static List<Guid> Read(HttpContext ctx)
    {
        try { return ctx.Request.Cookies[Cookie] is { Length: > 0 } kept ? [.. Protector(ctx).Unprotect(kept).Split(',').Select(Guid.Parse)] : []; }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or FormatException) { return []; } // made up, or from before a new key
    }

    private static void Write(HttpContext ctx, IEnumerable<Guid> sessions)
    {
        var all = sessions.Distinct().TakeLast(Most).ToList();
        var options = new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, Secure = ctx.Request.IsHttps, Path = "/", MaxAge = Auth.Absolute };
        if (all.Count == 0) ctx.Response.Cookies.Delete(Cookie, options);
        else ctx.Response.Cookies.Append(Cookie, Protector(ctx).Protect(string.Join(',', all)), options);
    }

    /// <summary>The other accounts that are still signed in here.</summary>
    private static async Task<List<(UserSession Session, User User)>> Others(HttpContext ctx, HuntarrDb db, TimeProvider clock)
    {
        var ids = Read(ctx);
        if (ids.Count == 0) return [];
        var (now, me) = (clock.GetUtcNow().UtcDateTime, Auth.Account(ctx)?.Id);
        var (seen, issued) = (now - Auth.Sliding, now - Auth.Absolute);
        return [.. (await db.UserSessions.AsNoTracking().Where(s => ids.Contains(s.Id) && s.LastSeenAt > seen && s.CreatedAt > issued).Join(db.Users.AsNoTracking(), s => s.UserId, u => u.Id, (s, u) => new { s, u }).ToListAsync())
            .Where(x => x.s.Stamp == x.u.SecurityStamp && x.u.Id != me).DistinctBy(x => x.u.Id).Select(x => (x.s, x.u))];
    }

    /// <summary>Switching must not be a way around what an account can't do: to an admin's it asks for the password, and from one with an age limit or a screen time to any other.</summary>
    public static bool NeedsPassword(User from, User to) => to.Role == UserRole.Admin || Limited(from);

    /// <summary>An age limit or a screen time: somebody looks after this account, and may see what it watched (USERS-43).</summary>
    public static bool Limited(User user) => user.Role == UserRole.User && (user.MaxAge is not null || ScreenTime.Has(user));

    /// <summary>Signing in next to the account used now (<c>?keep=true</c>): that one's session stays, to switch back to. False: not asked for, or nobody is signed in.</summary>
    internal static async Task<bool> Keep(HttpContext ctx, HuntarrDb db, User next)
    {
        if (ctx.Request.Query["keep"] != "true" || Auth.Account(ctx) is not { } now || now.Id == next.Id || Auth.SessionId(ctx.User) is not { } mine) return false;
        var kept = Read(ctx);
        await db.UserSessions.Where(s => kept.Contains(s.Id) && s.UserId == next.Id).ExecuteDeleteAsync(); // it gets a new one
        Write(ctx, [.. kept, mine]);
        return true;
    }

    /// <summary>Signing out leaves nobody signed in here: whoever comes next must not get in as another.</summary>
    internal static async Task Forget(HttpContext ctx, HuntarrDb db)
    {
        var kept = Read(ctx);
        if (kept.Count == 0) return;
        await db.UserSessions.Where(s => kept.Contains(s.Id)).ExecuteDeleteAsync();
        Write(ctx, []);
    }

    public static void MapAccountEndpoints(RouteGroupBuilder auth)
    {
        auth.MapGet("/accounts", async (HttpContext ctx, HuntarrDb db, TimeProvider clock) => Auth.Account(ctx) is not { } me ? []
            : (await Others(ctx, db, clock)).OrderBy(o => o.User.Username, StringComparer.OrdinalIgnoreCase).Select(o => new OtherAccount(o.User.Id, o.User.Username, NeedsPassword(me, o.User), !NeedsPassword(me, o.User) && o.User.PinHash is not null)).ToList());

        auth.MapPost("/switch", async (SwitchBody body, HttpContext ctx, HuntarrDb db, TimeProvider clock) =>
        {
            if (Auth.Account(ctx) is not { } me) return Results.Json(new { error = "Not signed in." }, statusCode: StatusCodes.Status401Unauthorized);
            var (session, user) = (await Others(ctx, db, clock)).Find(o => o.User.Id == body.UserId);
            if (session is null) return Results.Json(new { error = "This account isn't signed in here any more. Sign in to it again." }, statusCode: StatusCodes.Status404NotFound);
            if (NeedsPassword(me, user)) return Results.Json(new { error = $"Enter the password of {user.Username}.", password_required = true }, statusCode: StatusCodes.Status403Forbidden);
            if (user.PinHash is { } pin)
            {
                if (string.IsNullOrEmpty(body.Pin)) return Results.Json(new { error = $"Enter the PIN of {user.Username}.", pin_required = true }, statusCode: StatusCodes.Status403Forbidden);
                // counted before it is looked at, or many at once would all be the first
                var tries = Tries.AddOrUpdate(session.Id, 1, (_, n) => n + 1);
                if (tries > MostTries || !Auth.Verify(body.Pin, pin))
                {
                    if (tries < MostTries) return Results.Json(new { error = "That isn't the PIN.", pin_required = true }, statusCode: StatusCodes.Status403Forbidden);
                    await db.UserSessions.Where(s => s.Id == session.Id).ExecuteDeleteAsync();
                    return Results.Json(new { error = $"That was wrong {MostTries} times. {user.Username} has to sign in with the password again." }, statusCode: StatusCodes.Status403Forbidden);
                }
                Tries.TryRemove(session.Id, out _);
            }
            var kept = Read(ctx).Where(id => id != session.Id);
            Write(ctx, Auth.SessionId(ctx.User) is { } mine ? [.. kept, mine] : kept);
            await Auth.Resume(ctx, user, session);
            return Results.Ok(new { username = user.Username });
        });
    }
}
