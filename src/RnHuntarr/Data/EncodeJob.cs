using System.ComponentModel.DataAnnotations.Schema;

namespace RnHuntarr.Data;

public enum EncodeStatus { Queued, Running, Done, Skipped, Failed, Cancelled, Restored }

/// <summary>ENC-02: one Lidarr track file to re-encode, and what became of it. A done job with a backup can be restored (ENC-05).</summary>
public sealed class EncodeJob
{
    public long Id { get; set; }
    public Guid InstanceId { get; set; }
    public int ArtistId { get; set; }
    public int AlbumId { get; set; }
    public int TrackFileId { get; set; }
    /// <summary>The original file, as Lidarr (and RnHuntarr) see it.</summary>
    public string SourcePath { get; set; } = "";
    public string? OutputPath { get; set; }
    /// <summary>Where the original was moved to; null when backups were off.</summary>
    public string? BackupPath { get; set; }
    public string Format { get; set; } = "";
    public string Quality { get; set; } = "";
    public EncodeStatus Status { get; set; }
    /// <summary>Why it was skipped or failed.</summary>
    public string? Message { get; set; }
    public long? SizeBefore { get; set; }
    public long? SizeAfter { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    /// <summary>ENC-09: the ffmpeg command line, filled in for the queue API (not stored).</summary>
    [NotMapped] public string? Command { get; set; }
}
