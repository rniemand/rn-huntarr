namespace RnHuntarr.Data;

/// <summary>UI-24: one of a user's UI preferences (a page size, the player's queue…), the same in every browser they sign in on.
/// Key and value are the browser's own localStorage key and text.</summary>
public sealed class UserPref
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public DateTime UpdatedAt { get; set; }
}
