namespace RnHuntarr.Data;

/// <summary>MEDIA-74: a movie or episode somebody asked for as a smaller MP4. Waiting while it has neither <see cref="ReadyAt"/> nor <see cref="Error"/>.</summary>
public sealed class PhoneVideo
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public Guid InstanceId { get; set; }
    public int FileId { get; set; }
    /// <summary>MEDIA-75: the movie or (first) episode, whose place is saved. 0: made before that was kept.</summary>
    public int ItemId { get; set; }
    /// <summary>The movie's or show's page.</summary>
    public string Url { get; set; } = "";
    /// <summary>"Alien (1979)", "Bluey S01E02 · Hospital"</summary>
    public string Title { get; set; } = "";
    /// <summary>The original, as RnHuntarr sees it.</summary>
    public string Path { get; set; } = "";
    public int Height { get; set; }
    /// <summary>The sound track's stream in the original; null: its default one.</summary>
    public int? Track { get; set; }
    /// <summary>What it is made from and how: the name of the MP4, which everyone who asks for the same shares.</summary>
    public string Key { get; set; } = "";
    /// <summary>In bytes; the most it can be until it is made.</summary>
    public long Size { get; set; }
    public string? Error { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ReadyAt { get; set; }
    /// <summary>Its account knows how it ended.</summary>
    public bool Told { get; set; }
}
