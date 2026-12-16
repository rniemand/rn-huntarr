namespace RnHuntarr.Data;

/// <summary>LIB-34: a Radarr movie the user marked as a favourite, saved in RnHuntarr (not Radarr), so every browser sees it.</summary>
public sealed class FavoriteMovie
{
    public long Id { get; set; }
    public Guid InstanceId { get; set; }
    public int MovieId { get; set; }
    public DateTime CreatedAt { get; set; }
}
