using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr;

public sealed record AuthModeInfo(string Mode, bool Authenticated, bool SetupRequired, string? Username);

public sealed record Credentials(string? Username, string? Password, string? Code = null);

/// <summary>
/// S12 auth core: one account, cookie sessions (AUTH-03, SEC-03), antiforgery header (SEC-05), login rate limit
/// (SEC-08), security headers + CSP (SEC-06) and the RESET_AUTH recovery switch (AUTH-06). S22: the local-bypass and
/// no-login modes (AUTH-01) and trusted-proxy client addresses (SEC-04).
/// </summary>
public static class Auth
{
    public const string SessionCookie = "rnh-session";
    public const string CsrfCookie = "XSRF-TOKEN";
    public const string CsrfHeader = "X-CSRF-Token";
    public const string LoginLimit = "login";
    public static readonly TimeSpan Sliding = TimeSpan.FromDays(7);
    public static readonly TimeSpan Absolute = TimeSpan.FromDays(30);
    public const int LoginPermitsPerMinute = 5;

    private const string StampClaim = "rnh:stamp";
    private const string IssuedClaim = "rnh:issued";
    private const string BadLogin = "Invalid username or password.";

    /// <summary>Who a request is when a bypass mode lets it in without a session (no username, so no user menu).</summary>
    private static readonly ClaimsPrincipal BypassUser = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "bypass")], "bypass"));

    /// <summary>bcrypt's work factor (~250 ms a hash at 12). Only the tests lower it, to bcrypt's minimum.</summary>
    public static int HashCost { get; set; } = 12;

    // Login against a missing user still runs one verify, so timing doesn't reveal whether the name exists (SEC-08).
    private static readonly string DummyHash = HashPassword("not-a-real-password");

    public static string HashPassword(string password) => BCrypt.Net.BCrypt.EnhancedHashPassword(password, BCrypt.Net.HashType.SHA384, HashCost);

    internal static bool Verify(string password, string hash) => BCrypt.Net.BCrypt.EnhancedVerify(password, hash, BCrypt.Net.HashType.SHA384);

    public static void Register(IServiceCollection services, string configDir)
    {
        // SEC-01: a random key ring created on first run, kept in the config dir so sessions survive restarts (SEC-03).
        services.AddDataProtection().SetApplicationName("rn-huntarr")
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(configDir, "data-protection")));

        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
        {
            o.Cookie.Name = SessionCookie;
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Lax;
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            o.ExpireTimeSpan = Sliding;
            o.SlidingExpiration = true;
            o.Events.OnRedirectToLogin = ctx => Deny(ctx.HttpContext, StatusCodes.Status401Unauthorized, "Not signed in.");
            o.Events.OnRedirectToAccessDenied = ctx => Deny(ctx.HttpContext, StatusCodes.Status403Forbidden, "Forbidden.");
            o.Events.OnValidatePrincipal = ValidateSession;
        });
        services.AddOptions<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme)
            .Configure<TimeProvider>((o, clock) => o.TimeProvider = clock);

        // AUTH-01 Login mode: everything needs a session unless the endpoint allows anonymous.
        services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        services.AddAntiforgery(o =>
        {
            o.HeaderName = CsrfHeader;
            o.Cookie.Name = "rnh-csrf";
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        });

        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(LoginLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(
                ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = LoginPermitsPerMinute, Window = TimeSpan.FromMinutes(1) }));
        });
    }

    /// <summary>API → 401/403 JSON; pages → /login (AUTH-03).</summary>
    private static Task Deny(HttpContext ctx, int status, string error)
    {
        if (IsApi(ctx.Request))
        {
            ctx.Response.StatusCode = status;
            return ctx.Response.WriteAsJsonAsync(new { error });
        }
        ctx.Response.Redirect("/login");
        return Task.CompletedTask;
    }

    private static bool IsApi(HttpRequest request) => request.Path.StartsWithSegments("/api");

    /// <summary>A session ends when the account is gone or reset (stamp), or 30 days after sign-in (SEC-03).</summary>
    private static async Task ValidateSession(CookieValidatePrincipalContext ctx)
    {
        var stamp = ctx.Principal?.FindFirstValue(StampClaim);
        var issued = long.TryParse(ctx.Principal?.FindFirstValue(IssuedClaim), out var ticks) ? ticks : 0;
        var now = ctx.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        var db = ctx.HttpContext.RequestServices.GetRequiredService<HuntarrDb>();
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync();
        if (user is null || user.SecurityStamp != stamp || now - new DateTimeOffset(issued, TimeSpan.Zero) > Absolute)
        {
            ctx.RejectPrincipal();
            await ctx.HttpContext.SignOutAsync();
        }
    }

    /// <summary>Order: headers → static UI files → authentication → client address + bypass → authorization → rate limit → CSRF.</summary>
    public static void UseAuth(WebApplication app)
    {
        app.Use(SecurityHeaders);
        // UI-54: only the UI's own files: an API answer can hold a secret beside text an outsider chose (BREACH), and streams must not wait
        app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments("/assets"), assets => assets.UseResponseCompression());
        // UI assets are public; Vite fingerprints them, so they can be cached for good.
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = f =>
            {
                if (f.Context.Request.Path.StartsWithSegments("/assets"))
                    f.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
            },
        });
        app.UseAuthentication();
        app.Use(ClientAndBypass);
        app.UseAuthorization();
        app.UseRateLimiter();
        app.Use(Csrf);
    }

    /// <summary>
    /// SEC-04: replaces the socket address with the forwarded client when the peer is a trusted proxy (so the login
    /// rate limit and logs see the real client). AUTH-01: in no-login mode, and in local-bypass mode for a local client,
    /// a request without a session is let in as <see cref="BypassUser"/>.
    /// </summary>
    private static async Task ClientAndBypass(HttpContext ctx, Func<Task> next)
    {
        var general = await ctx.RequestServices.GetRequiredService<HuntarrDb>().GeneralSettings.AsNoTracking().SingleAsync();
        var (client, mayBeLocal) = ClientAddress.Resolve(ctx.Connection.RemoteIpAddress, ctx.Request.Headers["Forwarded"].ToString(),
            ctx.Request.Headers["X-Forwarded-For"].ToString(), general.TrustedProxies);
        ctx.Connection.RemoteIpAddress = client;
        if (ctx.User.Identity?.IsAuthenticated != true
            && (general.AuthMode == "no_login" || general.AuthMode == "local_bypass" && mayBeLocal && ClientAddress.IsLocal(client)))
            ctx.User = BypassUser;
        await next();
    }

    /// <summary>SEC-06: standard headers and a strict CSP (no inline script; inline style for the UI's style attributes).</summary>
    private static Task SecurityHeaders(HttpContext ctx, Func<Task> next)
    {
        var h = ctx.Response.Headers;
        h.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: https://image.tmdb.org; "
            + "media-src 'self' blob:; " // WATCH-10: hls.js feeds <video> through a blob URL
            + "connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
        h.XContentTypeOptions = "nosniff";
        h.XFrameOptions = "DENY";
        h["Referrer-Policy"] = "same-origin";
        h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        h["Cross-Origin-Opener-Policy"] = "same-origin";
        return next();
    }

    /// <summary>
    /// SEC-05: every state-changing request needs the antiforgery header; safe requests get a fresh token in the
    /// readable <see cref="CsrfCookie"/> cookie, which the UI echoes in <see cref="CsrfHeader"/>.
    /// </summary>
    private static async Task Csrf(HttpContext ctx, Func<Task> next)
    {
        var antiforgery = ctx.RequestServices.GetRequiredService<IAntiforgery>();
        if (HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method) || HttpMethods.IsOptions(ctx.Request.Method))
        {
            IssueCsrfToken(ctx, antiforgery);
            await next();
            return;
        }
        try
        {
            await antiforgery.ValidateRequestAsync(ctx);
        }
        catch (AntiforgeryValidationException)
        {
            ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
            await ctx.Response.WriteAsJsonAsync(new { error = "Missing or invalid CSRF token. Reload the page and try again." });
            return;
        }
        await next();
    }

    /// <summary>Tokens are bound to the signed-in user, so sign-in and sign-out issue a new one.</summary>
    private static void IssueCsrfToken(HttpContext ctx, IAntiforgery antiforgery)
    {
        var token = antiforgery.GetAndStoreTokens(ctx).RequestToken!;
        ctx.Response.Cookies.Append(CsrfCookie, token, new CookieOptions
        {
            HttpOnly = false, SameSite = SameSiteMode.Strict, Secure = ctx.Request.IsHttps, Path = "/",
        });
    }

    /// <summary>AUTH-06: RESET_AUTH=true deletes the account and sets auth_mode back to login; other settings stay.</summary>
    public static void ResetIfRequested(IConfiguration config, HuntarrDb db, ILogger log)
    {
        if (!string.Equals(config["RESET_AUTH"], "true", StringComparison.OrdinalIgnoreCase)) return;
        db.Users.ExecuteDelete();
        db.GeneralSettings.ExecuteUpdate(s => s.SetProperty(g => g.AuthMode, "login"));
        log.LogWarning("RESET_AUTH=true: the account was deleted and auth_mode set to login; open the UI to run setup again. "
            + "Remove RESET_AUTH from the container now, or every restart resets the account.");
    }

    public static void MapAuthEndpoints(this WebApplication app)
    {
        var auth = app.MapGroup("/api/auth").AllowAnonymous();

        auth.MapGet("/mode", async (HttpContext ctx, HuntarrDb db) =>
        {
            var user = await db.Users.AsNoTracking().SingleOrDefaultAsync();
            var mode = await db.GeneralSettings.Select(g => g.AuthMode).SingleAsync();
            // authenticated includes a bypass; username only for a real session (AUTH-05: no user menu otherwise).
            // No account: the wizard runs, except in no-login mode, which needs none (AUTH-02).
            var session = ctx.User.FindFirstValue(ClaimTypes.Name) is not null;
            return new AuthModeInfo(mode, ctx.User.Identity?.IsAuthenticated == true, user is null && mode != "no_login",
                session ? user?.Username : null);
        });

        // AUTH-02: only while no account exists.
        auth.MapPost("/setup", async (Credentials body, HttpContext ctx, HuntarrDb db, TimeProvider clock, ILoggerFactory logs) =>
        {
            var errors = new Dictionary<string, string[]>();
            var username = body.Username?.Trim() ?? "";
            if (username.Length is < 3 or > 64 || username.Any(char.IsControl))
                errors["username"] = ["Username must be 3 to 64 characters."];
            if (body.Password is not { Length: >= 8 and <= 1024 })
                errors["password"] = ["Password must be at least 8 characters."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            if (await db.Users.AnyAsync()) return Results.Conflict(new { error = "Setup is already done. Sign in instead." });
            var user = new User { Username = username, PasswordHash = HashPassword(body.Password!), CreatedAt = clock.GetUtcNow().UtcDateTime };
            db.Users.Add(user);
            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException) // a second setup racing this one
            {
                return Results.Conflict(new { error = "Setup is already done. Sign in instead." });
            }
            logs.CreateLogger("RnHuntarr.Auth").LogInformation("Account {Username} created", username);
            await SignIn(ctx, user, clock);
            return Results.Ok(new { username });
        }).RequireRateLimiting(LoginLimit);

        auth.MapPost("/login", async (Credentials body, HttpContext ctx, HuntarrDb db, TimeProvider clock, ILoggerFactory logs, Notify.NotifyRules notify) =>
        {
            var user = await db.Users.AsNoTracking().SingleOrDefaultAsync();
            var nameOk = user is not null && string.Equals(user.Username, body.Username?.Trim(), StringComparison.OrdinalIgnoreCase);
            var passwordOk = Verify(body.Password ?? "", nameOk ? user!.PasswordHash : DummyHash);
            if (!nameOk || !passwordOk)
            {
                logs.CreateLogger("RnHuntarr.Auth").LogWarning("Failed sign-in from {Address}", ctx.Connection.RemoteIpAddress);
                notify.SignInFailed(ctx.Connection.RemoteIpAddress?.ToString() ?? "an unknown address"); // NOTIFY-04
                return Results.Json(new { error = BadLogin }, statusCode: StatusCodes.Status401Unauthorized);
            }
            if (user!.TotpSecret is { } secret) // AUTH-03: the password was right; now the code, as a distinct answer
            {
                if (string.IsNullOrWhiteSpace(body.Code))
                    return Results.Json(new { error = "Enter the code from your authenticator app.", two_factor_required = true },
                        statusCode: StatusCodes.Status401Unauthorized);
                if (Totp.Verify(secret, body.Code, clock.GetUtcNow(), user.TotpLastStep) is not { } step)
                {
                    logs.CreateLogger("RnHuntarr.Auth").LogWarning("Wrong two-factor code from {Address}", ctx.Connection.RemoteIpAddress);
                    notify.SignInFailed(ctx.Connection.RemoteIpAddress?.ToString() ?? "an unknown address");
                    return Results.Json(new { error = "That code is not valid. Try the current one.", two_factor_required = true },
                        statusCode: StatusCodes.Status401Unauthorized);
                }
                await db.Users.ExecuteUpdateAsync(u => u.SetProperty(x => x.TotpLastStep, step));
            }
            await SignIn(ctx, user!, clock);
            return Results.Ok(new { username = user!.Username });
        }).RequireRateLimiting(LoginLimit);

        auth.MapPost("/logout", async (HttpContext ctx, IAntiforgery antiforgery) =>
        {
            await ctx.SignOutAsync();
            ctx.User = new ClaimsPrincipal(new ClaimsIdentity());
            IssueCsrfToken(ctx, antiforgery);
            return Results.NoContent();
        });
    }

    internal static async Task SignIn(HttpContext ctx, User user, TimeProvider clock)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(StampClaim, user.SecurityStamp),
            new Claim(IssuedClaim, clock.GetUtcNow().UtcTicks.ToString()),
        ], CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);
        await ctx.SignInAsync(principal, new AuthenticationProperties { IsPersistent = true });
        ctx.User = principal;
        IssueCsrfToken(ctx, ctx.RequestServices.GetRequiredService<IAntiforgery>());
    }

    /// <summary>
    /// Pages: <c>/login</c> and <c>/setup</c> are open, everything else needs a session (unauthenticated → /login).
    /// Unknown <c>/api</c> paths stay 404.
    /// </summary>
    public static void MapPages(this WebApplication app)
    {
        static IResult Page(HttpContext ctx, IWebHostEnvironment env)
        {
            if (IsApi(ctx.Request)) return Results.NotFound();
            var index = env.WebRootFileProvider.GetFileInfo("index.html");
            if (!index.Exists) return Results.Text("RnHuntarr: the UI is not built. Run `npm run build` in ui/.");
            ctx.Response.Headers.CacheControl = "no-cache"; // always pick up a new build
            return Results.File(index.CreateReadStream(), "text/html; charset=utf-8");
        }
        app.MapGet("/login", Page).AllowAnonymous();
        app.MapGet("/setup", Page).AllowAnonymous();
        app.MapFallback(Page);
    }
}
