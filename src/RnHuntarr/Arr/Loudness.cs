using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;
using RnHuntarr.Transcode;

namespace RnHuntarr.Arr;

/// <summary>PLAY-40: how loud a song is, so the player can play quiet and loud ones alike. Measured when a player first asks, one song at a time, and kept: a library nobody plays costs nothing.</summary>
public sealed class Loudness(IServiceScopeFactory scopes, Ffmpeg ffmpeg, ILogger<Loudness> log)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);
    /// <summary>What R 128 says of silence, and of anything too short to tell.</summary>
    private const double Silent = -69;
    private readonly SemaphoreSlim _one = new(1);

    /// <summary>In LUFS; null: it isn't known.</summary>
    public async Task<double?> Of(Guid instance, int file, Func<Task<string?>> path, CancellationToken ct)
    {
        if (await Known(instance, file, ct) is { } known) return known.Lufs;
        await _one.WaitAsync(ct);
        try
        {
            if (await Known(instance, file, ct) is { } meanwhile) return meanwhile.Lufs;
            if (await path() is not { } at || !File.Exists(at)) return null; // perhaps only a disk that isn't mounted
            double? lufs;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Timeout);
            try { lufs = await ffmpeg.Loudness(at, limit.Token); }
            catch (EncodeException e) { log.LogDebug("The loudness of {Path} can't be measured: {Error}", at, e.Message); lufs = null; }
            catch (Win32Exception) { return null; } // no ffmpeg here
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; } // a slow disk: another time
            var row = new SongLoudness { InstanceId = instance, FileId = file, Lufs = lufs is { } l && double.IsFinite(l) && l > Silent ? l : null };
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            db.SongLoudness.Add(row);
            await db.SaveChangesAsync(CancellationToken.None);
            return row.Lufs;
        }
        finally { _one.Release(); }
    }

    private async Task<SongLoudness?> Known(Guid instance, int file, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<HuntarrDb>().SongLoudness.AsNoTracking().SingleOrDefaultAsync(l => l.InstanceId == instance && l.FileId == file, ct);
    }
}
