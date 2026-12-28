namespace RnHuntarr.Data;

/// <summary>PROB-01: something wrong with a movie or an episode, as a user reported it.</summary>
public sealed class ProblemReport
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public Guid InstanceId { get; set; }
    public ArrApp App { get; set; }
    public int ItemId { get; set; } // Radarr's movie, Sonarr's episode or Lidarr's track; PROB-09: a whole album is its id below zero
    public int GroupId { get; set; } // the movie again, the episode's series or the track's album
    public int Season { get; set; } // of music the artist
    public string Title { get; set; } = "";
    /// <summary>"S01E02 · Its name"; null: a movie.</summary>
    public string? Episode { get; set; }
    /// <summary>One of <see cref="Media.ProblemEndpoints.Kinds"/>.</summary>
    public string Kind { get; set; } = "";
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; }
    /// <summary>PROB-05: its file was deleted and another release is looked for, since then; the report closes once there is a file again.</summary>
    public DateTime? ReplacingSince { get; set; }
    public DateTime? SolvedAt { get; set; }
    /// <summary>What the admin says to it.</summary>
    public string? Answer { get; set; }
    /// <summary>PROB-04: the reporter saw that it is solved.</summary>
    public bool Seen { get; set; }
    /// <summary>PROB-08: an admin wrote something the reporter hasn't seen, or the reporter something no admin has.</summary>
    public bool NewForUser { get; set; }
    public bool NewForAdmins { get; set; }
}
