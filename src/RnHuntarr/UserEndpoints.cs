using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using QRCoder;
using RnHuntarr.Data;

namespace RnHuntarr;

public sealed record UserDto(string Username, bool TwoFactorEnabled);

public sealed record UsernameChange(string? Username, string? Password);

public sealed record PasswordChange(string? CurrentPassword, string? NewPassword);

public sealed record TwoFactorCode(string? Code);

public sealed record TwoFactorDisable(string? Password, string? Code);

public sealed record TwoFactorSetupDto(string Secret, string OtpauthUri, string QrCode);

/// <summary>AUTH-04: the User page's account endpoints. They need a real session, not a bypass (AUTH-05).</summary>
public static class UserEndpoints
{
    public static void MapUserEndpoints(this WebApplication app)
    {
        var user = app.MapGroup("/api/user").AddEndpointFilter(async (ctx, next) =>
            ctx.HttpContext.User.FindFirstValue(ClaimTypes.Name) is null
                ? Results.Json(new { error = "Sign in with your account to change it." }, statusCode: StatusCodes.Status403Forbidden)
                : await next(ctx));

        user.MapGet("", async (HuntarrDb db) =>
        {
            var u = await db.Users.AsNoTracking().SingleAsync();
            return new UserDto(u.Username, u.TotpSecret is not null);
        });

        user.MapPut("/username", async (UsernameChange body, HttpContext ctx, HuntarrDb db, TimeProvider clock) =>
        {
            var u = await db.Users.SingleAsync();
            var username = body.Username?.Trim() ?? "";
            var errors = new Dictionary<string, string[]>();
            if (username.Length is < 3 or > 64 || username.Any(char.IsControl)) errors["username"] = ["Username must be 3 to 64 characters."];
            if (!Auth.Verify(body.Password ?? "", u.PasswordHash)) errors["password"] = ["Wrong password."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            u.Username = username;
            await db.SaveChangesAsync();
            await Auth.SignIn(ctx, u, clock); // the session carries the name
            return Results.Ok(new UserDto(u.Username, u.TotpSecret is not null));
        }).RequireRateLimiting(Auth.LoginLimit);

        user.MapPut("/password", async (PasswordChange body, HttpContext ctx, HuntarrDb db, TimeProvider clock) =>
        {
            var u = await db.Users.SingleAsync();
            var errors = new Dictionary<string, string[]>();
            if (!Auth.Verify(body.CurrentPassword ?? "", u.PasswordHash)) errors["current_password"] = ["Wrong password."];
            if (body.NewPassword is not { Length: >= 8 and <= 1024 }) errors["new_password"] = ["Password must be at least 8 characters."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            u.PasswordHash = Auth.HashPassword(body.NewPassword!);
            u.SecurityStamp = Guid.NewGuid().ToString("N"); // other sessions end (D-18)
            await db.SaveChangesAsync();
            await Auth.SignIn(ctx, u, clock);              // this one carries on
            return Results.NoContent();
        }).RequireRateLimiting(Auth.LoginLimit);

        // A new secret each time; it only takes effect once a code from it is verified.
        user.MapPost("/2fa/setup", async (HuntarrDb db) =>
        {
            var u = await db.Users.SingleAsync();
            if (u.TotpSecret is not null) return Results.Conflict(new { error = "Two-factor sign-in is already on. Turn it off first." });
            u.TotpPendingSecret = Totp.NewSecret();
            await db.SaveChangesAsync();
            var uri = Totp.Uri(u.TotpPendingSecret, u.Username);
            using var qr = QRCodeGenerator.GenerateQrCode(uri, QRCodeGenerator.ECCLevel.M);
            var png = new PngByteQRCode(qr).GetGraphic(6);
            return Results.Ok(new TwoFactorSetupDto(u.TotpPendingSecret, uri, "data:image/png;base64," + Convert.ToBase64String(png)));
        });

        user.MapPost("/2fa/verify", async (TwoFactorCode body, HuntarrDb db, TimeProvider clock) =>
        {
            var u = await db.Users.SingleAsync();
            if (u.TotpPendingSecret is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["code"] = ["Start the setup first."] });
            if (Totp.Verify(u.TotpPendingSecret, body.Code, clock.GetUtcNow(), 0) is not { } step)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["code"] = ["That code is not valid. Check the time on your phone and try the current code."] });
            (u.TotpSecret, u.TotpPendingSecret, u.TotpLastStep) = (u.TotpPendingSecret, null, step);
            await db.SaveChangesAsync();
            return Results.Ok(new UserDto(u.Username, true));
        }).RequireRateLimiting(Auth.LoginLimit);

        // Needs the password and a current code (AUTH-04).
        user.MapPost("/2fa/disable", async (TwoFactorDisable body, HuntarrDb db, TimeProvider clock) =>
        {
            var u = await db.Users.SingleAsync();
            if (u.TotpSecret is null) return Results.Conflict(new { error = "Two-factor sign-in is not on." });
            var errors = new Dictionary<string, string[]>();
            if (!Auth.Verify(body.Password ?? "", u.PasswordHash)) errors["password"] = ["Wrong password."];
            var step = Totp.Verify(u.TotpSecret, body.Code, clock.GetUtcNow(), u.TotpLastStep);
            if (step is null) errors["code"] = ["That code is not valid."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            (u.TotpSecret, u.TotpPendingSecret, u.TotpLastStep) = (null, null, 0);
            await db.SaveChangesAsync();
            return Results.Ok(new UserDto(u.Username, false));
        }).RequireRateLimiting(Auth.LoginLimit);
    }
}
