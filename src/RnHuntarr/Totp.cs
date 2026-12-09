using System.Security.Cryptography;
using System.Text;

namespace RnHuntarr;

/// <summary>RFC 6238 TOTP (HMAC-SHA1, 30 s, 6 digits), the settings every authenticator app supports (AUTH-04).</summary>
public static class Totp
{
    public const int StepSeconds = 30;
    public const int Window = 1; // accept the previous and next step too, for clock drift
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string NewSecret() => Base32(RandomNumberGenerator.GetBytes(20));

    public static long StepAt(DateTimeOffset time) => time.ToUnixTimeSeconds() / StepSeconds;

    public static string Code(string secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(counter, step);
        var hash = HMACSHA1.HashData(FromBase32(secret), counter);
        var offset = hash[^1] & 0x0F;
        var value = (hash[offset] & 0x7F) << 24 | hash[offset + 1] << 16 | hash[offset + 2] << 8 | hash[offset + 3];
        return (value % 1_000_000).ToString("D6");
    }

    /// <summary>The step a code matches within the window, after <paramref name="lastUsed"/> (no replays); null if none.</summary>
    public static long? Verify(string secret, string? code, DateTimeOffset now, long lastUsed)
    {
        code = code?.Replace(" ", "");
        if (code is not { Length: 6 } || !code.All(char.IsAsciiDigit)) return null;
        var current = StepAt(now);
        for (var step = current - Window; step <= current + Window; step++)
            if (step > lastUsed && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Code(secret, step)), Encoding.ASCII.GetBytes(code)))
                return step;
        return null;
    }

    /// <summary>The otpauth:// URI authenticator apps read from the QR code.</summary>
    public static string Uri(string secret, string account) =>
        $"otpauth://totp/{System.Uri.EscapeDataString("rn-huntarr:" + account)}?secret={secret}&issuer=rn-huntarr&algorithm=SHA1&digits=6&period={StepSeconds}";

    public static string Base32(byte[] data)
    {
        var sb = new StringBuilder();
        for (int i = 0, bits = 0, buffer = 0; i < data.Length; i++)
        {
            buffer = buffer << 8 | data[i];
            for (bits += 8; bits >= 5; bits -= 5) sb.Append(Base32Alphabet[buffer >> (bits - 5) & 31]);
            if (i == data.Length - 1 && bits > 0) sb.Append(Base32Alphabet[buffer << (5 - bits) & 31]);
        }
        return sb.ToString();
    }

    public static byte[] FromBase32(string text)
    {
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in text.TrimEnd('=').ToUpperInvariant())
        {
            var v = Base32Alphabet.IndexOf(c);
            if (v < 0) throw new FormatException("Not base32.");
            buffer = buffer << 5 | v;
            if ((bits += 5) >= 8) bytes.Add((byte)(buffer >> (bits -= 8)));
        }
        return [.. bytes];
    }
}
