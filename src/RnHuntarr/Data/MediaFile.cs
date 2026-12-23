namespace RnHuntarr.Data;

/// <summary>SCAN-01: what ffprobe found in a Sonarr episode file or Radarr movie file. True of the file while its path, size and time are the same.
/// When what is read changes (<see cref="Transcode.TrackDetails"/>), a migration must empty the table, so every file is read again.</summary>
public sealed class MediaFile
{
    public Guid InstanceId { get; set; }
    /// <summary>Sonarr's episode file or Radarr's movie file.</summary>
    public int FileId { get; set; }
    /// <summary>The show or movie.</summary>
    public int MediaId { get; set; }
    /// <summary>0 for a movie.</summary>
    public int Season { get; set; }
    /// <summary>As RnHuntarr sees it (VENC-16).</summary>
    public string Path { get; set; } = "";
    public long Size { get; set; }
    /// <summary>When the file was last written, in Unix milliseconds: MariaDB keeps fewer digits of a time than a disk.</summary>
    public long ModifiedMs { get; set; }
    /// <summary>A <see cref="Transcode.MediaDetails"/> as JSON; null when ffprobe couldn't read the file.</summary>
    public string? Details { get; set; }
    public string? Error { get; set; }
    /// <summary>The languages one can hear it in, as an *arr writes them ("en/ja"; "und": not labelled), without commentaries and descriptions.</summary>
    public string AudioLanguages { get; set; } = "";
    /// <summary>The languages of the subtitles inside the file, likewise.</summary>
    public string SubtitleLanguages { get; set; } = "";
    /// <summary>The subtitle files beside it: a list of <see cref="Subtitles.SubtitleFiles.Local"/> as JSON.</summary>
    public string SubtitleFiles { get; set; } = "[]";
    public DateTime ScannedAt { get; set; }
}
