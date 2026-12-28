using System.Globalization;
using Microsoft.AspNetCore.DataProtection;
using RnHuntarr.Data;
using RnHuntarr.Notify;

namespace RnHuntarr;

/// <summary>AUTH-14: an account hears of a sign-in in a browser it hasn't used before. Which accounts did is in a cookie of the browser's own, which only
/// RnHuntarr can read or make; it stays after signing out.</summary>
public static class KnownBrowsers
{
    public const string Cookie = "rnh-known";
    private const int Most = 20;

    private static IDataProtector Protector(HttpContext ctx) => ctx.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector("RnHuntarr.Known");

    private static List<int> Read(HttpContext ctx)
    {
        try { return ctx.Request.Cookies[Cookie] is { Length: > 0 } kept ? [.. Protector(ctx).Unprotect(kept).Split(',').Select(x => int.Parse(x, CultureInfo.InvariantCulture))] : []; }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or FormatException) { return []; }
    }

    /// <param name="same">It was signed in here already.</param>
    internal static void SignedIn(HttpContext ctx, User user, UserSession session, bool same)
    {
        var known = Read(ctx);
        // the very first sign-in of an account is no news
        if (!same && !known.Contains(user.Id) && user.LastSeenAt is not null)
            ctx.RequestServices.GetRequiredService<WebPush>().Send(PushKinds.SignIns, user.Id, $"New sign-in: {session.Device}",
                $"{(session.Address is { } at ? $"From {at}. " : "")}If this wasn't you, sign it out under Account → Devices and change your password.", "/user?tab=devices");
        ctx.Response.Cookies.Append(Cookie, Protector(ctx).Protect(string.Join(',', known.Where(k => k != user.Id).Append(user.Id).TakeLast(Most))),
            new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = ctx.Request.IsHttps, Path = "/", MaxAge = TimeSpan.FromDays(400) });
    }
}
