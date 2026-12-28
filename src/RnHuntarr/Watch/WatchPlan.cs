using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Watch;

/// <summary>One stream of a video file, as ffprobe reports it. DolbyVision (WATCH-28): what its picture is without Dolby Vision:
/// 1 or 6: HDR10, 2: SDR, 4: HLG, 0: nothing a browser shows right; null: it isn't Dolby Vision. Extra: a commentary or a description for the blind, not the film's own sound.</summary>
public sealed record MediaStream(int Index, string Type, string Codec, string? PixelFormat = null, string? Transfer = null, string? FieldOrder = null,
    bool Default = false, bool Picture = false, int Width = 0, int Height = 0, string? Language = null, string? Title = null, bool Forced = false, bool Sdh = false,
    string? PixelShape = null, int? DolbyVision = null, bool Extra = false);

/// <summary>A chapter, in seconds by the file's own clock.</summary>
public sealed record MediaChapter(double Start, double End, string? Title);

/// <summary>WATCH-29/30: a part to skip, in seconds; Kind: intro, recap or credits.</summary>
public sealed record SkipPart(string Kind, double From, double To);

/// <summary>What the player needs to know of a video file; Duration in seconds.</summary>
public sealed record MediaProbe(double Duration, List<MediaStream> Streams)
{
    /// <summary>The film itself, not a cover picture.</summary>
    public MediaStream? Video => Streams.FirstOrDefault(s => s.Type == "video" && !s.Picture);
    /// <summary>The time the file's own clock starts at; ffmpeg counts from there.</summary>
    public double Start { get; init; }
    public List<MediaChapter> Chapters { get; init; } = [];
    /// <summary>WATCH-21: the sound track chosen; null: the default one.</summary>
    public int? Track { get; init; }
    public MediaStream? Audio => Streams.FirstOrDefault(s => s.Type == "audio" && s.Index == Track) ?? DefaultAudio;
    /// <summary>The one a browser plays: it can't be told to play another.</summary>
    public MediaStream? DefaultAudio => Streams.FirstOrDefault(s => s.Type == "audio" && s.Default) ?? Streams.FirstOrDefault(s => s.Type == "audio");
}

/// <summary>WATCH-02/10/11: how a file is played: as it is, or converted by ffmpeg to HLS segments. No state, no files.</summary>
public static partial class WatchPlan
{
    public const int SegmentSeconds = 4;
    /// <summary>WATCH-11: ffmpeg stops this many segments ahead of the last one asked for (2 min), and goes on when this few are left (30 s).</summary>
    public const int MaxAhead = 30, MinAhead = 8;
    /// <summary>WATCH-12: segments kept behind the last one asked for (60 s).</summary>
    public const int KeepBehind = 15;
    /// <summary>WATCH-11: a segment this close after ffmpeg's last one is waited for; further away, restarting there is quicker.</summary>
    public const int WaitWithin = 3;
    /// <summary>WATCH-06: this much of an episode or movie, and it's watched.</summary>
    public const double WatchedAt = 0.9;

    /// <summary>WATCH-07: where to carry on from a saved place: a little before it, more after a day or longer, or the start when it's hardly begun (or past the end of a new file).</summary>
    public static double StartAt(double saved, double duration, TimeSpan since = default) => saved > 30 && saved < duration ? saved - (since >= TimeSpan.FromDays(1) ? 15 : 5) : 0;

    /// <summary>WATCH-29/30: the chapters named as an intro, a recap or credits; a file of several episodes has more than one of each.
    /// One longer than such a part lasts is likely a scene of the film, and "Credits" near the start are the opening ones.</summary>
    public static List<SkipPart> Skips(MediaProbe probe)
    {
        static string? Kind(MediaChapter c)
        {
            var (title, length) = (c.Title?.Trim() ?? "", c.End - c.Start);
            return length < 5 ? null
                : length <= 180 && IntroTitle().IsMatch(title) ? "intro"
                : length <= 180 && RecapTitle().IsMatch(title) ? "recap"
                : c.Start >= 300 && (length <= 180 && EndingTitle().IsMatch(title) || length <= 900 && CreditsTitle().IsMatch(title)) ? "credits" : null;
        }
        return [.. from c in probe.Chapters let kind = Kind(c) where kind is not null select new SkipPart(kind, Math.Max(0, c.Start - probe.Start), c.End - probe.Start)];
    }
    /// <summary>WATCH-40: the chapters to jump to; none when there is only one, which is the whole video.</summary>
    public static List<WatchEndpoints.ChapterOut> Chapters(MediaProbe probe) => probe.Chapters.Count < 2 ? []
        : [.. probe.Chapters.OrderBy(c => c.Start).Select(c => new WatchEndpoints.ChapterOut(Math.Max(0, c.Start - probe.Start), string.IsNullOrWhiteSpace(c.Title) ? null : c.Title.Trim()))];

    [GeneratedRegex(@"^(intro( start)?|op(ening)?( ?\d+)?|(opening|main|title) (credits|titles?|theme|song|sequence)|theme( song)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IntroTitle();
    [GeneratedRegex(@"^(recap( start)?|previously( on\b.*)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RecapTitle();
    [GeneratedRegex(@"^(outro|ending|ed)( ?\d+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EndingTitle();
    [GeneratedRegex(@"^((end|ending|closing) )?(credits|titles)( start)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CreditsTitle();

    /// <summary>WATCH-09: the next episode with a file, after the last one in this one's file. Specials follow only specials.</summary>
    public static SonarrEpisode? Next(IEnumerable<SonarrEpisode> show, SonarrEpisode episode)
    {
        var kind = show.Where(e => e.SeasonNumber == 0 == (episode.SeasonNumber == 0)).ToList();
        var last = kind.Where(e => episode.HasFile && e.EpisodeFileId == episode.EpisodeFileId).Append(episode).Max(Order);
        return kind.Where(e => e.HasFile && Order(e).CompareTo(last) > 0).MinBy(Order);
    }

    /// <summary>WATCH-48: the film after this one in its series, of those here, in the order Collections shows them (MEDIA-38).</summary>
    public static RadarrMovieIn? NextFilm(IEnumerable<RadarrMovieIn> films, int id)
    {
        var here = films.Where(m => m.HasFile && m.Collection is { TmdbId: > 0 }).ToList();
        return here.Find(m => m.Id == id) is not { } film ? null
            : here.Where(m => m.Collection!.TmdbId == film.Collection!.TmdbId).OrderBy(m => m.Year).SkipWhile(m => m.Id != id).Skip(1).FirstOrDefault();
    }

    /// <summary>WATCH-24: the one before, likewise; of a file with several, the one it starts with.</summary>
    public static SonarrEpisode? Previous(IEnumerable<SonarrEpisode> show, SonarrEpisode episode)
    {
        var kind = show.Where(e => e.HasFile && e.SeasonNumber == 0 == (episode.SeasonNumber == 0)).ToList();
        var first = kind.Where(e => episode.HasFile && e.EpisodeFileId == episode.EpisodeFileId).Append(episode).Min(Order);
        return kind.Where(e => Order(e).CompareTo(first) < 0).MaxBy(Order) is { } last ? kind.Where(e => e.EpisodeFileId == last.EpisodeFileId).MinBy(Order) : null;
    }

    private static (int, int) Order(SonarrEpisode e) => (e.SeasonNumber, e.EpisodeNumber);

    /// <summary>WATCH-08: the episode a show goes on with: the one watched last if it's unfinished, else the next. Of several from the same
    /// moment (a season marked as watched, a file with two episodes) the last counts. Null: nothing watched, or nothing left.</summary>
    public static SonarrEpisode? Continue(IReadOnlyCollection<SonarrEpisode> show, IEnumerable<WatchProgress> watched)
    {
        // rows of episodes that left Sonarr fall out of the join
        var last = watched.Join(show, p => p.ItemId, e => e.Id, (p, e) => (Row: p, Episode: e)).OrderBy(x => x.Row.UpdatedAt).ThenBy(x => Order(x.Episode)).LastOrDefault();
        if (last.Episode is not { } episode) return null;
        return episode.HasFile && (last.Row.Position > 0 || !last.Row.Watched)
            ? show.Where(e => e.HasFile && e.EpisodeFileId == episode.EpisodeFileId).Append(episode).MinBy(Order) // the file starts with this one
            : Next(show, episode);
    }

    private static readonly HashSet<string> DirectContainers = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".m4v", ".webm" };

    /// <summary>WATCH-02: whether a browser that decodes these codecs plays the file as it is.</summary>
    public static bool Direct(string path, MediaProbe probe, IReadOnlyCollection<string> video, IReadOnlyCollection<string> audio) =>
        DirectContainers.Contains(Path.GetExtension(path)) && probe.Video is { } v && video.Contains(v.Codec)
        && (v.Codec != "h264" || v.PixelFormat is "yuv420p" or "yuvj420p") // browsers don't decode 10-bit or 4:4:4 H.264
        && (probe.Audio is not { } a || (audio.Contains(a.Codec) && a == probe.DefaultAudio));

    /// <summary>WATCH-22: whether the picture can go to the browser as it is, in segments: only the sound is converted. Interlaced video and
    /// pixels that aren't square are left to ffmpeg, as browsers get those wrong. WATCH-23: HEVC too, where <paramref name="hevc"/>: the
    /// browser takes it in segments, which fewer do than play it from a file. WATCH-26: up to 4K, and HDR where <paramref name="hdr"/>: the screen shows it.
    /// WATCH-28: Dolby Vision, where the picture is also right without it.</summary>
    public static bool KeepsPicture(string path, MediaProbe probe, IReadOnlyCollection<string> video, bool hevc, bool hdr = false) =>
        Path.GetExtension(path).Equals(".mkv", StringComparison.OrdinalIgnoreCase)
        && (probe.Video is { Codec: "h264", PixelFormat: "yuv420p" } && video.Contains("h264") || probe.Video is { Codec: "hevc", PixelFormat: "yuv420p" or "yuv420p10le" } && hevc)
        && probe.Video is { DolbyVision: null or 1 or 2 or 4 or 6, FieldOrder: null or "progressive" or "unknown", PixelShape: null or "1:1" or "0:1", Width: <= 4096, Height: <= 2304 }
        && (hdr || Hdr(probe.Video) is null);

    /// <summary>HDR's transfer as HEVC numbers it: 16: HDR10, 18: HLG; null: not HDR.</summary>
    private static int? Hdr(MediaStream video) => video switch
    {
        { Transfer: "smpte2084" } or { DolbyVision: 1 or 6 } => 16,
        { Transfer: "arib-std-b67" } or { DolbyVision: 4 } => 18,
        _ => null,
    };

    /// <summary>WATCH-22: where the segments start: at key frames, at least <see cref="SegmentSeconds"/> apart. Null: they are too far apart to seek well.</summary>
    public static double[]? Cuts(IReadOnlyList<double> keyFrames, MediaProbe probe)
    {
        List<double> cuts = [0];
        foreach (var at in keyFrames.Select(k => k - probe.Start))
            if (at - cuts[^1] >= SegmentSeconds - 0.02 && probe.Duration - at >= 1) cuts.Add(at);
        return cuts.Append(probe.Duration).Zip(cuts.Skip(1).Append(probe.Duration), (from, to) => to - from).Max() <= MaxSegment ? [.. cuts] : null;
    }
    private const double MaxSegment = 20;

    /// <summary>WATCH-22: ffmpeg's arguments to repackage from segment <paramref name="first"/> to the end. It lists each segment once it is whole.</summary>
    public static List<string> KeepArguments(string path, MediaProbe probe, int first, string folder, double[] cuts)
    {
        static string Text(double seconds) => seconds.ToString("0.###", CultureInfo.InvariantCulture);
        // WATCH-26: some files give HDR's colours only in the container, which segments don't have: written into the picture's own settings
        var colours = Hdr(probe.Video!) is { } transfer ? $"hevc_metadata=colour_primaries=9:transfer_characteristics={transfer}:matrix_coefficients=9," : "";
        // WATCH-28: without Dolby Vision's own data (62) and second picture (63), what is left is ordinary HEVC
        var plain = probe.Video!.DolbyVision is null ? "" : "filter_units=remove_types=62-63,";
        // from just before the key frame, and nothing from before that: seeking alone may land on the one before
        var start = Math.Max(0, cuts[first] - 0.002);
        List<string> args = ["-v", "error", "-nostdin", "-y", "-ss", Text(start), "-i", $"file:{path}", "-copypriorss", "0", "-output_ts_offset", Text(start + 1),
            // copytb: the file's own clock; ffmpeg would round to whole frames, and miss a cut. The decoder's settings go with every key frame, so the browser can start at each
            "-map", $"0:{probe.Video!.Index}", "-c:v", "copy", "-copytb", "1", "-bsf:v", $"{probe.Video.Codec}_mp4toannexb,{plain}{colours}dump_extra=freq=keyframe"];
        if (probe.Audio is { } audio) args.AddRange(["-map", $"0:{audio.Index}", "-c:a", "aac", "-ac", "2", "-b:a", "192k"]);
        args.AddRange(["-f", "segment", "-segment_format", "mpegts", "-segment_time_delta", "0.05"]);
        // counted from this run's start; without any, ffmpeg would cut every 2 s
        args.AddRange(["-segment_times", first + 1 < cuts.Length ? string.Join(',', cuts.Skip(first + 1).Select(c => Text(c - start))) : Text(probe.Duration + 3600)]);
        args.AddRange(["-segment_start_number", first.ToString(CultureInfo.InvariantCulture), "-segment_list", Path.Combine(folder, KeepList), "-segment_list_type", "csv",
            Path.Combine(folder, "%d.ts")]);
        return args;
    }
    public const string KeepList = "list.csv";

    /// <summary>How many segments a film has. A last one under a second joins the one before: it could hold no picture.</summary>
    public static int Segments(double duration) => Math.Max(1, (int)Math.Ceiling((duration - 1) / SegmentSeconds));

    /// <summary>WATCH-10: the whole film's playlist, so the browser can seek to segments that don't exist yet.</summary>
    /// <param name="cuts">WATCH-22: where each starts, when that isn't every 4 s.</param>
    public static string Playlist(double duration, double[]? cuts = null)
    {
        var count = cuts?.Length ?? Segments(duration);
        double Start(int n) => cuts?[n] ?? n * SegmentSeconds;
        double Length(int n) => n < count - 1 ? Start(n + 1) - Start(n) : Math.Max(0.1, duration - Start(n));
        var text = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-PLAYLIST-TYPE:VOD\n#EXT-X-MEDIA-SEQUENCE:0\n")
            .Append(CultureInfo.InvariantCulture, $"#EXT-X-TARGETDURATION:{(int)Math.Ceiling(Math.Max(SegmentSeconds, Enumerable.Range(0, count).Max(Length)))}\n");
        for (var n = 0; n < count; n++)
            text.Append(CultureInfo.InvariantCulture, $"#EXTINF:{Length(n):0.000},\n{n}.ts\n");
        return text.Append("#EXT-X-ENDLIST\n").ToString();
    }

    /// <summary>WATCH-27: a size to convert to: the box the picture fits in, and the most bits a second, in kbit/s.</summary>
    public sealed record Quality(int Width, int Height, int Kbits);
    /// <summary>The first is what a video is converted to when none is chosen.</summary>
    public static readonly Quality[] Qualities = [new(1920, 1080, 8000), new(1280, 720, 4000), new(854, 480, 1500)];
    /// <summary>The ones worth offering: not those the video is smaller than, except the last.</summary>
    public static List<int> Heights(MediaStream? video) =>
        [.. Qualities.Where((q, i) => i == Qualities.Length - 1 || video is null or { Width: 0 } || video.Width > Qualities[i + 1].Width || video.Height > Qualities[i + 1].Height).Select(q => q.Height)];

    public const string Cpu = "libx264";
    /// <summary>WATCH-14: the GPU encoders, the first that works is used.</summary>
    public static readonly string[] Gpus = ["h264_nvenc", "h264_qsv"];

    /// <summary>The encoder and its settings. A GPU's key frames have to be asked to be ones a player can start from.</summary>
    internal static string[] Encoder(string name, Quality quality) => name switch
    {
        "h264_nvenc" => ["-c:v", name, "-preset", "p4", "-rc", "vbr", "-cq", "23", "-b:v", "0", "-forced-idr", "1", "-pix_fmt", "yuv420p"],
        // by bit rate: not every Intel GPU can go by quality with a limit
        "h264_qsv" => ["-c:v", name, "-preset", "veryfast", "-b:v", $"{quality.Kbits * 5 / 8}k", "-forced_idr", "1", "-pix_fmt", "nv12"],
        _ => ["-c:v", name, "-preset", "veryfast", "-crf", "23", "-sc_threshold", "0", "-pix_fmt", "yuv420p"],
    };

    /// <summary>WATCH-14: a second of black, encoded as a film would be: ffmpeg lists encoders whose GPU isn't there.</summary>
    public static List<string> Test(string encoder) =>
        ["-v", "error", "-nostdin", "-f", "lavfi", "-i", "color=size=1280x720:rate=25", "-frames:v", "25", .. Encoder(encoder, Qualities[0]), "-maxrate", "8M", "-bufsize", "16M", "-f", "null", "-"];

    /// <summary>WATCH-10: ffmpeg's arguments to convert from segment <paramref name="first"/> to the end, into <paramref name="folder"/>.</summary>
    /// <param name="burn">WATCH-16: a picture subtitle's stream, drawn into the video.</param>
    /// <param name="quality">WATCH-27; null: the first.</param>
    /// <param name="words">WATCH-58: a text subtitle's file, drawn into the video, and how many seconds later than it says.</param>
    public static List<string> Arguments(string path, MediaProbe probe, int first, string folder, int? burn = null, string encoder = Cpu, Quality? quality = null, (string File, double Late)? words = null)
    {
        quality ??= Qualities[0];
        var video = probe.Video ?? throw new ArgumentException("No video stream.", nameof(probe));
        var start = (first * SegmentSeconds).ToString(CultureInfo.InvariantCulture);
        // Every run a second later than its place: B-frames push times below 0 in a run from the start, and ffmpeg would then shift that run only.
        // The player counts from the first segment it gets, so an offset they all share doesn't show.
        var offset = (first * SegmentSeconds + 1).ToString(CultureInfo.InvariantCulture);
        List<string> args = ["-v", "error", "-nostdin", "-y", "-ss", start];
        // ffmpeg learns a Blu-ray subtitle's size from its first picture, which can be minutes in. Then: the size Blu-rays have.
        if (probe.Streams.Find(s => s.Index == burn) is { Codec: "hdmv_pgs_subtitle", Width: 0 }) args.AddRange(["-canvas_size", "1920x1080"]);
        args.AddRange(["-i", $"file:{path}", "-output_ts_offset", offset]);
        // the subtitle goes on last, so HDR's conversion leaves it alone; as wide as the video and from the bottom, since a film without its black bars is lower than it
        args.AddRange(burn is null ? ["-map", $"0:{video.Index}", "-vf", Filters(video, quality.Width, quality.Height) + (words is { } w ? Words(w.File, first * SegmentSeconds - w.Late) : "")]
            : ["-filter_complex", $"[0:{video.Index}]{Filters(video, quality.Width, quality.Height)}[v];[0:{burn}]scale={OutputWidth(video, quality)}:-1[s];[v][s]overlay=0:H-h:eof_action=pass[out]", "-map", "[out]"]);
        if (probe.Audio is { } audio) args.AddRange(["-map", $"0:{audio.Index}", "-c:a", "aac", "-ac", "2", "-b:a", "192k"]);
        args.AddRange([.. Encoder(encoder, quality), "-maxrate", $"{quality.Kbits}k", "-bufsize", $"{quality.Kbits * 2}k",
            // a key frame at every segment's start and nowhere else: hls_time is lower than the segments, so a frame a little early still cuts
            "-g", "10000", "-force_key_frames", $"expr:gte(t,n_forced*{SegmentSeconds})*lt(n_forced,{Segments(probe.Duration) - first})",
            "-f", "hls", "-hls_time", "3", "-hls_list_size", "0", "-hls_segment_type", "mpegts", "-hls_flags", "temp_file",
            "-start_number", first.ToString(CultureInfo.InvariantCulture), "-hls_segment_filename", Path.Combine(folder, "%d.ts"), Path.Combine(folder, "ffmpeg.m3u8")]);
        return args;
    }

    /// <summary>WATCH-58: ffmpeg counts from where it starts, and the subtitle from the film's start: the clock is put right for it, and back.</summary>
    private static string Words(string file, double from)
    {
        var at = from.ToString("0.###", CultureInfo.InvariantCulture);
        // escaped twice: as an option's value, and that in a list of filters
        var name = Special().Replace(file.Replace('\\', '/').Replace("'", @"\'").Replace(":", @"\:"), @"\$0");
        return $",setpts=PTS+({at})/TB,subtitles=filename={name},setpts=PTS-({at})/TB";
    }
    [GeneratedRegex(@"[\\'\[\],;]")]
    private static partial Regex Special();

    private static int OutputWidth(MediaStream v, Quality q) =>
        (v.Width == 0 ? q.Width : (int)(v.Width * Math.Min(1, Math.Min((double)q.Width / v.Width, (double)q.Height / Math.Max(1, v.Height))))) / 2 * 2;

    /// <summary>MEDIA-15: one frame, a fifth of the way in, 480 px wide. WATCH-38: or the key frame before <paramref name="at"/>, smaller: quick, as nothing after it is decoded.</summary>
    public static List<string> Picture(string path, MediaProbe probe, string output, double? at = null)
    {
        var video = probe.Video ?? throw new ArgumentException("No video stream.", nameof(probe));
        // a JPEG has no pixel shape, so a DVD's are made square; sar is 0 when it isn't known, and a width of 0 keeps the file's
        var size = at is null ? 480 : 240;
        return ["-v", "error", "-nostdin", "-y", .. at is null ? Array.Empty<string>() : ["-noaccurate_seek", "-skip_frame", "nokey"], "-ss", (at ?? Math.Max(0, probe.Duration) / 5).ToString("0.###", CultureInfo.InvariantCulture), "-i", $"file:{path}",
            "-map", $"0:{video.Index}", "-frames:v", "1", "-vf", $"scale=w='trunc(iw*sar/2)*2':h=ih,setsar=1,{Filters(video, size, size)}",
            "-c:v", "mjpeg", "-q:v", "4", "-f", "image2", "-update", "1", output];
    }

    internal static string Filters(MediaStream video, int width, int height)
    {
        var filters = new List<string>();
        if (video.FieldOrder is "tt" or "bb" or "tb" or "bt") filters.Add("yadif");
        filters.Add($"scale=w='min({width},iw)':h='min({height},ih)':force_original_aspect_ratio=decrease:force_divisible_by=2");
        if (Hdr(video) is { } transfer) // files often leave the other colour tags out, which zscale needs
            filters.Add($"setparams=color_primaries=bt2020:color_trc={(transfer == 16 ? "smpte2084" : "arib-std-b67")}:colorspace=bt2020nc,zscale=t=linear:npl=100,format=gbrpf32le,"
                + "zscale=p=bt709,tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,format=yuv420p");
        return string.Join(',', filters);
    }
}
