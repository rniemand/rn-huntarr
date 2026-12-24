using System.Collections.Concurrent;

namespace RnHuntarr.Media;

/// <summary>REQ-16, PROB-06: requests and reports just removed, for Undo to put back as they were. In memory: a restart forgets them.</summary>
public sealed class RemovedRows(TimeProvider clock)
{
    private static readonly TimeSpan Kept = TimeSpan.FromMinutes(10); // the toast shows for seconds, but stays under the pointer
    private readonly ConcurrentDictionary<(Type, long), (object Row, int By, DateTimeOffset At)> _rows = new();

    public void Keep<T>(long id, T row, int by) where T : class
    {
        foreach (var (key, old) in _rows)
            if (clock.GetUtcNow() - old.At > Kept) _rows.TryRemove(key, out _);
        _rows[(typeof(T), id)] = (row, by, clock.GetUtcNow());
    }

    /// <summary>Once, and only for whoever removed it.</summary>
    public T? Take<T>(long id, int by) where T : class =>
        _rows.TryGetValue((typeof(T), id), out var kept) && kept.By == by && clock.GetUtcNow() - kept.At <= Kept && _rows.TryRemove((typeof(T), id), out _) ? (T)kept.Row : null;
}
