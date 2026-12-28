using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Notify;

/// <summary>NOTIFY-26: once a day, whose list or playlist it is hears what others put on it.</summary>
public static class SharedLists
{
    /// <summary>The hour, in the server's time, from which the day's additions are told.</summary>
    public const int Hour = 18;
    private const int Named = 5;

    /// <summary>What was put on a list. The caller saves. Titles the owner's age limit hides are left out by the caller.</summary>
    public static void Added(HuntarrDb db, HttpContext ctx, int owner, bool playlist, long list, IEnumerable<(Guid Instance, int Item, string Title)> what, TimeProvider clock)
    {
        var (me, now) = (LikeEndpoints.UserId(ctx), clock.GetUtcNow().UtcDateTime);
        if (me != owner) db.ListNews.AddRange(what.Select(w => new ListNews { UserId = me, Playlist = playlist, ListId = list, InstanceId = w.Instance, ItemId = w.Item, Title = w.Title, CreatedAt = now }));
    }

    public static async Task Tell(HuntarrDb db, WebPush push, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetLocalNow().DateTime;
        var until = TimeZoneInfo.ConvertTimeToUtc(now.Date.AddDays(now.Hour >= Hour ? 0 : -1).AddHours(Hour), clock.LocalTimeZone);
        var news = await db.ListNews.AsNoTracking().Where(n => n.CreatedAt < until).OrderBy(n => n.Id).ToListAsync(ct);
        if (news.Count == 0) return;
        var ids = news.Select(n => n.Id).ToList();
        await db.ListNews.Where(n => ids.Contains(n.Id)).ExecuteDeleteAsync(ct); // first: once at most
        var names = await db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Username, ct);
        foreach (var list in news.GroupBy(n => (n.Playlist, n.ListId)))
        {
            var (playlist, id) = list.Key;
            // since then it may have gone, or isn't shared any more, and so may what was put on it
            int owner; string name; HashSet<(Guid, int)> there;
            if (playlist)
            {
                if (await db.SavedQueues.AsNoTracking().SingleOrDefaultAsync(q => q.Id == id && q.Shared, ct) is not { } queue) continue;
                (owner, name, there) = (queue.UserId, queue.Name, [.. SavedQueueEndpoints.Read(queue).Select(t => (t.InstanceId, t.TrackId))]);
            }
            else
            {
                if (await db.NamedLists.AsNoTracking().SingleOrDefaultAsync(l => l.Id == id && l.Shared, ct) is not { } titles) continue;
                (owner, name, there) = (titles.UserId, titles.Name, [.. (await db.NamedListItems.AsNoTracking().Where(i => i.ListId == id).Select(i => new { i.InstanceId, i.ItemId }).ToListAsync(ct)).Select(i => (i.InstanceId, i.ItemId))]);
            }
            var added = list.Where(n => there.Contains((n.InstanceId, n.ItemId))).DistinctBy(n => (n.InstanceId, n.ItemId)).ToList();
            if (added.Count == 0) continue;
            var by = added.Select(n => n.UserId).Distinct().ToList();
            var what = added.Count == 1 ? added[0].Title : $"{added.Count} {(playlist ? "songs" : "titles")}";
            var who = string.Join(" and ", by.Count > 2 ? [$"{by.Count} people"] : by.Select(u => names.GetValueOrDefault(u, "Someone")));
            var body = added.Count == 1 ? "" : string.Join(", ", added.Take(Named).Select(n => n.Title)) + (added.Count > Named ? $" and {added.Count - Named} more" : "");
            push.Send(PushKinds.Lists, owner, $"{who} added {what} to {name}", body, playlist ? $"/queues/{id}" : $"/media/list/{id}");
        }
    }
}
