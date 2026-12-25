using RnHuntarr.Data;

namespace RnHuntarr.Media;

/// <summary>WATCH-56: a title's row in watch_progress says when it was watched last; this keeps the times before that.</summary>
public static class Rewatch
{
    /// <summary>Watched to the end and back to its start or credits within this: still the same viewing.</summary>
    public static readonly TimeSpan Gap = TimeSpan.FromMinutes(10);
    /// <summary>Position 0 of a watched one means it is over, so a new viewing starts a little after it.</summary>
    public const double Begun = 0.1;

    public static bool Over(WatchProgress p) => p.Watched && p.Position <= 0;

    /// <summary>Before a row gets another moment: the viewing it was about is kept. True: there was one.</summary>
    public static bool Keep(HuntarrDb db, WatchProgress row, DateTime now)
    {
        if (!Over(row) || now - row.UpdatedAt <= Gap) return false;
        db.PastViewings.Add(Of(row));
        return true;
    }

    public static PastViewing Of(WatchProgress p) => new() { UserId = p.UserId, InstanceId = p.InstanceId, ItemId = p.ItemId, SeriesId = p.SeriesId, Duration = p.Duration, At = p.UpdatedAt };

    /// <summary>MEDIA-31: the places and what came before them as one list. One being watched again isn't watched this time yet.</summary>
    public static List<WatchProgress> All(IEnumerable<WatchProgress> progress, IEnumerable<PastViewing> past)
    {
        var before = past.ToList();
        var again = before.Select(v => (v.InstanceId, v.ItemId)).ToHashSet();
        return [.. progress.Select(p => !p.Watched || Over(p) || !again.Contains((p.InstanceId, p.ItemId)) ? p
                : new WatchProgress { UserId = p.UserId, InstanceId = p.InstanceId, ItemId = p.ItemId, SeriesId = p.SeriesId, Position = p.Position, Duration = p.Duration, UpdatedAt = p.UpdatedAt }),
            .. before.Select(v => new WatchProgress { UserId = v.UserId, InstanceId = v.InstanceId, ItemId = v.ItemId, SeriesId = v.SeriesId, Duration = v.Duration, Watched = true, UpdatedAt = v.At })];
    }
}
