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
        // A try on this browser only, with its result at once.
        app.MapPost("/api/push/test", async (PushBody body, HttpContext ctx, HuntarrDb db, WebPush push, CancellationToken ct) =>
        {
            var (user, hash) = (LikeEndpoints.UserId(ctx), Hash(body.Endpoint ?? ""));
            if (await db.PushSubscriptions.AsNoTracking().SingleOrDefaultAsync(p => p.UserId == user && p.EndpointHash == hash, ct) is not { } to)
                return Results.Json(new { error = "This device isn't on the list. Turn messages off and on again." }, statusCode: StatusCodes.Status404NotFound);
            return await push.Post(to, Payload("It works", "RnHuntarr's messages arrive on this device.", "/media/requests"), ct) is { } error
                ? Results.Json(new { error = $"The message couldn't be sent: {error}" }, statusCode: StatusCodes.Status502BadGateway) : Results.NoContent();
        });
    }

    private static bool Bytes(string? text, int length)
    {
        try { return text is { Length: <= 200 } && WebEncoders.Base64UrlDecode(text) is var b && b.Length == length && (length != 65 || b[0] == 4); }
        catch (FormatException) { return false; }
    }
    private static string Hash(string endpoint) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint)));
    private static byte[] Payload(string title, string body, string url) => JsonSerializer.SerializeToUtf8Bytes(new { title, body, url });

    /// <summary>Sends to every browser of an account, in the background; it never throws.</summary>
    public void Send(int user, string title, string body, string url) => Send(db => db.PushSubscriptions.Where(p => p.UserId == user), title, body, url);
    /// <summary>REQ-13: to every admin's browsers, but not to those of whoever it is from.</summary>
    public void SendAdmins(int from, string title, string body, string url) =>
        Send(db => db.PushSubscriptions.Where(p => p.UserId != from && db.Users.Any(u => u.Id == p.UserId && u.Role == UserRole.Admin)), title, body, url);

    private void Send(Func<HuntarrDb, IQueryable<PushSubscription>> to, string title, string body, string url) => _ = Task.Run(async () =>
    {
        try
        {
            List<PushSubscription> all;
            using (var scope = scopes.CreateScope())
                all = await to(scope.ServiceProvider.GetRequiredService<HuntarrDb>()).AsNoTracking().ToListAsync();
            var payload = Payload(title, body.Length > 300 ? body[..300] : body, url);
            await Task.WhenAll(all.Select(async one =>
            {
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
        catch (Exception e) { log.LogError(e, "Sending a message to an account's browsers failed"); }
    });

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
