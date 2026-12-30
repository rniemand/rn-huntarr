using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Plex;

/// <summary>PLEX-17: something being played. Kind: movie, episode, track or other; State: playing, paused or buffering, as Plex says; Remote: from outside the home.
/// Never the player's address. Thumb is Plex's own path.</summary>
public sealed record PlexStream(string Id, string Kind, string Title, string Detail, string User, string Player, string State, double Position, double Duration, bool Remote, string How,
    [property: JsonIgnore] string Thumb)
{
    public string? Picture => PlexArt.Name(Thumb);
}

/// <summary>PLEX-17: what is playing on Plex. Only asked while someone looks, and once for everyone who does.</summary>
public sealed class PlexPlaying(IServiceScopeFactory scopes, PlexApi api, TimeProvider clock, ILogger<PlexPlaying> log)
{
    /// <summary>Error: Plex doesn't answer now; Streams is what was playing up to a minute ago.</summary>
    public sealed record State(bool Connected, string? Error, IReadOnlyList<PlexStream> Streams);

    private static readonly TimeSpan Every = TimeSpan.FromSeconds(8), Glance = TimeSpan.FromSeconds(2), Keep = TimeSpan.FromMinutes(1);
    private readonly Lock _asking = new();
    private Task _reading = Task.CompletedTask;
    private DateTimeOffset _askedAt, _readAt;
    private State _state = new(false, null, []);
    private bool _warned;

    public async Task<State> Get(CancellationToken ct)
    {
        Task reading;
        lock (_asking)
        {
            if (_reading.IsCompleted && clock.GetUtcNow() - _askedAt >= Every)
            {
                _askedAt = clock.GetUtcNow();
                _reading = Task.Run(Read, CancellationToken.None);
            }
            reading = _reading;
        }
        try { await reading.WaitAsync(Glance, clock, ct); }
        catch (TimeoutException) { return Last("Plex is slow to answer."); } // the next look has it
        return _state;
    }

    /// <summary>The path of a picture of something that plays now, by its <see cref="PlexArt.Name"/>; no other is given out here.</summary>
    public string? PathOf(string picture) => _state.Streams.FirstOrDefault(s => s.Picture == picture)?.Thumb;

    private State Last(string error) => _state with { Error = error, Streams = clock.GetUtcNow() - _readAt < Keep ? _state.Streams : [] };

    private async Task Read()
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            var plex = await db.PlexSettings.AsNoTracking().SingleAsync();
            if (!plex.Enabled || plex.ApiUrl.Length == 0 || !plex.HasApiKey) { _state = new(false, null, []); return; }
            _state = _state with { Connected = true };
            var streams = await api.GetPlaying(plex, await db.GeneralSettings.AsNoTracking().SingleAsync(), CancellationToken.None);
            (_state, _readAt, _warned) = (new(true, null, streams), clock.GetUtcNow(), false);
        }
        catch (Exception e)
        {
            _state = Last(PlexApi.Describe(e));
            using var logScope = log.BeginAppScope(Logging.Plex);
            log.Log(_warned ? LogLevel.Debug : LogLevel.Warning, "Couldn't read what is playing on Plex: {Error}\n  {Details}", PlexApi.Describe(e), PlexApi.Detail(e)); // once for as long as it lasts
            _warned = true;
        }
    }
}
