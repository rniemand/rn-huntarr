namespace RnHuntarr.Data;

/// <summary>MEDIA-47: a list with a name, next to My List. Shared: every account sees it and can add to it.</summary>
public sealed class NamedList
{
    public long Id { get; set; }
    public int UserId { get; set; } // whose it is
    public string Name { get; set; } = "";
    public bool Shared { get; set; }
    /// <summary>MEDIA-91: the accounts it is shared with (<see cref="SharedWith"/>); empty: all.</summary>
    public string SharedWith { get; set; } = "";
    /// <summary>MEDIA-94: what it fills itself with, as JSON (<see cref="Media.ListRules"/>); empty: with what is put on it.</summary>
    public string Rules { get; set; } = "";
    /// <summary>MEDIA-100: played as a channel: after each episode another title, a show going on where the account is ("order") or with any episode ("random"); empty: one after the other.</summary>
    public string Mix { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

/// <summary>MEDIA-47: a movie or show on a <see cref="NamedList"/>, one row per list and title.</summary>
public sealed class NamedListItem
{
    public long Id { get; set; }
    public long ListId { get; set; }
    public Guid InstanceId { get; set; }
    public int ItemId { get; set; } // Radarr's movie or Sonarr's series, as the instance's app says
    public DateTime CreatedAt { get; set; }
    public int Place { get; set; } // MEDIA-68: as on My List
}
