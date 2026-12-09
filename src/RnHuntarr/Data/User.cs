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
}
