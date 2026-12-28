namespace RnHuntarr.Data;

/// <summary>NOTIFY-23: a message to an account, kept to read in the app, whether or not it also went to a device.</summary>
public sealed class InboxMessage
{
    public long Id { get; set; }
    public int UserId { get; set; }
    /// <summary>One of <see cref="Notify.PushKinds"/>.</summary>
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string Url { get; set; } = "";
    /// <summary>MEDIA-67: the account that recommends; null for RnHuntarr's own.</summary>
    public int? FromUser { get; set; }
    /// <summary>MEDIA-89: the name of what is recommended, which can be answered; empty: nothing to answer.</summary>
    public string Subject { get; set; } = "";
    public bool Answered { get; set; }
    public DateTime CreatedAt { get; set; }
    public bool Read { get; set; }
}
