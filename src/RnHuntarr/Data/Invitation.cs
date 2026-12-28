namespace RnHuntarr.Data;

/// <summary>USERS-39: a link with which one person makes their own account, once. The row goes when it is used.</summary>
public sealed class Invitation
{
    public int Id { get; set; }
    /// <summary>The admin who made it: it goes with their account (USERS-15).</summary>
    public int UserId { get; set; }
    /// <summary>AUTH-13: this one lets that account choose a new password, and makes none; null: an invitation.</summary>
    public int? ResetFor { get; set; }
    /// <summary>SHA-256 of the token, in hex. The token itself is only in the link.</summary>
    public string TokenHash { get; set; } = "";
    /// <summary>Who it is for, and the name proposed to them; empty: not said.</summary>
    public string Name { get; set; } = "";
    /// <summary>USERS-36: what the account gets; null: no limit.</summary>
    public int? MaxAge { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
}
