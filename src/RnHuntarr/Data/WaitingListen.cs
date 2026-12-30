namespace RnHuntarr.Data;

/// <summary>PLAY-54: a song an account played that its ListenBrainz doesn't have yet. As it was then: the song may be gone when it is sent.</summary>
public sealed class WaitingListen
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public int DurationMs { get; set; }
    /// <summary>When it began.</summary>
    public DateTime At { get; set; }
}
