using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Subtitles;

namespace RnHuntarr.Transcode;

/// <summary>VENC-27: a downloaded file in another container than the wanted one.</summary>
public sealed record ContainerFile(int FileId, int MediaId, string Title, int Year, int Season, List<int> Episodes, string? EpisodeTitle, string Name, long Size, string Container);
/// <summary><paramref name="Checked"/>: files looked at; <paramref name="KeepDays"/>: how long the originals are kept (SUBS-20).</summary>
public sealed record ContainerFiles(int Checked, string Target, int KeepDays, List<ContainerFile> Files);

/// <summary>VENC-27: the Non-MKV (or Non-MP4) tab of a Sonarr or Radarr library.</summary>
public static class ContainerEndpoints
{
    public static void MapContainerEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/instances/{id:guid}/containers", (Guid id, bool? refresh, HttpResponse response, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
            {
                if (instance.App is not (ArrApp.Sonarr or ArrApp.Radarr)) return Results.NotFound();
                var s = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                // as the other lists (SUBS-05): the last one at once, always stale, so the UI has it checked again
                var read = await cache.Get(instance, $"containers/{s.VideoContainer}", refresh == true, t => Check(client, instance, cache, s.VideoContainer, refresh == true, t), ct, freshFor: TimeSpan.Zero);
                read.Describe(response);
                return Results.Ok(read.Value with { KeepDays = s.RemovalKeepDays });
            }));

        // Queues files to be converted, in the background; the list below says how far they are. The UI asks first.
        app.MapPost("/api/instances/{id:guid}/containers/convert", (Guid id, RemoveBody body, HuntarrDb db, ArrClientFactory arr, Encoder encoder, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
            {
                if (instance.App is not (ArrApp.Sonarr or ArrApp.Radarr)) return Results.NotFound();
                if (body.FileIds is not { Count: > 0 } ids) return Results.ValidationProblem(new Dictionary<string, string[]> { ["file_ids"] = ["Required."] });
                var s = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                var files = (await SubtitleEndpoints.Files(s, client, instance.App, ids, ct)).Where(f => f.Path is not null && !ContainerChanger.Is(f.Path, s.VideoContainer));
                return Results.Ok(new { Queued = await encoder.EnqueueRemovals(db, id, instance.App, EncodeJob.Container, [s.VideoContainer], files, ct) });
            }));
        app.MapGet("/api/instances/{id:guid}/containers/jobs", (Guid id, HuntarrDb db, Encoder encoder, TimeProvider clock, CancellationToken ct) =>
            SubtitleEndpoints.Jobs(id, EncodeJob.Container, db, encoder, clock, ct));
    }

    private static async Task<ContainerFiles> Check(ArrClient client, Instance instance, ArrCache cache, string target, bool refresh, CancellationToken ct)
    {
        var seen = 0;
        var other = new ConcurrentBag<ContainerFile>();
        void Look(IEnumerable<SubtitleEndpoints.Item> items)
        {
            foreach (var i in items)
            {
                if (i.Path is not { } path) continue;
                Interlocked.Increment(ref seen);
                if (ContainerChanger.Is(path, target)) continue;
                other.Add(new(i.FileId, i.MediaId, i.Title, i.Year, i.Season, i.Episodes, i.EpisodeTitle, path[(path.LastIndexOfAny(['/', '\\']) + 1)..], i.Size, Path.GetExtension(path).TrimStart('.').ToLowerInvariant()));
            }
        }
        if (instance.App == ArrApp.Sonarr) await SubtitleEndpoints.Episodes(client, instance, cache, refresh, _ => true, Look, ct);
        else Look(await SubtitleEndpoints.Movies(client, instance, cache, refresh, ct));
        return new(seen, target, 0, [.. other.OrderBy(f => f.Title, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Season).ThenBy(f => f.Episodes.FirstOrDefault())]);
    }
}
