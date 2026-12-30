namespace RnHuntarr.Data;

/// <summary>AUTH-17: a key with which a script calls the API.</summary>
public sealed class ApiKey
{
    public int Id { get; set; }
    /// <summary>The admin who made it: it works while they are one, and goes with their account (USERS-15). Null: made where nobody signs in.</summary>
    public int? UserId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>SHA-256 of the key, in hex. The key itself is shown once.</summary>
    public string KeyHash { get; set; } = "";
    /// <summary>It may also start, pause and resume hunting; else it only reads.</summary>
    public bool CanControl { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
}
