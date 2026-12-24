using System.Buffers.Binary;
using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr;

public sealed record PasskeyDto(long Id, string Name, string Host, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt);
/// <summary>What the browser answers, in base64url as it names them. PublicKey: SubjectPublicKeyInfo, when adding; Signature: when signing in.</summary>
public sealed record PasskeyAnswer(string? Id, string? ClientData, string? AuthenticatorData, string? Signature = null, string? PublicKey = null, string? Name = null);
public sealed record PasskeyStart(string? Password);

/// <summary>AUTH-09: signing in with a passkey (WebAuthn): the browser asks for a finger, a face or the device's PIN and signs a challenge with a key only it has.
/// It stands in for the password and the two-factor code. No attestation: which make of device it is doesn't matter here.</summary>
public sealed class Passkeys(IDataProtectionProvider protection, TimeProvider clock)
{
    public static readonly TimeSpan ChallengeFor = TimeSpan.FromMinutes(5);
    public const int Most = 20;
    private const byte Present = 0x01, Verified = 0x04, HasKey = 0x40;

    private readonly IDataProtector _protector = protection.CreateProtector("RnHuntarr.Passkeys");
    private readonly ConcurrentDictionary<string, DateTimeOffset> _used = new(); // so an answer works once

    /// <param name="purpose">Whose passkey is added, or "login": a challenge for one is no good for the other.</param>
    public string Challenge(string purpose) =>
        Base64Url.EncodeToString(_protector.Protect(Encoding.UTF8.GetBytes($"{purpose}|{(clock.GetUtcNow() + ChallengeFor).UtcTicks}|{Guid.NewGuid():N}")));

    /// <summary>The host the browser was at when it is right, else null.</summary>
    private string? Check(PasskeyAnswer answer, string type, string purpose, out byte[] client, out byte[] data)
    {
        client = data = [];
        try
        {
            (client, data) = (Base64Url.DecodeFromChars(answer.ClientData), Base64Url.DecodeFromChars(answer.AuthenticatorData));
            var said = JsonDocument.Parse(client).RootElement;
            if (said.GetProperty("type").GetString() != type || !Uri.TryCreate(said.GetProperty("origin").GetString(), UriKind.Absolute, out var origin)) return null;
            var challenge = said.GetProperty("challenge").GetString()!;
            var parts = Encoding.UTF8.GetString(_protector.Unprotect(Base64Url.DecodeFromChars(challenge))).Split('|');
            var until = new DateTimeOffset(long.Parse(parts[1]), TimeSpan.Zero);
            if (parts[0] != purpose || until < clock.GetUtcNow()) return null;
            // Browsers only do this over https or on this very computer. The address is the browser's word, so it also holds behind a proxy.
            if (data.Length < 37 || !data.AsSpan(0, 32).SequenceEqual(SHA256.HashData(Encoding.UTF8.GetBytes(origin.IdnHost)))) return null;
            if ((data[32] & (Present | Verified)) != (Present | Verified)) return null;
            foreach (var old in _used.Where(u => u.Value < clock.GetUtcNow())) _used.TryRemove(old.Key, out _);
            return _used.TryAdd(parts[2], until) ? origin.IdnHost : null;
        }
        catch (Exception e) when (e is FormatException or JsonException or CryptographicException or KeyNotFoundException or InvalidOperationException or ArgumentException or IndexOutOfRangeException or OverflowException) { return null; }
    }

    private static long Counter(byte[] data) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(33));
    private static string Hash(byte[] id) => Convert.ToHexString(SHA256.HashData(id));

    /// <summary>The new passkey, or null when the answer isn't right.</summary>
    public Passkey? Added(PasskeyAnswer answer, int user)
    {
        if (Check(answer, "webauthn.create", $"add-{user}", out _, out var data) is not { } host) return null;
        try
        {
            var (id, key) = (Base64Url.DecodeFromChars(answer.Id), Base64Url.DecodeFromChars(answer.PublicKey));
            // the id is also in what the device made: 16 bytes of its make, the length, the id
            if ((data[32] & HasKey) == 0 || data.Length < 55 + id.Length || id.Length is 0 or > 1023
                || BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(53)) != id.Length || !data.AsSpan(55, id.Length).SequenceEqual(id)) return null;
            if (!Known(key)) return null;
            return new() { UserId = user, CredentialId = Base64Url.EncodeToString(id), CredentialHash = Hash(id), Host = host, PublicKey = Convert.ToBase64String(key), Counter = Counter(data) };
        }
        catch (Exception e) when (e is FormatException or CryptographicException or ArgumentException) { return null; }
    }

    private static bool Known(byte[] spki)
    {
        var key = PublicKey.CreateFromSubjectPublicKeyInfo(spki, out _);
        using var ec = key.GetECDsaPublicKey();
        using var rsa = key.GetRSAPublicKey();
        return ec is { KeySize: 256 } || rsa is { KeySize: >= 2048 };
    }

    /// <summary>The passkey that signed this answer, or null.</summary>
    public async Task<Passkey?> SignedBy(PasskeyAnswer answer, HuntarrDb db, CancellationToken ct)
    {
        if (Check(answer, "webauthn.get", "login", out var client, out var data) is not { } host) return null;
        try
        {
            var hash = Hash(Base64Url.DecodeFromChars(answer.Id));
            if (await db.Passkeys.SingleOrDefaultAsync(p => p.CredentialHash == hash, ct) is not { } passkey || passkey.Host != host) return null;
            byte[] signed = [.. data, .. SHA256.HashData(client)];
            var (key, signature) = (PublicKey.CreateFromSubjectPublicKeyInfo(Convert.FromBase64String(passkey.PublicKey), out _), Base64Url.DecodeFromChars(answer.Signature));
            using var ec = key.GetECDsaPublicKey();
            using var rsa = key.GetRSAPublicKey();
            if (!(ec?.VerifyData(signed, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)
                ?? rsa?.VerifyData(signed, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1) ?? false)) return null;
            // a device that counts and is at or behind what it said last was copied
            var counter = Counter(data);
            if ((counter > 0 || passkey.Counter > 0) && counter <= passkey.Counter) return null;
            (passkey.Counter, passkey.LastUsedAt) = (counter, clock.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync(ct);
            return passkey;
        }
        catch (Exception e) when (e is FormatException or CryptographicException or ArgumentException) { return null; }
    }

    public static void Map(WebApplication app)
    {
        var user = app.MapGroup("/api/user/passkeys").AddEndpointFilter(UserEndpoints.NeedsSession);
        user.MapGet("", async (HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var me = LikeEndpoints.UserId(ctx);
            return (await db.Passkeys.AsNoTracking().Where(p => p.UserId == me).OrderBy(p => p.Id).ToListAsync(ct)).Select(Out);
        });
        // Needs the password: a passkey signs in for good, so a browser left open can't be used to make one.
        user.MapPost("/challenge", async (PasskeyStart body, HttpContext ctx, HuntarrDb db, Passkeys passkeys, CancellationToken ct) =>
        {
            var me = LikeEndpoints.UserId(ctx);
            if (!Auth.Verify(body.Password ?? "", await db.Users.Where(u => u.Id == me).Select(u => u.PasswordHash).SingleAsync(ct)))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["password"] = ["Wrong password."] });
            var here = await db.Passkeys.Where(p => p.UserId == me).Select(p => p.CredentialId).ToListAsync(ct);
            if (here.Count >= Most) return Results.Conflict(new { error = $"You have {Most} passkeys, which is the most. Remove one first." });
            return Results.Ok(new { Challenge = passkeys.Challenge($"add-{me}"), UserHandle = Base64Url.EncodeToString(Encoding.UTF8.GetBytes($"rnh-{me}")), Known = here });
        }).RequireRateLimiting(Auth.LoginLimit);
        user.MapPost("", async (PasskeyAnswer body, HttpContext ctx, HuntarrDb db, Passkeys passkeys, TimeProvider clock, ILoggerFactory logs, CancellationToken ct) =>
        {
            var me = LikeEndpoints.UserId(ctx);
            var name = body.Name?.Trim() is { Length: > 0 } given ? given : Auth.Device(ctx.Request.Headers.UserAgent.ToString());
            if (name.Length > 60) return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Up to 60 characters."] });
            if (passkeys.Added(body, me) is not { } passkey) return Results.Json(new { error = "That passkey couldn't be checked. Try again." }, statusCode: StatusCodes.Status400BadRequest);
            if (await db.Passkeys.AnyAsync(p => p.CredentialHash == passkey.CredentialHash, ct)) return Results.Conflict(new { error = "This passkey is here already." });
            (passkey.Name, passkey.CreatedAt) = (name, clock.GetUtcNow().UtcDateTime);
            db.Passkeys.Add(passkey);
            await db.SaveChangesAsync(ct);
            logs.CreateLogger("RnHuntarr.Auth").LogInformation("{Username} added a passkey", Auth.Account(ctx)!.Username);
            return Results.Ok(Out(passkey));
        });
        user.MapDelete("/{passkeyId:long}", async (long passkeyId, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var me = LikeEndpoints.UserId(ctx);
            return await db.Passkeys.Where(p => p.Id == passkeyId && p.UserId == me).ExecuteDeleteAsync(ct) > 0 ? Results.NoContent() : Results.NotFound();
        });

        var auth = app.MapGroup("/api/auth/passkey").AllowAnonymous();
        auth.MapPost("/challenge", (Passkeys passkeys) => Results.Ok(new { Challenge = passkeys.Challenge("login") }));
        auth.MapPost("", async (PasskeyAnswer body, HttpContext ctx, HuntarrDb db, Passkeys passkeys, TimeProvider clock, ILoggerFactory logs, Notify.NotifyRules notify, CancellationToken ct) =>
        {
            if (await passkeys.SignedBy(body, db, ct) is not { } passkey || await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == passkey.UserId, ct) is not { } user)
            {
                logs.CreateLogger("RnHuntarr.Auth").LogWarning("Failed sign-in with a passkey from {Address}", ctx.Connection.RemoteIpAddress);
                notify.SignInFailed(ctx.Connection.RemoteIpAddress?.ToString() ?? "an unknown address");
                return Results.Json(new { error = "That passkey isn't known here. Sign in with your password." }, statusCode: StatusCodes.Status401Unauthorized);
            }
            await Auth.SignIn(ctx, user, clock);
            return Results.Ok(new { username = user.Username });
        }).RequireRateLimiting(Auth.LoginLimit);
    }

    private static PasskeyDto Out(Passkey p) => new(p.Id, p.Name, p.Host, Media.MediaPlan.Utc(p.CreatedAt), p.LastUsedAt is { } used ? Media.MediaPlan.Utc(used) : null);
}
