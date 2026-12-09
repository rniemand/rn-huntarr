namespace RnHuntarr.Data;

// All timestamps are UTC DateTime (HuntarrDb marks them UTC on read): SQLite compares them as text, which EF
// can translate, unlike DateTimeOffset.

/// <summary>STATE-01: one row per item or group searched on an instance.</summary>
public sealed class SearchedEntity
{
    public Guid InstanceId { get; set; }
    /// <summary>episode, season, series, movie, album, artist, book, author.</summary>
    public string EntityType { get; set; } = "";
    /// <summary>The id part, e.g. "123" or "12_3" for a season.</summary>
    public string EntityKey { get; set; } = "";
    public DateTime LastSearchedAt { get; set; }
    public int SearchCount { get; set; }
}

/// <summary>CAP-01: search commands and items sent per instance per clock hour.</summary>
public sealed class HourlyCap
{
    public Guid InstanceId { get; set; }
    public DateTime HourStart { get; set; }
    public int Commands { get; set; }
    public int Items { get; set; }
}

/// <summary>HIST-01: one row per item (or group) a command searched.</summary>
public sealed class HistoryEntry
{
    public long Id { get; set; }
    public DateTime Timestamp { get; set; }
    public string DisplayName { get; set; } = "";
    /// <summary>Full key, e.g. "episode:123".</summary>
    public string EntityKey { get; set; } = "";
    public Guid InstanceId { get; set; }
    /// <summary>sonarr, radarr, lidarr or swaparr (readarr in older rows).</summary>
    public string App { get; set; } = "";
    /// <summary>missing, upgrade or swaparr_removed.</summary>
    public string Operation { get; set; } = "";
    public int ItemsInCommand { get; set; }
}

/// <summary>STAT-01: lifetime item counters per instance.</summary>
public sealed class InstanceStats
{
    public Guid InstanceId { get; set; }
    public long Hunted { get; set; }
    public long Upgraded { get; set; }
    /// <summary>SWAP-09: queue items Swaparr removed (not in dry run).</summary>
    public long SwaparrRemoved { get; set; }
}

/// <summary>SWAP-03: a queue item Swaparr is watching on one instance (DEF-08: per instance, not per app).</summary>
public sealed class SwaparrStrike
{
    public Guid InstanceId { get; set; }
    public long QueueId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>The queue status seen on the last run (SWAP-08 table).</summary>
    public string Status { get; set; } = "";
    public int Strikes { get; set; }
    /// <summary>SWAP-05 step 4: when the item was first seen queued (the 1-hour grace timer).</summary>
    public DateTime? QueuedSince { get; set; }
    public DateTime? FirstStrikeAt { get; set; }
    public DateTime? LastStrikeAt { get; set; }
}

/// <summary>SWAP-03: something Swaparr removed, keyed by a hash of name and size so a re-added copy is spotted.</summary>
public sealed class SwaparrRemoved
{
    public Guid InstanceId { get; set; }
    public string Hash { get; set; } = "";
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public DateTime RemovedAt { get; set; }
    public string Reason { get; set; } = "";
}
