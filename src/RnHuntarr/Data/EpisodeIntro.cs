namespace RnHuntarr.Data;

/// <summary>WATCH-43: where an episode file's intro is, by its sound, and WATCH-60: its credits. To 0: none found, against Tried other files.</summary>
public sealed class EpisodeIntro
{
    public Guid InstanceId { get; set; }
    public int FileId { get; set; }
    /// <summary>The file it is true for.</summary>
    public long Size { get; set; }
    public long ModifiedMs { get; set; }
    public double From { get; set; } // seconds into the video
    public double To { get; set; }
    public int Tried { get; set; }
    public double CreditsFrom { get; set; }
    public double CreditsTo { get; set; }
    public int CreditsTried { get; set; }
}
