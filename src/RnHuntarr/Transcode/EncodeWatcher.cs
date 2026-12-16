using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Transcode;

public sealed record LidarrHistoryEvent(int AlbumId, int ArtistId);

/// <summary>
/// ENC-06: while auto-encode is on, asks each Lidarr instance every minute for the tracks it imported since the last
/// look, and queues their albums' files. It starts from the moment it's turned on (or RnHuntarr starts): the existing
/// library is never queued by itself.
/// </summary>
public sealed class EncodeWatcher(IServiceScopeFactory scopes, ArrClientFactory arr, Encoder encoder, TimeProvider clock,
    ILogger<EncodeWatcher> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private readonly Dictionary<Guid, DateTimeOffset> _since = [];

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Check(ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogError(e, "Checking Lidarr for new tracks to encode failed");
            }
            try { await Task.Delay(Interval, clock, ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    public async Task Check(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
        if (!settings.EncodingEnabled || !settings.EncodingAuto)
        {
            _since.Clear();
            return;
        }
        var instances = await db.Instances.AsNoTracking()
            .Where(i => i.App == ArrApp.Lidarr && i.DeletedAt == null && i.ApiUrl != "" && i.ApiKey != "").ToListAsync(ct);
        foreach (var instance in instances)
        {
            var now = clock.GetUtcNow();
            if (!_since.TryGetValue(instance.Id, out var since))
            {
                _since[instance.Id] = now;
                continue;
            }
            try
            {
                var client = arr.Create(instance, settings);
                var events = await client.Get<List<LidarrHistoryEvent>>(
                    $"history/since?date={Uri.EscapeDataString(since.UtcDateTime.ToString("o"))}&eventType=trackFileImported", ct);
                foreach (var album in events.Select(e => e.AlbumId).Where(a => a > 0).Distinct())
                {
                    var files = await client.Get<List<LidarrTrackFile>>($"trackfile?albumId={album}", ct);
                    var queued = await encoder.Enqueue(db, instance.Id, files, settings, ct);
                    if (queued > 0) log.LogInformation("Queued {Count} new tracks from {Instance} to encode", queued, instance.Name);
                }
                _since[instance.Id] = now;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning("Couldn't check {Instance} for new tracks to encode: {Error}", instance.Name, ArrErrors.Describe(e, instance.App));
            }
        }
    }
}
