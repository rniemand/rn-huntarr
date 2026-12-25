using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RnHuntarr.Data;
using RnHuntarr.Transcode;
using RnHuntarr.Watch;

namespace RnHuntarr.Tests;

/// <summary>WATCH-43: the intro is the sound a season's episodes share.</summary>
public sealed class IntroFinderTests
{
    private static int At(double seconds) => (int)(seconds / IntroFinder.Step);
    private static uint[] Sound(int seed, int length) { var r = new Random(seed); return [.. Enumerable.Range(0, length).Select(_ => (uint)r.NextInt64(1L << 32))]; }
    /// <summary>So many seconds of its own sound, with the intro (always the same 60 s) at a time; each copy a little different, as another encode is.</summary>
    private static uint[] Episode(int seed, double? introAt, int intro = 1, double length = 600)
    {
        var (all, random) = (Sound(seed, At(length)), new Random(seed));
        if (introAt is { } at)
            foreach (var (v, i) in Sound(-intro, At(60)).Select((v, i) => (v, i))) all[At(at) + i] = i % 3 == 0 ? v : v ^ (1u << random.Next(32));
        return all;
    }

    [Fact]
    public void Finds_the_shared_stretch_wherever_each_has_it()
    {
        var found = IntroFinder.Shared(Episode(1, 40), Episode(2, 200))!.Value;
        Assert.InRange(found.From, 39, 43);
        Assert.InRange(found.To, 95, 100); // never past its end
        Assert.Null(IntroFinder.Shared(Episode(1, 40), Episode(2, null)));
        Assert.Null(IntroFinder.Shared(new uint[4000], new uint[4000])); // silence
        Assert.Null(IntroFinder.Shared(Episode(1, 40), Episode(1, 40))); // the same episode twice: longer than any intro
        Assert.Null(IntroFinder.Shared([], Episode(1, 40)));
    }

    [Fact]
    public void Two_others_must_agree_when_there_are_enough()
    {
        Assert.Equal((10, 70), IntroFinder.Agreed([(10, 70), (300, 330), (11, 70)], 4));
        Assert.Null(IntroFinder.Agreed([(10, 70), (300, 330)], 4));
        Assert.Equal((10, 70), IntroFinder.Agreed([(10, 70)], 1));
        Assert.Null(IntroFinder.Agreed([], 2));
    }

    private sealed class FakeFfmpeg() : Ffmpeg(new ConfigurationBuilder().Build())
    {
        public int Read;
        public override Task<MediaProbe> Probe(string path, CancellationToken ct) => File.ReadAllText(path) == "broken" ? throw new EncodeException("no")
            : Task.FromResult(new MediaProbe(1500, [new(0, "video", "h264"), new(1, "audio", "aac")]));
        public override Task<uint[]> Fingerprint(string path, int stream, double from, double seconds, CancellationToken ct)
        {
            Interlocked.Increment(ref Read);
            var parts = File.ReadAllText(path).Split(' ');
            if (from > 0) // WATCH-60: the last quarter
            {
                Assert.Equal((1, 1125, 375), (stream, from, seconds));
                return Task.FromResult(Episode(int.Parse(parts[0]) + 100, parts.Length > 2 ? double.Parse(parts[2]) - from : null, 2, seconds));
            }
            Assert.Equal((1, 600), (stream, seconds));
            return Task.FromResult(Episode(int.Parse(parts[0]), parts.Length > 1 ? double.Parse(parts[1]) : null));
        }
    }

    [Fact]
    public async Task Each_file_is_compared_once_and_again_when_it_changes_or_more_came()
    {
        var folder = Directory.CreateTempSubdirectory("rnh-intro-").FullName;
        var ffmpeg = new FakeFfmpeg();
        await using var app = new TestApp(s => s.Replace(ServiceDescriptor.Singleton<Ffmpeg>(ffmpeg)));
        app.Api();
        var finder = app.Services.GetRequiredService<IntroFinder>();
        finder.Pause = TimeSpan.Zero;
        var instance = Guid.NewGuid();
        async Task Db(Func<HuntarrDb, Task> run) { using var scope = app.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>(); await run(db); await db.SaveChangesAsync(); }
        string Name(int id) => Path.Combine(folder, $"e{id}.mkv");
        Task Add(int id, string text, int season = 1) => Db(db =>
        {
            File.WriteAllText(Name(id), text);
            db.MediaFiles.Add(new() { InstanceId = instance, FileId = id, MediaId = 7, Season = season, Path = Name(id), Size = text.Length, ModifiedMs = id });
            return Task.CompletedTask;
        });
        async Task<string> Found(string kind = "intro")
        {
            var said = "";
            await Db(async db => { foreach (var id in Enumerable.Range(1, 5)) if (File.Exists(Name(id))) foreach (var p in await IntroFinder.Of(db, instance, id, Name(id), default)) if (p.Kind == kind) said += $"{id}:{Math.Round(p.From / 10) * 10} "; });
            return said.Trim();
        }
        try
        {
            await Add(1, "1 40"); await Add(2, "2 200"); await Add(3, "3"); await Add(4, "broken"); await Add(5, "5 40", season: 2);
            Assert.Equal((0, 0), (await finder.Pass(default), ffmpeg.Read)); // off
            await Db(db => { db.GeneralSettings.Single().FindIntros = true; return Task.CompletedTask; });
            Assert.Equal(2, await finder.Pass(default));
            Assert.Equal("1:40 2:200", await Found()); // 5 is alone in its season
            var read = ffmpeg.Read;
            await finder.Pass(default);
            await finder.Pass(default);
            Assert.InRange(ffmpeg.Read, read, read + 12); // 3 was compared with two, so perhaps once more; then never again
            read = ffmpeg.Read;

            await Db(db => { db.MediaFiles.Remove(db.MediaFiles.Single(f => f.FileId == 5)); return Task.CompletedTask; });
            File.Delete(Name(5));
            await Add(5, "6 100");
            Assert.Equal(1, await finder.Pass(default)); // only the new one
            Assert.Equal("1:40 2:200 5:100", await Found());
            Assert.Equal("", await Found("credits"));
            File.WriteAllText(Name(1), "an upgrade");
            Assert.Equal("2:200 5:100", await Found()); // not what was true of the old file

            // WATCH-60: 1400 to 1460 s, and the last minute of all, which counts to the end
            await Db(db => { db.MediaFiles.RemoveRange(db.MediaFiles); return Task.CompletedTask; });
            await Add(1, "11 40 1400"); await Add(2, "12 200 1440");
            await finder.Pass(default);
            Assert.Equal("1:40 2:200", await Found());
            Assert.Equal("1:1400 2:1440", await Found("credits"));
            await Db(async db =>
            {
                Assert.InRange((await IntroFinder.Of(db, instance, 1, Name(1), default)).Single(p => p.Kind == "credits").To, 1455, 1460);
                Assert.Equal(1500, (await IntroFinder.Of(db, instance, 2, Name(2), default)).Single(p => p.Kind == "credits").To);
            });
        }
        finally { Directory.Delete(folder, true); }
    }
}
