using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Notify;

public sealed record PushKeyOut(string Key);
/// <summary>NOTIFY-21, 22: Kinds: what this account can choose from; Muted: what it doesn't want; the hours are the server's, Now is what time it has.</summary>
public sealed record PushChoices(List<string> Kinds, List<string> Muted, TimeOnly? QuietStart, TimeOnly? QuietEnd, TimeOnly Now);
public sealed record PushChoicesBody(List<string>? Muted, TimeOnly? QuietStart, TimeOnly? QuietEnd);
public sealed record PushBody(string? Endpoint, string? P256dh, string? Auth);

/// <summary>REQ-11: messages to a user's browsers, through the service of each browser's maker (Web Push: RFC 8030, encrypted by RFC 8291, signed by RFC 8292).</summary>
public sealed class WebPush(IServiceScopeFactory scopes, IHttpClientFactory http, TimeProvider clock, ILogger<WebPush> log)
{
    public const int MostEach = 20;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2)];
    /// <summary>Who runs this, as the services want to know; no person's address.</summary>
    private const string Subject = "https://github.com/niemandr/rn-huntarr";
    private readonly SemaphoreSlim _making = new(1);

    /// <summary>The browser makers' own services. The address comes from a user, and RnHuntarr would else send to any they name.</summary>
    public static bool Known(string? endpoint) => endpoint is { Length: <= 1000 } && Uri.TryCreate(endpoint, UriKind.Absolute, out var u) && u is { Scheme: "https", IsDefaultPort: true, UserInfo: "" }
        && (u.Host is "fcm.googleapis.com" or "jmt17.google.com" || new[] { ".push.services.mozilla.com", ".notify.windows.com", ".push.apple.com" }.Any(h => u.Host.EndsWith(h, StringComparison.Ordinal)));

    public static void MapPushEndpoints(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/push", async (WebPush push, CancellationToken ct) =>
        {
            using var key = await push.Key(ct);
            return new PushKeyOut(WebEncoders.Base64UrlEncode(Public(key.ExportParameters(false))));
        });
        app.MapPost("/api/push", async (PushBody body, HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            if (!Known(body.Endpoint)) return Results.Json(new { error = "RnHuntarr doesn't know this browser's message service." }, statusCode: StatusCodes.Status400BadRequest);
            if (!Bytes(body.P256dh, 65) || !Bytes(body.Auth, 16)) return Results.Json(new { error = "The browser gave no usable key." }, statusCode: StatusCodes.Status400BadRequest);
            var (user, hash) = (LikeEndpoints.UserId(ctx), Hash(body.Endpoint!));
            // the same browser again, perhaps with another account: it is that one's from now on
            await db.PushSubscriptions.Where(p => p.EndpointHash == hash).ExecuteDeleteAsync(ct);
            var old = await db.PushSubscriptions.Where(p => p.UserId == user).OrderByDescending(p => p.Id).Skip(MostEach - 1).Select(p => p.Id).ToListAsync(ct);
            if (old.Count > 0) await db.PushSubscriptions.Where(p => old.Contains(p.Id)).ExecuteDeleteAsync(ct);
            db.PushSubscriptions.Add(new() { UserId = user, Endpoint = body.Endpoint!, EndpointHash = hash, P256dh = body.P256dh!, Auth = body.Auth!, CreatedAt = clock.GetUtcNow().UtcDateTime });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) when (db.PushSubscriptions.AsNoTracking().Any(p => p.EndpointHash == hash)) { } // pressed twice
            return Results.NoContent();
        });
        app.MapPost("/api/push/remove", async (PushBody body, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var (user, hash) = (LikeEndpoints.UserId(ctx), Hash(body.Endpoint ?? ""));
            await db.PushSubscriptions.Where(p => p.UserId == user && p.EndpointHash == hash).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });
        app.MapGet("/api/push/choices", async (HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            var kept = await db.Users.Where(u => u.Id == user).Select(u => new { u.MutedPushes, u.QuietStart, u.QuietEnd }).SingleOrDefaultAsync(ct);
            return new PushChoices(Kinds(ctx), PushKinds.Muted(kept?.MutedPushes ?? ""), kept?.QuietStart, kept?.QuietEnd, TimeOnly.FromDateTime(clock.GetLocalNow().DateTime));
        });
        app.MapPut("/api/push/choices", async (PushChoicesBody body, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var muted = body.Muted ?? [];
            if (muted.Except([.. PushKinds.ForUsers, .. PushKinds.ForAdmins]).Any()) return Results.ValidationProblem(new Dictionary<string, string[]> { ["muted"] = ["Unknown kind of message."] });
            if (body.QuietStart.HasValue != body.QuietEnd.HasValue) return Results.ValidationProblem(new Dictionary<string, string[]> { ["quiet_end"] = ["Set both the start and the end, or neither."] });
            if (body.QuietStart is { } start && start == body.QuietEnd) return Results.ValidationProblem(new Dictionary<string, string[]> { ["quiet_end"] = ["The end must differ from the start."] });
            var (user, text) = (LikeEndpoints.UserId(ctx), string.Join(',', muted.Distinct()));
            await db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(u => u.SetProperty(x => x.MutedPushes, text).SetProperty(x => x.QuietStart, body.QuietStart).SetProperty(x => x.QuietEnd, body.QuietEnd), ct);
            return Results.NoContent();
        });
        // A try on this browser only, with its result at once.
        app.MapPost("/api/push/test", async (PushBody body, HttpContext ctx, HuntarrDb db, WebPush push, CancellationToken ct) =>
        {
            var (user, hash) = (LikeEndpoints.UserId(ctx), Hash(body.Endpoint ?? ""));
            if (await db.PushSubscriptions.AsNoTracking().SingleOrDefaultAsync(p => p.UserId == user && p.EndpointHash == hash, ct) is not { } to)
                return Results.Json(new { error = "This device isn't on the list. Turn messages off and on again." }, statusCode: StatusCodes.Status404NotFound);
            return await push.Post(to, Payload("It works", "RnHuntarr's messages arrive on this device.", "/media/requests", await db.InboxMessages.CountAsync(m => m.UserId == user && !m.Read, ct)), ct) is { } error
                ? Results.Json(new { error = $"The message couldn't be sent: {error}" }, statusCode: StatusCodes.Status502BadGateway) : Results.NoContent();
        });
    }

    private static List<string> Kinds(HttpContext ctx) => [.. PushKinds.ForUsers, .. Auth.IsAdmin(ctx) ? PushKinds.ForAdmins : []];
    private static bool Bytes(string? text, int length)
    {
        try { return text is { Length: <= 200 } && WebEncoders.Base64UrlDecode(text) is var b && b.Length == length && (length != 65 || b[0] == 4); }
        catch (FormatException) { return false; }
    }
    private static string Hash(string endpoint) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint)));
    /// <param name="request">REQ-27: what an admin can answer from the message.</param>
    /// <param name="time">USERS-41: the account an admin can give screen time from the message.</param>
    /// <param name="unread">NOTIFY-24: the number on the app's icon.</param>
    private static byte[] Payload(string title, string body, string url, int unread, long? request = null, int? time = null) => JsonSerializer.SerializeToUtf8Bytes(new { title, body, url, request, time, unread });

    /// <summary>Puts it on the account's list of messages (NOTIFY-23), and sends it to every browser of an account that wants this kind of message, in the background; it never throws. In its quiet hours the message waits (NOTIFY-22).</summary>
    /// <param name="kind">One of <see cref="PushKinds"/>.</param>
    public void Send(string kind, int user, string title, string body, string url) => Send(kind, db => db.Users.Where(u => u.Id == user), title, body, url);
    /// <summary>REQ-13: to every admin's browsers, but not to those of whoever it is from.</summary>
    public void SendAdmins(string kind, int from, string title, string body, string url, long? request = null, int? time = null) => Send(kind, db => db.Users.Where(u => u.Id != from && u.Role == UserRole.Admin), title, body, url, request, time);

    private void Send(string kind, Func<HuntarrDb, IQueryable<User>> to, string title, string body, string url, long? request = null, int? time = null) => _ = Task.Run(async () =>
    {
        try { await Deliver(await Keep(kind, to, title, body, url, null), title, body, url, request, time); }
        catch (Exception e) { log.LogError(e, "Sending a message to an account failed"); }
    });

    /// <summary>MEDIA-67: from one account to others. It is on their lists when this returns; their devices follow.</summary>
    /// <param name="subject">MEDIA-89: what is recommended, when they can answer it.</param>
    /// <param name="hold">False: in their quiet hours it doesn't go to their devices, later neither.</param>
    public async Task Tell(string kind, List<int> users, string title, string body, string url, int from, bool hold = true, string subject = "")
    {
        var all = await Keep(kind, db => db.Users.Where(u => users.Contains(u.Id)), title, body, url, from, hold, subject);
        _ = Task.Run(async () =>
        {
            try { await Deliver(all, title, body, url); }
            catch (Exception e) { log.LogError(e, "Sending a message to an account's browsers failed"); }
        });
    }

    /// <summary>NOTIFY-23: on the lists of these accounts, also of who doesn't want this kind on a device. Returns the browsers it goes to now.</summary>
    private async Task<List<PushSubscription>> Keep(string kind, Func<HuntarrDb, IQueryable<User>> to, string title, string body, string url, int? from, bool hold = true, string subject = "")
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var (now, at) = (clock.GetLocalNow().DateTime, clock.GetUtcNow().UtcDateTime);
        var told = await to(db).AsNoTracking().Select(u => new { u.Id, u.MutedPushes, u.QuietStart, u.QuietEnd }).ToListAsync();
        db.InboxMessages.AddRange(told.Select(u => new InboxMessage { UserId = u.Id, Kind = kind, Title = title, Body = body, Url = url, FromUser = from, Subject = subject, CreatedAt = at }));
        var quiet = told.Where(u => !PushKinds.Muted(u.MutedPushes).Contains(kind)).ToDictionary(u => u.Id, u => NotificationTarget.QuietLeft(u.QuietStart, u.QuietEnd, now) is not null);
        var ids = quiet.Keys.ToList();
        var all = await db.PushSubscriptions.AsNoTracking().Where(p => ids.Contains(p.UserId)).ToListAsync();
        if (hold) db.HeldPushes.AddRange(all.Select(p => p.UserId).Distinct().Where(u => quiet[u]).Select(u => new HeldPush { UserId = u, Title = title, Body = body, Url = url, CreatedAt = at }));
        await db.SaveChangesAsync();
        all.RemoveAll(p => quiet[p.UserId]);
        return all;
    }

    /// <summary>NOTIFY-22: more than this many together are one message.</summary>
    public const int HeldEach = 3;

    /// <summary>NOTIFY-22: sends what waited to whom it isn't quiet any more.</summary>
    public async Task SendHeld(CancellationToken ct)
    {
        await sendingHeld.WaitAsync(ct); // two at a time would both read the same ones, and send them twice
        try { await SendHeldNow(ct); }
        finally { sendingHeld.Release(); }
    }

    private readonly SemaphoreSlim sendingHeld = new(1, 1);

    private async Task SendHeldNow(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var held = await db.HeldPushes.AsNoTracking().OrderBy(h => h.Id).ToListAsync(ct);
        if (held.Count == 0) return;
        var (now, ids) = (clock.GetLocalNow().DateTime, held.Select(h => h.UserId).Distinct().ToList());
        foreach (var user in await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, u.QuietStart, u.QuietEnd }).ToListAsync(ct))
        {
            if (NotificationTarget.QuietLeft(user.QuietStart, user.QuietEnd, now) is not null) continue;
            var mine = held.Where(h => h.UserId == user.Id).ToList();
            var last = mine[^1].Id;
            await db.HeldPushes.Where(h => h.UserId == user.Id && h.Id <= last).ExecuteDeleteAsync(ct); // first: once at most
            var to = await db.PushSubscriptions.AsNoTracking().Where(p => p.UserId == user.Id).ToListAsync(ct);
            _ = Task.Run(async () =>
            {
                try
                {
                    if (mine.Count > HeldEach) await Deliver(to, $"{mine.Count} messages while it was quiet", string.Join('\n', mine.Select(m => m.Title)), "/media");
                    else foreach (var m in mine) await Deliver(to, m.Title, m.Body, m.Url);
                }
                catch (Exception e) { log.LogError(e, "Sending a message to an account's browsers failed"); }
            }, CancellationToken.None);
        }
    }

    private async Task Deliver(List<PushSubscription> all, string title, string body, string url, long? request = null, int? time = null)
    {
        if (all.Count == 0) return;
        var users = all.Select(p => p.UserId).Distinct().ToList();
        Dictionary<int, int> unread;
        using (var scope = scopes.CreateScope())
            unread = await scope.ServiceProvider.GetRequiredService<HuntarrDb>().InboxMessages.Where(m => users.Contains(m.UserId) && !m.Read).GroupBy(m => m.UserId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count);
        await Task.WhenAll(all.Select(async one =>
        {
            var payload = Payload(title, body.Length > 300 ? body[..300] : body, url, unread.GetValueOrDefault(one.UserId), request, time);
            for (var attempt = 0; await Post(one, payload, CancellationToken.None) is { } error; attempt++)
            {
                if (attempt == RetryDelays.Length || error == Gone)
                {
                    if (error != Gone) log.LogWarning("Couldn't send a message to one of an account's browsers: {Error}", error);
                    return;
                }
                await Task.Delay(RetryDelays[attempt], clock);
            }
        }));
    }

    private const string Gone = "this device no longer takes them. Turn messages off and on again.";

    /// <summary>One attempt; null when the service took it. A browser that is gone is forgotten.</summary>
    private async Task<string?> Post(PushSubscription to, byte[] payload, CancellationToken ct)
    {
        try
        {
            using var key = await Key(ct);
            var content = new ByteArrayContent(Encrypt(payload, WebEncoders.Base64UrlDecode(to.P256dh), WebEncoders.Base64UrlDecode(to.Auth)));
            content.Headers.ContentType = new("application/octet-stream");
            content.Headers.ContentEncoding.Add("aes128gcm");
            using var request = new HttpRequestMessage(HttpMethod.Post, to.Endpoint) { Content = content };
            request.Headers.Add("TTL", "86400");
            request.Headers.Authorization = new AuthenticationHeaderValue("vapid", Signed(key, new Uri(to.Endpoint).GetLeftPart(UriPartial.Authority), clock.GetUtcNow()));
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Timeout);
            using var answer = await http.CreateClient(ArrClientFactory.Verified).SendAsync(request, limit.Token); // follows no redirect
            if (answer.IsSuccessStatusCode) return null;
            if (answer.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.Gone)) return $"the browser's service answered {(int)answer.StatusCode}.";
            using var scope = scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<HuntarrDb>().PushSubscriptions.Where(p => p.Id == to.Id).ExecuteDeleteAsync(CancellationToken.None);
            return Gone;
        }
        catch (Exception e) when (e is HttpRequestException or CryptographicException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return e is CryptographicException ? "the browser's key can't be used." : "the browser's service couldn't be reached.";
        }
    }

    /// <summary>The key browsers know RnHuntarr by. A new one would end every subscription, so it is kept with the settings.</summary>
    private async Task<ECDsa> Key(CancellationToken ct)
    {
        await _making.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            var kept = await db.GeneralSettings.Select(s => s.PushKey).SingleAsync(ct);
            if (kept.Length > 0)
            {
                var key = ECDsa.Create();
                key.ImportPkcs8PrivateKey(Convert.FromBase64String(kept), out _);
                return key;
            }
            var made = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var text = Convert.ToBase64String(made.ExportPkcs8PrivateKey());
            await db.GeneralSettings.ExecuteUpdateAsync(s => s.SetProperty(g => g.PushKey, text), ct);
            return made;
        }
        finally { _making.Release(); }
    }

    private static byte[] Public(ECParameters p) => [4, .. p.Q.X!, .. p.Q.Y!];

    /// <summary>RFC 8292: who sends, for this service only and half a day.</summary>
    private static string Signed(ECDsa key, string audience, DateTimeOffset now)
    {
        static string Part(object o) => WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(o));
        var token = $"{Part(new { typ = "JWT", alg = "ES256" })}.{Part(new { aud = audience, exp = now.AddHours(12).ToUnixTimeSeconds(), sub = Subject })}";
        return $"t={token}.{WebEncoders.Base64UrlEncode(key.SignData(Encoding.ASCII.GetBytes(token), HashAlgorithmName.SHA256))}, k={WebEncoders.Base64UrlEncode(Public(key.ExportParameters(false)))}";
    }

    /// <summary>RFC 8291: only the browser with these keys can read it, not its maker's service. <paramref name="own"/> and <paramref name="salt"/> are new for each message, but in a test.</summary>
    public static byte[] Encrypt(byte[] text, byte[] browser, byte[] secret, ECDiffieHellman? own = null, byte[]? salt = null)
    {
        using var made = own is null ? ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256) : null;
        own ??= made!;
        salt ??= RandomNumberGenerator.GetBytes(16);
        using var other = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new() { X = browser[1..33], Y = browser[33..65] } });
        var mine = Public(own.ExportParameters(false));
        var shared = HKDF.DeriveKey(HashAlgorithmName.SHA256, own.DeriveRawSecretAgreement(other.PublicKey), 32, secret, [.. "WebPush: info\0"u8, .. browser, .. mine]);
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 16, salt, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 12, salt, "Content-Encoding: nonce\0"u8.ToArray());
        byte[] plain = [.. text, 2]; // 2: the last record
        var (cipher, tag, size) = (new byte[plain.Length], new byte[16], new byte[4]);
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, plain, cipher, tag);
        BinaryPrimitives.WriteUInt32BigEndian(size, 4096);
        return [.. salt, .. size, (byte)mine.Length, .. mine, .. cipher, .. tag];
    }
}
