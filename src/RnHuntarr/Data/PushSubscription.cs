namespace RnHuntarr.Data;

/// <summary>REQ-11: a browser that shows a user RnHuntarr's messages, also while it is closed.</summary>
public sealed class PushSubscription
{
    public long Id { get; set; }
    public int UserId { get; set; }
    /// <summary>The address its maker takes messages at: whoever has it and the keys can send some, so it is never given out.</summary>
    public string Endpoint { get; set; } = "";
    public string EndpointHash { get; set; } = ""; // the address is too long for an index
    public string P256dh { get; set; } = "";
    public string Auth { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}
