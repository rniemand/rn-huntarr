namespace RnHuntarr.Data;

/// <summary>AUTH-08: a browser an account signed in with. Deleting the row signs it out.</summary>
public sealed class UserSession
{
    public Guid Id { get; set; }
    public int UserId { get; set; }
    /// <summary>The account's security stamp then: with another one now, this session has ended.</summary>
    public string Stamp { get; set; } = "";
    /// <summary>"Chrome on Windows"</summary>
    public string Device { get; set; } = "";
    public string? Address { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime LastSeenAt { get; set; }
}
