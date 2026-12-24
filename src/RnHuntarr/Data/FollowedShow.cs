namespace RnHuntarr.Data;

/// <summary>NOTIFY-17: a show a user gets a message about when a new episode is ready, one row per user and show.</summary>
public sealed class FollowedShow
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public Guid InstanceId { get; set; }
    public int SeriesId { get; set; }
    public DateTime CreatedAt { get; set; }
}
