using System.Buffers.Binary;
using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;
using RnHuntarr.Notify;
using RnHuntarr.Subtitles;
using RnHuntarr.Transcode;

namespace RnHuntarr.Watch;

/// <summary>MEDIA-74: makes the MP4s for phones, one at a time, and keeps them under CONFIG_DIR/phone-videos for <see cref="Kept"/>.</summary>
public sealed class PhoneVideos(IServiceScopeFactory scopes, Ffmpeg ffmpeg, WatchSessions sessions, WebPush push, AppPaths paths, TimeProvider clock, ILogger<PhoneVideos> log) : BackgroundService
{
    /// <summary>The sizes to choose from, less than the player's: they have to fit on a phone. The UI's estimate has the same numbers (lib/phoneVideos).</summary>
    public static readonly WatchPlan.Quality[] Sizes = [new(1280, 720, 2500), new(854, 480, 1000)];
    public const int SoundKbits = 128;
    public static readonly TimeSpan Kept = TimeSpan.FromDays(3);
    /// <summary>How many of an account can wait, and how much all of them may take.</summary>
    public const int MostWaiting = 50;
    public const long Most = 30_000_000_000;
    private const long LeaveFree = 2_000_000_000;

    private readonly SemaphoreSlim _wake = new(0);
    /// <summary>Held while files and the rows that name them change together.</summary>
    public readonly SemaphoreSlim Files = new(1, 1);
    private volatile Making? _now;
    private sealed record Making(string Key, CancellationTokenSource Stop) { public double Progress; }

    public string Folder => Path.Combine(paths.ConfigDir, "phone-videos");
    public string FileOf(string key) => Path.Combine(Folder, key + ".mp4");
    /// <summary>How far one is, 0 to 1; null: it isn't being made.</summary>
    public double? Progress(string key) => _now is { } now && now.Key == key ? now.Progress : null;
    public void Wake() => _wake.Release();

    public static string KeyOf(FileInfo file, int height, int? track) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|{height}|{track}")))[..32];

    /// <summary>The picture can stay as it is: every phone plays it, and it is no larger than asked for.</summary>
    public static bool KeepsPicture(MediaProbe probe, long length, WatchPlan.Quality size) =>
        probe.Video is { Codec: "h264", PixelFormat: "yuv420p", FieldOrder: null or "progressive" or "unknown", PixelShape: null or "1:1" or "0:1", Width: > 0 } v
        && v.Width <= size.Width && v.Height <= size.Height && probe.Duration > 0 && length * 8 / probe.Duration / 1000 <= size.Kbits * 1.25;

    /// <summary>The most bytes it can take.</summary>
    public static long Estimate(MediaProbe probe, long length, WatchPlan.Quality size)
    {
        var most = (long)((size.Kbits + SoundKbits) * 125 * probe.Duration);
        return KeepsPicture(probe, length, size) ? Math.Min(length, most) : most;
    }

    /// <param name="encoder">Null: the picture stays as it is.</param>
    /// <param name="subtitles">Text ones; each with the file to read it from.</param>
    public static List<string> Arguments(string path, MediaProbe probe, string output, WatchPlan.Quality size, string? encoder, IReadOnlyList<WatchSubtitle> subtitles, int threads)
    {
        var video = probe.Video ?? throw new ArgumentException("No video stream.", nameof(probe));
        var n = threads.ToString(CultureInfo.InvariantCulture);
        var beside = subtitles.Where(s => s.Stream is null).ToList();
        List<string> args = ["-v", "error", "-nostdin", "-y", "-threads", n, "-i", $"file:{path}", .. beside.SelectMany(s => new[] { "-i", $"file:{s.File}" }), "-map", $"0:{video.Index}"];
        if (probe.Audio is { } audio) args.AddRange(["-map", $"0:{audio.Index}"]);
        foreach (var s in subtitles) args.AddRange(["-map", s.Stream is { } stream ? $"0:{stream}" : $"{beside.IndexOf(s) + 1}:0"]);
        args.AddRange(encoder is null ? ["-c:v", "copy"]
            : ["-vf", WatchPlan.Filters(video, size.Width, size.Height), .. WatchPlan.Encoder(encoder, size), "-maxrate", $"{size.Kbits}k", "-bufsize", $"{size.Kbits * 2}k", "-threads", n]);
        args.AddRange(["-c:a", "aac", "-ac", "2", "-b:a", $"{SoundKbits}k", "-disposition:v:0", "default"]);
        if (probe.Audio is not null) args.AddRange(["-disposition:a:0", "default"]);
        if (subtitles.Count > 0) args.AddRange(["-c:s", "mov_text"]);
        foreach (var (s, i) in subtitles.Select((s, i) => (s, i)))
        {
            args.AddRange([$"-disposition:s:{i}", s.Forced ? "forced" : "0"]);
            if (s.Language is { } code) args.AddRange([$"-metadata:s:s:{i}", $"language={CultureInfo.GetCultureInfo(code).ThreeLetterISOLanguageName}"]);
        }
        // the index in front, so it plays while it is still coming in
        args.AddRange(["-max_muxing_queue_size", "4096", "-movflags", "+faststart", "-f", "mp4", $"file:{output}"]);
        return args;
    }

    /// <summary>ffmpeg marks an MP4's first subtitle as on, whatever it is told, and players then show it: in whatever language it is. This clears that mark.</summary>
    public static void SubtitlesOff(Stream mp4)
    {
        foreach (var moov in Boxes(mp4, 0, mp4.Length).Where(b => b.Type == "moov").ToList())
            foreach (var trak in Boxes(mp4, moov.Start, moov.End).Where(b => b.Type == "trak").ToList())
            {
                var parts = Boxes(mp4, trak.Start, trak.End).ToList();
                var kind = parts.Where(b => b.Type == "mdia").SelectMany(b => Boxes(mp4, b.Start, b.End).ToList()).FirstOrDefault(b => b.Type == "hdlr");
                if (kind.Type is null || Read(mp4, kind.Start + 8, 4) is not { } name || Encoding.ASCII.GetString(name) is not ("sbtl" or "text" or "subt")) continue;
                foreach (var head in parts.Where(b => b.Type == "tkhd"))
                {
                    var flags = Read(mp4, head.Start + 3, 1)![0]; // the lowest bit: this track is on
                    mp4.Position = head.Start + 3;
                    mp4.WriteByte((byte)(flags & ~1));
                }
            }
    }

    /// <summary>MEDIA-75: an MP4's subtitles as WebVTT, all in one pass over the file.</summary>
    public async Task<List<PhoneSubtitleOut>> Subtitles(string mp4, CancellationToken ct)
    {
        var all = WatchSubtitle.Of(mp4, await ffmpeg.Probe(mp4, ct), []);
        if (all.Count == 0) return [];
        var dir = Directory.CreateTempSubdirectory("rnh-subtitles-").FullName;
        try
        {
            string At(int i) => Path.Combine(dir, $"{i}.vtt");
            await ffmpeg.Encode(["-v", "error", "-nostdin", "-i", $"file:{mp4}", .. all.SelectMany((s, i) => new[] { "-map", $"0:{s.Stream}", "-f", "webvtt", $"file:{At(i)}" })], null, ct);
            var made = new List<PhoneSubtitleOut>();
            foreach (var (s, i) in all.Select((s, i) => (s, i))) made.Add(new(s.Language, s.Label, s.Forced, s.Sdh, await File.ReadAllTextAsync(At(i), ct)));
            return made;
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static byte[]? Read(Stream file, long at, int count)
    {
        var bytes = new byte[count];
        file.Position = at;
        return file.ReadAtLeast(bytes, count, throwOnEndOfStream: false) == count ? bytes : null;
    }

    /// <summary>An MP4 is boxes in boxes: each its length, its name and what is in it (Start to End).</summary>
    private static IEnumerable<(string Type, long Start, long End)> Boxes(Stream file, long from, long to)
    {
        while (from + 8 <= to && Read(file, from, 8) is { } head)
        {
            var (size, body) = ((long)BinaryPrimitives.ReadUInt32BigEndian(head), from + 8);
            if (size == 1 && Read(file, body, 8) is { } large) (size, body) = ((long)BinaryPrimitives.ReadUInt64BigEndian(large), body + 8);
            if (size == 0) size = to - from; // up to the end
            if (size < body - from || size > to - from) yield break; // not an MP4 after all
            yield return (Encoding.ASCII.GetString(head, 4, 4), body, from + size);
            from += size;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var more = false;
            try
            {
                using (var scope = scopes.CreateScope()) await Tidy(scope.ServiceProvider.GetRequiredService<HuntarrDb>(), ct);
                more = await Next(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e) { log.LogError(e, "Making videos for phones failed"); }
            try { if (!more) await _wake.WaitAsync(TimeSpan.FromHours(1), ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Makes the one that waits longest. False: none does.</summary>
    private async Task<bool> Next(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        if (await db.PhoneVideos.AsNoTracking().Where(v => v.ReadyAt == null && v.Error == null).OrderBy(v => v.Id).FirstOrDefaultAsync(ct) is not { } wanted) return false;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var making = _now = new(wanted.Key, stop);
        string? error = null;
        try
        {
            // removed between reading it and now: Tidy, which stops it, didn't know of it yet
            if (!await db.PhoneVideos.AnyAsync(v => v.Key == wanted.Key, ct)) return true;
            if (!File.Exists(FileOf(wanted.Key))) await Make(wanted, making, stop.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return true; } // nobody wants it any more
        catch (Win32Exception) { error = "ffmpeg isn't installed. RnHuntarr's Docker image has it."; }
        catch (EncodeException e)
        {
            log.LogWarning("Can't make {File} for a phone: {Error}", Path.GetFileName(wanted.Path), e.Message);
            error = "The server couldn't convert this video."; // users see it too, and ffmpeg's words can name folders
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogWarning("Can't make {File} for a phone: {Error}", Path.GetFileName(wanted.Path), e.Message);
            error = e is NoRoom ? e.Message : "The server couldn't read this video or keep the smaller one.";
        }
        finally { _now = null; }

        List<int> users;
        await Files.WaitAsync(ct);
        try
        {
            var rows = await db.PhoneVideos.Where(v => v.Key == wanted.Key && v.ReadyAt == null && v.Error == null).ToListAsync(ct);
            foreach (var row in rows)
                if (error is not null) row.Error = error;
                else (row.ReadyAt, row.Size) = (clock.GetUtcNow().UtcDateTime, new FileInfo(FileOf(wanted.Key)).Length);
            await db.SaveChangesAsync(ct);
            users = [.. rows.Select(r => r.UserId).Distinct()];
        }
        finally { Files.Release(); }
        foreach (var user in users) await Tell(db, user, ct);
        return true;
    }

    private sealed class NoRoom() : IOException("The server has too little free disk space for it.");

    private async Task Make(PhoneVideo wanted, Making making, CancellationToken ct)
    {
        Directory.CreateDirectory(Folder);
        if (new DriveInfo(Folder).AvailableFreeSpace < wanted.Size + LeaveFree) throw new NoRoom();
        var (size, output) = (Sizes.First(s => s.Height == wanted.Height), FileOf(wanted.Key));
        var temp = $"{output}.tmp";
        var copies = new List<string>();
        try
        {
            var probe = await ffmpeg.Probe(wanted.Path, ct) with { Track = wanted.Track };
            List<WatchSubtitle> subtitles = [];
            foreach (var s in WatchSubtitle.Of(wanted.Path, probe, SubtitleFiles.In(Path.GetDirectoryName(wanted.Path)!) ?? []).Where(s => !s.Picture))
            {
                if (s.Stream is not null) { subtitles.Add(s); continue; }
                // a file beside the video can be in any encoding; ffmpeg gets it in UTF-8
                var copy = $"{temp}.{copies.Count}{Path.GetExtension(s.File).ToLowerInvariant()}";
                copies.Add(copy);
                await File.WriteAllTextAsync(copy, SubtitleFiles.Decode(await File.ReadAllBytesAsync(s.File, ct), s.Language ?? "en"), ct);
                subtitles.Add(s with { File = copy });
            }
            var encoder = KeepsPicture(probe, new FileInfo(wanted.Path).Length, size) ? null : await sessions.Encoder.WaitAsync(ct);
            // half of the processor: someone may be watching meanwhile
            var threads = Math.Max(1, Environment.ProcessorCount / 2);
            var some = subtitles.Count > 0;
            List<(string? Encoder, bool Subtitles)> ways = [.. new (string?, bool)[] { (encoder, some), (WatchPlan.Cpu, some), (WatchPlan.Cpu, false) }.Distinct()];
            foreach (var (with, text) in ways)
            {
                try
                {
                    making.Progress = 0;
                    await ffmpeg.Encode(Arguments(wanted.Path, probe, temp, size, with, text ? subtitles : [], threads),
                        t => { if (probe.Duration > 0) making.Progress = Math.Clamp(t.TotalSeconds / probe.Duration, 0, 1); }, ct);
                    break;
                }
                // what a GPU, or a subtitle, doesn't take shows at once; one that breaks far in would take as long again
                catch (EncodeException e) when ((with, text) != ways[^1] && making.Progress < 0.05)
                {
                    log.LogInformation("Making {File} for a phone another way: {Error}", Path.GetFileName(wanted.Path), e.Message);
                }
            }
            await using (var made = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite)) SubtitlesOff(made);
            File.Move(temp, output, overwrite: true);
            log.LogInformation("Made {File} for a phone ({Height}p)", Path.GetFileName(wanted.Path), wanted.Height);
        }
        finally
        {
            foreach (var f in copies.Append(temp))
                try { File.Delete(f); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Tidy tries again
        }
    }

    /// <summary>One message once all that an account asked for is done.</summary>
    private async Task Tell(HuntarrDb db, int user, CancellationToken ct)
    {
        if (await db.PhoneVideos.AnyAsync(v => v.UserId == user && v.ReadyAt == null && v.Error == null, ct)) return;
        var news = await db.PhoneVideos.Where(v => v.UserId == user && !v.Told).ToListAsync(ct);
        foreach (var v in news) v.Told = true;
        await db.SaveChangesAsync(ct);
        var (ready, failed) = (news.Where(v => v.Error is null).ToList(), news.Where(v => v.Error is not null).ToList());
        var not = failed.Count == 0 ? "" : $" {failed.Count} couldn't be made.";
        if (ready.Count > 0) push.Send(PushKinds.Downloads, user, ready.Count == 1 ? $"{ready[0].Title} is ready to save" : $"{ready.Count} videos are ready to save", $"{(ready.Count == 1 ? "It is" : "They are")} kept for {Kept.Days} days.{not}", "/media/downloads");
        else if (failed.Count > 0) push.Send(PushKinds.Downloads, user, failed.Count == 1 ? $"{failed[0].Title} couldn't be made for your phone" : $"{failed.Count} videos couldn't be made for your phone", failed[0].Error!, "/media/downloads");
    }

    /// <summary>Forgets those kept long enough, deletes the files nobody has any more, and stops making one nobody wants.</summary>
    public async Task Tidy(HuntarrDb db, CancellationToken ct)
    {
        await Files.WaitAsync(ct);
        try
        {
            var before = clock.GetUtcNow().UtcDateTime - Kept;
            await db.PhoneVideos.Where(v => v.ReadyAt < before || v.Error != null && v.CreatedAt < before).ExecuteDeleteAsync(ct);
            var wanted = (await db.PhoneVideos.Select(v => v.Key).ToListAsync(ct)).ToHashSet();
            var now = _now;
            if (now is not null && !wanted.Contains(now.Key))
                try { now.Stop.Cancel(); }
                catch (ObjectDisposedException) { } // just done
            if (!Directory.Exists(Folder)) return;
            foreach (var file in Directory.EnumerateFiles(Folder))
            {
                var (name, key) = (Path.GetFileName(file), Path.GetFileName(file).Split('.')[0]);
                if (key == now?.Key || wanted.Contains(key) && name == key + ".mp4") continue;
                try { File.Delete(file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // being sent; next time
            }
        }
        finally { Files.Release(); }
    }
}
