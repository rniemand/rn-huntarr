namespace RnHuntarr.Data;

/// <summary>DISK-03: how much was free on a root folder's disk on a day, by this server's calendar.</summary>
public sealed class DiskSample
{
    public long Id { get; set; }
    public Guid InstanceId { get; set; }
    public DateOnly Day { get; set; }
    public string Path { get; set; } = "";
    public long Free { get; set; }
}
