using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RnHuntarr.Data;
using RnHuntarr.Transcode;
using RnHuntarr.Watch;

namespace RnHuntarr.Tests;

/// <summary>WATCH-44</summary>
public sealed class SeekPicturesTests
{
    private static byte[] Jpeg(byte n) => [0xFF, 0xD8, 0xFF, 0xDB, n, 0xFF, 0x00, 0xD8, 0xFF, 0xD9];

    private sealed class FakeFfmpeg() : Ffmpeg(new ConfigurationBuilder().Build())
    {
        public int Made;
        public override Task<MediaProbe> Probe(string path, CancellationToken ct) => Task.FromResult(new MediaProbe(25, [new(0, "video", "h264")]));
        public override Task Encode(IReadOnlyList<string> args, Action<TimeSpan>? progress, CancellationToken ct)
        {
            Made++;
            if (args.Any(a => a.EndsWith("bad.mkv"))) throw new EncodeException("no");
            File.WriteAllBytes(args[^1], [.. Jpeg(0), .. Jpeg(1), .. Jpeg(2)]);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Each_file_gets_its_pictures_once_and_they_go_with_it()
    {
        var folder = Directory.CreateTempSubdirectory("rnh-seek-").FullName;
        var ffmpeg = new FakeFfmpeg();
        await using var app = new TestApp(s => s.Replace(ServiceDescriptor.Singleton<Ffmpeg>(ffmpeg)));
        app.Api();
        var pictures = app.Services.GetRequiredService<SeekPictures>();
        pictures.Pause = TimeSpan.Zero;
        async Task Db(Func<HuntarrDb, Task> run) { using var scope = app.Services.CreateScope(); await run(scope.ServiceProvider.GetRequiredService<HuntarrDb>()); }
        string film = Path.Combine(folder, "film.mkv"), bad = Path.Combine(folder, "bad.mkv");
        await Db(async db =>
        {
            foreach (var (path, id) in new[] { (film, 1), (bad, 2), (Path.Combine(folder, "gone.mkv"), 3) })
            {
                if (id < 3) await File.WriteAllTextAsync(path, "video");
                var file = new FileInfo(path);
                db.MediaFiles.Add(new() { InstanceId = Guid.NewGuid(), FileId = id, Path = path, Size = 5, ModifiedMs = id < 3 ? new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds() : 1 });
            }
            await db.SaveChangesAsync();
        });
        Assert.Equal(0, await pictures.Pass(default)); // off
        await Db(db => db.GeneralSettings.ExecuteUpdateAsync(u => u.SetProperty(s => s.VideoSeekPicturesAhead, true)));
        Assert.Equal(0, await pictures.Pass(default)); // only with pictures on the seek bar
        await Db(db => db.GeneralSettings.ExecuteUpdateAsync(u => u.SetProperty(s => s.VideoSeekPictures, true)));

        Assert.Equal(1, await pictures.Pass(default));
        foreach (var (at, n) in new[] { (9.9, 0), (10, 1), (9999, 2) }) Assert.Equal(Jpeg((byte)n), await pictures.At(film, at, default));
        Assert.Null(await pictures.At(bad, 0, default)); // the player makes its own, or shows the time alone
        Assert.Equal((0, 2), (await pictures.Pass(default), ffmpeg.Made)); // neither is tried again

        await Db(db => db.MediaFiles.ExecuteDeleteAsync());
        await pictures.Pass(default);
        Assert.Null(await pictures.At(film, 0, default));
        Directory.Delete(folder, recursive: true);
    }
}
