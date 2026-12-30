using System.ComponentModel.DataAnnotations.Schema;

namespace RnHuntarr.Data;

/// <summary>Held (VENC-07): kept in the queue but skipped until resumed.</summary>
public enum EncodeStatus { Queued, Running, Done, Skipped, Failed, Cancelled, Restored, Held }

/// <summary>
/// ENC-02: one Lidarr track file to re-encode, and what became of it. A done job with a backup can be restored (ENC-05).
/// VENC-02: or one Sonarr episode file or Radarr movie file to encode to the video folder; for those ArtistId is the show or
/// movie, AlbumId the season (0 for a movie), TrackFileId the episode or movie file, Format the container and Quality the preset.
/// SUBS-08: or, with Format one of <see cref="Removals"/>, such a file whose subtitles or audio tracks in other languages than those in Quality ("en,fr") are to go;
/// BackupPath is then the file as it was, hidden beside it (SUBS-20). VENC-24: or, as <see cref="Container"/>, one to put into the container in Quality ("mkv"), at OutputPath.
/// </summary>
public sealed class EncodeJob
{
    public const string Subtitles = "subtitles", Audio = "audio", Container = "container";
    /// <summary>The kinds of job that change a library file in its place.</summary>
    public static readonly string[] Removals = [Subtitles, Audio, Container];

    public long Id { get; set; }
    public Guid InstanceId { get; set; }
    public ArrApp App { get; set; } = ArrApp.Lidarr;
    public int ArtistId { get; set; }
    public int AlbumId { get; set; }
    public int TrackFileId { get; set; }
    /// <summary>VENC-08: the queue order, after the running file; null sorts by Id (new files go last).</summary>
    public long? Position { get; set; }
    /// <summary>The original file, as Lidarr (and RnHuntarr) see it.</summary>
    public string SourcePath { get; set; } = "";
    public string? OutputPath { get; set; }
    /// <summary>Where the original was moved to; null when backups were off.</summary>
    public string? BackupPath { get; set; }
    public string Format { get; set; } = "";
    public string Quality { get; set; } = "";
    /// <summary>VENC-09: extra HandBrake options for a video file, comma separated: all-audio, all-subtitles.
    /// ENC-25: or a music file's limits: rate=44100, 16bit, stereo; once it has run, only those that changed it.
    /// SUBS-08: or the command line that takes a file's tracks out, once it has started: only the file says which tracks.</summary>
    public string? Options { get; set; }
    public EncodeStatus Status { get; set; }
    /// <summary>Why it was skipped or failed.</summary>
    public string? Message { get; set; }
    public long? SizeBefore { get; set; }
    public long? SizeAfter { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    /// <summary>ENC-16: a job that went well and is cleared from History is hidden, not deleted, so the report keeps it.</summary>
    public DateTime? ClearedAt { get; set; }
    /// <summary>ENC-09: the command line, filled in for the queue API (not stored).</summary>
    [NotMapped] public string? Command { get; set; }
    /// <summary>VENC-10: how far it is, 0–1, while it encodes (audio and video encode side by side), for the queue API.</summary>
    [NotMapped] public double? Progress { get; set; }
    /// <summary>ENC-13: seconds left while it encodes, once it can be estimated.</summary>
    [NotMapped] public int? EtaSeconds { get; set; }
}
