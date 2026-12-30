namespace RnHuntarr.Data;

/// <summary>CLEAN-08: a movie or show an admin set a date for, on which it is deleted unless somebody keeps it.</summary>
public sealed class LeavingTitle
{
    public long Id { get; set; }
    public Guid InstanceId { get; set; }
    public ArrApp App { get; set; }
    public int ItemId { get; set; } // Radarr's movie or Sonarr's series
    /// <summary>What it was called then: on the day, the *arr must still know it by this, or it isn't deleted.</summary>
    public string Title { get; set; } = "";
    public DateTime LeavesOn { get; set; }
    public DateTime CreatedAt { get; set; }
    /// <summary>CLEAN-11: who watches or follows it was told.</summary>
    public bool Told { get; set; }
    /// <summary>CLEAN-12: the rule set the day, and takes it off again when the title doesn't match any more.</summary>
    public bool Auto { get; set; }
}
