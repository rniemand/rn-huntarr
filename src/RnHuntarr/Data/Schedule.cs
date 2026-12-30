namespace RnHuntarr.Data;

/// <summary>SCHED-01: one scheduled action. Times are in the container's time zone (SCHED-09).</summary>
public sealed class Schedule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int Hour { get; set; }
    public int Minute { get; set; }
    /// <summary>Lower-case weekday names; empty = every day.</summary>
    public List<string> Days { get; set; } = [];
    /// <summary>pause, resume, restore-cap, backup, api-N or sab-limit-N.</summary>
    public string Action { get; set; } = "";
    /// <summary>global, app:&lt;type&gt; or instance:&lt;id&gt;.</summary>
    public string Target { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>SCHED-04: the local date of the last firing, so a restart inside the window doesn't fire it twice.</summary>
    public DateOnly? LastFiredOn { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>SCHED-06: one entry of the execution log (the last 50 are kept).</summary>
public sealed class ScheduleRun
{
    public long Id { get; set; }
    public DateTime Timestamp { get; set; }
    public Guid? ScheduleId { get; set; }
    public string Action { get; set; } = "";
    public string Target { get; set; } = "";
    /// <summary>success, error, skipped or info.</summary>
    public string Status { get; set; } = "";
    public string Message { get; set; } = "";
}
