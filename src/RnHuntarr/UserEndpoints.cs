using Microsoft.EntityFrameworkCore;
using QRCoder;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr;

/// <summary>AUTH-16: RecoveryCodesLeft; RecoveryCodes: new ones, given this once.</summary>
public sealed record UserDto(string Username, bool TwoFactorEnabled, int RecoveryCodesLeft = 0, List<string>? RecoveryCodes = null);

/// <summary>USERS-44.</summary>
public sealed record Look(string? Colour, string? Icon);
/// <summary>MEDIA-93.</summary>
public sealed record ThumbsShown(bool Shown);
/// <summary>PLAY-54: Name: whose token it is, as it is given.</summary>
public sealed record ListenBrainzState(bool Connected, string? Problem = null, string? Name = null);
public sealed record ListenBrainzToken(string? Token);
/// <summary>AUTH-15.</summary>
public sealed record PinSet(bool Set);
public sealed record AccountLook(int Id, string Username, string Colour, string Icon);

public sealed record UsernameChange(string? Username, string? Password);

public sealed record PasswordChange(string? CurrentPassword, string? NewPassword);

public sealed record SessionDto(Guid Id, string Device, string? Address, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt, bool Current);

public sealed record TwoFactorCode(string? Code);

public sealed record TwoFactorDisable(string? Password, string? Code);

public sealed record TwoFactorSetupDto(string Secret, string OtpauthUri, string QrCode);

/// <summary>AUTH-04: the User page's account endpoints. They need a real session, not a bypass (AUTH-05).</summary>
public static partial class UserEndpoints
{
    [System.Text.RegularExpressions.GeneratedRegex(@"\A[a-z]{0,20}\z")]
    private static partial System.Text.RegularExpressions.Regex LookName();

    internal static async ValueTask<object?> NeedsSession(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next) =>
        Auth.Account(ctx.HttpContext) is null
            ? Results.Json(new { error = "Sign in with your account first." }, statusCode: StatusCodes.Status403Forbidden)
            : await next(ctx);

    public static void MapUserEndpoints(this WebApplication app)
    {
        // USERS-44, MEDIA-91: everyone here, by name, with how they look. Names are known to every account already (MEDIA-67).
        app.MapGet("/api/accounts", async (HuntarrDb db, CancellationToken ct) =>
            (await db.Users.AsNoTracking().Select(u => new AccountLook(u.Id, u.Username, u.Colour, u.Icon)).ToListAsync(ct)).OrderBy(u => u.Username, StringComparer.OrdinalIgnoreCase));

        var user = app.MapGroup("/api/user").AddEndpointFilter(NeedsSession);

        user.MapGet("", async (HttpContext ctx, HuntarrDb db) =>
        {
            var u = await db.Users.AsNoTracking().SingleAsync(x => x.Id == LikeEndpoints.UserId(ctx));
            return new UserDto(u.Username, u.TotpSecret is not null, RecoveryCodes.Left(u.RecoveryCodes));
        });

        user.MapPut("/username", async (UsernameChange body, HttpContext ctx, HuntarrDb db, TimeProvider clock) =>
        {
            var u = await db.Users.SingleAsync(x => x.Id == LikeEndpoints.UserId(ctx));
            var username = body.Username?.Trim() ?? "";
            var errors = new Dictionary<string, string[]>();
            if (await Auth.NameProblem(db, username, u.Id) is { } problem) errors["username"] = [problem];
            if (!Auth.Verify(body.Password ?? "", u.PasswordHash)) errors["password"] = ["Wrong password."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            u.Username = username;
            await db.SaveChangesAsync();
            await Auth.SignIn(ctx, u, clock); // the session carries the name
            return Results.Ok(new UserDto(u.Username, u.TotpSecret is not null, RecoveryCodes.Left(u.RecoveryCodes)));
        }).RequireRateLimiting(Auth.LoginLimit);

        user.MapPut("/look", async (Look body, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var (colour, icon, me) = (body.Colour ?? "", body.Icon ?? "", LikeEndpoints.UserId(ctx));
            // the UI knows the names; one it doesn't have shows as none
            if (!LookName().IsMatch(colour) || !LookName().IsMatch(icon)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["look"] = ["Pick a colour and a picture from the list."] });
            await db.Users.Where(u => u.Id == me).ExecuteUpdateAsync(s => s.SetProperty(u => u.Colour, colour).SetProperty(u => u.Icon, icon), ct);
            return Results.NoContent();
        });

        user.MapGet("/thumbs", async (HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var me = LikeEndpoints.UserId(ctx);
            return new ThumbsShown(await db.Users.Where(u => u.Id == me).Select(u => u.ShowsThumbs).SingleAsync(ct));
        });
        user.MapPut("/thumbs", async (ThumbsShown body, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var me = LikeEndpoints.UserId(ctx);
            await db.Users.Where(u => u.Id == me).ExecuteUpdateAsync(s => s.SetProperty(u => u.ShowsThumbs, body.Shown), ct);
            return Results.NoContent();
        });

        // PLAY-54
        user.MapGet("/listenbrainz", async (HttpContext ctx, HuntarrDb db, ListenBrainzPlays listens, CancellationToken ct) =>
        {
            var me = LikeEndpoints.UserId(ctx);
            return new ListenBrainzState(await db.Users.AnyAsync(u => u.Id == me && u.ListenBrainzToken != "", ct), listens.Problem(me));
        });
        user.MapPut("/listenbrainz", async (ListenBrainzToken body, HttpContext ctx, HuntarrDb db, ListenBrainzPlays listens, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
        {
            IResult Wrong(string why) => Results.ValidationProblem(new Dictionary<string, string[]> { ["token"] = [why] });
            var token = body.Token?.Trim() ?? "";
            if (token.Length is 0 or > 100 || !token.All(char.IsAsciiLetterOrDigit) && !Guid.TryParse(token, out _)) return Wrong("Paste the user token from your ListenBrainz settings.");
            string? name;
            try { name = await ListenBrainzPlays.NameOf(http, await db.GeneralSettings.AsNoTracking().SingleAsync(ct), token, clock, ct); }
            catch (Exception e) when (!ct.IsCancellationRequested && !DatabaseOutage.Is(e)) { return Results.Json(new { error = ListenBrainz.Describe(e) }, statusCode: StatusCodes.Status502BadGateway); }
            if (name is null) return Wrong("ListenBrainz doesn't know this token.");
            var me = LikeEndpoints.UserId(ctx);
            await db.Users.Where(u => u.Id == me).ExecuteUpdateAsync(s => s.SetProperty(u => u.ListenBrainzToken, token), ct);
            listens.Forget(me);
            return Results.Ok(new ListenBrainzState(true, Name: name));
        });
        user.MapDelete("/listenbrainz", async (HttpContext ctx, HuntarrDb db, ListenBrainzPlays listens, CancellationToken ct) =>
        {
            var me = LikeEndpoints.UserId(ctx);
            await db.Users.Where(u => u.Id == me).ExecuteUpdateAsync(s => s.SetProperty(u => u.ListenBrainzToken, ""), ct);
            listens.Forget(me);
            return Results.NoContent();
        });

        user.MapGet("/pin", (HttpContext ctx) => new PinSet(Auth.Account(ctx)!.PinHash is not null)); // AUTH-15
        user.MapPut("/pin", async (PinBody body, HttpContext ctx, HuntarrDb db) =>
        {
            var u = await db.Users.SingleAsync(x => x.Id == LikeEndpoints.UserId(ctx));
            var errors = new Dictionary<string, string[]>();
            if (!Auth.Verify(body.Password ?? "", u.PasswordHash)) errors["password"] = ["Wrong password."];
            if (body.Pin is not null && !Accounts.IsPin(body.Pin)) errors["pin"] = ["From 4 to 8 digits."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            u.PinHash = body.Pin is null ? null : Auth.HashPassword(body.Pin);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireRateLimiting(Auth.LoginLimit);

        user.MapPut("/password", async (PasswordChange body, HttpContext ctx, HuntarrDb db, TimeProvider clock) =>
        {
            var u = await db.Users.SingleAsync(x => x.Id == LikeEndpoints.UserId(ctx));
            var errors = new Dictionary<string, string[]>();
            if (!Auth.Verify(body.CurrentPassword ?? "", u.PasswordHash)) errors["current_password"] = ["Wrong password."];
            if (!Auth.IsPassword(body.NewPassword)) errors["new_password"] = [Auth.PasswordRule];
            else if (body.NewPassword == body.CurrentPassword) errors["new_password"] = ["Choose a password other than the current one."]; // USERS-19
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            u.PasswordHash = Auth.HashPassword(body.NewPassword!);
            u.MustChangePassword = false;
            u.SecurityStamp = Guid.NewGuid().ToString("N"); // other sessions end (D-18)
            await db.SaveChangesAsync();
            await Invitations.NoLink(db, u.Id);
            await Auth.SignIn(ctx, u, clock);              // this one carries on
            return Results.NoContent();
        }).RequireRateLimiting(Auth.LoginLimit);

        // AUTH-08: where this account is signed in. A browser that signed in before this was kept isn't in it, but does end with the others.
        user.MapGet("/sessions", async (HttpContext ctx, HuntarrDb db, TimeProvider clock) =>
        {
            var (me, here, now) = (Auth.Account(ctx)!, Auth.SessionId(ctx.User), clock.GetUtcNow().UtcDateTime);
            var (seen, issued) = (now - Auth.Sliding, now - Auth.Absolute);
            var rows = await db.UserSessions.AsNoTracking().Where(s => s.UserId == me.Id && s.Stamp == me.SecurityStamp && s.LastSeenAt > seen && s.CreatedAt > issued).ToListAsync();
            return rows.OrderByDescending(s => s.Id == here).ThenByDescending(s => s.LastSeenAt)
                .Select(s => new SessionDto(s.Id, s.Device, s.Address, Media.MediaPlan.Utc(s.CreatedAt), Media.MediaPlan.Utc(s.LastSeenAt), s.Id == here));
        });
        user.MapDelete("/sessions/{sessionId:guid}", async (Guid sessionId, HttpContext ctx, HuntarrDb db) =>
        {
            if (sessionId == Auth.SessionId(ctx.User)) return Results.Conflict(new { error = "That is this browser. Sign out instead." });
            var me = LikeEndpoints.UserId(ctx);
            return await db.UserSessions.Where(s => s.Id == sessionId && s.UserId == me).ExecuteDeleteAsync() > 0 ? Results.NoContent() : Results.NotFound(new { error = "It was signed out already." });
        });
        user.MapDelete("/sessions", async (HttpContext ctx, HuntarrDb db, TimeProvider clock) =>
        {
            var me = LikeEndpoints.UserId(ctx);
            var u = await db.Users.SingleAsync(x => x.Id == me);
            u.SecurityStamp = Guid.NewGuid().ToString("N");
            await db.SaveChangesAsync();
            await db.UserSessions.Where(s => s.UserId == me).ExecuteDeleteAsync();
            await Auth.SignIn(ctx, u, clock); // this one carries on
            return Results.NoContent();
        });

        // A new secret each time; it only takes effect once a code from it is verified.
        user.MapPost("/2fa/setup", async (HttpContext ctx, HuntarrDb db) =>
        {
            var u = await db.Users.SingleAsync(x => x.Id == LikeEndpoints.UserId(ctx));
            if (u.TotpSecret is not null) return Results.Conflict(new { error = "Two-factor sign-in is already on. Turn it off first." });
            u.TotpPendingSecret = Totp.NewSecret();
            await db.SaveChangesAsync();
            var uri = Totp.Uri(u.TotpPendingSecret, u.Username);
            using var qr = QRCodeGenerator.GenerateQrCode(uri, QRCodeGenerator.ECCLevel.M);
            var png = new PngByteQRCode(qr).GetGraphic(6);
            return Results.Ok(new TwoFactorSetupDto(u.TotpPendingSecret, uri, "data:image/png;base64," + Convert.ToBase64String(png)));
        });

        user.MapPost("/2fa/verify", async (TwoFactorCode body, HttpContext ctx, HuntarrDb db, TimeProvider clock) =>
        {
            var u = await db.Users.SingleAsync(x => x.Id == LikeEndpoints.UserId(ctx));
            if (u.TotpPendingSecret is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["code"] = ["Start the setup first."] });
            if (Totp.Verify(u.TotpPendingSecret, body.Code, clock.GetUtcNow(), 0) is not { } step)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["code"] = ["That code is not valid. Check the time on your phone and try the current code."] });
            (var codes, u.RecoveryCodes) = RecoveryCodes.New(); // AUTH-16
            (u.TotpSecret, u.TotpPendingSecret, u.TotpLastStep) = (u.TotpPendingSecret, null, step);
            await db.SaveChangesAsync();
            return Results.Ok(new UserDto(u.Username, true, codes.Count, codes));
        }).RequireRateLimiting(Auth.LoginLimit);

        // AUTH-16: new ones in place of those there were. Asks for as much as turning it off, which they could be used for.
        user.MapPost("/2fa/recovery-codes", async (TwoFactorDisable body, HttpContext ctx, HuntarrDb db, TimeProvider clock) =>
        {
            var u = await db.Users.SingleAsync(x => x.Id == LikeEndpoints.UserId(ctx));
            if (u.TotpSecret is null) return Results.Conflict(new { error = "Two-factor sign-in is not on." });
            if (Wrong(u, body, clock) is { } errors) return Results.ValidationProblem(errors);
            (var codes, u.RecoveryCodes) = RecoveryCodes.New();
            await db.SaveChangesAsync();
            return Results.Ok(new UserDto(u.Username, true, codes.Count, codes));
        }).RequireRateLimiting(Auth.LoginLimit);

        // Needs the password and a current code (AUTH-04).
        user.MapPost("/2fa/disable", async (TwoFactorDisable body, HttpContext ctx, HuntarrDb db, TimeProvider clock) =>
        {
            var u = await db.Users.SingleAsync(x => x.Id == LikeEndpoints.UserId(ctx));
            if (u.TotpSecret is null) return Results.Conflict(new { error = "Two-factor sign-in is not on." });
            if (Wrong(u, body, clock) is { } errors) return Results.ValidationProblem(errors);
            (u.TotpSecret, u.TotpPendingSecret, u.TotpLastStep, u.RecoveryCodes) = (null, null, 0, null);
            await db.SaveChangesAsync();
            return Results.Ok(new UserDto(u.Username, false));
        }).RequireRateLimiting(Auth.LoginLimit);
    }

    /// <summary>What is wrong with the password and the code, from the app or a recovery code (AUTH-16); null: nothing.</summary>
    private static Dictionary<string, string[]>? Wrong(User u, TwoFactorDisable body, TimeProvider clock)
    {
        var errors = new Dictionary<string, string[]>();
        if (!Auth.Verify(body.Password ?? "", u.PasswordHash)) errors["password"] = ["Wrong password."];
        if (Totp.Verify(u.TotpSecret!, body.Code, clock.GetUtcNow(), u.TotpLastStep) is null && RecoveryCodes.Use(u.RecoveryCodes, body.Code) is null) errors["code"] = ["That code is not valid."];
        return errors.Count > 0 ? errors : null;
    }
}
