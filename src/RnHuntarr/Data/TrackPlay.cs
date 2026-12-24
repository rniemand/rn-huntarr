namespace RnHuntarr.Data;

/// <summary>PLAY-29: how often a user has played a Lidarr track, one row per user and track.</summary>
public sealed class TrackPlay
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public Guid InstanceId { get; set; }
    public int TrackId { get; set; }
    public int Count { get; set; }
    public DateTime LastPlayedAt { get; set; }
}

/// <summary>PLAY-39: how often on a day, by this server's calendar, for Your listening. What was played before this was kept is on the day it was last played.</summary>
public sealed class ListenedDay
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public Guid InstanceId { get; set; }
    public int TrackId { get; set; }
    public DateOnly Day { get; set; }
    public int Count { get; set; }
}
