using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Media;

/// <summary>PLEX-04, MEDIA-90: something watched elsewhere, at a moment (UTC). Series: 0 for a movie.</summary>
public sealed record Viewed(DateTime At, bool Watched, double Position, double Duration, Guid Instance, int Series, int Item);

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

    /// <summary>PLEX-04, MEDIA-90: what was watched elsewhere joins what is known here: the newest wins the place and the date, what was seen in either stays watched. Saves.</summary>
    public static async Task Merge(HuntarrDb db, int user, List<Viewed> found, CancellationToken ct)
    {
        async Task Write()
        {
            var rows = await db.WatchProgress.Where(p => p.UserId == user).ToDictionaryAsync(p => (p.InstanceId, p.ItemId), ct);
            var past = (await db.PastViewings.Where(v => v.UserId == user).Select(v => new { v.InstanceId, v.ItemId, v.At }).ToListAsync(ct)).Select(v => (v.InstanceId, v.ItemId, v.At)).ToHashSet();
            foreach (var (at, watched, position, duration, instance, series, item) in found.OrderBy(f => f.At))
            {
                if (!rows.TryGetValue((instance, item), out var row))
                    db.WatchProgress.Add(rows[(instance, item)] = row = new() { UserId = user, InstanceId = instance, ItemId = item, SeriesId = series });
                if (row.UpdatedAt < at && Keep(db, row, at)) past.Add((instance, item, row.UpdatedAt)); // WATCH-56
                row.Watched |= watched;
                if (row.UpdatedAt >= at) // PLEX-04: played here since
                {
                    if (watched && row.UpdatedAt - at > Gap && past.Add((instance, item, at)))
                        db.PastViewings.Add(new() { UserId = user, InstanceId = instance, ItemId = item, SeriesId = series, Duration = duration, At = at });
                    continue;
                }
                (row.Position, row.Duration, row.UpdatedAt, row.PlexAt, row.Hidden) = (row.Watched && !watched ? Math.Max(position, Begun) : position, duration, at, at, false);
            }
            await db.SaveChangesAsync(ct);
        }
        try { await Write(); }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); await Write(); } // the player saved its place in between
        db.ChangeTracker.Clear();
    }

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
