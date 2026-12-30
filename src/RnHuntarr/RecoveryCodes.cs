using System.Security.Cryptography;
using System.Text;

namespace RnHuntarr;

/// <summary>AUTH-16: codes that work once each in place of the authenticator app's, for a lost phone. Only their hashes are kept, one a line;
/// a plain SHA-256 will do, as each code is 50 random bits.</summary>
public static class RecoveryCodes
{
    public const int Count = 10;

    public static (List<string> Codes, string Kept) New()
    {
        var codes = Enumerable.Range(0, Count).Select(_ => RandomNumberGenerator.GetString("ABCDEFGHIJKLMNOPQRSTUVWXYZ234567", 10).Insert(5, "-")).ToList();
        return (codes, string.Join('\n', codes.Select(Hash)));
    }

    /// <summary>What is left once <paramref name="code"/> is used, or null when it isn't one of them.</summary>
    public static string? Use(string? kept, string? code)
    {
        var (hashes, hash) = (Lines(kept), Hash(code ?? ""));
        return hashes.Contains(hash) ? string.Join('\n', hashes.Where(h => h != hash)) : null;
    }

    public static int Left(string? kept) => Lines(kept).Length;

    private static string[] Lines(string? kept) => (kept ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>However it is typed: small letters, without the dash, with spaces.</summary>
    private static string Hash(string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(code.Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant())));
}
