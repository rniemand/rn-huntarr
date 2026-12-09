namespace RnHuntarr.Data;

/// <summary>The single account (AUTH-02). Username stored in clear, password as bcrypt (SEC-02).</summary>
public sealed class User
{
    public const int SingleId = 1;

    public int Id { get; set; } = SingleId;
    public string Username { get; set; } = "";
    public string PasswordHash { get; set; } = "";

    /// <summary>Changes whenever existing sessions must end (reset, later password change); sessions carry a copy.</summary>
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");

    public DateTime CreatedAt { get; set; }

    /// <summary>AUTH-04: base32 TOTP secret, set once a code has been verified. Null = 2FA off.</summary>
    public string? TotpSecret { get; set; }

    /// <summary>A secret handed out by 2FA setup that hasn't been verified yet.</summary>
    public string? TotpPendingSecret { get; set; }

    /// <summary>The 30-second step of the last accepted code, so a code can't be used twice.</summary>
    public long TotpLastStep { get; set; }
}
