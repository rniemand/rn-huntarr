namespace RnHuntarr.Data;

/// <summary>QUEUE-01: a named play queue the user saved. Its songs are kept as JSON (Arr.TrackRef: Lidarr ids and a snapshot of the
/// names), in order; they're only ever read and written as a whole.</summary>
public sealed class SavedQueue
{
    public long Id { get; set; }
    public int UserId { get; set; } // USERS-16: whose it is
    public string Name { get; set; } = "";
    public string TracksJson { get; set; } = "[]";
    public int TrackCount { get; set; }
    /// <summary>QUEUE-24: Arr.AutoRules, of a playlist that fills itself: it keeps no songs. Null: an ordinary one.</summary>
    public string? RulesJson { get; set; }
    /// <summary>QUEUE-25: everyone with an account sees it, plays it and changes its songs.</summary>
    public bool Shared { get; set; }
    /// <summary>MEDIA-91: the accounts it is shared with (<see cref="SharedWith"/>); empty: all.</summary>
    public string SharedWith { get; set; } = "";
    /// <summary>QUEUE-28: the album whose picture it has, as "{instance}/{album}"; empty: made from its songs.</summary>
    public string Cover { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
