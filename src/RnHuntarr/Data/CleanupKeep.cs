namespace RnHuntarr.Data;

/// <summary>CLEAN-05: a movie or show that Clean up doesn't suggest any more.</summary>
public sealed class CleanupKeep
{
    public long Id { get; set; }
    public Guid InstanceId { get; set; }
    public int ItemId { get; set; } // Radarr's movie or Sonarr's series, as the instance's app says
    public DateTime CreatedAt { get; set; }
    /// <summary>CLEAN-10: whose account did it. Not named UserId: it stays when that account is deleted (USERS-15).</summary>
    public int? KeptBy { get; set; }
}
