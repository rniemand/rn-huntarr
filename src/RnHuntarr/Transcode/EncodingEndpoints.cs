using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Transcode;

/// <summary>SUBS-22: a file as it was before a removal; Until: when it is deleted by itself.</summary>
public sealed record KeptOriginal(long Id, string Name, string Kind, long Size, DateTimeOffset? Until);

/// <summary>ENC-01..07: encoder status, the queue (pause, resume, cancel), queuing an album and restoring originals.</summary>
public static class EncodingEndpoints
{
    public sealed record OnlyBody(List<long>? FileIds, List<long>? JobIds);

    private static readonly EncodeStatus[] Finished = [EncodeStatus.Done, EncodeStatus.Skipped, EncodeStatus.Failed, EncodeStatus.Cancelled, EncodeStatus.Restored];
    private static readonly string[] ReportKinds = ["music", "episodes", "movies", EncodeJob.Subtitles, EncodeJob.Audio, EncodeJob.Container];

    public static void MapEncodingEndpoints(this IEndpointRouteBuilder app)
    {
        // What the Encoding settings tab shows: the formats, whether ffmpeg is there and whether the backup folder is writable.
        // VENC-03/04: and for video, HandBrake's version and presets and whether the video folder is writable.
        app.MapGet("/api/encoding/status", async (Ffmpeg ffmpeg, HandBrake handBrake, EncodePaths paths, CancellationToken ct) => Results.Ok(new
        {
            Ffmpeg = await ffmpeg.Version(ct),
            BackupDir = paths.BackupDir,
            BackupWritable = Writable(paths.BackupDir),
            HandBrake = await handBrake.Version(ct),
            // VENC-13: a hardware preset is available only when HandBrake found that encoder (GPU passed to the container)
            Presets = await handBrake.HardwareEncoders(ct) is var hardware
                ? (await handBrake.Presets(ct)).Select(p => new { p.Category, p.Name, p.Description, p.Container,
                    Available = p.Hardware is null || hardware.Contains(p.Hardware) })
                : null,
            VideoDir = paths.VideoDir,
            VideoWritable = Directory.Exists(paths.VideoDir) && Writable(paths.VideoDir),
            Formats = EncodeFormats.All.Select(f => new
            {
                Key = f.Key, f.Value.Label, f.Value.Extension, Lossless = EncodeFormats.IsLossless(f.Value.Codec),
                Qualities = f.Value.Qualities.Select(q => new { Key = q.Key, q.Value.Label }),
            }),
        }));

        // ENC-07: the queue: counts, then queued and running files first, then the latest finished ones.
        // ENC-12: active_page / recent_page page each list by limit.
        app.MapGet("/api/encoding/queue", async (int? limit, [FromQuery(Name = "active_page")] int? activePage, [FromQuery(Name = "recent_page")] int? recentPage,
            string? q, string? kind, string? status, HuntarrDb db, Encoder encoder, CancellationToken ct) =>
        {
            if (Active(db, q, kind, status) is not { } matching) return BadFilter(); // ENC-36
            var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
            var counts = await db.EncodeJobs.Where(j => j.ClearedAt == null).GroupBy(j => j.Status).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
            var take = Math.Clamp(limit ?? 200, 0, 1000);
            var active = await matching.AsNoTracking()
                .OrderByDescending(j => j.Status == EncodeStatus.Running).ThenBy(j => j.Position ?? j.Id).ThenBy(j => j.Id).Skip(Skip(activePage, take)).Take(take).ToListAsync(ct);
            var done = await db.EncodeJobs.AsNoTracking().Where(j => Finished.Contains(j.Status) && j.ClearedAt == null)
                .OrderByDescending(j => j.FinishedAt).ThenByDescending(j => j.Id).Skip(Skip(recentPage, take)).Take(take).ToListAsync(ct);
            foreach (var j in active.Concat(done).Where(j => j.Status != EncodeStatus.Skipped || j.App != ArrApp.Lidarr)) j.Command = EncodeFormats.Command(j); // ENC-09
            foreach (var j in active.Where(j => j.Status == EncodeStatus.Running))
                (j.Progress, j.EtaSeconds) = (encoder.ProgressOf(j.Id), encoder.EtaOf(j.Id)); // VENC-10, ENC-13
            foreach (var j in active.Where(j => j.SizeBefore is null)) // ENC-19: the size of a file still waiting, read from disk
                j.SizeBefore = new FileInfo(j.SourcePath) is { Exists: true } file ? file.Length : null; // one look: the encoder may replace the file meanwhile
            return Results.Ok(new
            {
                Enabled = settings.EncodingEnabled,
                Sonarr = settings.VideoEncodingSonarr, // VENC-01
                Radarr = settings.VideoEncodingRadarr,
                Format = settings.EncodingFormat, // ENC-11: the artist page offers Encode for albums not in it
                Container = settings.VideoContainer, // VENC-27: the name of the libraries' tab
                Paused = settings.EncodingPaused,
                Watching = counts.GetValueOrDefault(EncodeStatus.Queued) > 0 && encoder.HeldForViewers(settings), // ENC-47
                LowMemory = encoder.LowMemory && counts.GetValueOrDefault(EncodeStatus.Queued) > 0, // VENC-21
                encoder.Progress, // ENC-10
                Queued = counts.GetValueOrDefault(EncodeStatus.Queued),
                Running = counts.GetValueOrDefault(EncodeStatus.Running),
                Held = counts.GetValueOrDefault(EncodeStatus.Held), // VENC-07
                Failed = counts.GetValueOrDefault(EncodeStatus.Failed), // ENC-31
                Finished = Finished.Sum(s => counts.GetValueOrDefault(s)),
                Matching = await matching.CountAsync(ct),
                Active = active,
                Recent = done,
            });
        });

        app.MapPost("/api/encoding/pause", async (HuntarrDb db, Encoder encoder, CancellationToken ct) => { await encoder.SetPaused(db, true, ct); return Results.NoContent(); });
        app.MapPost("/api/encoding/resume", async (HuntarrDb db, Encoder encoder, CancellationToken ct) => { await encoder.SetPaused(db, false, ct); return Results.NoContent(); });
        app.MapPost("/api/encoding/cancel", async (string? q, string? kind, string? status, HttpRequest request, HuntarrDb db, Encoder encoder, CancellationToken ct) =>
        {
            var (only, bad) = await Only(request, "job_ids", b => b.JobIds, ct); // ENC-41: just these, if waiting
            if (bad is not null) return bad;
            if (only is not null) return Results.Ok(new { Cancelled = await encoder.CancelWaiting(db, only, ct) });
            return Active(db, q, kind, status) is not { } matching ? BadFilter()
                : Results.Ok(new { Cancelled = await encoder.CancelAll(db, ct, string.IsNullOrWhiteSpace(q + kind + status) ? null : matching) });
        });

        // ENC-33: cancel one job.
        app.MapPost("/api/encoding/jobs/{jobId:long}/cancel", async (long jobId, HuntarrDb db, Encoder encoder, CancellationToken ct) =>
            await encoder.Cancel(db, jobId, ct) ? Results.NoContent()
                : !await db.EncodeJobs.AnyAsync(j => j.Id == jobId, ct) ? Results.NotFound()
                : Results.Json(new { error = "Only a waiting or running job can be cancelled." }, statusCode: StatusCodes.Status409Conflict));

        // Clears finished files from the list, except encoded ones whose original can still be restored. ENC-16: jobs that
        // went well are only hidden, for the report.
        app.MapDelete("/api/encoding/finished", async (HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            var cleared = db.EncodeJobs.Where(j => Finished.Contains(j.Status) && j.ClearedAt == null && !(j.Status == EncodeStatus.Done && j.BackupPath != null));
            var hidden = await cleared.Where(j => j.Status == EncodeStatus.Done)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.ClearedAt, clock.GetUtcNow().UtcDateTime), ct);
            return Results.Ok(new { Deleted = hidden + await cleared.Where(j => j.Status != EncodeStatus.Done).ExecuteDeleteAsync(ct) });
        });

        // ENC-20: the History tab: finished files, filtered by name and result, sorted and paged on the server.
        app.MapGet("/api/encoding/history", async (int? page, int? size, string? sort, bool? desc, string? q, string? status, HuntarrDb db, CancellationToken ct) =>
        {
            var jobs = db.EncodeJobs.AsNoTracking().Where(j => Finished.Contains(j.Status) && j.ClearedAt == null);
            if (!string.IsNullOrEmpty(status))
            {
                if (!Enum.TryParse<EncodeStatus>(status, true, out var s) || !Finished.Contains(s))
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["status must be done, skipped, failed, cancelled or restored."] });
                jobs = jobs.Where(j => j.Status == s);
            }
            if (q?.Trim().ToLowerInvariant() is { Length: > 0 } text)
                jobs = jobs.Where(j => j.SourcePath.ToLower().Contains(text) || (j.OutputPath != null && j.OutputPath.ToLower().Contains(text)));
            var down = desc ?? sort is null;
            IOrderedQueryable<EncodeJob> sorted = (sort ?? "finished") switch
            {
                "finished" => down ? jobs.OrderByDescending(j => j.FinishedAt) : jobs.OrderBy(j => j.FinishedAt),
                "file" => down ? jobs.OrderByDescending(j => j.SourcePath) : jobs.OrderBy(j => j.SourcePath),
                "status" => down ? jobs.OrderByDescending(j => j.Status) : jobs.OrderBy(j => j.Status),
                "before" => down ? jobs.OrderByDescending(j => j.SizeBefore) : jobs.OrderBy(j => j.SizeBefore),
                "after" => down ? jobs.OrderByDescending(j => j.SizeAfter) : jobs.OrderBy(j => j.SizeAfter),
                "saved" => down ? jobs.OrderByDescending(j => j.SizeBefore - j.SizeAfter) : jobs.OrderBy(j => j.SizeBefore - j.SizeAfter),
                _ => null!,
            };
            if (sorted is null)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["sort"] = ["sort must be finished, file, status, before, after or saved."] });
            var take = Math.Clamp(size ?? 25, 1, 100);
            var items = await (down ? sorted.ThenByDescending(j => j.Id) : sorted.ThenBy(j => j.Id)).Skip(Skip(page, take)).Take(take).ToListAsync(ct);
            foreach (var j in items.Where(j => j.Status != EncodeStatus.Skipped || j.App != ArrApp.Lidarr)) j.Command = EncodeFormats.Command(j); // ENC-09
            return Results.Ok(new { Total = await jobs.CountAsync(ct), Items = items });
        });

        // ENC-16: the Reporting tab, of all time or the last ?days=. Sizes are those logged as each job ran. Restored files don't count: their
        // original is back. A file done more than once counts each time. Failures are those not cleared from History.
        app.MapGet("/api/encoding/report", async (int? days, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            var jobs = db.EncodeJobs.AsNoTracking().Where(j => j.Status == EncodeStatus.Done || j.Status == EncodeStatus.Failed);
            if (days is > 0 and <= 3650)
            {
                var since = clock.GetUtcNow().UtcDateTime.AddDays(-days.Value);
                jobs = jobs.Where(j => j.FinishedAt >= since);
            }
            var done = jobs.Where(j => j.Status == EncodeStatus.Done);
            var groups = await jobs.GroupBy(j => new { j.App, j.Format, j.Status }).Select(g => new
            {
                g.Key.App, g.Key.Format, g.Key.Status, Files = g.Count(),
                Before = g.Sum(j => j.SizeBefore != null && j.SizeAfter != null ? j.SizeBefore.Value : 0),
                After = g.Sum(j => j.SizeBefore != null && j.SizeAfter != null ? j.SizeAfter.Value : 0),
            }).ToListAsync(ct);
            // how many tracks went is only in the job's message: "3 non-English subtitles removed."
            var removed = await done.Where(j => EncodeJob.Removals.Contains(j.Format)).GroupBy(j => new { j.Format, j.Message })
                .Select(g => new { g.Key.Format, g.Key.Message, Files = g.Count() }).ToListAsync(ct);
            var backups = done.Where(j => j.BackupPath != null && !EncodeJob.Removals.Contains(j.Format));
            return Results.Ok(new
            {
                Kinds = groups.GroupBy(g => EncodeJob.Removals.Contains(g.Format) ? g.Format : g.App switch { ArrApp.Lidarr => "music", ArrApp.Sonarr => "episodes", _ => "movies" })
                    .OrderBy(k => Array.IndexOf(ReportKinds, k.Key)).Select(k =>
                    {
                        var ok = k.Where(g => g.Status == EncodeStatus.Done).ToList();
                        return new
                        {
                            Kind = k.Key, Files = ok.Sum(g => g.Files), Failed = k.Sum(g => g.Files) - ok.Sum(g => g.Files), SizeBefore = ok.Sum(g => g.Before), SizeAfter = ok.Sum(g => g.After),
                            Tracks = removed.Where(r => r.Format == k.Key).Sum(r => int.TryParse(r.Message?.Split(' ')[0], out var n) ? n * r.Files : 0),
                        };
                    }),
                Backups = await backups.CountAsync(ct),
                BackupSize = await backups.SumAsync(j => j.SizeBefore ?? 0, ct),
                // what freed space: an encoded video is a copy beside its original
                Biggest = await done.Where(j => (j.App == ArrApp.Lidarr || EncodeJob.Removals.Contains(j.Format)) && j.SizeBefore > j.SizeAfter)
                    .OrderByDescending(j => j.SizeBefore - j.SizeAfter).ThenByDescending(j => j.Id).Take(5).ToListAsync(ct),
                Failures = await jobs.Where(j => j.Status == EncodeStatus.Failed).GroupBy(j => j.Message).Select(g => new { Message = g.Key, Files = g.Count() })
                    .OrderByDescending(g => g.Files).ThenBy(g => g.Message).Take(5).ToListAsync(ct),
            });
        });

        // SUBS-22: the files kept as they were before a removal, those whose days are over first.
        app.MapGet("/api/encoding/originals", async (HuntarrDb db, CancellationToken ct) =>
        {
            var days = (await db.GeneralSettings.AsNoTracking().SingleAsync(ct)).RemovalKeepDays;
            var jobs = await db.EncodeJobs.AsNoTracking().Where(j => j.Status == EncodeStatus.Done && EncodeJob.Removals.Contains(j.Format) && j.BackupPath != null).OrderBy(j => j.FinishedAt).ToListAsync(ct);
            return jobs.AsParallel().AsOrdered().WithDegreeOfParallelism(4).Select(j => new KeptOriginal(j.Id, Path.GetFileName(j.SourcePath), j.Format, Subtitles.TrackRemover.KeptSize(j),
                j.FinishedAt is { } at ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)).AddDays(days) : null)).ToList();
        });
        app.MapPost("/api/encoding/originals/delete", async (HttpRequest request, HuntarrDb db, CancellationToken ct) =>
        {
            var (only, bad) = await Only(request, "job_ids", b => b.JobIds, ct);
            if (bad is not null || only is null) return bad ?? Results.ValidationProblem(new Dictionary<string, string[]> { ["job_ids"] = ["Required."] });
            var (deleted, errors) = (0, new List<string>());
            foreach (var ids in only.Chunk(500))
                foreach (var job in await db.EncodeJobs.Where(j => ids.Contains(j.Id) && EncodeJob.Removals.Contains(j.Format) && j.BackupPath != null).ToListAsync(ct))
                    if (await Subtitles.TrackRemover.Forget(db, job, ct) is { } error) errors.Add(error);
                    else deleted++;
            return errors.Count == 0 ? Results.Ok(new { Deleted = deleted })
                : Results.Json(new { error = $"{(deleted > 0 ? $"Deleted {deleted}, but not the rest. " : "")}{string.Join(" ", errors.Take(5))}", deleted }, statusCode: StatusCodes.Status409Conflict);
        });

        app.MapPost("/api/encoding/jobs/{jobId:long}/restore", async (long jobId, HuntarrDb db, Encoder encoder, CancellationToken ct) =>
            await db.EncodeJobs.FindAsync([jobId], ct) is not { } job ? Results.NotFound()
                : await encoder.Restore(db, job, ct) is { } error ? Results.Json(new { error }, statusCode: StatusCodes.Status409Conflict)
                : Results.NoContent());

        // ENC-31: queue a failed job again, or every one.
        app.MapPost("/api/encoding/jobs/{jobId:long}/retry", async (long jobId, HuntarrDb db, Encoder encoder, CancellationToken ct) =>
        {
            if (await db.EncodeJobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == jobId, ct) is not { } job) return Results.NotFound();
            var (queued, off) = await encoder.Retry(db, new HashSet<long> { jobId }, ct);
            return queued > 0 ? Results.NoContent() : Results.Json(new
            {
                error = job.Status != EncodeStatus.Failed ? "Only a failed job can be tried again."
                    : off > 0 ? $"Turn on {job.App} encoding in Settings → Encoding first." : "This file is queued again already, or was done since.",
            }, statusCode: StatusCodes.Status409Conflict);
        });
        app.MapPost("/api/encoding/retry", async (HttpRequest request, HuntarrDb db, Encoder encoder, CancellationToken ct) =>
        {
            var (only, bad) = await Only(request, "job_ids", b => b.JobIds, ct); // ENC-42: just these
            if (bad is not null) return bad;
            var (queued, off) = await encoder.Retry(db, only, ct);
            return Results.Ok(new { Queued = queued, Off = off });
        });

        // ENC-42: put the originals of several jobs back, of any album.
        app.MapPost("/api/encoding/restore", async (HttpRequest request, HuntarrDb db, Encoder encoder, CancellationToken ct) =>
        {
            var (only, bad) = await Only(request, "job_ids", b => b.JobIds, ct);
            if (bad is not null || only is null) return bad ?? Results.ValidationProblem(new Dictionary<string, string[]> { ["job_ids"] = ["Required."] });
            var jobs = new List<EncodeJob>();
            foreach (var ids in only.Chunk(500))
                jobs.AddRange(await db.EncodeJobs.Where(j => ids.Contains(j.Id) && j.Status == EncodeStatus.Done && j.BackupPath != null).ToListAsync(ct));
            var (restored, errors) = await RestoreAll(db, encoder, jobs);
            return errors.Count == 0 ? Results.Ok(new { Restored = restored })
                : Results.Json(new { error = $"{(restored > 0 ? $"Restored {restored}, but not the rest. " : "")}{string.Join(" ", errors)}", restored }, statusCode: StatusCodes.Status409Conflict);
        });

        // ENC-17: download an encoded file's original from the backup folder. The path comes from the job, never the request.
        app.MapGet("/api/encoding/jobs/{jobId:long}/backup", async (long jobId, HuntarrDb db, CancellationToken ct) =>
            await db.EncodeJobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == jobId, ct) is not { Status: EncodeStatus.Done, BackupPath: { } path }
                ? Results.Json(new { error = "This file has no backup." }, statusCode: StatusCodes.Status404NotFound)
                : !File.Exists(path) ? Results.Json(new { error = $"The backup is gone: {path}." }, statusCode: StatusCodes.Status404NotFound)
                : TypedResults.PhysicalFile(path, "application/octet-stream", Path.GetFileName(path), enableRangeProcessing: true));

        // ENC-30: delete an original from the backup folder; the encoded file in the library stays. The UI asks first.
        app.MapDelete("/api/encoding/jobs/{jobId:long}/backup", async (long jobId, HuntarrDb db, EncodePaths paths, CancellationToken ct) =>
        {
            if (await db.EncodeJobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == jobId, ct) is not { Status: EncodeStatus.Done, BackupPath: { } path } job)
                return Results.Json(new { error = "This file has no backup." }, statusCode: StatusCodes.Status404NotFound);
            if (EncodeJob.Removals.Contains(job.Format)) return Results.Json(new { error = "Use Jobs → Reporting to delete this original." }, statusCode: StatusCodes.Status409Conflict); // SUBS-22: it can be more than one file
            if (!File.Exists(path)) // the job keeps its path: the backup folder may just not be mounted
                return Results.Json(new { error = $"The backup is gone: {path}." }, statusCode: StatusCodes.Status404NotFound);
            // an encode may be reading this backup, or about to move another original into its folder
            if (await db.EncodeJobs.AnyAsync(j => j.Status == EncodeStatus.Running && j.InstanceId == job.InstanceId && j.App == ArrApp.Lidarr && j.AlbumId == job.AlbumId, ct))
                return Results.Json(new { error = "This album is being encoded. Try again when that's done." }, statusCode: StatusCodes.Status409Conflict);
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Results.Json(new { error = $"Can't delete {Path.GetFileName(path)}: {e.Message} Is the backup folder mounted read-write?" }, statusCode: StatusCodes.Status409Conflict);
            }
            EncodePaths.PruneEmpty(paths.BackupDir, Path.GetDirectoryName(path));
            // ENC-26: every encode made from it. The file is gone, so this is saved even if the browser has left.
            await db.EncodeJobs.Where(j => j.BackupPath == path).ExecuteUpdateAsync(s => s.SetProperty(j => j.BackupPath, (string?)null), CancellationToken.None);
            return Results.NoContent();
        });

        // ENC-30: every original in the backup folder, by artist and album. What Lidarr no longer has goes by its folders' names.
        app.MapGet("/api/instances/{id:guid}/backups", (Guid id, bool? refresh, HttpResponse response, HuntarrDb db, ArrClientFactory arr, ArrCache cache,
                CancellationToken ct) =>
            LibraryEndpoints.With(ArrApp.Lidarr, id, db, arr, ct, async (client, instance) =>
            {
                var artists = await LibraryEndpoints.Artists(cache, instance, client, refresh == true, ct);
                var albums = await LibraryEndpoints.AllAlbums(cache, instance, client, refresh == true, ct);
                ArrCache.Describe(response, artists, albums);
                var artistNames = artists.Value.ToDictionary(a => a.Id, a => a.ArtistName);
                var albumTitles = albums.Value.ToDictionary(a => a.Id, a => a.Title);
                var jobs = await db.EncodeJobs.AsNoTracking().Where(j => j.InstanceId == id && j.App == ArrApp.Lidarr && j.Status == EncodeStatus.Done && j.BackupPath != null)
                    .OrderByDescending(j => j.Id).Select(j => new { j.Id, j.ArtistId, j.AlbumId, Path = j.BackupPath! }).ToListAsync(ct);
                return Results.Ok(jobs.DistinctBy(j => j.Path) // ENC-26: a re-encoded file has several jobs, one original
                    .Select(j => (Job: j, File: new FileInfo(j.Path))).Where(b => b.File.Exists)
                    .GroupBy(b => b.Job.ArtistId).Select(artist => new
                    {
                        Id = artist.Key, Name = artistNames.GetValueOrDefault(artist.Key) ?? artist.First().File.Directory?.Parent?.Name ?? "Unknown artist",
                        Albums = artist.GroupBy(b => b.Job.AlbumId).Select(album => new
                        {
                            Id = album.Key, Title = albumTitles.GetValueOrDefault(album.Key) ?? album.First().File.Directory?.Name ?? "Unknown album",
                            Files = album.OrderBy(b => b.Job.Path, StringComparer.OrdinalIgnoreCase).Select(b => new { JobId = b.Job.Id, b.File.Name, Size = b.File.Length }),
                        }).OrderByTitle(a => a.Title),
                    }).OrderByTitle(a => a.Name));
            }));

        // ENC-02: queue an album's files with the current default format and quality.
        app.MapPost("/api/instances/{id:guid}/albums/{albumId:int}/encode", (Guid id, int albumId, HuntarrDb db, ArrClientFactory arr,
                Encoder encoder, CancellationToken ct) =>
            LibraryEndpoints.With(ArrApp.Lidarr, id, db, arr, ct, async (client, _) =>
            {
                if (await EncodingOn(db, ct) is not { } settings) return EncodingOff();
                var files = await client.Get<List<LidarrTrackFile>>($"trackfile?albumId={albumId}", ct);
                return Results.Ok(new { Queued = await encoder.Enqueue(db, id, files, settings, ct) });
            }));

        // ENC-02: queue every album of an artist the same way.
        app.MapPost("/api/instances/{id:guid}/artists/{artistId:int}/encode", (Guid id, int artistId, HuntarrDb db, ArrClientFactory arr,
                Encoder encoder, CancellationToken ct) =>
            LibraryEndpoints.With(ArrApp.Lidarr, id, db, arr, ct, async (client, _) =>
            {
                if (await EncodingOn(db, ct) is not { } settings) return EncodingOff();
                var files = await client.Get<List<LidarrTrackFile>>($"trackfile?artistId={artistId}", ct);
                return Results.Ok(new { Queued = await encoder.Enqueue(db, id, files, settings, ct) });
            }));

        // ENC-18: one track file, from the Encode candidates list.
        app.MapPost("/api/instances/{id:guid}/trackfiles/{fileId:int}/encode", (Guid id, int fileId, HuntarrDb db, ArrClientFactory arr,
                Encoder encoder, CancellationToken ct) =>
            LibraryEndpoints.With(ArrApp.Lidarr, id, db, arr, ct, async (client, _) =>
                await EncodingOn(db, ct) is not { } settings ? EncodingOff()
                    : Results.Ok(new { Queued = await encoder.Enqueue(db, id, [await client.Get<LidarrTrackFile>($"trackfile/{fileId}", ct)], settings, ct) })));

        // ENC-18: every file in the library still to encode (what Encode would queue), from the cached track file lists.
        app.MapGet("/api/instances/{id:guid}/encoding/candidates", (Guid id, bool? refresh, bool? changed, HttpResponse response, HuntarrDb db,
                ArrClientFactory arr, ArrCache cache, Encoder encoder, CancellationToken ct) =>
            LibraryEndpoints.With(ArrApp.Lidarr, id, db, arr, ct, async (client, instance) =>
            {
                if (await EncodingOn(db, ct) is not { } settings) return EncodingOff();
                var (files, artists) = await Candidates(db, encoder, cache, instance, client, settings, refresh == true, changed == true, response, ct);
                files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(artists.GetValueOrDefault(a.File.ArtistId), artists.GetValueOrDefault(b.File.ArtistId)) is not 0 and var by
                    ? by : StringComparer.Ordinal.Compare(a.File.Path, b.File.Path));
                return Results.Ok(files.Select(c => new // made one by one while sending: there can be 100,000
                {
                    c.File.Id, c.File.Path, c.File.Size, c.File.AlbumId, c.File.ArtistId, Quality = c.File.Quality?.Quality?.Name,
                    ArtistName = artists.GetValueOrDefault(c.File.ArtistId), Folder = Path.GetFileName(Path.GetDirectoryName(c.File.Path)),
                    c.Lossy, FromBackup = c.Backup is not null, // ENC-26
                }));
            }));

        // ENC-18: queue every candidate at once, or (ENC-34) only those of file_ids.
        app.MapPost("/api/instances/{id:guid}/encoding/candidates/encode", (Guid id, HttpRequest request, HttpResponse response, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, Encoder encoder, CancellationToken ct) =>
            LibraryEndpoints.With(ArrApp.Lidarr, id, db, arr, ct, async (client, instance) =>
            {
                if (await EncodingOn(db, ct) is not { } settings) return EncodingOff();
                var (only, bad) = await Only(request, "file_ids", b => b.FileIds, ct);
                if (bad is not null) return bad;
                var (files, _) = await Candidates(db, encoder, cache, instance, client, settings, false, false, response, ct);
                return Results.Ok(new { Queued = await encoder.Enqueue(db, id, files.Select(c => c.File).Where(f => only?.Contains(f.Id) != false), settings, ct) });
            }));

        // What the album page needs: how many of its files are queued, and how many originals can be restored.
        app.MapGet("/api/instances/{id:guid}/albums/{albumId:int}/encoding", async (Guid id, int albumId, HuntarrDb db, CancellationToken ct) =>
        {
            var jobs = db.EncodeJobs.Where(j => j.InstanceId == id && j.AlbumId == albumId);
            return Results.Ok(new
            {
                Queued = await jobs.CountAsync(j => j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Running, ct),
                Restorable = await jobs.Where(j => j.Status == EncodeStatus.Done && j.BackupPath != null).Select(j => j.BackupPath).Distinct().CountAsync(ct),
            });
        });

        // ENC-05: put back every original of an album that has a backup.
        app.MapPost("/api/instances/{id:guid}/albums/{albumId:int}/restore", async (Guid id, int albumId, HttpRequest request, HuntarrDb db, Encoder encoder,
            CancellationToken ct) =>
        {
            var (only, bad) = await Only(request, "job_ids", b => b.JobIds, ct); // ENC-37: just these of the album's
            if (bad is not null) return bad;
            var jobs = await db.EncodeJobs.Where(j => j.InstanceId == id && j.AlbumId == albumId && j.Status == EncodeStatus.Done && j.BackupPath != null)
                .ToListAsync(ct);
            var (restored, errors) = await RestoreAll(db, encoder, jobs.Where(j => only?.Contains(j.Id) != false));
            return errors.Count == 0 ? Results.Ok(new { Restored = restored })
                : Results.Json(new { error = string.Join(" ", errors), restored }, statusCode: StatusCodes.Status409Conflict);
        });
    }

    /// <summary>Puts the originals of these done jobs back, with one rescan per album: how many, and each different error.
    /// Never cancelled: files move, so closing the page mustn't leave an album half recorded, or not rescanned.</summary>
    private static async Task<(int Restored, List<string> Errors)> RestoreAll(HuntarrDb db, Encoder encoder, IEnumerable<EncodeJob> jobs)
    {
        var (restored, errors) = (0, new List<string>());
        var all = jobs.ToList();
        foreach (var job in all.Where(j => EncodeJob.Removals.Contains(j.Format)).OrderByDescending(j => j.Id)) // SUBS-20: the last first: each has the file as the one before left it
            if (await encoder.Restore(db, job, CancellationToken.None) is { } error) errors.Add(error);
            else restored++;
        foreach (var album in all.Where(j => !EncodeJob.Removals.Contains(j.Format)).DistinctBy(j => j.BackupPath).GroupBy(j => (j.InstanceId, j.AlbumId)).ToList()) // ENC-26: a re-encoded file has several jobs, one original
        {
            var before = restored;
            foreach (var job in album)
                if (await encoder.Restore(db, job, CancellationToken.None, rescan: false) is { } error) errors.Add(error);
                else restored++;
            if (restored > before)
                await encoder.Rescan(db, album.Key.InstanceId, album.Key.AlbumId, album.Select(j => Path.GetDirectoryName(j.SourcePath)!).Distinct(), CancellationToken.None);
        }
        return (restored, [.. errors.Distinct()]);
    }

    /// <summary>The ids an optional JSON body limits an action to; null without a body, an error when a body has none (never taken for "all").
    /// Read by hand, as a body parameter would refuse a request without one.</summary>
    private static async Task<(HashSet<long>? Ids, IResult? Error)> Only(HttpRequest request, string name, Func<OnlyBody, List<long>?> ids, CancellationToken ct)
    {
        if (!request.HasJsonContentType()) return (null, null);
        try
        {
            if (await request.ReadFromJsonAsync<OnlyBody>(ct) is { } body && ids(body) is { } list) return ([.. list], null);
        }
        catch (System.Text.Json.JsonException) { }
        return (null, Results.ValidationProblem(new Dictionary<string, string[]> { [name] = ["Required."] }));
    }

    /// <summary>ENC-36: the waiting and running jobs, by file or folder name, kind (as in the report) and status; null when one of those is unknown.</summary>
    private static IQueryable<EncodeJob>? Active(HuntarrDb db, string? q, string? kind, string? status)
    {
        var jobs = db.EncodeJobs.Where(j => j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Running || j.Status == EncodeStatus.Held);
        if (!string.IsNullOrEmpty(status))
        {
            if (!Enum.TryParse<EncodeStatus>(status, true, out var s) || s is not (EncodeStatus.Queued or EncodeStatus.Running or EncodeStatus.Held)) return null;
            jobs = jobs.Where(j => j.Status == s);
        }
        if (!string.IsNullOrEmpty(kind))
        {
            if (!ReportKinds.Contains(kind)) return null;
            if (EncodeJob.Removals.Contains(kind)) jobs = jobs.Where(j => j.Format == kind);
            else
            {
                var app = kind switch { "music" => ArrApp.Lidarr, "episodes" => ArrApp.Sonarr, _ => ArrApp.Radarr };
                jobs = jobs.Where(j => j.App == app && !EncodeJob.Removals.Contains(j.Format));
            }
        }
        return q?.Trim().ToLowerInvariant() is { Length: > 0 } text ? jobs.Where(j => j.SourcePath.ToLower().Contains(text)) : jobs;
    }

    private static IResult BadFilter() => Results.ValidationProblem(new Dictionary<string, string[]>
        { ["filter"] = [$"kind must be {string.Join(", ", ReportKinds)}; status queued, running or held."] });

    private static async Task<GeneralSettings?> EncodingOn(HuntarrDb db, CancellationToken ct) =>
        await db.GeneralSettings.AsNoTracking().SingleAsync(ct) is { EncodingEnabled: true } s ? s : null;

    private static IResult EncodingOff() =>
        Results.Json(new { error = "Turn on encoding in Settings → Encoding first." }, statusCode: StatusCodes.Status409Conflict);

    /// <summary>ENC-18: the library's files still to encode, and the artists' names. One cached track file list per artist with files.</summary>
    private static async Task<(List<Encoder.Candidate> Files, Dictionary<int, string> Artists)> Candidates(HuntarrDb db, Encoder encoder, ArrCache cache, Instance instance,
        ArrClient client, GeneralSettings settings, bool refresh, bool changedOnly, HttpResponse response, CancellationToken ct)
    {
        var choose = await encoder.Chooser(db, instance.Id, null, settings, ct);
        var found = new List<Encoder.Candidate>();
        var qualities = new Dictionary<string, RadarrQuality>(); // one of each, not one per file
        var (artists, reads) = await LibraryEndpoints.AllFiles(cache, instance, client, refresh, changedOnly,
            (_, files) =>
            {
                foreach (var c in choose(files))
                {
                    var quality = c.File.Quality;
                    if (quality?.Quality?.Name is { } name && !qualities.TryAdd(name, quality)) quality = qualities[name];
                    found.Add(c with { File = c.File with { MediaInfo = null, Quality = quality } }); // the audio details aren't needed, and big
                }
            }, ct);
        ArrCache.Describe(response, reads);
        return (found, artists.ToDictionary(a => a.Id, a => a.ArtistName));
    }

    private static int Skip(int? page, int size) => (int)Math.Min(int.MaxValue, (Math.Max(page ?? 1, 1) - 1L) * size);

    internal static bool Writable(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, ".rnh-write-test");
            lock (Encoder.Probe)
            {
                File.WriteAllText(probe, "");
                File.Delete(probe);
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
