namespace RnHuntarr.Data;

/// <summary>RATE-01: a user's 1–5 rating of a Lidarr track, keyed per user so each account has its own (one account today: AUTH-02).</summary>
public sealed class TrackRating
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public Guid InstanceId { get; set; }
    public int TrackId { get; set; }
    public int Rating { get; set; }
    public DateTime RatedAt { get; set; }
}
