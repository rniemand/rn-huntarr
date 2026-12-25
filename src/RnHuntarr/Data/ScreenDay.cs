namespace RnHuntarr.Data;

/// <summary>USERS-38: how long an account watched on a day. Apart from <see cref="WatchedTime"/>, which goes with the history an account may clear.</summary>
public sealed class ScreenDay
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public DateOnly Day { get; set; } // the server's
    public double Seconds { get; set; }
}
