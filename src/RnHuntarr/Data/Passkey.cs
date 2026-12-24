namespace RnHuntarr.Data;

/// <summary>AUTH-09: a key pair on a user's phone, computer or password manager that signs them in; here is its public half.</summary>
public sealed class Passkey
{
    public long Id { get; set; }
    public int UserId { get; set; }
    /// <summary>What the browser calls it, base64url: up to 1023 bytes, so it is found by <see cref="CredentialHash"/>.</summary>
    public string CredentialId { get; set; } = "";
    public string CredentialHash { get; set; } = "";
    /// <summary>The address it is for: a browser gives it to no other.</summary>
    public string Host { get; set; } = "";
    /// <summary>SubjectPublicKeyInfo, base64.</summary>
    public string PublicKey { get; set; } = "";
    /// <summary>How often it signed, by its own count; 0 for those that don't count.</summary>
    public long Counter { get; set; }
    public string Name { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
}
