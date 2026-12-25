namespace RnHuntarr.Arr;

/// <summary>
/// LIB-45: cover art kept on disk under CONFIG_DIR/covers/{instance}, so a poster is fetched from the *arr once and then served
/// locally (global search, galleries, the player). Refetched after <see cref="KeepFor"/>; an old copy is served if the *arr is down.
/// </summary>
public sealed class CoverCache(AppPaths paths, TimeProvider clock)
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(7);

    private string Folder(Guid instanceId) => Path.Combine(paths.ConfigDir, "covers", instanceId.ToString("N"));

    /// <summary><paramref name="path"/> is the cover endpoint's checked path ("Albums/12/cover.jpg"): digits, letters and one dot only.</summary>
    public async Task<(byte[] Bytes, string ContentType)?> Get(Guid instanceId, string path,
        Func<Task<(byte[] Bytes, string? ContentType)>> fetch, CancellationToken ct)
    {
        var file = Path.Combine(Folder(instanceId), path.Replace('/', '_'));
        var type = path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
        var info = new FileInfo(file);
        if (info.Exists && clock.GetUtcNow() - info.LastWriteTimeUtc < KeepFor)
            return (await File.ReadAllBytesAsync(file, ct), type);
        (byte[] Bytes, string? ContentType) fetched;
        try { fetched = await fetch(); }
        catch (Exception e) when (info.Exists && e is HttpRequestException { StatusCode: null or >= System.Net.HttpStatusCode.InternalServerError } or TimeoutException)
        {
            return (await File.ReadAllBytesAsync(file, ct), type); // CACHE-06's rule: the *arr is unreachable, so the last copy
        }
        if (fetched.ContentType?.StartsWith("image/") != true) return null; // SEC-09: serve and keep images only
        Directory.CreateDirectory(Folder(instanceId));
        var temp = $"{file}.{Guid.NewGuid():N}.tmp"; // a reader never sees half a file
        await File.WriteAllBytesAsync(temp, fetched.Bytes, ct);
        File.Move(temp, file, overwrite: true);
        return (fetched.Bytes, fetched.ContentType);
    }

    /// <summary>CAST-03: the file of a cover that was shown before; null: it isn't here.</summary>
    public string? Kept(Guid instanceId, string path) => Path.Combine(Folder(instanceId), path.Replace('/', '_')) is var file && File.Exists(file) ? file : null;

    /// <summary>MEDIA-15: where the picture of an episode's file is kept; the id makes a replaced file get a new one.</summary>
    public string Episode(Guid instanceId, int fileId) => Path.Combine(Folder(instanceId), $"episode_{fileId}.jpg");

    /// <summary>CACHE-08/09: an instance's covers, or every one when null.</summary>
    public void Drop(Guid? instanceId)
    {
        var folder = instanceId is { } id ? Folder(id) : Path.Combine(paths.ConfigDir, "covers");
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (IOException) { } // a cover being read right now; it is refetched within a week anyway
    }
}
