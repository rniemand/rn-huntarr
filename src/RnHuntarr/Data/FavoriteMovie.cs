namespace RnHuntarr.Data;

/// <summary>LIB-34: a Radarr movie the user marked as a favourite, saved in RnHuntarr (not Radarr), so every browser sees it.
/// LIB-103: also a Sonarr show or Lidarr artist: an instance is of one app, which says what <see cref="MovieId"/> is the id of.</summary>
public sealed class FavoriteMovie
{
    public long Id { get; set; }
    public Guid InstanceId { get; set; }
    public int MovieId { get; set; }
    public DateTime CreatedAt { get; set; }
}
