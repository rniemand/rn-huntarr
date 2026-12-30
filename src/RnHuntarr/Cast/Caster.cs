using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Transcode;
using RnHuntarr.Watch;

namespace RnHuntarr.Cast;

/// <summary>A song to play: Key is the player's own name for it in its queue; Cover the address the player shows.</summary>
public sealed record CastSong(string Key, Guid InstanceId, int TrackFileId, int? TrackId, string Title, string Artist, string Album, string? Cover);
/// <summary>A video for a TV, as the server opened it: Session is its stream; Subtitle and AudioTrack are the keys of those in it; MediaId is its show or movie; Position where the account was.</summary>
public sealed record CastVideo([property: JsonIgnore] Guid Session, Guid InstanceId, int ItemId, string App, string Title, string? Detail, string? Poster, int SeriesId, List<WatchEndpoints.SubtitleOut> Subtitles, string? Subtitle,
    List<WatchAudio> AudioTracks, int? AudioTrack, List<SkipPart> Skips, CastNext? Next, [property: JsonIgnore] double Position, [property: JsonIgnore] int MediaId, [property: JsonIgnore] string? Certification);
/// <summary>CAST-10: what comes after it: an episode, or with an instance of its own a list's next title, whose name is then in Code.</summary>
public sealed record CastNext(int ItemId, string Code, string? Title, Guid? InstanceId = null, string? App = null);
/// <summary>CAST-10/11: how it goes on: Subtitles and Audio are languages ("off": none) for this show, the Any ones for everything else; Late moves this video's subtitles; null: as kept (WATCH-61).</summary>
public sealed record CastWants(bool AutoNext = true, bool AutoSkip = false, string? Subtitles = null, string? Audio = null, string? AnySubtitles = null, string? AnyAudio = null, int? Height = null, long? List = null, double? Late = null);
/// <summary>CAST-15: a video that waits its turn. It plays for whoever added it (User, By); By: null when that is who asks. Position: null: where they were in it.</summary>
public sealed record CastLater(Guid Key, Guid InstanceId, int ItemId, string App, string Title, string? Detail, string? By, [property: JsonIgnore] int User, [property: JsonIgnore] int MediaId, [property: JsonIgnore] string? Certification,
    [property: JsonIgnore] CastWants Wants, [property: JsonIgnore] double? Position);
/// <summary>CAST-13: who asks: they see their own, and what plays on the shared devices within their age limit.</summary>
public sealed record CastViewer(int Id, int? MaxAge = null, string Shared = "");

/// <summary>What plays on a TV or speaker. State: opening, playing, paused, waiting or ended; Over: once it ended, finished, stopped or failed.
/// By: whose it is, when it is someone else's; Asking: it waits for an answer to "Still watching?"; SleepAt, SleepEnd: when it stops by itself; Screen: what is left of your own screen time (CAST-16).</summary>
public sealed record CastOut(Guid Id, string DeviceId, string Device, string State, string? Over, string? Error, double Position, double Duration, double? Volume, bool Muted, CastVideo? Video, CastSong? Song, int SongsLeft, List<CastLater> Later,
    string? By = null, bool Asking = false, DateTimeOffset? SleepAt = null, bool SleepEnd = false, ScreenTimeOut? Screen = null);

/// <summary>CAST-03..13: tells TVs and speakers what to play, and follows it, so it goes on without the page it was started from.</summary>
public sealed partial class Caster(WatchSessions sessions, SpeakerSongs speaker, TitleAges ages, IServiceScopeFactory scopes, TimeProvider clock, ILogger<Caster> log) : IAsyncDisposable
{
    /// <summary>Google's own player, which every Chromecast has.</summary>
    public const string Player = "CC1AD845";
    public const int MaxFailures = 3, MostSongs = 1000, MostLater = 50;
    /// <summary>CAST-10: so many start by themselves before it asks whether anyone is there, as in the player (WATCH-37).</summary>
    public const int Unattended = 3;
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan Look = TimeSpan.FromSeconds(5), Wait = TimeSpan.FromSeconds(8), Starting = TimeSpan.FromSeconds(20),
        Loading = TimeSpan.FromSeconds(60), // a video that is converted needs a moment
        Remembered = TimeSpan.FromSeconds(30); // so that every page hears how it ended

    private readonly ConcurrentDictionary<Guid, Cast> _casts = new();
    private readonly ConcurrentDictionary<string, bool> _fetched = new(); // the keys of addresses a TV did ask for; those of running casts only

    private sealed class Cast(int user, string name, CastDevice device, CastVideo? video, CastWants wants, List<CastSong> songs, string repeat, DateTimeOffset now)
    {
        public readonly Guid Id = Guid.NewGuid();
        public readonly DateTimeOffset Began = now;
        public readonly CastDevice Device = device;
        public readonly SemaphoreSlim Doing = new(1, 1); // one command at a time; taken before Gate
        public readonly CancellationTokenSource Gone = new();
        public readonly Lock Gate = new(); // guards everything below
        public int User = user; // whose video it is, or music; another's when theirs has its turn (CAST-15)
        public string Name = name;
        public int? Traceless; // WATCH-67: whose account keeps nothing of it
        public List<CastLater> Later = [];
        public CastVideo? Video = video; // null: music, for good
        public CastWants Wants = wants;
        public bool Asking;
        public DateTimeOffset AskedAt;
        public int Alone; // videos started by themselves since anyone did anything
        public DateTimeOffset? SleepAt;
        public bool SleepEnd;
        public readonly HashSet<double> Passed = []; // WATCH-42: parts skipped by themselves, each once
        public List<CastSong> Songs = songs; // the first is the one that plays
        public string Repeat = repeat;
        public CastLink? Link;
        public string Base = "", Url = "", App = "", Session = ""; // App: where its player listens; Session: this run of it
        public bool Ours; // the TV said that it opened Url
        public int Media;
        public string State = "opening";
        public string? Over, Error;
        public DateTimeOffset At, OverAt; // At: when Position was right
        public double Position, Duration;
        public double? Volume; // null: it can't be set from here
        public bool Muted;
        public int Failures;
        public double Heard, HeardTo; // PLAY-29
        public bool Counted;
        public double Saved = -1;
        public ScreenTimeOut? Screen; // CAST-16: as it was at Saved
    }

    public List<CastOut> Of(CastViewer who)
    {
        foreach (var (id, c) in _casts) lock (c.Gate) if (c.Over is not null && clock.GetUtcNow() - c.OverAt > Remembered) _casts.TryRemove(id, out _);
        return [.. _casts.Values.Where(c => Sees(who, c)).OrderBy(c => c.Began).Select(c => Out(c, who))];
    }

    private bool Sees(CastViewer who, Cast c) => c.User == who.Id
        || who.Shared.Split(',').Contains(c.Device.Id) && (c.Video is not { } v || AgeLimit.Allows(who.MaxAge, v.Certification, ages.Of(v.InstanceId, v.MediaId)));
    private bool Sees(CastViewer who, CastLater l) => l.User == who.Id || AgeLimit.Allows(who.MaxAge, l.Certification, ages.Of(l.InstanceId, l.MediaId));

    private CastOut Out(Cast c, CastViewer who)
    {
        lock (c.Gate)
            return new(c.Id, c.Device.Id, c.Device.Name, c.Over is null ? c.State : "ended", c.Over, c.Error, PositionOf(c), c.Duration, c.Volume, c.Muted, c.Video, c.Songs.FirstOrDefault(), c.Songs.Count,
                [.. c.Later.Where(l => Sees(who, l)).Select(l => l.User == who.Id ? l with { By = null } : l)],
                c.User == who.Id ? null : c.Name, c.Asking, c.SleepAt, c.SleepEnd, c.User == who.Id && c.Screen?.SecondsLeft is not null ? c.Screen : null);
    }

    private double PositionOf(Cast c)
    {
        var at = c.Position + (c is { State: "playing", Over: null } ? (clock.GetUtcNow() - c.At).TotalSeconds : 0);
        return c.Duration > 0 ? Math.Min(at, c.Duration) : at;
    }

    /// <summary>CAST-14: they play something there already, so nobody is disturbed.</summary>
    public bool Has(int user, string device) => _casts.Values.Any(c => c.User == user && c.Device.Id == device && c.Over is null);

    /// <summary>What came of starting: Busy is what the TV plays for someone else.</summary>
    public sealed record Started(CastOut? Cast, string? Error = null, string? Busy = null);

    /// <param name="reach">The address the TV can reach RnHuntarr at, given this server's own one on its network; an error when there is none.</param>
    /// <param name="over">Though the TV plays something else.</param>
    public async Task<Started> Start(User user, CastDevice device, CastVideo? video, CastWants wants, List<CastSong> songs, string repeat, double position, bool over,
        Func<IPAddress, Task<(string? Url, string? Error)>> reach, CancellationToken ct, bool traceless = false, double? quiet = null)
    {
        var c = new Cast(user.Id, user.Username, device, video, wants, songs, repeat, clock.GetUtcNow()) { Position = position, At = clock.GetUtcNow(), Traceless = traceless ? user.Id : null };
        try
        {
            var link = c.Link = await CastLink.Open(device.At, (channel, said) => Heard(c, channel, said), ct);
            if (await reach(link.Here) is var (url, error) && url is null) return await Not(error!);
            c.Base = url.TrimEnd('/');
            var status = await link.Ask(CastLink.Receiver, CastLink.Tv, new() { ["type"] = "GET_STATUS" }, Wait, ct);
            var mine = _casts.Values.Where(o => quiet is null && o.User == user.Id && o.Over is null && (o.Device.Id == device.Id || o.Video is null == video is null)).ToList();
            if (!over && Running(status) is { } app && !mine.Exists(o => o.Device.Id == device.Id && o.Session == CastLink.Text(app, "sessionId")))
            {
                await Not("");
                return new(null, null, CastLink.Text(app, "statusText") is { Length: > 0 } text ? text : CastLink.Text(app, "displayName") ?? "something else");
            }
            foreach (var old in _casts.Values.Where(o => o.Over is null && (mine.Contains(o) || o.Device.Id == device.Id)).ToList()) await End(old, "stopped", null, stop: o => o.Device.Id != device.Id);
            // it answers once the player runs; a TV that was off comes on first
            status = await link.Ask(CastLink.Receiver, CastLink.Tv, new() { ["type"] = "LAUNCH", ["appId"] = Player }, Starting, ct);
            for (var i = 0; i < 20 && !Joined(c, status); i++)
            {
                if (CastLink.Text(status, "type") == "LAUNCH_ERROR") return await Not($"{device.Name} didn't start its player.");
                await Task.Delay(500, ct);
                status = await link.Ask(CastLink.Receiver, CastLink.Tv, new() { ["type"] = "GET_STATUS" }, Wait, ct);
            }
            if (c.App.Length == 0) return await Not($"{device.Name} didn't start its player.");
            await link.Send(CastLink.Connection, c.App, new() { ["type"] = "CONNECT" }, ct);
            if (quiet is { } level) // before anything is heard
                try { await link.Ask(CastLink.Receiver, CastLink.Tv, new() { ["type"] = "SET_VOLUME", ["volume"] = new JsonObject { ["level"] = level } }, Wait, ct); }
                catch (IOException e) { log.LogWarning("{Device} doesn't take a volume: {Reason}", device.Name, e.Message); } // better loud than not at all
        }
        catch (Exception e) when (e is IOException or SocketException)
        {
            log.LogWarning("Can't reach {Device} at {Address}: {Reason}", device.Name, device.At, e.Message);
            return await Not($"{device.Name} doesn't answer. Is it on, and on the network?");
        }
        catch { await Not(""); throw; }
        _casts[c.Id] = c;
        log.LogInformation("Playing {What} on {Device}.", video?.Title ?? $"{songs.Count} songs", device.Name);
        _ = Follow(c);
        _ = Do(c, () => Load(c, position));
        _ = LookAhead(c);
        return new(Out(c, new(user.Id)));

        async Task<Started> Not(string error)
        {
            if (c.Link is not null) await c.Link.DisposeAsync();
            return new(null, error);
        }
    }

    /// <summary>The app that runs on it; null: none, or only its idle screen.</summary>
    private static JsonElement? Running(JsonElement status) =>
        status.TryGetProperty("status", out var s) && s.TryGetProperty("applications", out var all) && all.ValueKind == JsonValueKind.Array && all.GetArrayLength() > 0
            && all[0] is var app && !(app.TryGetProperty("isIdleScreen", out var idle) && idle.ValueKind == JsonValueKind.True) ? app : null;

    private static bool Joined(Cast c, JsonElement status)
    {
        if (Running(status) is not { } app || CastLink.Text(app, "appId") != Player || CastLink.Text(app, "transportId") is not { } at) return false;
        lock (c.Gate) (c.App, c.Session) = (at, CastLink.Text(app, "sessionId") ?? "");
        return true;
    }

    /// <summary>One that they may steer and that hasn't ended.</summary>
    private Cast? Find(CastViewer who, Guid id) => _casts.TryGetValue(id, out var c) && c.Over is null && Sees(who, c) ? c : null;

    /// <summary>play, pause, stop, seek (seconds), volume (0 to 1), mute (0 or 1), next, or sleep (minutes; 0: off, below 0: at the end of this one). Null: there is no such cast any more.</summary>
    public async Task<(CastOut? Cast, string? Error)> Control(CastViewer who, Guid id, string what, double value)
    {
        if (Find(who, id) is not { } c) return default;
        string? error = null;
        lock (c.Gate) c.Alone = 0;
        if (what == "stop") await End(c, "stopped", null);
        else if (what == "sleep") lock (c.Gate) (c.SleepAt, c.SleepEnd) = (value > 0 ? clock.GetUtcNow().AddMinutes(Math.Min(value, 24 * 60)) : null, value < 0);
        else if (what == "next")
        {
            error = c.Video is { } video && await GoOn(c, video, auto: true, ask: false) is (true, var why) ? why : "Nothing comes after this one.";
        }
        else await Do(c, async () =>
        {
            CastLink link;
            string app;
            int media;
            bool ours;
            lock (c.Gate) (link, app, media, ours) = (c.Link!, c.App, c.Media, c.Ours);
            JsonObject? volume = what switch { "volume" => new() { ["level"] = Math.Clamp(value, 0, 1) }, "mute" => new() { ["muted"] = value > 0 }, _ => null };
            if (volume is not null) await link.Ask(CastLink.Receiver, CastLink.Tv, new() { ["type"] = "SET_VOLUME", ["volume"] = volume }, Wait);
            else if (!ours) return; // it isn't open yet
            else
            {
                var ask = new JsonObject { ["type"] = what.ToUpperInvariant(), ["mediaSessionId"] = media };
                if (what == "seek") ask["currentTime"] = Math.Clamp(value, 0, Math.Max(0, c.Duration - 1));
                await link.Ask(CastLink.Media, app, ask, Loading); // to a place that isn't converted yet
            }
        });
        return (Out(c, who), error);
    }

    /// <summary>CAST-11: with another subtitle (null: none) or sound track, by their keys, from the same place.</summary>
    public async Task<(CastOut? Cast, string? Error)> Tracks(CastViewer who, Guid id, string? subtitle, int? audio)
    {
        if (Find(who, id) is not { } c || c.Video is not { } v) return default;
        var (drawn, sound) = (v.Subtitles.Find(t => t.Key == subtitle), v.AudioTracks.Find(t => t.Key == audio));
        if (drawn is null && subtitle is not null || sound is null && audio is not null) return (Out(c, who), "The video doesn't have that.");
        CastWants wants;
        lock (c.Gate)
        {
            c.Alone = 0;
            wants = c.Wants;
            // one whose language isn't known says nothing about the next video
            if (subtitle != v.Subtitle) wants = wants with { Late = null, Subtitles = drawn is null ? "off" : drawn.Language ?? wants.Subtitles };
            if (audio != v.AudioTrack) wants = wants with { Audio = sound?.Language ?? wants.Audio };
        }
        var error = await Move(c, v, new(v.ItemId, "", null), Asked(wants) with { Burn = subtitle, BurnLanguage = null, AudioTrack = audio, Late = wants.Late }, wants, same: true, ask: false);
        return (Out(c, who), error);
    }

    /// <summary>CAST-15: puts a video after what plays, and what waits there already.</summary>
    public (CastOut? Cast, string? Error) Add(CastViewer who, Guid id, CastLater later)
    {
        if (Find(who, id) is not { Video: not null } c) return default;
        string? error;
        lock (c.Gate)
        {
            error = c.Later.Exists(l => (l.InstanceId, l.ItemId) == (later.InstanceId, later.ItemId)) ? "It is waiting there already." : c.Later.Count >= MostLater ? $"At most {MostLater} can wait." : null;
            if (error is null) (c.Alone, c.Later) = (0, [.. c.Later, later]);
        }
        return (Out(c, who), error);
    }

    /// <summary>CAST-15: up (below 0) or down past the next one they see, or with 0 off. One that isn't there any more is no error: it has its turn.</summary>
    public CastOut? Rearrange(CastViewer who, Guid id, Guid key, int by)
    {
        if (Find(who, id) is not { } c) return null;
        lock (c.Gate)
        {
            c.Alone = 0;
            var (all, seen) = (c.Later.ToList(), c.Later.Where(l => Sees(who, l)).ToList());
            var at = seen.FindIndex(l => l.Key == key);
            if (at >= 0 && by == 0) all.Remove(seen[at]);
            else if (at >= 0 && seen.ElementAtOrDefault(at + Math.Sign(by)) is { } other)
                (all[all.IndexOf(seen[at])], all[all.IndexOf(other)]) = (other, seen[at]);
            c.Later = all;
        }
        return Out(c, who);
    }

    /// <summary>What comes after a video: what was put there (CAST-15), else with auto what follows by itself. Any: something did, or, with what stood in the way, should have.</summary>
    private async Task<(bool Any, string? Why)> GoOn(Cast c, CastVideo v, bool auto, bool ask)
    {
        string? why = null;
        while (true)
        {
            CastLater? later;
            lock (c.Gate) later = c.Later.FirstOrDefault();
            if (later is null) break;
            if ((why = await Move(c, v, new(later.ItemId, "", null, later.InstanceId), Asked(later.Wants), later.Wants, same: false, ask, later)) is null) return (true, null);
            log.LogWarning("{Device} leaves out {What}: {Reason}", c.Device.Name, later.Title, why);
            lock (c.Gate) c.Later = [.. c.Later.Where(l => l.Key != later.Key)];
        }
        // MEDIA-100: on a channel the next title comes before the show's next episode; one looked up already has an instance of its own
        var following = !auto ? null : v.Next is { InstanceId: null } && await Mixed(c) ? await OnList(c, v) ?? v.Next : v.Next ?? await OnList(c, v);
        return following is { } next ? (true, await Next(c, v, next, ask)) : (why is not null, why);
    }

    private static WatchEndpoints.WatchBody Asked(CastWants w) => new(["h264"], ["aac"], Tv: true, Height: w.Height, AudioLanguage: w.Audio, BurnLanguage: w.Subtitles); // WATCH-58: what every TV plays

    /// <summary>CAST-10: what follows a video, on the same TV; ask: it waits there for someone to press play. What stood in the way; null: it plays.</summary>
    private Task<string?> Next(Cast c, CastVideo v, CastNext next, bool ask)
    {
        CastWants wants;
        lock (c.Gate) wants = c.Wants with { Late = null };
        if (next.InstanceId is not null) wants = wants with { Subtitles = wants.AnySubtitles, Audio = wants.AnyAudio };
        return Move(c, v, next, Asked(wants), wants, same: false, ask);
    }

    /// <summary>Another video, or this one made anew, takes the place of `from`, unless something else did already.</summary>
    private async Task<string?> Move(Cast c, CastVideo from, CastNext to, WatchEndpoints.WatchBody body, CastWants wants, bool same, bool ask, CastLater? later = null)
    {
        string? why = null;
        await Do(c, async () =>
        {
            if (c.Video!.Session != from.Session) return;
            CastVideo? made;
            (made, why) = await Opened(later?.User ?? c.User, to.InstanceId ?? from.InstanceId, to.ItemId, body, c.Gone.Token);
            if (made is null) return;
            await Save(c); // of the one that was
            double position;
            bool gone, play;
            lock (c.Gate)
            {
                if (!(gone = c.Over is not null))
                {
                    if (same) made = made with { Next = c.Video.Next }; // a list's was looked up already
                    else c.Passed.Clear();
                    (position, play) = same ? (PositionOf(c), c.State != "paused") : (later?.Position ?? made.Position, !ask);
                    (c.Video, c.Wants, c.Saved, c.Asking, c.AskedAt) = (made, wants, -1, ask, clock.GetUtcNow());
                    if (later is not null) (c.User, c.Name, c.Later, c.Screen) = (later.User, later.By!, [.. c.Later.Where(l => l.Key != later.Key)], null);
                }
                else (position, play) = (0, false);
            }
            if (gone) { sessions.End(made.Session); return; }
            log.LogInformation("{Device} goes on with {What}.", c.Device.Name, $"{made.Title} {made.Detail}".Trim());
            try { await Load(c, position, play); }
            finally { sessions.End(from.Session); } // not before: the TV was still playing it
        });
        if (why is null && !same) _ = LookAhead(c);
        return why;
    }

    /// <summary>Opens a video as the account would, with its limits, while nobody may be there.</summary>
    private async Task<(CastVideo? Video, string? Why)> Opened(int user, Guid instance, int item, WatchEndpoints.WatchBody body, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        if (await scope.ServiceProvider.GetRequiredService<HuntarrDb>().Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == user, ct) is not { } account) return (null, "The account it played for is gone.");
        var answer = (await WatchEndpoints.Open(instance, item, body, Auth.For(account, scope.ServiceProvider), ct) as IValueHttpResult)?.Value;
        return answer is WatchEndpoints.WatchOut made && sessions.Shown(made.Session) is { } video ? (video, null)
            : (null, answer is null ? "It can't be opened." : JsonSerializer.SerializeToNode(answer)?["error"]?.GetValue<string>() ?? "It can't be opened.");
    }

    /// <summary>WATCH-54: what the list goes on with after this movie, or this show's last episode.</summary>
    private async Task<CastNext?> OnList(Cast c, CastVideo v)
    {
        if (c.Wants.List is not { } list) return null;
        using var scope = scopes.CreateScope();
        if (await scope.ServiceProvider.GetRequiredService<HuntarrDb>().Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == c.User) is not { } account) return null;
        return await Media.ListEndpoints.Next(list, v.InstanceId, v.MediaId, Auth.For(account, scope.ServiceProvider), c.Gone.Token) is { } n
            ? new(n.ItemId, n.Title, n.Detail, n.InstanceId, n.App.ToString().ToLowerInvariant()) : null;
    }

    private async Task<bool> Mixed(Cast c)
    {
        if (c.Wants.List is not { } list) return false;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        return await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == c.User) is { } account && await Media.ListEndpoints.Mixes(db, Auth.For(account, scope.ServiceProvider), list, c.Gone.Token);
    }

    /// <summary>So that the remote can name it.</summary>
    private async Task LookAhead(Cast c)
    {
        if (c.Video is not { } v || c.Wants.List is null) return;
        try
        {
            if (v.Next is not null && !await Mixed(c)) return;
            if (await OnList(c, v) is { } next) lock (c.Gate) if (c.Video.Session == v.Session) c.Video = c.Video with { Next = next };
        }
        catch (Exception e) when (e is not OutOfMemoryException) { log.LogDebug("Can't tell what the list goes on with: {Reason}", e.Message); } // asked again at the end
    }

    /// <summary>PLAY-45: the queue changed. The song that plays goes on when it is still the first.</summary>
    public async Task<CastOut?> Queue(int user, Guid id, List<CastSong> songs, string repeat)
    {
        if (Find(new(user), id) is not { Video: null } c) return null;
        bool other;
        lock (c.Gate)
        {
            other = c.Songs.FirstOrDefault()?.Key != songs[0].Key;
            (c.Songs, c.Repeat) = (songs, repeat);
            if (other) (c.State, c.Position, c.Duration, c.Ours, c.Failures) = ("opening", 0, 0, false, 0);
        }
        if (other) _ = Do(c, () => Load(c, 0));
        return Out(c, new(user));
    }

    /// <summary>A command; one that gets no answer is let go: the next look tells how things are.</summary>
    private async Task Do(Cast c, Func<Task> what)
    {
        await c.Doing.WaitAsync();
        try { if (c.Over is null) await what(); }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException) { log.LogDebug("{Device} didn't do it: {Reason}", c.Device.Name, e.Message); }
        catch (Exception e)
        {
            log.LogWarning(e, "Casting to {Device} failed", c.Device.Name);
            _ = End(c, "failed", "Something went wrong. The log says what.");
        }
        finally { c.Doing.Release(); }
    }

    /// <param name="play">No: it waits there, paused.</param>
    private async Task Load(Cast c, double position, bool play = true)
    {
        string path, type;
        JsonObject about;
        CastSong? song = null;
        if (c.Video is { } v)
        {
            if (sessions.ForTv(v.Session) is not { } stream) { _ = End(c, "failed", "The video isn't there any more. Start it again."); return; }
            (path, type) = (stream.Path, stream.Direct ? "video/mp4" : "application/vnd.apple.mpegurl");
            about = new() { ["metadataType"] = 0, ["title"] = v.Title, ["subtitle"] = c.Asking ? $"Still watching? Press play to go on.{(v.Detail is null ? "" : $" {v.Detail}")}" : v.Detail };
            lock (c.Gate) c.Duration = stream.Duration;
        }
        else
        {
            lock (c.Gate) song = c.Songs[0];
            var (key, kind, why) = await Open(song, c.Gone.Token);
            if (key is null) { Failed(c, song, why!); return; }
            (path, type) = ($"/api/tv/{key}/song", kind);
            about = new() { ["metadataType"] = 3, ["title"] = song.Title, ["artist"] = song.Artist, ["albumName"] = song.Album };
        }
        if (Picture(c, c.Video?.Poster ?? song?.Cover) is { } picture) about["images"] = new JsonArray(new JsonObject { ["url"] = picture });
        CastLink link;
        string app, url;
        lock (c.Gate)
        {
            if (song is not null && c.Songs[0].Key != song.Key) return; // another one was picked meanwhile
            url = c.Url = c.Base + path;
            (link, app, c.Ours, c.State, c.Position, c.At) = (c.Link!, c.App, false, "opening", position, clock.GetUtcNow());
            (c.Heard, c.HeardTo, c.Counted) = (0, position, false);
        }
        var media = new JsonObject { ["contentId"] = url, ["contentType"] = type, ["streamType"] = "BUFFERED", ["metadata"] = about };
        if (type != "video/mp4" && song is null) (media["hlsSegmentFormat"], media["hlsVideoSegmentFormat"]) = ("ts", "mpeg2_ts");
        // the answer only says that it begins; Heard() gets what comes of it
        await link.Ask(CastLink.Media, app, new() { ["type"] = "LOAD", ["autoplay"] = play, ["currentTime"] = position, ["media"] = media }, Loading, c.Gone.Token);
    }

    /// <summary>The song's file and an address for it.</summary>
    private async Task<(string? Key, string Type, string? Why)> Open(CastSong song, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var (db, arr) = (scope.ServiceProvider.GetRequiredService<HuntarrDb>(), scope.ServiceProvider.GetRequiredService<ArrClientFactory>());
        if (await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == song.InstanceId && i.DeletedAt == null && i.App == ArrApp.Lidarr, ct) is not { } instance) return (null, "", "Its Lidarr is no longer set up.");
        try
        {
            var opened = await speaker.Open(arr.Create(instance, await db.GeneralSettings.SingleAsync(ct)), song.TrackFileId, scope.ServiceProvider.GetRequiredService<LightSongs>(), scope.ServiceProvider.GetRequiredService<Ffmpeg>(), ct);
            return (opened.Key, opened.Type, opened.Gone is null ? "It isn't an audio file RnHuntarr can play." : UserAccess.FileGone);
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { return (null, "", ArrErrors.Describe(e, ArrApp.Lidarr)); }
    }

    /// <summary>A cover the page has shown is on the disk (LIB-45); the TV gets an address for that file.</summary>
    private string? Picture(Cast c, string? cover)
    {
        if (cover is null || Cover().Match(cover) is not { Success: true } m) return null;
        using var scope = scopes.CreateScope();
        return scope.ServiceProvider.GetRequiredService<CoverCache>().Kept(Guid.Parse(m.Groups[1].Value), (m.Groups[3].Success ? "360/" : "") + m.Groups[2].Value) is { } file
            ? $"{c.Base}/api/tv/{speaker.Add(file, file.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg")}/song" : null;
    }
    [GeneratedRegex(@"^/api/instances/([0-9a-fA-F-]{36})/cover/((?:[A-Za-z]+/)?\d+/[A-Za-z0-9-]+\.[a-z]+)(\?size=360)?$")]
    private static partial Regex Cover();

    /// <summary>What the TV says, in its order; never waits for it, as nothing else would be heard meanwhile.</summary>
    private void Heard(Cast c, string channel, JsonElement said)
    {
        var type = CastLink.Text(said, "type");
        if (channel == CastLink.Receiver && type == "RECEIVER_STATUS" && said.TryGetProperty("status", out var status))
        {
            var gone = false;
            lock (c.Gate)
            {
                if (status.TryGetProperty("volume", out var volume))
                {
                    c.Volume = CastLink.Text(volume, "controlType") != "fixed" && volume.TryGetProperty("level", out var level) && level.TryGetDouble(out var l) ? l : null;
                    c.Muted = volume.TryGetProperty("muted", out var muted) && muted.ValueKind == JsonValueKind.True;
                }
                gone = c.Session.Length > 0 && (Running(said) is not { } app || CastLink.Text(app, "sessionId") != c.Session);
            }
            if (gone) _ = End(c, "stopped", null, stop: _ => false); // on the TV, or something else plays there now
        }
        if (channel == CastLink.Media && type is "LOAD_FAILED" or "INVALID_REQUEST")
        {
            string? refused;
            lock (c.Gate) refused = c.State == "opening" && (type == "LOAD_FAILED" || !c.Ours) ? c.Url : null; // else it is about a command
            if (refused is not null) Refused(c, refused);
        }
        if (channel != CastLink.Media || type != "MEDIA_STATUS" || !said.TryGetProperty("status", out var all) || all.ValueKind != JsonValueKind.Array) return;
        foreach (var s in all.EnumerateArray())
        {
            string? url = null;
            Action? then = null;
            lock (c.Gate)
            {
                if (!s.TryGetProperty("mediaSessionId", out var m) || !m.TryGetInt32(out var id)) continue;
                var media = s.TryGetProperty("media", out var about) ? about : default;
                var content = CastLink.Text(media, "contentId");
                if (!c.Ours)
                {
                    if (content != c.Url || c.Url.Length == 0) continue; // still about the one before
                    (c.Ours, c.Media) = (true, id);
                }
                else if (id != c.Media)
                {
                    if (id > c.Media && content is not null) then = () => _ = End(c, "stopped", null, stop: _ => false); // another app sent it something
                    goto Said;
                }
                var state = CastLink.Text(s, "playerState");
                var why = CastLink.Text(s, "idleReason");
                if (state == "IDLE" && why is null) continue; // it loads
                // until it plays it says that it is at 0
                if ((c.State != "opening" || state is "PLAYING" or "PAUSED") && s.TryGetProperty("currentTime", out var t) && t.TryGetDouble(out var at) && double.IsFinite(at))
                {
                    // PLAY-29: a jump isn't listening
                    if (at - c.HeardTo is > 0 and var step && step < (clock.GetUtcNow() - c.At).TotalSeconds + 2) c.Heard += step;
                    (c.Position, c.At, c.HeardTo) = (at, clock.GetUtcNow(), at);
                }
                if (c.Video is null && media.ValueKind == JsonValueKind.Object && media.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number) c.Duration = d.GetDouble();
                if (state == "PLAYING") c.Failures = 0;
                if (state == "PLAYING" && c.Asking || state == "PAUSED" && c.State == "playing") (c.Alone, c.Asking) = (0, false); // somebody is there, perhaps with the TV's own remote
                c.State = state switch { "PLAYING" => "playing", "PAUSED" => "paused", "BUFFERING" or "LOADING" when c.State != "opening" => "waiting", _ => c.State };
                if (state != "IDLE") goto Said;
                (c.Ours, url) = (false, c.Url); // that is all for this one
                then = why switch
                {
                    "FINISHED" => () => _ = Finished(c),
                    "ERROR" => () => Refused(c, url),
                    "INTERRUPTED" => null, // by the next song, or by another app: that one says so itself
                    _ => () => _ = End(c, "stopped", null),
                };
            }
        Said:
            then?.Invoke();
        }
    }

    private async Task Finished(Cast c)
    {
        if (c.Video is { } v)
        {
            bool auto, over, ask;
            lock (c.Gate)
            {
                (auto, over) = (c.Wants.AutoNext, c.SleepEnd || c.SleepAt <= clock.GetUtcNow());
                (c.State, c.Position, c.At) = ("opening", c.Duration, clock.GetUtcNow()); // WATCH-06: watched
                ask = c.Alone >= Unattended;
                c.Alone++;
            }
            try
            {
                var (any, why) = over ? default : await GoOn(c, v, auto, ask);
                if (!any) await End(c, "finished", null);
                else if (why is not null) await End(c, "failed", $"The next one doesn't start: {why}");
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (c.Over is null) log.LogWarning(e, "{Device} can't go on", c.Device.Name);
                await End(c, "finished", null);
            }
            return;
        }
        await Listened(c);
        lock (c.Gate)
        {
            var done = c.Songs[0];
            if (c.Repeat != "one") c.Songs = [.. c.Songs[1..], .. c.Repeat == "all" ? [done] : Array.Empty<CastSong>()];
            (c.State, c.Position, c.Duration) = ("opening", 0, 0);
        }
        if (c.Songs.Count == 0) await End(c, "finished", null);
        else await Do(c, () => Load(c, 0));
    }

    /// <summary>WATCH-42: the intro or recap that is next to skip itself, and how long until then.</summary>
    private (SkipPart Part, double In)? Skipping(Cast c)
    {
        lock (c.Gate)
        {
            if (!c.Wants.AutoSkip || c is not { State: "playing", Over: null, Video: { } v }) return null;
            var at = PositionOf(c);
            return v.Skips.Where(p => p.Kind != "credits" && p.To - 1 > at && !c.Passed.Contains(p.From)).OrderBy(p => p.From).Select(p => ((SkipPart, double)?)(p, p.From - at)).FirstOrDefault();
        }
    }

    /// <summary>The TV can't play it: when it never even asked for it, the address is wrong.</summary>
    private void Refused(Cast c, string url)
    {
        CastSong? song;
        lock (c.Gate)
        {
            if (url.Length == 0 || c.Url != url || c.Over is not null) return;
            song = c.Songs.FirstOrDefault();
            c.Url = ""; // it says so twice
        }
        var asked = _fetched.ContainsKey(url.Split('/')[^2]);
        log.LogWarning("{Device} can't play {Address}: {Reason}", c.Device.Name, c.Base, asked ? "it doesn't take the file" : "it never asked for it");
        if (!asked) _ = End(c, "failed", $"{c.Device.Name} can't reach RnHuntarr at {c.Base}. Someone who can change the settings can enter another address under Settings, “Address for TVs”.");
        else if (song is null) _ = End(c, "failed", $"{c.Device.Name} can't play this video.");
        else Failed(c, song, $"{c.Device.Name} can't play it.");
    }

    /// <summary>PLAY-28: on to the next song, unless several in a row don't play.</summary>
    private void Failed(Cast c, CastSong song, string why)
    {
        bool on;
        lock (c.Gate)
        {
            if (c.Songs.FirstOrDefault()?.Key != song.Key) return;
            on = ++c.Failures < MaxFailures && c.Songs.Count > 1;
            if (on) (c.Songs, c.State) = (c.Songs[1..], "opening");
        }
        log.LogWarning("{Song} doesn't play on {Device}: {Reason}", song.Title, c.Device.Name, why);
        _ = on ? Task.Run(() => Do(c, () => Load(c, 0))) : End(c, "failed", $"{song.Title} doesn't play: {why}");
    }

    /// <summary>Looks how far it is, keeps the place, and connects again when the connection is lost.</summary>
    private async Task Follow(Cast c)
    {
        var (gone, lost, saved) = (c.Gone.Token, 0, clock.GetUtcNow());
        try
        {
            while (true)
            {
                CastLink link;
                string app;
                lock (c.Gate) (link, app) = (c.Link!, c.App);
                var wait = Skipping(c) is { } soon && soon.In < Look.TotalSeconds ? TimeSpan.FromSeconds(Math.Max(0.2, soon.In + 0.2)) : Look;
                await Task.WhenAny(Task.Delay(wait, clock, gone), link.Closed);
                gone.ThrowIfCancellationRequested();
                DateTimeOffset? sleep, asked;
                lock (c.Gate) (sleep, asked) = (c.SleepAt, c.Asking ? c.AskedAt : null);
                if (sleep <= clock.GetUtcNow() || asked + Patience <= clock.GetUtcNow()) { await End(c, "stopped", null); return; } // CAST-10, 11
                if (Skipping(c) is { In: <= 0, Part: var part })
                {
                    lock (c.Gate) c.Passed.Add(part.From);
                    await Do(c, () => link.Ask(CastLink.Media, app, new() { ["type"] = "SEEK", ["mediaSessionId"] = c.Media, ["currentTime"] = part.To }, Loading, gone));
                }
                if (c.Video is { } v) sessions.StillThere(v.Session); // also while it is paused
                if (link.Closed.IsCompleted)
                {
                    if (++lost > 5 || !await Again(c, gone))
                    {
                        if (lost <= 5) { await Task.Delay(TimeSpan.FromSeconds(3), clock, gone); continue; }
                        await End(c, "failed", $"The connection to {c.Device.Name} was lost.");
                        return;
                    }
                    lost = 0;
                    continue;
                }
                try { await link.Ask(CastLink.Media, app, new() { ["type"] = "GET_STATUS" }, Wait, gone); }
                catch (IOException) { continue; }
                await Listened(c);
                if (clock.GetUtcNow() - saved < TimeSpan.FromSeconds(9)) continue;
                saved = clock.GetUtcNow();
                if (await Save(c) is { } why) { await End(c, "failed", why); return; } // USERS-38
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            log.LogWarning(e, "Casting to {Device} failed", c.Device.Name);
            await End(c, "failed", "Something went wrong. The log says what.");
        }
    }

    private async Task<bool> Again(Cast c, CancellationToken ct)
    {
        CastLink? link = null;
        try
        {
            link = await CastLink.Open(c.Device.At, (channel, said) => Heard(c, channel, said), ct);
            await link.Ask(CastLink.Receiver, CastLink.Tv, new() { ["type"] = "GET_STATUS" }, Wait, ct); // Heard() ends it when its player is gone
            await link.Send(CastLink.Connection, c.App, new() { ["type"] = "CONNECT" }, ct);
            CastLink old;
            lock (c.Gate) (old, c.Link) = (c.Link!, link);
            await old.DisposeAsync();
            if (c.Over is not null) await link.DisposeAsync(); // it ended meanwhile
            return true;
        }
        catch (Exception e) when (e is IOException or SocketException)
        {
            if (link is not null) await link.DisposeAsync();
            return false;
        }
    }

    /// <summary>WATCH-06: the place in the video, as the player in the browser saves it. What to say when the account's time is over (USERS-38).</summary>
    private async Task<string?> Save(Cast c)
    {
        double at, duration;
        int user;
        CastVideo v;
        lock (c.Gate)
        {
            if (c.Video is null) return null;
            (v, user, at, duration) = (c.Video, c.User, PositionOf(c), c.Duration);
            if (duration <= 0 || Math.Abs(at - c.Saved) < 0.5 || at <= 0) return null;
            c.Saved = at;
            if (c.Traceless == user) return null;
        }
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            await WatchEndpoints.SavePlace(db, sessions, clock, user, v.InstanceId, v.ItemId, at, duration, null, default);
            var screen = await ScreenTime.Now(await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == user), db, clock, default);
            lock (c.Gate) if (c.User == user) c.Screen = screen;
            return screen.Why;
        }
        catch (Exception e) when (e is DbUpdateException or InvalidOperationException)
        {
            log.LogWarning("Can't save the place in {Title}: {Reason}", v.Title, e.Message);
            return null;
        }
    }

    /// <summary>PLAY-29: a song counts once 30 seconds of it were heard, or half of a short one.</summary>
    private Task Listened(Cast c)
    {
        CastSong? song;
        lock (c.Gate)
        {
            song = c.Songs.FirstOrDefault();
            if (song?.TrackId is null || c.Counted || c.Heard < Math.Min(30, (c.Duration > 0 ? c.Duration : 60) / 2)) return Task.CompletedTask;
            c.Counted = true;
            if (c.Traceless == c.User) return Task.CompletedTask;
        }
        using var scope = scopes.CreateScope();
        var (db, now) = (scope.ServiceProvider.GetRequiredService<HuntarrDb>(), clock.GetUtcNow().UtcDateTime);
        LikeEndpoints.CountPlay(db, clock, c.User, song.InstanceId, song.TrackId.Value, now);
        scope.ServiceProvider.GetRequiredService<ListenBrainzPlays>().Add(db, c.User, song.InstanceId, song.TrackId.Value, now);
        return Task.CompletedTask;
    }

    /// <param name="stop">Whether the TV's player is closed; yes when not given.</param>
    private async Task End(Cast c, string over, string? error, Func<Cast, bool>? stop = null)
    {
        CastLink link;
        string session;
        CastVideo? video;
        lock (c.Gate)
        {
            if (c.Over is not null) return;
            (video, c.Asking) = (c.Video, false);
            // the place first: PositionOf() stands still once it is over
            (c.Position, c.At) = (PositionOf(c), clock.GetUtcNow());
            (c.State, c.Over, c.Error, c.OverAt, link, session) = ("paused", over, error, clock.GetUtcNow(), c.Link!, c.Session);
        }
        await Task.Yield(); // it may be the connection's own reader that got here
        c.Gone.Cancel();
        log.LogInformation("{Device} is done: {How}", c.Device.Name, error ?? over);
        await Save(c);
        try { if (stop?.Invoke(c) != false && session.Length > 0) await link.Ask(CastLink.Receiver, CastLink.Tv, new() { ["type"] = "STOP", ["sessionId"] = session }, TimeSpan.FromSeconds(3)); }
        catch (IOException) { } // it is off already
        await link.DisposeAsync();
        if (video is not null) sessions.End(video.Session);
        if (_casts.Values.All(o => o.Over is not null)) _fetched.Clear();
    }

    /// <summary>A TV asked for this address.</summary>
    public void Fetched(string key) { if (!_casts.IsEmpty) _fetched[key] = true; }

    public async ValueTask DisposeAsync()
    {
        // what they play comes from here, so it would stop anyway
        await Task.WhenAll(_casts.Values.Select(c => End(c, "stopped", null)));
    }
}
