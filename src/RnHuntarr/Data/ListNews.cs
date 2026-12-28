namespace RnHuntarr.Data;

/// <summary>NOTIFY-26: something somebody put on another's shared list or playlist, until its owner is told.</summary>
public sealed class ListNews
{
    public long Id { get; set; }
    /// <summary>Who added it.</summary>
    public int UserId { get; set; }
    /// <summary>A <see cref="SavedQueue"/>'s id, else a <see cref="NamedList"/>'s.</summary>
    public bool Playlist { get; set; }
    public long ListId { get; set; }
    public Guid InstanceId { get; set; }
    public int ItemId { get; set; } // a movie, a show, or a song's track
    public string Title { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}
