using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Plex;

/// <summary>PLEX-17: something being played. Kind: movie, episode, track or other; State: playing, paused or buffering, as Plex says; Remote: from outside the home.
/// Never the player's address. Thumb is Plex's own path; Key: the movie's or show's number there; Session: what stopping it (PLEX-22) goes by.</summary>
public sealed record PlexStream(string Id, string Kind, string Title, string Detail, string User, string Player, string State, double Position, double Duration, bool Remote, string How,
    [property: JsonIgnore] string Thumb, [property: JsonIgnore] long Key = 0, [property: JsonIgnore] int Season = 0, [property: JsonIgnore] string Session = "")
{
    public string? Picture => PlexArt.Name(Thumb);
}

/// <summary>PLEX-17: what is playing on Plex. Only asked while someone looks, once for everyone who does, or for <see cref="PlexWatcher"/>.</summary>
public sealed class PlexPlaying(IServiceScopeFactory scopes, PlexApi api, Watch.WatchSessions sessions, TimeProvider clock, ILogger<PlexPlaying> log)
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

    public PlexStream? Find(string id) => _state.Streams.FirstOrDefault(s => s.Id == id);

    /// <summary>PLEX-22: it was stopped, so it isn't shown until Plex is asked again.</summary>
    public void Stopped(string id) => _state = _state with { Streams = [.. _state.Streams.Where(s => s.Id != id)] };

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
            if (streams.Exists(s => s.Kind != "track" && s.State != "paused")) sessions.WatchedOnPlex(); // PLEX-19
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

/// <summary>PLEX-19: looks whether anyone watches on Plex, for what makes way for them: encoding (ENC-47) and SABnzbd's limit (SAB-27). Nothing is asked when neither is in use.</summary>
public sealed class PlexWatcher(IServiceScopeFactory scopes, PlexPlaying playing, IConfiguration config, TimeProvider clock, ILogger<PlexWatcher> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!config.GetValue("PLEX_BACKGROUND", true)) return; // as PlexSync: not in the tests
        using var timer = new PeriodicTimer(Sabnzbd.SabnzbdLimits.Interval, clock);
        var down = false;
        do
        {
            try
            {
                await Tick(ct);
                down = false;
            }
            catch (Exception e) when (DatabaseOutage.Is(e) && down) { } // DB-14: logged once
            catch (Exception e) when (e is not OperationCanceledException)
            {
                down = DatabaseOutage.Is(e);
                log.LogError(e, "Looking whether someone watches on Plex failed");
            }
        }
        while (await timer.WaitForNextTickAsync(ct));
    }

    /// <summary>One look. Public for tests.</summary>
    public async Task Tick(CancellationToken ct = default)
    {
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            if (!await db.GeneralSettings.AnyAsync(s => s.EncodingHoldWatching && (s.EncodingEnabled || s.VideoEncodingSonarr || s.VideoEncodingRadarr), ct)
                && !await db.SabnzbdInstances.AnyAsync(i => i.Enabled && i.WatchingLimitKb > 0, ct)) return;
        }
        await playing.Get(ct);
    }
}
