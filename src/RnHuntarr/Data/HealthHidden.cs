namespace RnHuntarr.Data;

/// <summary>HEALTH-07: an issue the user hid, per instance; <see cref="Key"/> is <see cref="Health.HealthMonitor.Key"/>.</summary>
public sealed class HealthHidden
{
    public Guid InstanceId { get; set; }
    public string Key { get; set; } = "";
    public DateTime HiddenAt { get; set; }
}
