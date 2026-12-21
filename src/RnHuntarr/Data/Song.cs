namespace RnHuntarr.Data;

/// <summary>SONG-01: a downloaded Lidarr track and what it can be picked by, kept current by SongIndexer. Lidarr's
/// data only, so any row can be read again. It has no track file id (that changes on every upgrade): look it up when playing.</summary>
public sealed class Song
{
    public long Id { get; set; }
    public Guid InstanceId { get; set; }
    public int TrackId { get; set; }
    public int ArtistId { get; set; }
    public int AlbumId { get; set; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    /// <summary>"|Rock|Trip Hop|", or empty when Lidarr has none: <c>Genres.Contains("|Rock|")</c> finds a whole genre on both databases.</summary>
    public string Genres { get; set; } = "";
    /// <summary>0 when Lidarr doesn't know.</summary>
    public int DurationMs { get; set; }
    /// <summary>The album's release year.</summary>
    public int? Year { get; set; }
}
