namespace RnHuntarr.Data;

/// <summary>WATCH-61: how many seconds later (below 0: earlier) than its file says a subtitle shows, for everyone.</summary>
public sealed class SubtitleTiming
{
    /// <summary>Which one: <see cref="Watch.WatchSubtitle.Mark"/>.</summary>
    public required string Mark { get; set; }
    public double Late { get; set; }
}
