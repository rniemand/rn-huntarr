namespace RnHuntarr.Data;

/// <summary>USERS-37: from what age an admin says a movie or show is, whatever its rating.</summary>
public sealed class TitleAge
{
    public Guid InstanceId { get; set; }
    public int ItemId { get; set; } // Radarr's movie or Sonarr's series, as the instance's app says
    public int Age { get; set; }
}
