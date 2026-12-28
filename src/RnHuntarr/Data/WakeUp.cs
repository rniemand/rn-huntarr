namespace RnHuntarr.Data;

/// <summary>CAST-17: a playlist that starts by itself on a speaker or TV.</summary>
public sealed class WakeUp
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public long PlaylistId { get; set; } // a SavedQueue, the account's or shared with it; 0: its liked songs
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public TimeOnly At { get; set; } // in the server's time
    /// <summary>A bit for each day, Sunday the lowest (<see cref="DayOfWeek"/>); 0: the next time only.</summary>
    public int Days { get; set; }
    public int Volume { get; set; } // 1 to 100
    public bool Shuffle { get; set; }
    public bool Enabled { get; set; }
    /// <summary>The address RnHuntarr was open at, for the device to fetch the songs (CAST-05); 0.0.0.0 stands for the server's own on that network.</summary>
    public string Address { get; set; } = "";
    /// <summary>The last day it is done with: it rang, or its time had passed when it was set.</summary>
    public DateOnly? Done { get; set; }
}
