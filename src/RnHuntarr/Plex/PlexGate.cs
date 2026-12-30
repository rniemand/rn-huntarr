namespace RnHuntarr.Plex;

/// <summary>PLEX-16: who a request to Plex is for. Background: the sync, what artwork there is, changed files. Page: pictures and texts of a page. Live: what is playing.
/// Person: someone pressed a button for it.</summary>
public enum PlexLane { Background, Page, Live, Person }

/// <summary>PLEX-16: every request to the Plex server goes through here, a few at a time and each kind in its own lane, so none holds up another.</summary>
public sealed class PlexGate(TimeProvider clock)
{
    /// <summary>PLEX-11: how long pages leave a Plex alone that didn't answer.</summary>
    public static readonly TimeSpan Rest = TimeSpan.FromMinutes(1);

    // one heavy job at a time: a library of thousands of titles, or a file to analyze, is real work for it
    private readonly Dictionary<PlexLane, SemaphoreSlim> _lanes = new()
    {
        [PlexLane.Background] = new(1), [PlexLane.Page] = new(4), [PlexLane.Live] = new(1), [PlexLane.Person] = new(2),
    };
    private long _restUntil;

    /// <summary>Plex didn't answer a moment ago: nothing is asked for a page.</summary>
    public bool Down => clock.GetUtcNow().UtcTicks < Interlocked.Read(ref _restUntil);
    public void Answered() => Interlocked.Exchange(ref _restUntil, 0);

    private static bool ForPage(PlexLane lane) => lane is PlexLane.Page or PlexLane.Live;

    /// <summary>Whether that failure means Plex is away. Background work may take long, and a person may be trying another address.</summary>
    public void Failed(PlexLane lane, Exception e)
    {
        if (!Down && (e is HttpRequestException { StatusCode: null } ? lane != PlexLane.Person : e is TimeoutException && ForPage(lane)))
            Interlocked.Exchange(ref _restUntil, (clock.GetUtcNow() + Rest).UtcTicks);
    }

    /// <summary>Asks when it's this one's turn; the time a request may take starts then.</summary>
    public async Task<T> Run<T>(PlexLane lane, Func<Task<T>> ask, CancellationToken ct)
    {
        await _lanes[lane].WaitAsync(ct);
        try
        {
            if (ForPage(lane) && Down) throw new TimeoutException("Plex doesn't answer.");
            var answer = await ask();
            if (lane == PlexLane.Person) Answered();
            return answer;
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { Failed(lane, e); throw; }
        finally { _lanes[lane].Release(); }
    }
}
