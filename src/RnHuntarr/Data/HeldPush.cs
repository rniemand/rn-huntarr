namespace RnHuntarr.Data;

/// <summary>NOTIFY-22: a message to an account's browsers that waits until its quiet hours are over.</summary>
public sealed class HeldPush
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}
