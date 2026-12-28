namespace RnHuntarr.Data;

/// <summary>USERS-38: how long an account watched on a day. Apart from <see cref="WatchedTime"/>, which goes with the history an account may clear.</summary>
public sealed class ScreenDay
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public DateOnly Day { get; set; } // the server's
    public double Seconds { get; set; }
    /// <summary>USERS-40: what an admin gave on top, that day only; and until when, in UTC, it is no bedtime either.</summary>
    public int ExtraMinutes { get; set; }
    public DateTime? OpenUntil { get; set; }
    /// <summary>When it asked for more, in UTC; null: it didn't, or has its answer.</summary>
    public DateTime? AskedAt { get; set; }
}
