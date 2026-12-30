namespace RnHuntarr.Data;

// All timestamps are UTC DateTime (HuntarrDb marks them UTC on read): MariaDB has no column that keeps
// an offset, and its provider stores a DateTimeOffset to the whole second.

/// <summary>STATE-01: one row per item or group searched on an instance.</summary>
public sealed class SearchedEntity
{
    public Guid InstanceId { get; set; }
    /// <summary>episode, season, series, movie, album, artist, book, author.</summary>
    public string EntityType { get; set; } = "";
    /// <summary>The id part, e.g. "123" or "12_3" for a season.</summary>
    public string EntityKey { get; set; } = "";
    public DateTime LastSearchedAt { get; set; }
    /// <summary>Since the item was last imported or its download failed (STATE-09).</summary>
    public int SearchCount { get; set; }
    /// <summary>STATE-10: searches in a row, since the last import, whose download failed.</summary>
    public int FailedCount { get; set; }
    /// <summary>The failure last counted: a search counts once, however many of its releases fail.</summary>
    public DateTime? FailedAt { get; set; }
}

/// <summary>STATE-11: an episode, movie or album the hunts leave alone; keyed as <see cref="SearchedEntity"/>, but kept until undone.</summary>
public sealed class HuntSkip
{
    public Guid InstanceId { get; set; }
    public string EntityType { get; set; } = "";
    public string EntityKey { get; set; } = "";
}

/// <summary>CAP-01: search commands and items sent per instance per clock hour.</summary>
public sealed class HourlyCap
{
    public Guid InstanceId { get; set; }
    public DateTime HourStart { get; set; }
    public int Commands { get; set; }
    public int Items { get; set; }
    /// <summary>CAP-06: the upgrade share of <see cref="Commands"/> and <see cref="Items"/>; the rest are missing.</summary>
    public int UpgradeCommands { get; set; }
    public int UpgradeItems { get; set; }
}

/// <summary>HIST-01: one row per item (or group) a command searched.</summary>
public sealed class HistoryEntry
{
    public long Id { get; set; }
    public DateTime Timestamp { get; set; }
    public string DisplayName { get; set; } = "";
    /// <summary>Full key, e.g. "episode:123".</summary>
    public string EntityKey { get; set; } = "";
    /// <summary>HIST-07: the item's page in the *arr UI, relative to the instance URL; null in older rows.</summary>
    public string? LinkPath { get; set; }
    /// <summary>LIB-23: the item's page in the library browser, after /{app}/{instance}; null where the key gives it, and in older rows.</summary>
    public string? LibraryPath { get; set; }
    public Guid InstanceId { get; set; }
    /// <summary>sonarr, radarr or lidarr (readarr or swaparr in older rows).</summary>
    public string App { get; set; } = "";
    /// <summary>missing or upgrade (swaparr_removed in older rows).</summary>
    public string Operation { get; set; } = "";
    public int ItemsInCommand { get; set; }
    /// <summary>HIST-10: false in rows from before results were kept, whose result is unknown.</summary>
    public bool ResultTracked { get; set; }
    /// <summary>HIST-10: when the *arr grabbed a release after this search, and when it then imported the item.</summary>
    public DateTime? GrabbedAt { get; set; }
    /// <summary>HIST-11: when that download failed; null again once another release is grabbed for it.</summary>
    public DateTime? FailedAt { get; set; }
    public DateTime? ImportedAt { get; set; }
}

/// <summary>STAT-01: lifetime item counters per instance.</summary>
public sealed class InstanceStats
{
    public Guid InstanceId { get; set; }
    public long Hunted { get; set; }
    public long Upgraded { get; set; }
}
