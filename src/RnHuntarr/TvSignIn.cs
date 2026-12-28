using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using QRCoder;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr;

/// <param name="Origin">How the TV reached RnHuntarr, for the address in its QR code: only that page gets it back.</param>
public sealed record TvStart(string? Origin);
/// <summary>Code: to type on a phone; Key: known to this TV only, which signs in with it; QrCode: the same address with the code in it.</summary>
public sealed record TvCode(string Code, string Key, string? QrCode, int Seconds);
public sealed record TvKey(string? Key);
/// <summary>What is signed in by letting this code in. Password: an admin's account asks for it.</summary>
public sealed record TvAsking(string Device, string? Address, DateTimeOffset AskedAt, bool Password);
public sealed record TvLetIn(string? Password);

/// <summary>AUTH-12: signing in where typing is hard: the TV shows a code, and somebody who is signed in elsewhere lets it in with their own account. Kept in memory: a restart ends the codes.</summary>
public sealed partial class TvSignIn(TimeProvider clock)
{
    public static readonly TimeSpan Lasts = TimeSpan.FromMinutes(10);
    public const int Most = 200;
    private readonly TimeProvider _clock = clock;
    private const string Letters = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // none that look alike

    /// <param name="By">Whose account it gets, with their security stamp then; null: nobody let it in yet.</param>
    private sealed record Waiting(string Key, string Device, string? Address, DateTimeOffset At, (int User, string Stamp)? By = null);
    private readonly ConcurrentDictionary<string, Waiting> _codes = new();

    private Waiting? Find(string code) => _codes.TryGetValue(code, out var w) && _clock.GetUtcNow() - w.At < Lasts ? w : null;

    /// <summary>As somebody types it: any case, with or without the dash.</summary>
    private static string Plain(string code) => NotInCode().Replace(code.ToUpperInvariant(), "");
    [GeneratedRegex("[^A-Z0-9]")] private static partial Regex NotInCode();

    public static void Map(WebApplication app)
    {
        var tv = app.MapGroup("/api/auth/tv").AllowAnonymous();
        tv.MapPost("", (TvStart body, HttpContext ctx, TvSignIn codes) =>
        {
            var now = codes._clock.GetUtcNow();
            foreach (var (old, w) in codes._codes) if (now - w.At >= Lasts) codes._codes.TryRemove(old, out _);
            if (codes._codes.Count >= Most) return Results.Json(new { error = "Too many TVs are waiting. Try again in a few minutes." }, statusCode: StatusCodes.Status429TooManyRequests);
            var made = new Waiting(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), Auth.Device(ctx.Request.Headers.UserAgent.ToString()), ctx.Connection.RemoteIpAddress?.ToString(), now);
            string code;
            do code = RandomNumberGenerator.GetString(Letters, 8); while (!codes._codes.TryAdd(code, made));
            string? picture = null;
            if (body.Origin is { Length: <= 200 } origin && Instance.IsHttpUrl(origin))
            {
                using var qr = QRCodeGenerator.GenerateQrCode($"{origin.TrimEnd('/')}/tv?code={code}", QRCodeGenerator.ECCLevel.M);
                picture = "data:image/png;base64," + Convert.ToBase64String(new PngByteQRCode(qr).GetGraphic(6));
            }
            return Results.Ok(new TvCode($"{code[..4]}-{code[4..]}", made.Key, picture, (int)Lasts.TotalSeconds));
        }).RequireRateLimiting(Auth.LoginLimit);

        // asked every few seconds; the key is too long to guess
        tv.MapPost("/enter", async (TvKey body, HttpContext ctx, HuntarrDb db, TvSignIn codes, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
        {
            var (code, w) = codes._codes.FirstOrDefault(c => c.Value.Key == body.Key);
            if (code is null || codes.Find(code) is null) return Results.Json(new { error = "This code ran out." }, statusCode: StatusCodes.Status404NotFound);
            if (w.By is not { } by) return Results.NoContent();
            if (!codes._codes.TryRemove(code, out _)) return Results.NoContent(); // asked twice at once
            // signed out everywhere, or with a new password, since
            if (await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == by.User && u.SecurityStamp == by.Stamp, ct) is not { } user) return Results.Json(new { error = "This code ran out." }, statusCode: StatusCodes.Status404NotFound);
            await Auth.SignIn(ctx, user, clock);
            logs.CreateLogger("RnHuntarr.Auth").LogInformation("{Username} signed in with a code on {Device} at {Address}", user.Username, w.Device, w.Address);
            return Results.Ok(new { username = user.Username });
        });

        var mine = app.MapGroup("/api/user/tv").AddEndpointFilter(UserEndpoints.NeedsSession);
        mine.MapGet("/{code}", (string code, HttpContext ctx, TvSignIn codes) => codes.Find(Plain(code)) is { By: null } w
            ? Results.Ok(new TvAsking(w.Device, w.Address, w.At, Auth.Account(ctx)!.Role == UserRole.Admin)) : Unknown());
        mine.MapPost("/{code}", (string code, TvLetIn body, HttpContext ctx, TvSignIn codes) =>
        {
            var (plain, me) = (Plain(code), Auth.Account(ctx)!);
            if (codes.Find(plain) is not { By: null } w) return Unknown();
            // as for switching to one (AUTH-11): a browser left open mustn't give away an admin's account
            if (me.Role == UserRole.Admin && !Auth.Verify(body.Password ?? "", me.PasswordHash)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["password"] = ["Wrong password."] });
            return codes._codes.TryUpdate(plain, w with { By = (me.Id, me.SecurityStamp) }, w) ? Results.NoContent() : Unknown();
        }).RequireRateLimiting(Auth.LoginLimit);
    }

    private static IResult Unknown() => Results.Json(new { error = "No TV shows this code. Check it, or get a new one on the TV: a code works once, for 10 minutes." }, statusCode: StatusCodes.Status404NotFound);
}
