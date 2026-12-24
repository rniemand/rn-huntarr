using RnHuntarr.Arr;

namespace RnHuntarr.Media;

/// <summary>REQ-20: why something asked for can't be here yet. Kind: home (on disc or online from At), cinemas (from At), only_cinemas (there now, no other date known),
/// starts (a show's first episode, or a season's) or unknown (no date yet).</summary>
public sealed record Release(string Kind, DateTimeOffset? At = null)
{
    /// <summary>A film with no other date is thought to be only in cinemas for this long.</summary>
    public static readonly TimeSpan InCinemas = TimeSpan.FromDays(90);

    /// <summary>Null: it is out.</summary>
    public static Release? Movie(DateTimeOffset? cinemas, DateTimeOffset? digital, DateTimeOffset? physical, string? status, DateTimeOffset now)
    {
        if ((digital < physical ? digital : physical ?? digital) is { } home) return home > now ? new("home", home) : null;
        if (cinemas is { } first) return first > now ? new("cinemas", first) : now - first < InCinemas ? new("only_cinemas") : null;
        return status is "tba" or "announced" ? new("unknown") : null;
    }

    public static Release? Show(DateTimeOffset? first, string? status, DateTimeOffset now) =>
        first > now ? new("starts", first) : status == "upcoming" ? new("unknown") : null;

    /// <summary>Of these seasons, once Sonarr looks for them: it dates only what is monitored.</summary>
    public static Release? Seasons(SonarrSeries show, List<int> seasons, DateTimeOffset now)
    {
        var those = (show.Seasons ?? []).Where(s => seasons.Contains(s.SeasonNumber)).ToList();
        if (those.Count == 0 || those.Exists(s => !s.Monitored || s.Statistics is null || s.Statistics.PreviousAiring is not null || s.Statistics.EpisodeFileCount > 0)) return null;
        return those.Min(s => s.Statistics!.NextAiring) is { } next ? next > now ? new("starts", next) : null : new("unknown");
    }
}
