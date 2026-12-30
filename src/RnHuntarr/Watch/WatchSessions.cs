using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using RnHuntarr.Subtitles;
using RnHuntarr.Transcode;

namespace RnHuntarr.Watch;

public enum SegmentState { Ready, Unknown, PastEnd, Failed, Late }

/// <summary>WATCH-10..13: the streams being watched. Each converted one has at most one ffmpeg, writing segments a little ahead of the viewer.</summary>
public sealed class WatchSessions : IDisposable
{
    public const int MaxConverting = 3;
    public static readonly TimeSpan IdleEnd = TimeSpan.FromMinutes(30);
    /// <summary>At the limit, a stream nobody has asked anything of for this long makes room: its player gets a new one if it goes on.</summary>
    public static readonly TimeSpan MayReplace = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SegmentWait = TimeSpan.FromSeconds(30);

    /// <summary>WATCH-06: the show and episodes of the files played, by instance and episode, so saving a place doesn't ask Sonarr each time.</summary>
    public readonly ConcurrentDictionary<(Guid Instance, int Episode), (int Series, List<int> Ids)> Items = new();

    /// <summary>USERS-35: what each account plays. A player saves its place every 10 s while it plays, so one that is silent for longer has paused or closed.</summary>
    public sealed record Playing(string Title, DateTimeOffset At, double Position = 0, double Duration = 0);
    public static readonly TimeSpan Silent = TimeSpan.FromSeconds(45);
    private readonly ConcurrentDictionary<(int User, Guid Instance, int Item), Playing> _playing = new();

    public void Opened(int user, Guid instance, int item, string title)
    {
        var now = _clock.GetUtcNow();
        foreach (var (key, old) in _playing) if (now - old.At > IdleEnd) _playing.TryRemove(key, out _);
        _playing[(user, instance, item)] = new(title, now);
    }
    public void Reached(int user, Guid instance, int item, double position, double duration)
    {
        if (_playing.TryGetValue((user, instance, item), out var p)) _playing[(user, instance, item)] = p with { At = _clock.GetUtcNow(), Position = position, Duration = duration };
    }
    private long _onPlex; // when a video was last seen playing there, in ticks
    /// <summary>PLEX-19: someone watches on Plex now.</summary>
    public void WatchedOnPlex() => Interlocked.Exchange(ref _onPlex, _clock.GetUtcNow().UtcTicks);
    /// <summary>ENC-47: someone watches, here or on Plex, or did a moment ago: a pause or the next episode isn't the end.</summary>
    public bool Watched(TimeSpan ago)
    {
        var since = _clock.GetUtcNow() - Silent - ago;
        return Interlocked.Read(ref _onPlex) >= since.UtcTicks || _playing.Values.Any(p => p.At >= since);
    }
    /// <summary>WATCH-45</summary>
    public string? TitleOf(int user, Guid instance, int item) => _playing.GetValueOrDefault((user, instance, item))?.Title;
    public ILookup<int, Playing> Now()
    {
        var now = _clock.GetUtcNow();
        return _playing.Where(p => now - p.Value.At <= Silent).ToLookup(p => p.Key.User, p => p.Value);
    }

    private readonly ConcurrentDictionary<Guid, Stream> _streams = new();
    private readonly Lock _adding = new();
    private readonly Ffmpeg _ffmpeg;
    private readonly TimeProvider _clock;
    private readonly ILogger<WatchSessions> _log;
    private readonly string _root;
    private readonly Lazy<Task<string>> _encoder;

    /// <summary>WATCH-14: what videos are converted with here.</summary>
    public Task<string> Encoder => _encoder.Value;

    public WatchSessions(Ffmpeg ffmpeg, TimeProvider clock, AppPaths paths, ILogger<WatchSessions> log)
    {
        (_ffmpeg, _clock, _log) = (ffmpeg, clock, log);
        _encoder = new(FindEncoder);
        // one folder per config folder, so two RnHuntarrs on a machine don't empty each other's
        _root = Path.Combine(Path.GetTempPath(), "rn-huntarr-watch", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(paths.ConfigDir)))[..16]);
        Remove(_root); // WATCH-12: left by a crash
    }

    private sealed class Stream(string path, MediaProbe probe, string? folder, IReadOnlyList<WatchSubtitle> subtitles, int? burn, double[]? cuts, Func<List<WatchSubtitle>>? look, WatchPlan.Quality? quality, DateTimeOffset now)
    {
        /// <summary>WATCH-22: where the segments start when the picture is kept as it is; null: converted, a segment every 4 s.</summary>
        public readonly double[]? Cuts = cuts;
        public int Count => Cuts?.Length ?? WatchPlan.Segments(Probe.Duration);
        // repackaging is quick to start again, and a film's own picture can be big
        public int MaxAhead => Cuts is null ? WatchPlan.MaxAhead : Big ? 6 : 12;
        public int MinAhead => Cuts is null ? WatchPlan.MinAhead : Big ? 3 : 5;
        private bool Big => Probe.Video is { Width: > 1920 }; // WATCH-26: 40 MB and more a segment
        public int KeepBehind => Cuts is null ? WatchPlan.KeepBehind : 4;
        public readonly Func<List<WatchSubtitle>>? Look = look;
        public volatile IReadOnlyList<WatchSubtitle> Subtitles = subtitles; // replaced whole, under Gate
        public readonly int? Burn = burn;
        public readonly WatchPlan.Quality? Quality = quality;
        public string? Tv { get; init; } // WATCH-58: the key in the address a TV gets
        public (string Text, double Late)? Words { get; init; } // WATCH-58: drawn into the picture
        public readonly CancellationTokenSource Gone = new(); // the stream ended
        public readonly Dictionary<string, Task<string>> Texts = []; // subtitles read, by key; guarded by Gate
        public readonly string Path = path;
        public readonly MediaProbe Probe = probe;
        public readonly string? Folder = folder; // null: direct
        public readonly Lock Gate = new(); // guards everything below
        public DateTimeOffset Used = now;
        public IFfmpegRun? Run;
        public string? Encoder; // null: nothing converted yet
        public int Runs, Head = -1, Wanted; // Head: the last whole segment of the current folder, whose segments follow one another
        public int Kept; // the first segment that isn't deleted
        public bool Finished, Ended;
        public bool Misplaced; // WATCH-22: ffmpeg didn't cut where the file's index said
        public string RunFolder => System.IO.Path.Combine(Folder!, Runs.ToString(CultureInfo.InvariantCulture));
        public string File(int n) => System.IO.Path.Combine(RunFolder, $"{n}.ts");
    }

    /// <summary>Starts a stream; null when <see cref="MaxConverting"/> others are converting. Nothing is converted until a segment is asked for.</summary>
    /// <param name="look">WATCH-25: reads the subtitles again.</param>
    public Guid? Add(string path, MediaProbe probe, bool direct, IReadOnlyList<WatchSubtitle>? subtitles = null, int? burn = null, double[]? cuts = null, Func<List<WatchSubtitle>>? look = null,
        WatchPlan.Quality? quality = null, string? tv = null, (string Text, double Late)? words = null)
    {
        var id = Guid.NewGuid();
        lock (_adding)
        {
            var now = _clock.GetUtcNow();
            var converting = _streams.Where(s => s.Value.Folder is not null).OrderBy(s => s.Value.Used).ToList();
            if (!direct && converting.Count >= MaxConverting)
            {
                if (now - converting[0].Value.Used < MayReplace) return null;
                End(converting[0].Key);
            }
            _streams[id] = new(path, probe, direct ? null : Path.Combine(_root, id.ToString("N")), subtitles ?? [], burn, cuts, look, quality, now) { Tv = tv, Words = words };
            if (tv is not null) _tvs[tv] = id;
        }
        _ = Tend(id);
        return id;
    }

    private readonly ConcurrentDictionary<string, Guid> _tvs = new();
    /// <summary>WATCH-58: the stream a TV may fetch with this key: it can't sign in. As long as the stream lasts.</summary>
    public Guid? OfTv(string key) => _tvs.TryGetValue(key, out var id) ? id : null;

    /// <summary>CAST-03: where a TV fetches this stream; null when it isn't one for a TV, or is over.</summary>
    public (string Path, bool Direct, double Duration)? ForTv(Guid id) => Use(id) is { Tv: { } key } s ? ($"/api/tv/{key}/{(s.Folder is null ? "video.mp4" : "index.m3u8")}", s.Folder is null, s.Probe.Duration) : null;

    private readonly ConcurrentDictionary<Guid, Cast.CastVideo> _shown = new();
    /// <summary>CAST-10: what a TV's stream is of, as the server knows it: a request only names the stream.</summary>
    public void Shows(Cast.CastVideo video) => _shown[video.Session] = video;
    public Cast.CastVideo? Shown(Guid id) => _shown.GetValueOrDefault(id);

    /// <summary>CAST-03: it plays, or is paused, on a TV.</summary>
    public void StillThere(Guid id) => Use(id);

    /// <summary>WATCH-58: a text subtitle as WebVTT, for a stream that isn't there yet.</summary>
    public Task<string> Words(WatchSubtitle track, CancellationToken ct) => Read(track, ct);

    /// <summary>MEDIA-15: whether an ffmpeg is converting for a player right now.</summary>
    public bool Converting => _streams.Values.Any(s => { lock (s.Gate) return s.Run is { Exited.IsCompleted: false }; });

    /// <summary>WATCH-02: the file of a direct stream.</summary>
    public string? DirectFile(Guid id) => Use(id) is { Folder: null } s ? s.Path : null;

    /// <summary>WATCH-38: what a stream plays, to take a picture from.</summary>
    public (string Path, MediaProbe Probe)? Source(Guid id) => Use(id) is { } s ? (s.Path, s.Probe) : null;

    public string? Playlist(Guid id) => Use(id) is { Folder: not null } s ? WatchPlan.Playlist(s.Probe.Duration, s.Cuts) : null;

    private Stream? Use(Guid id)
    {
        if (!_streams.TryGetValue(id, out var s)) return null;
        lock (s.Gate) s.Used = _clock.GetUtcNow();
        return s;
    }

    /// <summary>WATCH-25: the subtitles, with files that came beside the video since. Those known keep their keys: one may be showing.</summary>
    public IReadOnlyList<WatchSubtitle>? LookAgain(Guid id)
    {
        if (Use(id) is not { } s) return null;
        var now = s.Look?.Invoke() ?? [];
        lock (s.Gate)
        {
            var files = s.Subtitles.Count(t => t.Stream is null);
            return s.Subtitles = [.. s.Subtitles, .. now.Where(t => t.Stream is null && s.Subtitles.All(k => k.File != t.File)).Select((t, i) => t with { Key = $"f{files + i}" })];
        }
    }

    /// <summary>One of its text subtitles; null: it has none by that key, or the stream has ended.</summary>
    public WatchSubtitle? Written(Guid id, string key) => Use(id)?.Subtitles.FirstOrDefault(t => t.Key == key && !t.Picture);

    /// <summary>WATCH-15/18: one text subtitle as WebVTT, read once per stream: from inside a big file that can take a minute.</summary>
    public async Task<(SegmentState State, string? TextOrError)> Subtitle(Guid id, string key, CancellationToken ct)
    {
        if (Use(id) is not { } s || s.Subtitles.FirstOrDefault(t => t.Key == key && !t.Picture) is not { } track) return (SegmentState.Unknown, null);
        Task<string>? read;
        lock (s.Gate)
        {
            if (s.Ended) return (SegmentState.Unknown, null);
            if (!s.Texts.TryGetValue(key, out read) || read.IsFaulted) s.Texts[key] = read = Read(track, s.Gone.Token);
        }
        try { return (SegmentState.Ready, await read.WaitAsync(ct)); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (SegmentState.Unknown, null); }
        catch (Exception e) when (e is EncodeException or IOException or UnauthorizedAccessException)
        {
            _log.LogWarning("Can't read the subtitle {Label} of {File}: {Reason}", track.Label, Path.GetFileName(track.File), e.Message);
            return (SegmentState.Failed, e is EncodeException ? e.Message : "This subtitle file can't be read.");
        }
    }

    private async Task<string> Read(WatchSubtitle track, CancellationToken ct)
    {
        if (track.Stream is { } stream) return await _ffmpeg.WebVtt(track.File, stream, ct);
        // a file beside the video can be in any encoding; ffmpeg gets it in UTF-8
        var text = SubtitleFiles.Decode(await File.ReadAllBytesAsync(track.File, ct), track.Language ?? "en");
        var temp = Path.Combine(_root, $"{Guid.NewGuid():N}{Path.GetExtension(track.File).ToLowerInvariant()}");
        Directory.CreateDirectory(_root);
        try
        {
            await File.WriteAllTextAsync(temp, text, ct);
            return await _ffmpeg.WebVtt(temp, 0, ct);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>WATCH-11: segment <paramref name="n"/>, made now if it has to be.</summary>
    public async Task<(SegmentState State, string? PathOrError)> Segment(Guid id, int n, CancellationToken ct)
    {
        if (Use(id) is not { Folder: not null } s || n < 0 || n >= s.Count) return (SegmentState.Unknown, null);
        var encoder = s.Cuts is null ? await _encoder.Value.WaitAsync(ct) : null;
        int run;
        lock (s.Gate)
        {
            if (s.Ended) return (SegmentState.Unknown, null);
            s.Wanted = n;
            s.Encoder ??= encoder;
            LeftGpu(s);
            Advance(s);
            var made = n >= s.Kept && n <= s.Head;
            if (!made && s.Finished && n > s.Head) return (SegmentState.PastEnd, null);
            if (made)
            {
                if (s.Run is null && !s.Finished && s.Head - n < s.MinAhead) Start(s, s.Head + 1);
                return (SegmentState.Ready, s.File(n));
            }
            if (s.Run is null || n < s.Kept || n > s.Head + WatchPlan.WaitWithin) Start(s, n);
            run = s.Runs;
        }
        var until = _clock.GetUtcNow() + SegmentWait;
        while (true)
        {
            lock (s.Gate)
            {
                if (s.Ended) return (SegmentState.Unknown, null);
                if (s.Runs != run) return (SegmentState.Late, "Another place was asked for."); // a newer seek won
                if (LeftGpu(s)) Start(s, s.Head + 1);
                if (Settle(s) is { } error) return (SegmentState.Failed, error);
                if (n <= s.Head) return (SegmentState.Ready, s.File(n));
                if (s.Finished) return (SegmentState.PastEnd, null);
                s.Used = _clock.GetUtcNow();
            }
            if (_clock.GetUtcNow() > until) return (SegmentState.Late, "The server can't convert this video fast enough.");
            await Task.Delay(TimeSpan.FromMilliseconds(50), _clock, ct);
        }
    }

    /// <summary>Notes how far ffmpeg got: segments appear whole, one after another. Started past the picture's end it writes an empty one.</summary>
    private static void Advance(Stream s)
    {
        if (s.Cuts is { } cuts)
        {
            foreach (var (n, end) in Listed(Path.Combine(s.RunFolder, WatchPlan.KeepList)))
            {
                if (n != s.Head + 1 || s.Misplaced) continue;
                if (n + 1 < cuts.Length && Math.Abs(end - 1 - cuts[n + 1]) > 0.5) s.Misplaced = true; // later segments would be at the wrong place
                else s.Head++;
            }
            return;
        }
        while (new FileInfo(s.File(s.Head + 1)) is { Exists: true, Length: > 0 }) s.Head++;
    }

    /// <summary>WATCH-22: the whole segments ffmpeg lists, "5.ts,21.85,25.98", and when each ends.</summary>
    private static List<(int Number, double End)> Listed(string list)
    {
        try
        {
            using var file = new StreamReader(new FileStream(list, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return [.. file.ReadToEnd().Split('\n')[..^1].Select(l => l.TrimEnd('\r').Split(',')).Where(p => p.Length == 3)
                .Select(p => (int.Parse(Path.GetFileNameWithoutExtension(p[0]), CultureInfo.InvariantCulture), double.Parse(p[2], CultureInfo.InvariantCulture)))];
        }
        catch (IOException) { return []; } // not there yet
    }

    /// <summary>WATCH-14: the first GPU encoder that passes a test, else the CPU. Looked for once: a GPU doesn't come or go while we run.</summary>
    private async Task<string> FindEncoder()
    {
        foreach (var gpu in WatchPlan.Gpus)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10)); // a stuck driver
            try
            {
                await _ffmpeg.Encode(WatchPlan.Test(gpu), null, limit.Token);
                _log.LogInformation("Videos are converted for the player with {Encoder}.", gpu);
                return gpu;
            }
            catch (Exception e) when (e is EncodeException or OperationCanceledException or Win32Exception)
            {
                _log.LogDebug("{Encoder} can't be used: {Reason}", gpu, e.Message);
            }
        }
        _log.LogInformation("Videos are converted for the player with the CPU: no working NVIDIA or Intel encoder.");
        return WatchPlan.Cpu;
    }

    /// <summary>WATCH-14: when the GPU failed, the stream goes on with the CPU. The last segment is made again: ffmpeg cuts it short when it fails.</summary>
    private bool LeftGpu(Stream s)
    {
        if (s.Encoder is null or WatchPlan.Cpu || s.Run?.Exited is not { IsCompleted: true } exited || exited.GetAwaiter().GetResult() is not { Code: not 0, Error: var why }) return false;
        _log.LogWarning("Converting {File} with {Encoder} failed, going on with the CPU: {Error}", Path.GetFileName(s.Path), s.Encoder, why);
        (s.Encoder, s.Run) = (WatchPlan.Cpu, null);
        Advance(s);
        if (s.Head >= s.Kept)
            try { File.Delete(s.File(s.Head)); s.Head--; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // being sent, so the player has it already
        return true;
    }

    /// <summary>Notes an ffmpeg that ended by itself. Returns why, when it failed.</summary>
    private string? Settle(Stream s)
    {
        var ended = s.Run?.Exited is { IsCompleted: true } exited ? exited.GetAwaiter().GetResult() : ((int Code, string Error)?)null; // before Advance: its last segments count
        Advance(s);
        if (s.Misplaced)
        {
            _log.LogWarning("{File} can't be played with its own picture: its index doesn't match its key frames.", Path.GetFileName(s.Path));
            return "This video's index is wrong.";
        }
        if (ended is not { } e) return null;
        s.Run = null;
        if (e.Code == 0)
        {
            s.Finished = true;
            return null;
        }
        _log.LogWarning("Converting {File} to play it failed: {Error}", Path.GetFileName(s.Path), e.Error);
        return $"This video can't be converted: {e.Error}";
    }

    /// <summary>(Re)starts ffmpeg at a segment: on from the last one in the same folder, elsewhere in a new one.</summary>
    private void Start(Stream s, int n)
    {
        s.Run?.Kill();
        if (s.Runs == 0 || n != s.Head + 1)
        {
            if (s.Runs > 0) Remove(s.RunFolder); // what an open request still reads or ffmpeg still held goes with the stream
            s.Runs++;
            (s.Head, s.Kept, s.Finished) = (n - 1, n, false);
        }
        Directory.CreateDirectory(s.RunFolder);
        (string, double)? words = s.Words is { } w ? (System.IO.Path.Combine(s.Folder!, "words.vtt"), w.Late) : null;
        if (words is { } file && !File.Exists(file.Item1)) File.WriteAllText(file.Item1, s.Words!.Value.Text);
        s.Run = _ffmpeg.Start(s.Cuts is { } cuts ? WatchPlan.KeepArguments(s.Path, s.Probe, n, s.RunFolder, cuts)
            : WatchPlan.Arguments(s.Path, s.Probe, n, s.RunFolder, s.Burn, s.Encoder!, s.Quality, words));
    }

    /// <summary>Looks after a stream each second: holds ffmpeg when it is far ahead, deletes what was watched, and ends the stream when it's left alone.</summary>
    private async Task Tend(Guid id)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), _clock);
        while (await timer.WaitForNextTickAsync() && _streams.TryGetValue(id, out var s))
        {
            var idle = false;
            lock (s.Gate)
            {
                idle = _clock.GetUtcNow() - s.Used > IdleEnd;
                if (s.Ended || s.Folder is null || s.Runs == 0 || idle) { }
                else
                {
                    if (s.Run is null || !s.Run.Exited.IsCompleted) Advance(s); // an ended one is settled by the request that needs it
                    if (s.Run is not null && !s.Run.Exited.IsCompleted && s.Head - s.Wanted >= s.MaxAhead)
                    {
                        s.Run.Kill();
                        s.Run = null;
                    }
                    for (; s.Kept < s.Wanted - s.KeepBehind && s.Kept <= s.Head; s.Kept++)
                        try { File.Delete(s.File(s.Kept)); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // being sent: it goes with the stream
                }
            }
            if (idle) End(id);
        }
    }

    /// <summary>WATCH-13: stops the stream's ffmpeg and deletes its files.</summary>
    public bool End(Guid id)
    {
        if (!_streams.TryRemove(id, out var s)) return false;
        if (s.Tv is not null) _tvs.TryRemove(s.Tv, out _);
        _shown.TryRemove(id, out _);
        IFfmpegRun? run;
        lock (s.Gate) (run, s.Run, s.Ended) = (s.Run, null, true);
        run?.Kill();
        s.Gone.Cancel();
        if (s.Folder is not null) Remove(s.Folder);
        return true;
    }

    private void Remove(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log.LogWarning("Can't delete {Folder}: {Reason}", folder, e.Message); }
    }

    public void Dispose()
    {
        foreach (var id in _streams.Keys) End(id);
    }
}
