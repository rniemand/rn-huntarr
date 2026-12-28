using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Transcode;
using RnHuntarr.Watch;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>WATCH-02/10/11/13/19: how a file is played, the segments made on demand, and what's left behind (nothing).</summary>
public sealed class WatchTests : IAsyncLifetime
{
    /// <summary>An ffmpeg that writes segments when told to.</summary>
    private sealed class FakeRun(IReadOnlyList<string> args) : IFfmpegRun
    {
        private readonly TaskCompletionSource<(int, string)> _exit = new();
        public int First { get; } = int.Parse(args[args.ToList().FindIndex(a => a is "-start_number" or "-segment_start_number") + 1]);
        public string Folder { get; } = Path.GetDirectoryName(args[^1])!;
        public string Input { get; } = args[args.ToList().IndexOf("-i") + 1];
        public string Encoder { get; } = args[args.ToList().IndexOf("-c:v") + 1];
        public bool Killed;
        public Task<(int Code, string Error)> Exited => _exit.Task;
        public void Kill() => Killed = true;
        public void Make(int from, int to) { for (var n = from; n <= to; n++) File.WriteAllText(Path.Combine(Folder, $"{n}.ts"), $"segment {n}"); }
        /// <summary>WATCH-22: segments of a kept picture, and the list ffmpeg makes of the whole ones.</summary>
        public void Keep(int from, params double[] ends)
        {
            Make(from, from + ends.Length); // the last isn't whole yet
            File.AppendAllLines(Path.Combine(Folder, "list.csv"), ends.Select((end, i) => FormattableString.Invariant($"{from + i}.ts,0.000000,{end:0.000000}")));
        }
        public void Exit(int code, string error = "") => _exit.TrySetResult((code, error));
    }

    private sealed class FakeFfmpeg() : Ffmpeg(new ConfigurationBuilder().Build())
    {
        public readonly List<FakeRun> Runs = [];
        public MediaProbe? Mp4; // what every mp4 has
        public int Instant; // segments each run writes at once
        public override Task<MediaProbe> Probe(string path, CancellationToken ct) => Path.GetExtension(path) == ".mp4"
            ? Task.FromResult(Mp4 ?? Film("aac")) : File.ReadAllText(path) == "broken" ? throw new EncodeException("ffprobe can't read the file: no") : Task.FromResult(Film("ac3"));
        public string? Gpu; // the encoder that passes the test
        public int Tests;
        public override Task Encode(IReadOnlyList<string> args, Action<TimeSpan>? progress, CancellationToken ct)
        {
            Tests++;
            return Gpu is not null && args.Contains(Gpu) ? Task.CompletedTask : throw new EncodeException("ffmpeg failed: no such device");
        }
        public int Reads;
        public override async Task<string> WebVtt(string path, int stream, CancellationToken ct)
        {
            Reads++;
            if (stream == 9) await Task.Delay(Timeout.Infinite, ct); // a big file on a slow disk
            return stream == 8 ? throw new EncodeException("This subtitle can't be read: no") : $"WEBVTT {stream} {await File.ReadAllTextAsync(path, ct)}";
        }
        public override IFfmpegRun Start(IReadOnlyList<string> args)
        {
            var run = new FakeRun(args);
            lock (Runs) Runs.Add(run);
            if (Instant > 0) run.Make(run.First, run.First + Instant - 1);
            return run;
        }
    }

    private static MediaProbe Film(string audio, string video = "h264", string pixels = "yuv420p", double duration = 1000) =>
        new(duration, [new(0, "video", "mjpeg", Picture: true), new(1, "video", video, pixels), new(2, "audio", "dts"), new(3, "audio", audio, Default: true)]);

    private readonly FakeFfmpeg _ffmpeg = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly string _dir = Directory.CreateTempSubdirectory("rnh-watch-").FullName;
    private readonly WatchSessions _sessions;

    public WatchTests() => _sessions = new(_ffmpeg, _clock, new(_dir), NullLogger<WatchSessions>.Instance);

    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync()
    {
        _sessions.Dispose();
        Directory.Delete(_dir, recursive: true);
        return Task.CompletedTask;
    }

    private Guid Converted(double duration = 1000) => _sessions.Add("/tv/x.mkv", Film("ac3", duration: duration), direct: false)!.Value;
    private Task<(SegmentState State, string? PathOrError)> Ask(Guid id, int n) => _sessions.Segment(id, n, default);
    private async Task Pass(TimeSpan time)
    {
        for (var t = TimeSpan.Zero; t < time; t += TimeSpan.FromSeconds(1)) { _clock.Advance(TimeSpan.FromSeconds(1)); await Task.Delay(1); }
        await Task.Delay(50); // what a tick set off
    }

    [Theory]
    [InlineData("a.mp4", "h264", "yuv420p", "aac", true)]
    [InlineData("a.M4V", "h264", "yuv420p", "aac", true)]
    [InlineData("a.mkv", "h264", "yuv420p", "aac", false)] // the container
    [InlineData("a.mp4", "h264", "yuv420p10le", "aac", false)] // 10-bit H.264
    [InlineData("a.mp4", "h264", "yuv420p", "ac3", false)]
    [InlineData("a.mp4", "hevc", "yuv420p10le", "aac", false)] // this browser has no HEVC
    [InlineData("a.webm", "av1", "yuv420p10le", "opus", true)]
    public void A_file_plays_directly_when_the_browser_can(string path, string video, string pixels, string audio, bool direct) =>
        Assert.Equal(direct, WatchPlan.Direct(path, Film(audio, video, pixels), ["h264", "av1"], ["aac", "opus"]));

    [Theory]
    [InlineData(12, 3, "4.000")]
    [InlineData(10.5, 3, "2.500")]
    [InlineData(8.4, 2, "4.400")] // no sliver of a segment, which could hold no picture
    [InlineData(2, 1, "2.000")]
    public void The_playlist_lists_the_whole_film(double duration, int segments, string last)
    {
        var lines = WatchPlan.Playlist(duration).Split('\n');
        Assert.Equal(segments, lines.Count(l => l.EndsWith(".ts")));
        Assert.Equal(["#EXTINF:" + last + ",", $"{segments - 1}.ts", "#EXT-X-ENDLIST", ""], lines[^4..]);
        Assert.Contains($"#EXT-X-TARGETDURATION:{(last == "4.400" ? 5 : 4)}", lines);
    }

    [Fact]
    public void Ffmpeg_gets_the_film_the_default_sound_and_the_place()
    {
        var args = WatchPlan.Arguments("/tv/-x.mkv", Film("ac3"), 10, "/tmp/x");
        var text = string.Join(' ', args);
        Assert.Contains("-ss 40 -i file:/tv/-x.mkv -output_ts_offset 41 -map 0:1 -vf ", text); // not the cover or the first sound
        Assert.Contains("-map 0:3 -c:a aac", text);
        Assert.Contains("-start_number 10", text);
        Assert.Contains("-c:v libx264", text);
        Assert.DoesNotContain("tonemap", text);
        Assert.DoesNotContain("yadif", text);

        var hdr = new MediaProbe(100, [new(0, "video", "hevc", "yuv420p10le", "smpte2084", "tt")]);
        var filters = WatchPlan.Arguments("/a.mkv", hdr, 0, "/tmp/x") is var a ? a[a.IndexOf("-vf") + 1] : "";
        Assert.StartsWith("yadif,scale=", filters);
        Assert.Contains("tonemap", filters);
        Assert.DoesNotContain("-c:a", a); // no sound at all
    }

    /// <summary>A Matroska element; sizes always in 8 bytes.</summary>
    private static byte[] Mkv(string id, params byte[][] parts)
    {
        var body = parts.SelectMany(p => p).ToArray();
        var size = BitConverter.GetBytes((ulong)body.Length).Reverse().ToArray();
        size[0] = 1;
        return [.. Convert.FromHexString(id), .. size, .. body];
    }

    [Theory] // WATCH-22
    [InlineData(false), InlineData(true)]
    public void Key_frames_come_from_the_files_index_at_its_start_or_end(bool atEnd)
    {
        static byte[] N(int n) => [(byte)(n >> 8), (byte)n];
        byte[] Point(int time, int track) => Mkv("BB", Mkv("B3", N(time)), Mkv("B7", Mkv("F7", N(track))));
        var info = Mkv("1549A966", Mkv("2AD7B1", [0x1E, 0x84, 0x80])); // 2 ms
        var tracks = Mkv("1654AE6B", Mkv("AE", Mkv("D7", N(1)), Mkv("83", [2])), Mkv("AE", Mkv("D7", N(2)), Mkv("83", [1])));
        var cues = Mkv("1C53BB6B", Point(0, 2), Point(2500, 2), Point(2600, 1), Point(5000, 2)); // 1 is the sound
        var film = Mkv("1F43B675", new byte[5000]);
        byte[] Head(int place) => Mkv("114D9B74", Mkv("4DBB", Mkv("53AB", Convert.FromHexString("1C53BB6B")), Mkv("53AC", N(place))));
        var place = Head(0).Length + info.Length + tracks.Length + film.Length;
        byte[] file = [.. Mkv("1A45DFA3", new byte[20]), .. Mkv("18538067", atEnd ? [Head(place), info, tracks, film, cues] : [info, tracks, cues, film])];
        Assert.Equal([0.0, 5.0, 10.0], MatroskaIndex.KeyFrames(new MemoryStream(file))!);

        // damaged, cut short, or something else altogether: no answer, and no exception from the file version
        var path = Path.Combine(_dir, "x.mkv");
        foreach (var bad in new[] { [], file[..^10], "not a film at all"u8.ToArray(), Mkv("1A45DFA3", new byte[5]), [.. file[..40], .. new byte[200]] })
        {
            File.WriteAllBytes(path, bad);
            if (bad.Length == file.Length - 10 && !atEnd) continue; // only the film is cut
            Assert.Null(MatroskaIndex.KeyFrames(path));
        }
        Assert.Null(MatroskaIndex.KeyFrames(Path.Combine(_dir, "gone.mkv")));
    }

    [Fact] // WATCH-22
    public void A_picture_is_kept_when_browsers_show_it_right_and_it_can_be_cut()
    {
        MediaProbe Of(MediaStream video, double duration = 30) => new(duration, [video]);
        var fine = new MediaStream(0, "video", "h264", "yuv420p", FieldOrder: "progressive", Width: 1920, Height: 1080, PixelShape: "1:1");
        Assert.True(WatchPlan.KeepsPicture("/a.MKV", Of(fine), ["h264"], false));
        Assert.False(WatchPlan.KeepsPicture("/a.ts", Of(fine), ["h264"], true));
        Assert.False(WatchPlan.KeepsPicture("/a.mkv", Of(fine), ["vp9"], true));
        foreach (var other in new[] { fine with { Codec = "hevc" }, fine with { PixelFormat = "yuv420p10le" }, fine with { FieldOrder = "tt" }, fine with { PixelShape = "16:15" }, fine with { Width = 7680 } })
            Assert.False(WatchPlan.KeepsPicture("/a.mkv", Of(other), ["h264", "hevc"], false));

        // WATCH-23
        var hevc = fine with { Codec = "hevc", PixelFormat = "yuv420p10le" };
        Assert.True(WatchPlan.KeepsPicture("/a.mkv", Of(hevc), [], true));
        Assert.False(WatchPlan.KeepsPicture("/a.mkv", Of(hevc), ["h264", "hevc"], false)); // only from a file
        foreach (var other in new[] { hevc with { PixelFormat = "yuv444p10le" }, hevc with { Transfer = "smpte2084" }, hevc with { DolbyVision = 0 }, hevc with { Width = 7680, Height = 4320 } })
            Assert.False(WatchPlan.KeepsPicture("/a.mkv", Of(other), ["hevc"], true));
        Assert.Contains("-bsf:v hevc_mp4toannexb,", string.Join(' ', WatchPlan.KeepArguments("/a.mkv", Of(hevc), 0, "/tmp/x", [0])));

        // WATCH-26
        Assert.True(WatchPlan.KeepsPicture("/a.mkv", Of(fine with { Width = 3840, Height = 2160 }), ["h264"], false));
        var hdr = hevc with { Width = 3840, Height = 2160, Transfer = "smpte2084" };
        Assert.True(WatchPlan.KeepsPicture("/a.mkv", Of(hdr), [], true, hdr: true));
        Assert.False(WatchPlan.KeepsPicture("/a.mkv", Of(hdr), [], true, hdr: false)); // a screen without it
        Assert.Contains("colour_primaries=9:transfer_characteristics=16:", string.Join(' ', WatchPlan.KeepArguments("/a.mkv", Of(hdr), 0, "/tmp/x", [0])));
        Assert.DoesNotContain("hevc_metadata", string.Join(' ', WatchPlan.KeepArguments("/a.mkv", Of(hevc), 0, "/tmp/x", [0])));

        // WATCH-28: played as the HDR10, HLG or ordinary picture it also is
        bool Dolby(int id, bool screen, string? transfer = null) => WatchPlan.KeepsPicture("/a.mkv", Of(hdr with { DolbyVision = id, Transfer = transfer }), [], true, screen);
        Assert.All([1, 2, 4, 6], id => Assert.True(Dolby(id, true)));
        Assert.All([1, 4, 6], id => Assert.False(Dolby(id, false))); // HDR also when the file doesn't say so
        Assert.True(Dolby(2, false));
        Assert.All([0, 3], id => Assert.False(Dolby(id, true, "smpte2084"))); // only right as Dolby Vision
        string Bare(int? id) => string.Join(' ', WatchPlan.KeepArguments("/a.mkv", Of(hdr with { DolbyVision = id, Transfer = null }), 0, "/tmp/x", [0]));
        Assert.Contains("hevc_mp4toannexb,filter_units=remove_types=62-63,hevc_metadata=colour_primaries=9:transfer_characteristics=16:", Bare(6));
        Assert.Contains("transfer_characteristics=18:", Bare(4));
        Assert.DoesNotContain("filter_units", Bare(null));

        Assert.Equal([0, 5, 9, 20], WatchPlan.Cuts([0, 5, 6, 9, 20, 29.5], Of(fine))!); // not 1 s after another, nor just before the end
        Assert.Equal([0, 5], WatchPlan.Cuts([0.5, 5.5], Of(fine, 20) with { Start = 0.5 })!);
        Assert.Null(WatchPlan.Cuts([0, 5], Of(fine))); // 25 s without one
        Assert.Contains("#EXTINF:11.000,\n2.ts\n#EXTINF:10.000,\n3.ts\n#EXT-X-ENDLIST", WatchPlan.Playlist(30, [0, 5, 9, 20]));
        Assert.Contains("#EXT-X-TARGETDURATION:11\n", WatchPlan.Playlist(30, [0, 5, 9, 20]));
        var text = string.Join(' ', WatchPlan.KeepArguments("/a.mkv", Of(fine), 1, "/tmp/x", [0, 5, 9, 20]));
        Assert.Contains("-ss 4.998 -i file:/a.mkv -copypriorss 0 -output_ts_offset 5.998 -map 0:0 -c:v copy", text);
        Assert.Contains("-segment_times 4.002,15.002 -segment_start_number 1", text);
    }

    [Fact] // WATCH-22
    public async Task A_kept_pictures_segments_are_sent_once_whole_and_checked_against_the_index()
    {
        var id = _sessions.Add("/tv/x.mkv", Film("ac3", duration: 100), direct: false, cuts: [0, 10, 20, 30, 40, 50, 60, 70, 80, 90])!.Value;
        var waiting = Ask(id, 2);
        _ffmpeg.Runs[0].Make(2, 2); // still being written
        await Pass(TimeSpan.FromSeconds(1));
        Assert.False(waiting.IsCompleted);
        Assert.Equal(0, _ffmpeg.Tests); // no encoder is looked for
        _ffmpeg.Runs[0].Keep(2, 31.0, 41.04);
        await Pass(TimeSpan.FromSeconds(1));
        Assert.Equal("segment 2", File.ReadAllText((await waiting).PathOrError!));
        Assert.Equal(SegmentState.Unknown, (await Ask(id, 10)).State);

        waiting = Ask(id, 4);
        _ffmpeg.Runs[0].Keep(4, 57.0); // the index said 50
        await Pass(TimeSpan.FromSeconds(1));
        Assert.Equal(SegmentState.Failed, (await waiting).State);
    }

    [Fact] // WATCH-21
    public void The_sound_is_the_track_asked_for_then_the_language_then_the_files_default()
    {
        MediaStream Sound(int index, string? language, string? title = null, bool main = false) => new(index, "audio", "aac", Language: language, Title: title, Default: main);
        MediaProbe File(params MediaStream[] sounds) => new(100, [new(0, "video", "h264", "yuv420p"), .. sounds]);
        var film = File(Sound(1, "jpn", main: true), Sound(2, "eng", "Commentary by the director"), Sound(3, "eng", "English"), Sound(4, "und", "Surround 5.1"));
        Assert.Equal(["1 ja Japanese · AAC", "2 en English · Commentary by the director", "3 en English · AAC", "4  Unknown language · Surround 5.1"],
            WatchAudio.Of(film).Select(t => $"{t.Key} {t.Language} {t.Label}"));
        Assert.Equal(new int?[] { 2, 3, 3, null, null }, [WatchAudio.Pick(film, 2, "ja"), WatchAudio.Pick(film, null, "en"), WatchAudio.Pick(film, 0, "en"), // 0 is the picture
            WatchAudio.Pick(film, null, "fr"), WatchAudio.Pick(film, null, null)]);

        // a browser only plays the default one
        Assert.True(WatchPlan.Direct("a.mp4", film, ["h264"], ["aac"]));
        Assert.True(WatchPlan.Direct("a.mp4", film with { Track = 1 }, ["h264"], ["aac"]));
        Assert.False(WatchPlan.Direct("a.mp4", film with { Track = 3 }, ["h264"], ["aac"]));
        Assert.Contains("-map 0:3 -c:a aac", string.Join(' ', WatchPlan.Arguments("/a.mp4", film with { Track = 3 }, 0, "/tmp/x")));

        // an encoded copy numbers its tracks anew, and may lack some
        Assert.Equal(2, WatchAudio.Same(film with { Track = 3 }, File(Sound(1, "eng", main: true), Sound(2, "eng"))));
        Assert.Null(WatchAudio.Same(film with { Track = 3 }, File(Sound(1, "jpn", main: true))));
        Assert.Equal(1, WatchAudio.Same(File(Sound(5, "eng")), File(Sound(1, null)))); // only one: it's that
    }

    [Fact] // WATCH-16
    public void A_picture_subtitle_is_drawn_into_the_converted_video()
    {
        MediaProbe Film(int width, int height, int canvas = 0) => new(100, [new(0, "video", "hevc", "yuv420p", Width: width, Height: height), new(1, "audio", "ac3"),
            new(2, "subtitle", "hdmv_pgs_subtitle", Width: canvas)]);
        var text = string.Join(' ', WatchPlan.Arguments("/a.mkv", Film(3840, 1600), 0, "/tmp/x", burn: 2));
        Assert.Contains("-canvas_size 1920x1080 -i file:/a.mkv", text);
        Assert.Matches(@"-filter_complex \[0:0\]scale=.*\[v\];\[0:2\]scale=1920:-1\[s\];\[v\]\[s\]overlay=\S+\[out\] -map \[out\] -map 0:1", text);
        Assert.DoesNotContain("-vf", text);
        text = string.Join(' ', WatchPlan.Arguments("/a.mkv", Film(1440, 1440, 720), 0, "/tmp/x", burn: 2));
        Assert.Contains("scale=1080:-1", text);
        Assert.DoesNotContain("-canvas_size", text);
    }

    [Fact] // WATCH-58
    public void A_text_subtitle_is_drawn_in_by_the_films_clock()
    {
        string Vf(int first, double late, string file) => WatchPlan.Arguments("/a.mkv", Film("ac3"), first, "/tmp/x", words: (file, late)) is var a ? a[a.IndexOf("-vf") + 1] : "";
        Assert.EndsWith(",setpts=PTS+(40)/TB,subtitles=filename=/tmp/words.vtt,setpts=PTS-(40)/TB", Vf(10, 0, "/tmp/words.vtt"));
        Assert.Contains("PTS+(-1.5)/TB", Vf(0, 1.5, "/tmp/words.vtt"));
        Assert.Contains(@"filename=C\\:/it\\\'s\, a/words.vtt,", Vf(0, 0, @"C:\it's, a\words.vtt"));
    }

    [Fact] // WATCH-40
    public void Chapters_are_told_from_where_the_video_starts_and_one_is_none()
    {
        var probe = new MediaProbe(1400, []) { Start = 10, Chapters = [new(300, 600, " "), new(10, 300, " Opening ")] };
        Assert.Equal([new(0, "Opening"), new(290, null)], WatchPlan.Chapters(probe));
        Assert.Empty(WatchPlan.Chapters(probe with { Chapters = [new(0, 1400, "All")] }));
    }

    [Fact] // WATCH-29
    public void Finds_the_intro_among_the_chapters()
    {
        List<SkipPart> Of(string? title, double from = 60, double to = 150, double start = 0) => WatchPlan.Skips(new(1400, []) { Start = start, Chapters = [new(0, from, "Part A"), new(from, to, title), new(to, 1400, "Part B")] });
        Assert.All(["Intro", " INTRO ", "OP", "Opening", "Opening 2", "Opening Credits", "Main Title", "Title Sequence", "Theme Song", "Intro Start"], t => Assert.Equal([new("intro", 60, 150)], Of(t)));
        Assert.All([null, "", "Introducing Bob", "Opening Night", "Intro End", "Operation", "Chapter 02", "Ending"], t => Assert.Empty(Of(t)));
        Assert.Empty(Of("Opening", to: 300)); // a scene
        Assert.Empty(Of("Intro", to: 62));
        Assert.Equal([new("intro", 59, 149)], Of("Intro", start: 1)); // the player counts from the start

        // WATCH-30
        Assert.All(["Recap", "Previously", "Previously on Lost"], t => Assert.Equal([new("recap", 60, 150)], Of(t)));
        Assert.All(["Credits", "End Credits", "Closing credits", "End Titles", "Ending", "ED", "Outro 2"], t => Assert.Equal([new("credits", 1200, 1290)], Of(t, 1200, 1290)));
        Assert.All(["Credits", "Ending"], t => Assert.Empty(Of(t))); // near the start
        Assert.Single(Of("End Credits", 400, 1000));
        Assert.Empty(Of("Ending", 400, 1000)); // a scene
        Assert.All(["Previously Unseen", "The Ending", "Edward", "Credits Roll Out"], t => Assert.Empty(Of(t, 1200, 1290)));
    }

    [Fact] // WATCH-27
    public void Converts_to_the_size_chosen()
    {
        static List<int> Sizes(int width, int height) => WatchPlan.Heights(new(0, "video", "h264", Width: width, Height: height));
        Assert.Equal([1080, 720, 480], Sizes(3840, 1600));
        Assert.Equal([1080, 720, 480], Sizes(1920, 800)); // without its black bars
        Assert.Equal([720, 480], Sizes(1280, 720));
        Assert.Equal([480], Sizes(640, 360));
        Assert.Equal([1080, 720, 480], Sizes(0, 0)); // not known

        var film = new MediaProbe(100, [new(0, "video", "h264", "yuv420p", Width: 1920, Height: 800), new(1, "subtitle", "hdmv_pgs_subtitle", Width: 1920)]);
        string Run(string encoder, int? burn = null) => string.Join(' ', WatchPlan.Arguments("/a.mkv", film, 0, "/tmp/x", burn, encoder, WatchPlan.Qualities[1]));
        Assert.Contains("min(1280,iw)':h='min(720,ih)'", Run(WatchPlan.Cpu));
        Assert.Contains("-maxrate 4000k -bufsize 8000k", Run(WatchPlan.Cpu));
        Assert.Contains("-b:v 2500k", Run("h264_qsv"));
        Assert.Contains("scale=1280:-1[s]", Run(WatchPlan.Cpu, burn: 1));
    }

    [Fact] // WATCH-15
    public void Subtitles_are_listed_by_language_from_the_file_and_beside_it()
    {
        var probe = new MediaProbe(100, [new(0, "video", "h264"), new(2, "subtitle", "subrip", Language: "ger"), new(3, "subtitle", "ass", Language: "eng", Title: "Signs & Songs"),
            new(4, "subtitle", "hdmv_pgs_subtitle", Language: "eng", Title: "English SDH"), new(5, "subtitle", "mov_text", Language: "und", Forced: true), new(6, "subtitle", "eia_608")]);
        string[] files = ["/tv/a.en.srt", "/tv/a.fr.forced.ass", "/tv/a.en.sup", "/tv/b.en.srt"];
        Assert.Equal(["s3 English · Signs & Songs", "s4 English (SDH) picture", "f0 English · subtitle file", "f1 French (Forced) · subtitle file", "s2 German", "s5 Unknown language (Forced)"],
            WatchSubtitle.Of("/tv/a.mkv", probe, files).Select(t => $"{t.Key} {t.Label}{(t.Picture ? " picture" : "")}"));
    }

    [Fact] // WATCH-15/18
    public async Task A_subtitle_is_read_once_whatever_its_encoding_and_stops_with_the_stream()
    {
        var beside = Path.Combine(_dir, "x.de.srt");
        File.WriteAllBytes(beside, [.. "1\n00:00:01,000 --> 00:00:02,000\nsch"u8, 0xF6, .. "n"u8]); // Windows-1252
        WatchSubtitle Track(string key, int? stream, bool picture = false) => new(key, stream is null ? beside : "/tv/x.mkv", stream, "de", key, false, false, picture);
        var id = _sessions.Add("/tv/x.mkv", Film("ac3"), direct: true, [Track("file", null), Track("bad", 8), Track("slow", 9), Track("picture", 4, picture: true)])!.Value;
        Task<(SegmentState State, string? Text)> Read(string key) => _sessions.Subtitle(id, key, default);

        Assert.EndsWith("schön", (await Read("file")).Text);
        await Read("file");
        Assert.Equal(1, _ffmpeg.Reads);
        Assert.Equal((SegmentState.Failed, "This subtitle can't be read: no"), await Read("bad"));
        await Read("bad"); // tried again
        Assert.Equal(3, _ffmpeg.Reads);
        Assert.Equal(SegmentState.Unknown, (await Read("picture")).State);
        Assert.Equal(SegmentState.Unknown, (await Read("../x")).State);

        var slow = Read("slow");
        Assert.False(slow.IsCompleted);
        _sessions.End(id);
        Assert.Equal(SegmentState.Unknown, (await slow.WaitAsync(TimeSpan.FromSeconds(5))).State);
        Assert.Equal(SegmentState.Unknown, (await Read("file")).State);
    }

    [Fact]
    public void The_probe_reads_ffprobes_answer()
    {
        var probe = Ffmpeg.ParseProbe("""
            {"streams": [{"index": 0, "codec_name": "hevc", "codec_type": "video", "pix_fmt": "yuv420p10le", "field_order": "progressive", "color_transfer": "smpte2084",
              "disposition": {"default": 1, "attached_pic": 0}}, {"index": 1, "codec_name": "ac3", "codec_type": "audio", "disposition": {"default": 0, "attached_pic": 0}},
              {"index": 2, "codec_name": "subrip", "codec_type": "subtitle", "disposition": {"forced": 1, "hearing_impaired": 1}, "tags": {"language": "eng", "title": "x"}}],
             "chapters": [{"start_time": "1.500000", "end_time": "31.000000", "tags": {"title": "Intro"}}, {"start_time": "31.000000", "end_time": "61.500000"}],
             "format": {"duration": "61.5"}}
            """);
        Assert.Equal(61.5, probe.Duration);
        Assert.Equal([new(1.5, 31, "Intro"), new(31, 61.5, null)], probe.Chapters);
        Assert.Equal(new MediaStream(0, "video", "hevc", "yuv420p10le", "smpte2084", "progressive", true), probe.Video);
        Assert.Equal(1, probe.Audio!.Index);
        Assert.Equal(new MediaStream(2, "subtitle", "subrip", Language: "eng", Title: "x", Forced: true, Sdh: true), probe.Streams[2]);
        static int? Dolby(string side) => Ffmpeg.ParseProbe($$"""{"streams": [{"index": 0, "codec_type": "video", "side_data_list": [{{side}}]}]}""").Video!.DolbyVision;
        Assert.Equal(6, Dolby("""{"side_data_type": "Mastering display metadata"}, {"side_data_type": "DOVI configuration record", "dv_bl_signal_compatibility_id": 6}"""));
        Assert.Equal(0, Dolby("""{"side_data_type": "DOVI configuration record"}"""));
        Assert.Null(Dolby("""{"side_data_type": "Mastering display metadata"}"""));
        Assert.Equal(0, Ffmpeg.ParseProbe("{}").Duration);
    }

    [Fact]
    public async Task Segments_near_ffmpeg_are_waited_for_and_others_restart_it()
    {
        _ffmpeg.Instant = 5; // 0..4
        var id = Converted();
        Assert.Equal(SegmentState.Ready, (await Ask(id, 0)).State);
        Assert.Equal("segment 4", File.ReadAllText((await Ask(id, 4)).PathOrError!));

        var soon = Ask(id, 6);
        _ffmpeg.Runs[0].Make(5, 6);
        await Pass(TimeSpan.FromSeconds(1));
        Assert.Equal(SegmentState.Ready, (await soon).State);
        Assert.Single(_ffmpeg.Runs);

        Assert.Equal(SegmentState.Ready, (await Ask(id, 100)).State); // far ahead
        Assert.True(_ffmpeg.Runs[0].Killed);
        Assert.Equal(100, _ffmpeg.Runs[1].First);
        Assert.Equal(SegmentState.Ready, (await Ask(id, 50)).State); // and back
        Assert.True(_ffmpeg.Runs[1].Killed);
        Assert.False(File.Exists(Path.Combine(_ffmpeg.Runs[0].Folder, "0.ts")));
    }

    [Fact]
    public async Task The_newest_seek_wins()
    {
        var id = Converted();
        var first = Ask(id, 10);
        var second = Ask(id, 90);
        _ffmpeg.Runs[1].Make(90, 90);
        await Pass(TimeSpan.FromSeconds(1));
        Assert.Equal(SegmentState.Late, (await first).State);
        Assert.Equal(SegmentState.Ready, (await second).State);
    }

    [Fact]
    public async Task Ffmpeg_stops_when_far_ahead_and_goes_on_when_little_is_left()
    {
        _ffmpeg.Instant = 40; // 0..39
        var id = Converted();
        await Ask(id, 0);
        await Pass(TimeSpan.FromSeconds(2));
        Assert.True(_ffmpeg.Runs[0].Killed);
        await Ask(id, 30);
        Assert.Single(_ffmpeg.Runs);
        await Ask(id, 32);
        Assert.Equal(40, _ffmpeg.Runs[1].First);
        Assert.Equal(_ffmpeg.Runs[0].Folder, _ffmpeg.Runs[1].Folder); // what was made stays
        await Pass(TimeSpan.FromSeconds(2));
        Assert.False(File.Exists(Path.Combine(_ffmpeg.Runs[0].Folder, "16.ts"))); // WATCH-12: watched over a minute ago
        Assert.True(File.Exists(Path.Combine(_ffmpeg.Runs[0].Folder, "17.ts")));
    }

    [Theory] // WATCH-14
    [InlineData("h264_nvenc", 1), InlineData("h264_qsv", 2), InlineData(null, 2)]
    public async Task The_first_encoder_that_passes_a_test_is_used_and_looked_for_once(string? gpu, int tests)
    {
        (_ffmpeg.Gpu, _ffmpeg.Instant) = (gpu, 9);
        await Ask(Converted(), 0);
        await Ask(Converted(), 0);
        Assert.Equal([gpu ?? "libx264", gpu ?? "libx264"], _ffmpeg.Runs.Select(r => r.Encoder));
        Assert.Equal(tests, _ffmpeg.Tests);
    }

    [Fact] // WATCH-14
    public async Task A_stream_whose_GPU_fails_goes_on_with_the_CPU()
    {
        _ffmpeg.Gpu = "h264_nvenc";
        var id = Converted();
        var waiting = Ask(id, 12);
        _ffmpeg.Runs[0].Make(12, 14);
        await Pass(TimeSpan.FromSeconds(1));
        Assert.Equal(SegmentState.Ready, (await waiting).State);

        waiting = Ask(id, 15);
        _ffmpeg.Runs[0].Exit(1, "out of memory"); // 14 may have been cut short
        await Pass(TimeSpan.FromSeconds(1));
        Assert.Equal(("libx264", 14, _ffmpeg.Runs[0].Folder), (_ffmpeg.Runs[1].Encoder, _ffmpeg.Runs[1].First, _ffmpeg.Runs[1].Folder));
        Assert.False(File.Exists(Path.Combine(_ffmpeg.Runs[0].Folder, "14.ts")));
        _ffmpeg.Runs[1].Make(14, 15);
        await Pass(TimeSpan.FromSeconds(1));
        Assert.Equal(SegmentState.Ready, (await waiting).State);

        waiting = Ask(id, 17);
        _ffmpeg.Runs[1].Exit(1, "bad frame"); // it wasn't the GPU
        await Pass(TimeSpan.FromSeconds(1));
        Assert.Equal(SegmentState.Failed, (await waiting).State);
        _ = Ask(id, 100);
        Assert.Equal("libx264", _ffmpeg.Runs[^1].Encoder);
        _ = Ask(Converted(), 0);
        Assert.Equal("h264_nvenc", _ffmpeg.Runs[^1].Encoder); // the next one tries it again
    }

    [Fact]
    public async Task The_end_a_failure_and_a_slow_server_are_told_apart()
    {
        var id = Converted(100); // 25 segments
        var waiting = Ask(id, 20);
        _ffmpeg.Runs[0].Make(20, 21);
        File.WriteAllText(Path.Combine(_ffmpeg.Runs[0].Folder, "22.ts"), ""); // as ffmpeg does with nothing left to convert
        _ffmpeg.Runs[0].Exit(0); // the picture ends before the file says
        await Pass(TimeSpan.FromSeconds(1));
        Assert.Equal(SegmentState.Ready, (await waiting).State);
        Assert.Equal(SegmentState.PastEnd, (await Ask(id, 22)).State);
        Assert.Equal(SegmentState.Unknown, (await Ask(id, 25)).State);
        Assert.Equal(SegmentState.Unknown, (await Ask(id, -1)).State);
        Assert.Single(_ffmpeg.Runs);

        waiting = Ask(id, 3);
        _ffmpeg.Runs[1].Exit(1, "bad frame");
        await Pass(TimeSpan.FromSeconds(1));
        var (state, why) = await waiting;
        Assert.Equal((SegmentState.Failed, true), (state, why!.Contains("bad frame")));

        waiting = Ask(id, 3); // asked again: tried again
        await Pass(TimeSpan.FromSeconds(32));
        Assert.Equal(SegmentState.Late, (await waiting).State);
    }

    [Fact]
    public async Task A_stream_left_alone_ends_and_leaves_nothing()
    {
        _ffmpeg.Instant = 1;
        var (closed, idle) = (Converted(), Converted());
        await Ask(closed, 0);
        await Ask(idle, 0);
        Assert.True(_sessions.End(closed));
        Assert.True(_ffmpeg.Runs[0].Killed);
        Assert.False(Directory.Exists(_ffmpeg.Runs[0].Folder));
        Assert.Equal(SegmentState.Unknown, (await Ask(closed, 0)).State);

        var folder = Path.GetDirectoryName(_ffmpeg.Runs[1].Folder)!;
        _clock.Advance(WatchSessions.IdleEnd - TimeSpan.FromMinutes(1));
        await Task.Delay(50);
        Assert.True(Directory.Exists(folder));
        for (var i = 0; i < 100 && Directory.Exists(folder); i++) { _clock.Advance(TimeSpan.FromMinutes(1)); await Task.Delay(10); }
        Assert.True(_ffmpeg.Runs[1].Killed);
        Assert.False(Directory.Exists(folder));

        var last = Converted();
        await Ask(last, 0);
        _sessions.Dispose(); // RnHuntarr stops
        Assert.True(_ffmpeg.Runs[2].Killed);
    }

    [Fact]
    public void Three_convert_at_once_unless_one_was_left_alone()
    {
        var oldest = Converted();
        _clock.Advance(TimeSpan.FromSeconds(1));
        Converted();
        Converted();
        Assert.Null(_sessions.Add("/a.mkv", Film("ac3"), direct: false));
        Assert.NotNull(_sessions.Add("/a.mp4", Film("aac"), direct: true)); // costs nothing
        _clock.Advance(WatchSessions.MayReplace + TimeSpan.FromSeconds(1));
        Assert.NotNull(_sessions.Add("/a.mkv", Film("ac3"), direct: false));
        Assert.Null(_sessions.Playlist(oldest));
    }

    [Theory] // WATCH-07
    [InlineData(30, 0)] // hardly begun
    [InlineData(31, 26)]
    [InlineData(100, 0)] // a shorter file since
    public void Playing_carries_on_a_little_before_the_saved_place(double saved, double start) => Assert.Equal(start, WatchPlan.StartAt(saved, 100));

    [Fact] // WATCH-07
    public void A_day_later_it_goes_back_further() => Assert.Equal((55, 45, 0), (WatchPlan.StartAt(60, 100, TimeSpan.FromHours(23)), WatchPlan.StartAt(60, 100, TimeSpan.FromDays(1)), WatchPlan.StartAt(30, 100, TimeSpan.FromDays(9))));

    [Theory] // WATCH-09
    [InlineData(1, 5)] // the file holds 1 and 2; 3 has no file; on to the next season
    [InlineData(2, 5)]
    [InlineData(3, 5)] // without a file itself
    [InlineData(5, null)] // the last one
    [InlineData(10, 11)] // specials
    [InlineData(11, null)]
    public void The_next_episode_is_the_first_with_a_file_after_this_ones(int from, int? next)
    {
        SonarrEpisode Episode(int id, int season, int number, int file) => new(id, season, number, null, null, file > 0, true, file);
        List<SonarrEpisode> show = [Episode(5, 2, 1, 23), Episode(11, 0, 4, 32), Episode(10, 0, 1, 31), Episode(3, 1, 3, 0), Episode(2, 1, 2, 21), Episode(1, 1, 1, 21), Episode(6, 2, 2, 0)];
        Assert.Equal(next, WatchPlan.Next(show, show.Single(e => e.Id == from))?.Id);
    }

    [Theory] // WATCH-48
    [InlineData(1, 3)] // 2 isn't downloaded
    [InlineData(3, null)] // the last one
    [InlineData(4, null)] // not in a series
    public void The_next_film_is_the_first_downloaded_one_after_it_in_its_series(int from, int? next)
    {
        RadarrMovieIn Film(int id, int year, bool here, int series) => new(id, $"Film {id}", year, null, null, true, here, true, 0, null, 0, null, null, Collection: series > 0 ? new("Series", series) : null);
        List<RadarrMovieIn> films = [Film(3, 2010, true, 9), Film(5, 2006, true, 8), Film(2, 2005, false, 9), Film(1, 2000, true, 9), Film(4, 1999, true, 0)];
        Assert.Equal(next, WatchPlan.NextFilm(films, from)?.Id);
    }

    [Theory] // WATCH-24
    [InlineData(5, 1)] // the file before holds 1 and 2: it starts with 1; 3 has no file
    [InlineData(2, null)] // its own file starts the show
    [InlineData(3, 1)]
    [InlineData(11, 10)]
    [InlineData(10, null)]
    public void The_previous_episode_is_where_the_file_before_starts(int from, int? previous)
    {
        SonarrEpisode Episode(int id, int season, int number, int file) => new(id, season, number, null, null, file > 0, true, file);
        List<SonarrEpisode> show = [Episode(5, 2, 1, 23), Episode(11, 0, 4, 32), Episode(10, 0, 1, 31), Episode(3, 1, 3, 0), Episode(2, 1, 2, 21), Episode(1, 1, 1, 21)];
        Assert.Equal(previous, WatchPlan.Previous(show, show.Single(e => e.Id == from))?.Id);
    }

    [Fact] // WATCH-25
    public void A_subtitle_that_came_since_is_listed_and_the_others_keep_their_keys()
    {
        var video = Path.Combine(_dir, "film.mkv");
        List<WatchSubtitle> Look() => WatchSubtitle.Of(video, Film("ac3"), Directory.GetFiles(_dir, "*.srt"));
        File.WriteAllText(Path.Combine(_dir, "film.fr.srt"), "x");
        var id = _sessions.Add(video, Film("ac3"), direct: false, Look(), look: Look)!.Value;
        File.WriteAllText(Path.Combine(_dir, "film.en.srt"), "x"); // before it by name
        Assert.Equal([("f0", "fr"), ("f1", "en")], _sessions.LookAgain(id)!.Select(t => (t.Key, t.Language!)));
        Assert.Equal(2, _sessions.LookAgain(id)!.Count);
        Assert.Null(_sessions.LookAgain(Guid.NewGuid()));
    }

    [Theory] // WATCH-08: "item:position, w when watched, @minute"
    [InlineData("", null)]
    [InlineData("1:500@1 2:500@1", 1)] // one file with two episodes: it starts with the first
    [InlineData("1:0w@1 2:0w@1", 5)]
    [InlineData("5:0w@1 6:0w@1 1:0w@1 2:0w@1", 7)] // marked together, in any order: after the last of them
    [InlineData("5:0w@1 1:0w@2", 5)] // the first season again: on from there
    [InlineData("99:20@3 5:20@1", 5)] // 99 left Sonarr
    [InlineData("7:0w@1", null)]
    [InlineData("10:0w@1 7:0w@1", null)] // a whole show with specials: the last isn't a special
    public void A_show_goes_on_after_what_was_watched_last(string rows, int? next)
    {
        SonarrEpisode Episode(int id, int season, int number, int file) => new(id, season, number, null, null, file > 0, true, file);
        List<SonarrEpisode> show = [Episode(10, 0, 1, 31), Episode(11, 0, 2, 32), Episode(1, 1, 1, 21), Episode(2, 1, 2, 21), Episode(5, 2, 1, 23), Episode(6, 2, 2, 24), Episode(7, 2, 3, 25)];
        var watched = rows.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Split(':', '@')).Select(r => new WatchProgress
        {
            ItemId = int.Parse(r[0]), Position = int.Parse(r[1].TrimEnd('w')), Watched = r[1].EndsWith('w'), Duration = 1000,
            UpdatedAt = DateTime.UnixEpoch.AddMinutes(int.Parse(r[2])),
        });
        Assert.Equal(next, WatchPlan.Continue(show, watched)?.Id);
    }

    [Fact] // WATCH-06/07
    public async Task The_place_is_saved_per_user_for_every_episode_in_the_file()
    {
        var file = Path.Combine(_dir, "a.mp4");
        File.WriteAllText(file, "film");
        await using var app = new TestApp(s => s.Replace(ServiceDescriptor.Singleton<Ffmpeg>(_ffmpeg)));
        app.Arr.Respond = (path, _) => Task.FromResult(path switch
        {
            "episode/1" or "episode/2" or "episode/3" => Json($$"""{"id": {{path[^1]}}, "seriesId": 7, "seasonNumber": 1, "episodeNumber": {{path[^1]}}, "hasFile": true, "monitored": true, "episodeFileId": {{(path[^1] == '3' ? 12 : 11)}}}"""),
            "episode?seriesId=7" => Json("""
                [{"id": 3, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 3, "title": "Three", "hasFile": true, "monitored": true, "episodeFileId": 12},
                 {"id": 1, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 1, "hasFile": true, "monitored": true, "episodeFileId": 11},
                 {"id": 2, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 2, "hasFile": true, "monitored": true, "episodeFileId": 11}]
                """),
            "episodefile?seriesId=7" => Json("[]"),
            "episodefile/11" => Json($$"""{"id": 11, "seriesId": 7, "size": 1, "path": {{JsonSerializer.Serialize(file)}}}"""),
            "series/7" => Json("""{"id": 7, "title": "Show"}"""),
            _ => Status(HttpStatusCode.NotFound),
        });
        var http = app.Api();
        async Task<string> Instance(string name)
        {
            using var r = await http.PostAsJsonAsync($"/api/apps/{name}/instances", new { api_url = $"http://{name}:1", api_key = "0123456789abcdef0123456789abcdef" });
            return (await r.Content.ReadFromJsonAsync<JsonNode>())!["id"]!.GetValue<string>();
        }
        var (sonarr, radarr, lidarr) = (await Instance("sonarr"), await Instance("radarr"), await Instance("lidarr"));
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            db.WatchProgress.Add(new() { UserId = 99, InstanceId = Guid.Parse(sonarr), ItemId = 1, SeriesId = 7, Position = 900, Duration = 1000 }); // someone else's
            db.SaveChanges();
        }
        async Task<HttpStatusCode> Save(string instance, int item, double position, double duration = 1000) =>
            (await http.PutAsJsonAsync($"/api/instances/{instance}/watch/{item}/progress", new { position, duration })).StatusCode;
        async Task<string> Saved(string instance, string query = "") => string.Join(" ", JsonNode.Parse(await http.GetStringAsync($"/api/instances/{instance}/watch{query}"))!.AsArray()
            .OrderBy(p => (int)p!["item_id"]!).Select(p => $"{p!["item_id"]}:{p["position"]}{((bool)p["watched"]! ? "w" : "")}"));
        async Task<string?> Continue(int series = 7) =>
            await http.GetStringAsync($"/api/instances/{sonarr}/watch/continue?series_id={series}") is { Length: > 0 } text ? (string?)JsonNode.Parse(text)!["code"] : null;
        async Task<double> StartsAt(int item)
        {
            using var r = await http.PostAsJsonAsync($"/api/instances/{sonarr}/watch/{item}", new { video = new[] { "h264" }, audio = new[] { "aac" } });
            var body = (await r.Content.ReadFromJsonAsync<JsonNode>())!;
            Assert.Equal((3, "S01E03", "Three"), ((int)body["next"]!["item_id"]!, (string)body["next"]!["code"]!, (string)body["next"]!["title"]!)); // WATCH-09
            Assert.Equal(7, (int)body["series_id"]!); // WATCH-35
            return (double)body["position"]!;
        }

        Assert.Equal(0, await StartsAt(1));
        Assert.Equal("", await Saved(sonarr));
        Assert.Null(await Continue()); // someone else watched it
        Assert.All(await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Save(sonarr, 1, 500))), s => Assert.Equal(HttpStatusCode.NoContent, s)); // at once
        Assert.Equal("1:500 2:500", await Saved(sonarr, "?series_id=7"));
        Assert.Equal("", await Saved(sonarr, "?series_id=8"));
        Assert.Equal(495, await StartsAt(2));
        Assert.Equal("S01E01", await Continue()); // WATCH-08

        await Save(sonarr, 2, 900); // 90%
        Assert.Equal("1:0w 2:0w", await Saved(sonarr));
        Assert.Equal("S01E03", await Continue());
        Assert.Equal(0, await StartsAt(1));
        await Save(sonarr, 1, 200); // watched again: it stays watched, and carries on
        Assert.Equal("1:200w 2:200w", await Saved(sonarr));
        Assert.Equal("S01E01", await Continue());
        Assert.Equal(HttpStatusCode.NoContent, await Save(sonarr, 3, 950));
        Assert.Null(await Continue()); // nothing left

        await Save(radarr, 5, 40); // never played since RnHuntarr started
        Assert.Equal("5:40", await Saved(radarr));
        Assert.Equal(HttpStatusCode.BadRequest, await Save(radarr, 5, -1));
        Assert.Equal(HttpStatusCode.BadRequest, await Save(radarr, 5, 1, 0));
        Assert.Equal(HttpStatusCode.NotFound, await Save(lidarr, 5, 40));

        var stranger = app.Api(signIn: false);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync($"/api/instances/{sonarr}/watch")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.PutAsJsonAsync($"/api/instances/{sonarr}/watch/1/progress", new { position = 1, duration = 2 })).StatusCode);
    }

    [Fact]
    public async Task The_api_plays_an_episode_or_movie_and_needs_a_sign_in()
    {
        var video = Path.Combine(_dir, "video");
        string Write(string relative, string content)
        {
            var path = Path.Combine(_dir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            return path;
        }
        string Path1(string name, string content = "film") => JsonSerializer.Serialize(Write(name, content));
        var film = Write("movies/Film.mkv", "film");
        await using var app = new TestApp(s => s.Replace(ServiceDescriptor.Singleton<Ffmpeg>(_ffmpeg)), settings: new() { ["VIDEO_DIR"] = video });
        app.Arr.Respond = (path, _) => Task.FromResult(path switch
        {
            "episode/101" => Json("""{"id": 101, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 2, "title": "Two", "hasFile": true, "monitored": true, "episodeFileId": 11}"""),
            "episode/102" => Json("""{"id": 102, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 3, "hasFile": false, "monitored": true}"""),
            "episode?seriesId=7" => Json("""[{"id": 101, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 2, "hasFile": true, "monitored": true, "episodeFileId": 11}]"""),
            "episodefile?seriesId=7" => Json("[]"),
            "episodefile/11" => Json($$"""{"id": 11, "seriesId": 7, "size": 1, "path": {{Path1("tv/a.mp4")}}}"""),
            "series/7" => Json("""{"id": 7, "title": "Show", "images": [{"coverType": "poster", "url": "/MediaCover/7/poster.jpg?lastWrite=1"}]}"""),
            "movie/5" => Json($$$"""{"id": 5, "title": "Film", "year": 2020, "hasFile": true, "collection": {"title": "Films", "tmdbId": 9}, "movieFile": {"id": 31, "movieId": 5, "path": {{{JsonSerializer.Serialize(film)}}}}}"""),
            "movie" => Json("""[{"id": 9, "title": "Film II", "year": 2022, "hasFile": true, "collection": {"tmdbId": 9}}, {"id": 5, "title": "Film", "year": 2020, "hasFile": true, "collection": {"tmdbId": 9}}]"""), // WATCH-48
            "movie/6" => Json($$$"""{"id": 6, "title": "Notes", "year": 2020, "hasFile": true, "movieFile": {"id": 32, "movieId": 6, "path": {{{Path1("movies/notes.txt")}}}}}"""),
            "movie/7" => Json($$$"""{"id": 7, "title": "Broken", "year": 2020, "hasFile": true, "movieFile": {"id": 33, "movieId": 7, "path": {{{Path1("movies/b.mkv", "broken")}}}}}"""),
            "movie/8" => Json($$$"""{"id": 8, "title": "Gone", "year": 2020, "hasFile": true, "movieFile": {"id": 34, "movieId": 8, "path": {{{JsonSerializer.Serialize(Path.Combine(_dir, "gone.mkv"))}}}}}"""),
            _ => Status(HttpStatusCode.NotFound),
        });
        var http = app.Api();
        async Task<string> Instance(string name)
        {
            using var r = await http.PostAsJsonAsync($"/api/apps/{name}/instances", new { api_url = $"http://{name}:1", api_key = "0123456789abcdef0123456789abcdef" });
            return (await r.Content.ReadFromJsonAsync<JsonNode>())!["id"]!.GetValue<string>();
        }
        async Task<(HttpStatusCode Status, JsonNode Body)> Play(string instance, int item, bool convert = false)
        {
            using var r = await http.PostAsJsonAsync($"/api/instances/{instance}/watch/{item}", new { video = new[] { "h264" }, audio = new[] { "aac" }, convert });
            return (r.StatusCode, (await r.Content.ReadFromJsonAsync<JsonNode>())!);
        }
        var (sonarr, radarr) = (await Instance("sonarr"), await Instance("radarr"));

        var (_, episode) = await Play(sonarr, 101);
        Assert.EndsWith("/cover/7/poster.jpg", (string)episode["poster"]!); // WATCH-50
        Assert.Equal(("direct", "Show", "S01E02 · Two"), ((string)episode["mode"]!, (string)episode["title"]!, (string)episode["detail"]!));
        using (var part = await http.SendAsync(new(HttpMethod.Get, (string)episode["url"]!) { Headers = { Range = new(1, 2) } }))
        {
            Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
            Assert.Equal("video/mp4", part.Content.Headers.ContentType!.MediaType);
            Assert.Equal("il", await part.Content.ReadAsStringAsync());
        }
        Assert.Equal(HttpStatusCode.NotFound, (await Play(sonarr, 102)).Status);

        Write("tv/a.en.srt", "hello"); // WATCH-15
        (_, episode) = await Play(sonarr, 101);
        Assert.Equal(("f0", "en"), ((string)episode["subtitles"]![0]!["key"]!, (string)episode["subtitles"]![0]!["language"]!));
        var subtitle = ((string)episode["url"]!).Replace("/file", "/subtitles/f0");
        using (var r = await http.GetAsync(subtitle))
        {
            Assert.Equal("text/vtt; charset=utf-8", r.Content.Headers.ContentType!.ToString());
            Assert.EndsWith("hello", await r.Content.ReadAsStringAsync());
        }
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(subtitle.Replace("f0", "f1"))).StatusCode);
        Assert.Equal("converted", (string)(await Play(sonarr, 101, convert: true)).Body["mode"]!);

        _ffmpeg.Instant = 1;
        // WATCH-58: a TV fetches its stream without a sign-in, that one only, and while it lasts
        var television = app.Api(signIn: false);
        async Task<JsonNode> OnTv(int item, string instance, string? burn = null)
        {
            using var r = await http.PostAsJsonAsync($"/api/instances/{instance}/watch/{item}", new { video = new[] { "h264" }, audio = new[] { "aac" }, tv = true, burn, late = 2 });
            return (await r.Content.ReadFromJsonAsync<JsonNode>())!;
        }
        var shown = await OnTv(101, sonarr);
        Assert.Matches("^/api/tv/[0-9a-f]{64}/video.mp4$", (string)shown["url"]!);
        using (var part = await television.SendAsync(new(HttpMethod.Get, (string)shown["url"]!) { Headers = { Range = new(1, 2) } }))
        {
            Assert.Equal((HttpStatusCode.PartialContent, "il", "*"), (part.StatusCode, await part.Content.ReadAsStringAsync(), part.Headers.GetValues("Access-Control-Allow-Origin").Single()));
        }
        Assert.Equal(HttpStatusCode.OK, (await television.SendAsync(new(HttpMethod.Head, (string)shown["url"]!))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await television.SendAsync(new(HttpMethod.Options, (string)shown["url"]!))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await television.GetAsync($"/api/watch/{shown["session"]}/file")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await television.GetAsync($"/api/tv/{shown["session"]}/video.mp4")).StatusCode);
        (await http.DeleteAsync($"/api/watch/{shown["session"]}")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await television.GetAsync((string)shown["url"]!)).StatusCode);
        shown = await OnTv(101, sonarr, "f0"); // its text is drawn in
        Assert.Equal("converted", (string)shown["mode"]!);
        Assert.Contains("#EXTM3U", await television.GetStringAsync((string)shown["url"]!));
        Assert.Equal("segment 9", await television.GetStringAsync(((string)shown["url"]!).Replace("index.m3u8", "9.ts")));
        Assert.EndsWith("hello", File.ReadAllText(Path.Combine(_ffmpeg.Runs[^1].Folder, "..", "words.vtt")));
        (await http.DeleteAsync($"/api/watch/{shown["session"]}")).EnsureSuccessStatusCode();
        // WATCH-53: the show's own language, before the usual one
        _ffmpeg.Mp4 = new(1000, [new(0, "video", "h264", "yuv420p"), new(1, "audio", "aac", Language: "eng", Default: true), new(2, "audio", "aac", Language: "jpn")]);
        async Task<int> Sound(int show)
        {
            using var r = await http.PostAsJsonAsync($"/api/instances/{sonarr}/watch/101", new { video = new[] { "h264" }, audio = new[] { "aac" }, audio_language = "en", show_audio = new Dictionary<string, string> { [$"{show}"] = "ja" } });
            var body = (await r.Content.ReadFromJsonAsync<JsonNode>())!;
            (await http.DeleteAsync($"/api/watch/{body["session"]}")).EnsureSuccessStatusCode(); // only so many at once
            return (int)body["audio_track"]!;
        }
        Assert.Equal((2, 1), (await Sound(7), await Sound(8)));
        _ffmpeg.Mp4 = null;

        var (_, movie) = await Play(radarr, 5);
        var url = (string)movie["url"]!;
        Assert.Equal((9, "Film II", 2022), ((int)movie["next_film"]!["item_id"]!, (string)movie["next_film"]!["title"]!, (int)movie["next_film"]!["year"]!)); // WATCH-48
        Assert.Null(episode["next_film"]);
        Assert.Contains("#EXTM3U", await http.GetStringAsync(url));
        Assert.Equal("segment 9", await http.GetStringAsync(url.Replace("index.m3u8", "9.ts")));
        Assert.Equal($"file:{Path.GetFullPath(film)}", _ffmpeg.Runs[^1].Input);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(url.Replace("index.m3u8", "9999.ts"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(url.Replace("index.m3u8", "file"))).StatusCode);

        // VENC-05: an encoded copy the browser plays wins over converting the original
        var copy = Path.ChangeExtension(Path.Combine(video, "movies", Path.GetRelativePath(Path.GetPathRoot(film)!, film)), ".mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.WriteAllText(copy, "copy");
        Assert.Equal("copy", await http.GetStringAsync((string)(await Play(radarr, 5)).Body["url"]!));

        // WATCH-21: another sound than the default is converted, from the original
        using (var r = await http.PostAsJsonAsync($"/api/instances/{radarr}/watch/5", new { video = new[] { "h264" }, audio = new[] { "aac" }, audio_track = 2 }))
        {
            var other = (await r.Content.ReadFromJsonAsync<JsonNode>())!;
            Assert.Equal(("converted", 2, 2), ((string)other["mode"]!, (int)other["audio_track"]!, other["audio_tracks"]!.AsArray().Count));
        }

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await Play(radarr, 6)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Play(radarr, 7)).Status);
        Assert.Contains("Mount your Radarr folder", (string)(await Play(radarr, 8)).Body["error"]!);

        var stranger = app.Api(signIn: false);
        foreach (var path in new[] { subtitle, url, url.Replace("index.m3u8", "9.ts"), url.Replace("index.m3u8", "file") })
            Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.PostAsJsonAsync($"/api/instances/{radarr}/watch/5", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.DeleteAsync(url.Replace("/index.m3u8", ""))).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync(url.Replace("/index.m3u8", ""))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(url)).StatusCode);
    }
}
