using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

/// <summary>HOME-13: a show, movie, artist or album a file belongs to.</summary>
public sealed record ImportItem(int Id, string Title, int Year = 0);
public sealed record ImportEpisode(int Id, int SeasonNumber, int EpisodeNumber, string? Title);
public sealed record ImportTrack(int Id, string? Number, string? Title);
/// <summary>HOME-13: a file of a finished download, what the *arr takes it for, and why it wouldn't import it.</summary>
public sealed record ImportFile(string Path, string Name, long Size, ImportItem? Item, List<ImportEpisode> Episodes, ImportItem? Album, int AlbumReleaseId,
    List<ImportTrack> Tracks, int QualityId, string? Quality, List<string> Languages, List<string> Reasons);
public sealed record ImportFiles(List<ImportFile> Files, List<ImportItem> Qualities);
/// <summary>What the person says a file is; the *arr's own answer stands for whatever is absent.</summary>
public sealed record ImportChoice(string? Path, int? ItemId, List<int>? EpisodeIds, int? AlbumId, int? AlbumReleaseId, List<int>? TrackIds, int? QualityId);
public sealed record ImportBody(string? DownloadId, List<ImportChoice>? Files);
/// <summary><c>Imported</c>: how many of the files the *arr's history says it imported; null when it couldn't be read. <c>Running</c>: still at it.</summary>
public sealed record ImportResult(int? Imported, int Of, bool Running);

/// <summary>HOME-13: importing a finished download the *arr couldn't by itself, with its manual import. Only files the *arr lists for that
/// download are ever sent back, with what it said about them, so a path can't be made up.</summary>
public static class ManualImportEndpoints
{
    private sealed record Kind(string Item, string ItemId, string ImportedEvent);
    private static readonly Dictionary<ArrApp, Kind> Kinds = new()
    {
        [ArrApp.Sonarr] = new("series", "seriesId", "downloadFolderImported"),
        [ArrApp.Radarr] = new("movie", "movieId", "downloadFolderImported"),
        [ArrApp.Lidarr] = new("artist", "artistId", "trackFileImported"),
    };

    public static void MapManualImportEndpoints(this IEndpointRouteBuilder app)
    {
        const string route = "/api/instances/{id:guid}/manual-import";

        app.MapGet(route, (Guid id, string? download_id, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
            For(id, download_id, db, arr, ct, async (client, app, kind) =>
            {
                var files = Files(client, download_id!, ct);
                var qualities = Qualities(client, ct);
                await Task.WhenAll(files, qualities);
                return Results.Ok(new ImportFiles(files.Result.Select(f => Row(f, app, kind)).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                    qualities.Result.Select(q => new ImportItem((int?)q["id"] ?? 0, (string?)q["name"] ?? "")).ToList()));
            }));

        // Asks the *arr again with another show, movie or album: Sonarr finds the episodes and Lidarr the tracks, and each says what it thinks now.
        app.MapPost(route + "/match", (Guid id, ImportBody body, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
            For(id, body.DownloadId, db, arr, ct, async (client, app, kind) =>
            {
                var picked = await Picked(client, body, ct);
                if (picked is null) return UnknownFile();
                if (picked.Any(p => p.Choice.ItemId is not > 0 || (app == ArrApp.Lidarr && p.Choice.AlbumId is not > 0)))
                    return Invalid("files", "Say what each file is.");
                var qualities = picked.Any(p => p.Choice.QualityId is not null) ? await Qualities(client, ct) : [];
                var request = new JsonArray();
                foreach (var (file, choice) in picked)
                {
                    if (!SetQuality(file, choice, qualities)) return Invalid("quality_id", "Not one of its qualities.");
                    var item = Common(file, body.DownloadId!);
                    item["id"] = file["id"]?.DeepClone();
                    item["name"] = file["name"]?.DeepClone();
                    item[kind.ItemId] = choice.ItemId;
                    if (app == ArrApp.Sonarr) item["episodeIds"] = new JsonArray();
                    if (app == ArrApp.Lidarr)
                    {
                        item["albumId"] = choice.AlbumId;
                        item["replaceExistingFiles"] = true; // here it only means: match these files alone, not with the album's current ones
                    }
                    request.Add(item);
                }
                var answers = (await client.Post<JsonArray>("manualimport", request, ct)).OfType<JsonObject>().ToDictionary(a => (string?)a["path"] ?? "");
                var titles = new Dictionary<int, JsonObject>(); // Sonarr's answer has only the show's id
                if (app != ArrApp.Lidarr)
                    foreach (var item in picked.Select(p => p.Choice.ItemId!.Value).Distinct()) titles[item] = await client.Get<JsonObject>($"{kind.Item}/{item}", ct);
                return Results.Ok(picked.Select(p =>
                {
                    foreach (var key in new[] { "episodes", "tracks", "album", "albumReleaseId" }) p.File.Remove(key); // the old match's
                    if (answers.GetValueOrDefault((string?)p.File["path"] ?? "") is { } answer)
                        foreach (var (key, value) in answer) if (value is not null && key is not ("path" or "name" or "size")) p.File[key] = value.DeepClone();
                    if (titles.GetValueOrDefault(p.Choice.ItemId!.Value) is { } item) p.File[kind.Item] = item.DeepClone();
                    return Row(p.File, app, kind);
                }).ToList());
            }));

        app.MapPost(route, (Guid id, ImportBody body, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
            For(id, body.DownloadId, db, arr, ct, async (client, app, kind) =>
            {
                var picked = await Picked(client, body, ct);
                if (picked is null) return UnknownFile();
                if (picked.Any(p => p.Choice.ItemId is not > 0 || (app == ArrApp.Sonarr && p.Choice.EpisodeIds is not { Count: > 0 })
                    || (app == ArrApp.Lidarr && (p.Choice.AlbumId is not > 0 || p.Choice.AlbumReleaseId is not > 0 || p.Choice.TrackIds is not { Count: > 0 }))))
                    return Invalid("files", "Say what each file is.");
                var qualities = picked.Any(p => p.Choice.QualityId is not null) ? await Qualities(client, ct) : [];
                var files = new JsonArray();
                foreach (var (file, choice) in picked)
                {
                    if (!SetQuality(file, choice, qualities)) return Invalid("quality_id", "Not one of its qualities.");
                    var item = Common(file, body.DownloadId!);
                    if (file["folderName"] is { } folder) item["folderName"] = folder.DeepClone();
                    item[kind.ItemId] = choice.ItemId;
                    if (app == ArrApp.Sonarr) item["episodeIds"] = Ids(choice.EpisodeIds!);
                    if (app == ArrApp.Lidarr)
                    {
                        item["albumId"] = choice.AlbumId;
                        item["albumReleaseId"] = choice.AlbumReleaseId;
                        item["trackIds"] = Ids(choice.TrackIds!);
                    }
                    files.Add(item);
                }
                var command = new JsonObject { ["name"] = "ManualImport", ["importMode"] = "auto", ["files"] = files }; // auto: moves, or copies what's still seeding
                if (app == ArrApp.Lidarr) command["replaceExistingFiles"] = false; // true deletes every file the album has first

                var before = await Imports(client, kind, body.DownloadId!, ct);
                var outcome = CommandOutcome.Failed;
                try { outcome = await client.WaitForCommand(await client.PostCommand(command, ct), 1, 300, ct); }
                finally
                {
                    foreach (var item in picked.Select(p => p.Choice.ItemId!.Value).Distinct()) // CACHE-04
                        await (app switch
                        {
                            ArrApp.Sonarr => LibraryEndpoints.SeriesChanged(cache, id, item, episodes: true),
                            ArrApp.Radarr => LibraryEndpoints.MovieChanged(cache, id, item),
                            _ => LibraryEndpoints.ArtistChanged(cache, id, item, files: true),
                        });
                }
                if (outcome == CommandOutcome.Failed)
                    return Results.Json(new { error = "The import failed; see the app's logs." }, statusCode: StatusCodes.Status502BadGateway);
                // The command completes even when a file couldn't be imported, so its history says what was.
                var paths = picked.Select(p => (string?)p.File["path"] ?? "").ToHashSet();
                var after = before is null ? null : await Imports(client, kind, body.DownloadId!, ct);
                return Results.Ok(new ImportResult(after?.Where(i => !before!.ContainsKey(i.Key)).Select(i => i.Value).Where(paths.Contains).Distinct().Count(),
                    paths.Count, outcome != CommandOutcome.Completed));
            }));
    }

    private static Task<IResult> For(Guid id, string? downloadId, HuntarrDb db, ArrClientFactory arr, CancellationToken ct,
        Func<ArrClient, ArrApp, Kind, Task<IResult>> action) => string.IsNullOrWhiteSpace(downloadId)
        ? Task.FromResult(Invalid("download_id", "Required."))
        : LibraryEndpoints.With(null, id, db, arr, ct, (client, instance) =>
            Kinds.TryGetValue(instance.App, out var kind) ? action(client, instance.App, kind) : Task.FromResult(Results.NotFound()));

    private static IResult Invalid(string field, string why) => Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [why] });
    private static IResult UnknownFile() => Invalid("files", "Not among this download's files any more.");
    private static JsonArray Ids(List<int> ids) => new([.. ids.Distinct().Select(i => (JsonNode)i)]);

    private static async Task<List<JsonObject>> Files(ArrClient client, string downloadId, CancellationToken ct) =>
        (await client.Get<JsonArray>($"manualimport?downloadId={Uri.EscapeDataString(downloadId)}&filterExistingFiles=false", ct)).OfType<JsonObject>().ToList();

    private static async Task<List<JsonObject>> Qualities(ArrClient client, CancellationToken ct) =>
        (await client.Get<JsonArray>("qualitydefinition", ct)).Select(d => d?["quality"]).OfType<JsonObject>().ToList();

    /// <summary>The files chosen, as the *arr lists them now; null when one isn't there (or none was chosen).</summary>
    private static async Task<List<(JsonObject File, ImportChoice Choice)>?> Picked(ArrClient client, ImportBody body, CancellationToken ct)
    {
        if (body.Files is not { Count: > 0 }) return null;
        var files = (await Files(client, body.DownloadId!, ct)).ToDictionary(f => (string?)f["path"] ?? "");
        var picked = body.Files.DistinctBy(c => c.Path).Where(c => c.Path is not null && files.ContainsKey(c.Path)).Select(c => (files[c.Path!], c)).ToList();
        return picked.Count == body.Files.Count ? picked : null;
    }

    private static bool SetQuality(JsonObject file, ImportChoice choice, List<JsonObject> qualities)
    {
        if (choice.QualityId is not { } wanted || wanted == ((int?)file["quality"]?["quality"]?["id"] ?? 0)) return true;
        if (qualities.FirstOrDefault(q => (int?)q["id"] == wanted) is not { } quality) return false;
        file["quality"] = new JsonObject { ["quality"] = quality.DeepClone(), ["revision"] = file["quality"]?["revision"]?.DeepClone() ?? Revision() };
        return true;
    }

    private static JsonObject Revision() => new() { ["version"] = 1, ["real"] = 0, ["isRepack"] = false };

    /// <summary>What both the match and the import send of a file, as the *arr gave it.</summary>
    private static JsonObject Common(JsonObject file, string downloadId)
    {
        var item = new JsonObject
        {
            ["path"] = file["path"]?.DeepClone(),
            ["downloadId"] = downloadId,
            ["quality"] = file["quality"]?.DeepClone()
                ?? new JsonObject { ["quality"] = new JsonObject { ["id"] = 0, ["name"] = "Unknown" }, ["revision"] = Revision() },
            ["languages"] = file["languages"] is JsonArray { Count: > 0 } l ? l.DeepClone() : new JsonArray(new JsonObject { ["id"] = 0, ["name"] = "Unknown" }),
        };
        foreach (var key in new[] { "releaseGroup", "indexerFlags", "releaseType" }) if (file[key] is { } value) item[key] = value.DeepClone();
        return item;
    }

    private static ImportFile Row(JsonObject f, ArrApp app, Kind kind)
    {
        static ImportItem? Item(JsonNode? n, string title) => n is JsonObject o && (int?)o["id"] is int id and > 0 ? new(id, (string?)o[title] ?? "", (int?)o["year"] ?? 0) : null;
        static IEnumerable<JsonObject> All(JsonNode? n) => (n as JsonArray)?.OfType<JsonObject>() ?? [];
        var path = (string?)f["path"] ?? "";
        return new(path, (string?)f["relativePath"] is { Length: > 0 } relative ? relative : path[(path.LastIndexOfAny(['/', '\\']) + 1)..], (long?)f["size"] ?? 0,
            Item(f[kind.Item], app == ArrApp.Lidarr ? "artistName" : "title"),
            All(f["episodes"]).Select(e => new ImportEpisode((int?)e["id"] ?? 0, (int?)e["seasonNumber"] ?? 0, (int?)e["episodeNumber"] ?? 0, (string?)e["title"])).ToList(),
            Item(f["album"], "title"), (int?)f["albumReleaseId"] ?? 0,
            All(f["tracks"]).Select(t => new ImportTrack((int?)t["id"] ?? 0, t["trackNumber"]?.ToString(), (string?)t["title"])).ToList(),
            (int?)f["quality"]?["quality"]?["id"] ?? 0, (string?)f["quality"]?["quality"]?["name"],
            All(f["languages"]).Select(l => (string?)l["name"] ?? "").Where(l => l is not ("" or "Unknown")).ToList(),
            All(f["rejections"]).Select(r => (string?)r["reason"] ?? "").Where(r => r.Length > 0).Distinct().ToList());
    }

    /// <summary>The download's imports in the *arr's history: the record's id and the file it came from. Null when it can't be read.</summary>
    private static async Task<Dictionary<long, string>?> Imports(ArrClient client, Kind kind, string downloadId, CancellationToken ct)
    {
        try
        {
            var page = await client.Get<JsonObject>($"history?page=1&pageSize=1000&sortKey=date&sortDirection=descending&downloadId={Uri.EscapeDataString(downloadId)}", ct);
            return (page["records"] as JsonArray ?? []).OfType<JsonObject>().Where(r => (string?)r["eventType"] == kind.ImportedEvent)
                .DistinctBy(r => (long?)r["id"] ?? 0).ToDictionary(r => (long?)r["id"] ?? 0, r => (string?)r["data"]?["droppedPath"] ?? "");
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or TimeoutException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
