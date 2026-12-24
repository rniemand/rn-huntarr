namespace RnHuntarr.Data;

/// <summary>PLAY-40: how loud a Lidarr track file is, measured once: another file has another id.</summary>
public sealed class SongLoudness
{
    public Guid InstanceId { get; set; }
    public int FileId { get; set; }
    /// <summary>The whole song's, in LUFS (EBU R 128); null: it can't be measured, or is silent.</summary>
    public double? Lufs { get; set; }
}
