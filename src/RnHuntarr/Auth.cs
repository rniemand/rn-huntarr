using System.Globalization;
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

/// <summary>Role: null when not signed in; OtherAccounts: besides the first (USERS-06), told to an admin and during setup only; ScreenTime: this account has one (USERS-38); CreatedAt: when it was made (UPD-03); Limited: it has an age limit or screen time (WATCH-67).</summary>
public sealed record AuthModeInfo(string Mode, bool Authenticated, bool SetupRequired, string? Username, UserRole? Role = null,
    bool MustChangePassword = false, bool OtherAccounts = false, bool ScreenTime = false, DateTime? CreatedAt = null, bool Limited = false);

public sealed record Credentials(string? Username, string? Password, string? Code = null);

/// <summary>
/// S12 auth core: cookie sessions (AUTH-03, SEC-03), antiforgery header (SEC-05), login rate limit
/// (SEC-08), security headers + CSP (SEC-06) and the RESET_AUTH recovery switch (AUTH-06). S22: the local-bypass and
/// no-login modes (AUTH-01) and trusted-proxy client addresses (SEC-04).
/// </summary>
public static partial class Auth
{
    public const string SessionCookie = "rnh-session";
    public const string CsrfCookie = "XSRF-TOKEN";
    public const string CsrfHeader = "X-CSRF-Token";
    public const string LoginLimit = "login";
    public static readonly TimeSpan Sliding = TimeSpan.FromDays(7);
    public static readonly TimeSpan Absolute = TimeSpan.FromDays(30);
    public const int LoginPermitsPerMinute = 5;
    /// <summary>USERS-34: how often an account's last visit is written down.</summary>
    public static readonly TimeSpan SeenEvery = TimeSpan.FromMinutes(1);

    private const string StampClaim = "rnh:stamp";
    private const string IssuedClaim = "rnh:issued";
    private const string SessionClaim = "rnh:session"; // AUTH-08; not in a cookie from before it, which works until it runs out
    private const string BadLogin = "Invalid username or password.";

    /// <summary>Who a request is when a bypass mode lets it in without a session (no username, so no user menu).</summary>
    private static readonly ClaimsPrincipal BypassUser = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "bypass")], "bypass"));

    /// <summary>The signed-in account, as it is now; null for a bypass or without a session (USERS-04).</summary>
    public static User? Account(HttpContext ctx) => ctx.Items[typeof(User)] as User;

    /// <summary>USERS-01: an admin's session, or a request a bypass mode let in.</summary>
    public static bool IsAdmin(HttpContext ctx) => Account(ctx) is { Role: UserRole.Admin } || ReferenceEquals(ctx.User, BypassUser);

    /// <summary>CAST-10: stands for an account where nobody asks: what plays on a TV goes on by itself, within that account's limits.</summary>
    public static HttpContext For(User user, IServiceProvider services) => new DefaultHttpContext
    {
        RequestServices = services,
        User = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))], "tv")),
        Items = { [typeof(User)] = user },
    };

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
            o.Events.OnRedirectToAccessDenied = ctx => Deny(ctx.HttpContext, StatusCodes.Status403Forbidden, "Your account can't do this.");
            o.Events.OnValidatePrincipal = ValidateSession;
        });
        services.AddOptions<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme)
            .Configure<TimeProvider>((o, clock) => o.TimeProvider = clock);

        // AUTH-01 Login mode: everything needs a session unless the endpoint allows anonymous. USERS-07: and an admin's, unless it is open to users.
        services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser()
            .RequireAssertion(c => c.Resource is HttpContext http && UserAccess.Allows(http)).Build());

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
            o.OnRejected = (r, _) => // API-01
            {
                if (r.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait))
                    r.HttpContext.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                return ValueTask.CompletedTask;
            };
            o.AddPolicy(LoginLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(
                ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = LoginPermitsPerMinute, Window = TimeSpan.FromMinutes(1) }));
            o.AddPolicy(Watch.Guests.Limit, ctx => RateLimitPartition.GetFixedWindowLimiter(
                ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = Watch.Guests.PermitsPerMinute, Window = TimeSpan.FromMinutes(1) }));
        });
    }

    /// <summary>API → 401/403 JSON; pages without a session → /login (AUTH-03).</summary>
    private static Task Deny(HttpContext ctx, int status, string error)
    {
        if (IsApi(ctx.Request) || status == StatusCodes.Status403Forbidden)
        {
            ctx.Response.StatusCode = status;
            if (status == StatusCodes.Status403Forbidden && Account(ctx) is { MustChangePassword: true }) // USERS-18
                return ctx.Response.WriteAsJsonAsync(new { error = "Choose a new password first.", must_change_password = true });
            return ctx.Response.WriteAsJsonAsync(new { error });
        }
        ctx.Response.Redirect("/login");
        return Task.CompletedTask;
    }

    private static bool IsApi(HttpRequest request) => request.Path.StartsWithSegments("/api");

    /// <summary>A session ends when its account is gone or changed (stamp), or 30 days after sign-in (SEC-03). Its role is read each time (USERS-04).</summary>
    private static async Task ValidateSession(CookieValidatePrincipalContext ctx)
    {
        var stamp = ctx.Principal?.FindFirstValue(StampClaim);
        var issued = long.TryParse(ctx.Principal?.FindFirstValue(IssuedClaim), out var ticks) ? ticks : 0;
        var now = ctx.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        var db = ctx.HttpContext.RequestServices.GetRequiredService<HuntarrDb>();
        var id = int.TryParse(ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var given) ? given : 0;
        var key = SessionId(ctx.Principal);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id);
        var session = key is null ? null : await db.UserSessions.AsNoTracking().SingleOrDefaultAsync(s => s.Id == key && s.UserId == id);
        if (user is null || user.SecurityStamp != stamp || key is not null && session is null || now - new DateTimeOffset(issued, TimeSpan.Zero) > Absolute)
        {
            ctx.RejectPrincipal();
            await ctx.HttpContext.SignOutAsync();
            return;
        }
        ctx.HttpContext.Items[typeof(User)] = user;
        try
        {
            if (session is not null && now.UtcDateTime - session.LastSeenAt >= SeenEvery)
                await db.UserSessions.Where(s => s.Id == session.Id).ExecuteUpdateAsync(u => u.SetProperty(s => s.LastSeenAt, now.UtcDateTime));
            if (user.LastSeenAt is not { } seen || now.UtcDateTime - seen >= SeenEvery)
                await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.LastSeenAt, now.UtcDateTime));
        }
        catch (System.Data.Common.DbException) { } // the database is busy: the next request writes it
    }

    [System.Text.RegularExpressions.GeneratedRegex("^/api/instances/[0-9a-f-]{36}/(series|movies|missing-subtitles|non-english-subtitles|non-english-audio|albums|encoding/candidates)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex LongList();

    /// <summary>Order: errors without a body → database outage → headers → static UI files → authentication → client address + bypass → authorization → rate limit → CSRF.</summary>
    public static void UseAuth(WebApplication app)
    {
        app.UseStatusCodePages(c => ApiError(c.HttpContext));
        // in development its own page tells more
        if (!app.Environment.IsDevelopment()) app.UseExceptionHandler(e => e.Run(ctx => SecurityHeaders(ctx, () => Task.CompletedTask)));
        app.Use(DatabaseDown);
        app.Use(SecurityHeaders);
        // UI-54: only the UI's own files: an API answer can hold a secret beside text an outsider chose (BREACH), and streams must not wait
        // CACHE-14: and two long library lists, which hold no secrets.
        app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments("/assets") || LongList().IsMatch(ctx.Request.Path.Value ?? ""), assets => assets.UseResponseCompression());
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
        app.Use(AgeLimit.Gate); // USERS-36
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
        if (!await ctx.RequestServices.GetRequiredService<ApiKeys>().LetIn(ctx, ctx.RequestServices.GetRequiredService<HuntarrDb>())) return; // AUTH-17
        if (ctx.User.Identity?.IsAuthenticated != true
            && (general.AuthMode == "no_login" || general.AuthMode == "local_bypass" && mayBeLocal && ClientAddress.IsLocal(client)))
            ctx.User = BypassUser;
        await next();
    }

    /// <summary>API-01: an API error that has no body yet gets one, in the shape of all others. The words are what the UI shows.</summary>
    private static Task ApiError(HttpContext ctx)
    {
        if (!IsApi(ctx.Request)) return Task.CompletedTask;
        var status = ctx.Response.StatusCode;
        return ctx.Response.WriteAsJsonAsync(new { error = status switch
        {
            400 => "RnHuntarr couldn't read this request. A value may be missing or of the wrong kind.",
            403 => "Your account can't do this.",
            404 => "This can't be found. It may have been removed.",
            413 => "This is too large.",
            429 => ctx.Response.Headers.RetryAfter.ToString() is { Length: > 0 } wait ? $"Too many attempts. Try again in {wait} s." : "Too many attempts. Wait a minute and try again.",
            >= 500 => $"Something went wrong in RnHuntarr ({status}). Its logs may say why.",
            _ => $"Request failed ({status}).",
        } });
    }

    /// <summary>DB-14: 503 while MariaDB is away: JSON for the API, else a small page that tries again by itself.</summary>
    private static async Task DatabaseDown(HttpContext ctx, Func<Task> next)
    {
        try { await next(); }
        catch (Exception e) when (!ctx.Response.HasStarted && DatabaseOutage.Is(e))
        {
            ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("RnHuntarr.Database")
                .LogWarning("{Method} {Path} failed: {Error}", ctx.Request.Method, ctx.Request.Path, DatabaseOutage.Message);
            ctx.Response.Clear();
            await SecurityHeaders(ctx, () =>
            {
                ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                ctx.Response.Headers.CacheControl = "no-store";
                ctx.Response.Headers[DatabaseOutage.Header] = "true";
                if (IsApi(ctx.Request)) return ctx.Response.WriteAsJsonAsync(new { error = DatabaseOutage.Message });
                ctx.Response.ContentType = "text/html; charset=utf-8";
                return ctx.Response.WriteAsync($"<!doctype html><html lang=\"en\"><meta name=\"viewport\" content=\"width=device-width\"><meta http-equiv=\"refresh\" content=\"5\">"
                    + $"<title>RnHuntarr</title><h1>{DatabaseOutage.Message}</h1><p>It may be restarting. This page tries again every few seconds.</p></html>");
            });
        }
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
        if (ApiKeys.Of(ctx) is not null) // AUTH-17: no browser sends the key by itself, so another site can't make it
        {
            await next();
            return;
        }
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

    /// <summary>AUTH-06: RESET_AUTH=true deletes the first account and sets auth_mode back to login; other settings and accounts (USERS-05) stay.</summary>
    public static void ResetIfRequested(IConfiguration config, HuntarrDb db, ILogger log)
    {
        if (!string.Equals(config["RESET_AUTH"], "true", StringComparison.OrdinalIgnoreCase)) return;
        db.Users.Where(u => u.Id == User.FirstId).ExecuteDelete();
        db.Passkeys.Where(p => p.UserId == User.FirstId).ExecuteDelete(); // else they would sign in to the next first account
        db.UserSessions.Where(s => s.UserId == User.FirstId).ExecuteDelete();
        db.Invitations.Where(i => i.UserId == User.FirstId).ExecuteDelete(); // nor would their links be the next one's
        db.ApiKeys.Where(k => k.UserId == User.FirstId).ExecuteDelete();
        db.GeneralSettings.ExecuteUpdate(s => s.SetProperty(g => g.AuthMode, "login"));
        log.LogWarning("RESET_AUTH=true: the first admin account was deleted and auth_mode set to login; open the UI to run setup again. "
            + "Remove RESET_AUTH from the container now, or every restart resets it.");
    }

    public static void MapAuthEndpoints(this WebApplication app)
    {
        var auth = app.MapGroup("/api/auth").AllowAnonymous();
        Accounts.MapAccountEndpoints(auth);
        Invitations.MapInvited(auth);

        auth.MapGet("/mode", async (HttpContext ctx, HuntarrDb db) =>
        {
            var account = Account(ctx);
            var mode = await db.GeneralSettings.Select(g => g.AuthMode).SingleAsync();
            // authenticated includes a bypass; username only for a real session (AUTH-05: no user menu otherwise).
            // No first account: the wizard runs, except in no-login mode, which needs none (AUTH-02), and for others signed in (USERS-05).
            var setup = account is null && mode != "no_login" && !await db.Users.AnyAsync(u => u.Id == User.FirstId);
            var admin = IsAdmin(ctx);
            return new AuthModeInfo(mode, ctx.User.Identity?.IsAuthenticated == true, setup, account?.Username,
                account?.Role ?? (admin ? UserRole.Admin : null), account?.MustChangePassword == true,
                (setup || admin) && await db.Users.AnyAsync(u => u.Id != User.FirstId), RnHuntarr.ScreenTime.Has(account), account?.CreatedAt, account is not null && Accounts.Limited(account));
        });

        // AUTH-02: only while there is no first account (USERS-05).
        auth.MapPost("/setup", async (Credentials body, HttpContext ctx, HuntarrDb db, TimeProvider clock, ILoggerFactory logs) =>
        {
            if (await db.Users.AnyAsync(u => u.Id == User.FirstId)) return Results.Conflict(new { error = "Setup is already done. Sign in instead." });
            var errors = new Dictionary<string, string[]>();
            var username = body.Username?.Trim() ?? "";
            if (await NameProblem(db, username, User.FirstId) is { } problem) errors["username"] = [problem];
            if (!IsPassword(body.Password)) errors["password"] = [PasswordRule];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var user = new User { Id = User.FirstId, Role = UserRole.Admin, Username = username, PasswordHash = HashPassword(body.Password!), CreatedAt = clock.GetUtcNow().UtcDateTime };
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
            var name = body.Username?.Trim();
            // a handful of accounts: compared here, as the databases differ in what they call the same letters
            var user = (await db.Users.AsNoTracking().ToListAsync()).Find(u => string.Equals(u.Username, name, StringComparison.OrdinalIgnoreCase));
            var nameOk = user is not null;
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
                if (Totp.Verify(secret, body.Code, clock.GetUtcNow(), user.TotpLastStep) is { } step)
                    await db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.TotpLastStep, step));
                else if (RecoveryCodes.Use(user.RecoveryCodes, body.Code) is { } left // AUTH-16; only while they are as read, so none works twice at once
                    && await db.Users.Where(u => u.Id == user.Id && u.RecoveryCodes == user.RecoveryCodes).ExecuteUpdateAsync(u => u.SetProperty(x => x.RecoveryCodes, left)) == 1)
                    logs.CreateLogger("RnHuntarr.Auth").LogWarning("{Username} signed in with a recovery code; {Left} left", user.Username, RecoveryCodes.Left(left));
                else
                {
                    logs.CreateLogger("RnHuntarr.Auth").LogWarning("Wrong two-factor code from {Address}", ctx.Connection.RemoteIpAddress);
                    notify.SignInFailed(ctx.Connection.RemoteIpAddress?.ToString() ?? "an unknown address");
                    return Results.Json(new { error = "That code is not valid. Try the current one.", two_factor_required = true },
                        statusCode: StatusCodes.Status401Unauthorized);
                }
            }
            await SignIn(ctx, user!, clock);
            return Results.Ok(new { username = user!.Username });
        }).RequireRateLimiting(LoginLimit);

        auth.MapPost("/logout", async (HttpContext ctx, HuntarrDb db, IAntiforgery antiforgery) =>
        {
            if (SessionId(ctx.User) is { } session) await db.UserSessions.Where(s => s.Id == session).ExecuteDeleteAsync();
            await Accounts.Forget(ctx, db); // AUTH-11
            await ctx.SignOutAsync();
            ctx.User = new ClaimsPrincipal(new ClaimsIdentity());
            IssueCsrfToken(ctx, antiforgery);
            return Results.NoContent();
        });
    }

    internal const string PasswordRule = "Password must be at least 8 characters.";
    internal static bool IsPassword(string? password) => password is { Length: >= 8 and <= 1024 };

    /// <summary>USERS-03: what is wrong with a user name for the account <paramref name="id"/>, or null.</summary>
    internal static async Task<string?> NameProblem(HuntarrDb db, string username, int id) =>
        username.Length is < 3 or > 64 || username.Any(char.IsControl) ? "Username must be 3 to 64 characters."
        : (await db.Users.Where(u => u.Id != id).Select(u => u.Username).ToListAsync()).Contains(username, StringComparer.OrdinalIgnoreCase) ? "Another account has this name."
        : null;

    /// <summary>AUTH-08: which <see cref="UserSession"/> this is; null for a bypass or an older cookie.</summary>
    internal static Guid? SessionId(ClaimsPrincipal? user) => Guid.TryParse(user?.FindFirstValue(SessionClaim), out var id) ? id : null;

    /// <summary>AUTH-08: "Chrome on Windows", as far as the browser says.</summary>
    public static string Device(string agent)
    {
        string? First(params (string In, string Name)[] of) => of.FirstOrDefault(x => agent.Contains(x.In, StringComparison.Ordinal)).Name;
        // most name others too, so the order matters
        var browser = First(("Edg", "Edge"), ("OPR/", "Opera"), ("SamsungBrowser", "Samsung Internet"), ("Firefox/", "Firefox"), ("FxiOS", "Firefox"), ("CriOS", "Chrome"), ("Chrome/", "Chrome"), ("Safari/", "Safari"));
        var system = First(("iPhone", "iPhone"), ("iPad", "iPad"), ("Android", "Android"), ("Windows", "Windows"), ("Macintosh", "Mac"), ("CrOS", "ChromeOS"), ("Linux", "Linux"));
        return browser is null ? system ?? "Unknown browser" : system is null ? browser : $"{browser} on {system}";
    }

    internal static async Task SignIn(HttpContext ctx, User user, TimeProvider clock)
    {
        var (db, now, old) = (ctx.RequestServices.GetRequiredService<HuntarrDb>(), clock.GetUtcNow().UtcDateTime, SessionId(ctx.User));
        if (await Accounts.Keep(ctx, db, user)) old = null; // AUTH-11
        // The same account again in this browser, as after a new name: what it is asking at this moment with the old cookie still counts.
        var again = old is not null && await db.UserSessions.AnyAsync(s => s.Id == old && s.UserId == user.Id && s.Stamp == user.SecurityStamp);
        var session = new UserSession { Id = again ? old!.Value : Guid.NewGuid(), UserId = user.Id, Stamp = user.SecurityStamp, Device = Device(ctx.Request.Headers.UserAgent.ToString()), Address = ctx.Connection.RemoteIpAddress?.ToString(), CreatedAt = now, LastSeenAt = now };
        if (old is not null) await db.UserSessions.Where(s => s.Id == old).ExecuteDeleteAsync(); // this browser's last one
        db.UserSessions.Add(session);
        await db.SaveChangesAsync();
        KnownBrowsers.SignedIn(ctx, user, session, Account(ctx)?.Id == user.Id); // AUTH-14
        await Resume(ctx, user, session);
    }

    /// <summary>The cookie for this session; AUTH-11: of one that was there already, which ends when it would have.</summary>
    internal static async Task Resume(HttpContext ctx, User user, UserSession session)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(StampClaim, user.SecurityStamp),
            new Claim(IssuedClaim, session.CreatedAt.Ticks.ToString()),
            new Claim(SessionClaim, session.Id.ToString()),
        ], CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);
        await ctx.SignInAsync(principal, new AuthenticationProperties { IsPersistent = true });
        ctx.User = principal;
        IssueCsrfToken(ctx, ctx.RequestServices.GetRequiredService<IAntiforgery>());
    }

    /// <summary>
    /// Pages: <c>/login</c>, <c>/setup</c> and <c>/invite</c> are open, everything else needs a session (unauthenticated → /login).
    /// Unknown <c>/api</c> paths stay 404.
    /// </summary>
    public static void MapPages(this WebApplication app)
    {
        static IResult Page(HttpContext ctx, IWebHostEnvironment env)
        {
            // a known address asked in another way ends here too, so not a 405 or 415
            if (IsApi(ctx.Request)) return Results.NotFound(new { error = $"The API has no {ctx.Request.Method} {ctx.Request.Path}"
                + (ctx.Request.ContentType is null || ctx.Request.HasJsonContentType() ? "." : " that takes this Content-Type. Most take application/json.") });
            var index = env.WebRootFileProvider.GetFileInfo("index.html");
            if (!index.Exists) return Results.Text("RnHuntarr: the UI is not built. Run `npm run build` in ui/.");
            ctx.Response.Headers.CacheControl = "no-cache"; // always pick up a new build
            return Results.File(index.CreateReadStream(), "text/html; charset=utf-8");
        }
        app.MapGet("/login", Page).AllowAnonymous();
        app.MapGet("/setup", Page).AllowAnonymous();
        app.MapGet("/invite", Page).AllowAnonymous(); // USERS-39
        app.MapGet("/guest", Page).AllowAnonymous(); // PLAY-51
        app.MapGet("/password", Page).AllowAnonymous(); // AUTH-13
        app.MapFallback(Page);
    }
}
