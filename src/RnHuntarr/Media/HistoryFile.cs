using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace RnHuntarr.Media;

/// <summary>MEDIA-90: something watched, as another service's export says it. Season: null for a movie. At: UTC.</summary>
public sealed record WatchedElsewhere(string Title, int Year, int? TmdbId, int? TvdbId, int? Season, int Episode, DateTime At);

/// <summary>MEDIA-90: reads what was watched out of Trakt's (JSON) or Letterboxd's (CSV) export, whole as its zip or one of its files.</summary>
public static class HistoryFile
{
    private const long MaxUnpacked = 200L * 1024 * 1024; // a small zip can hold any amount

    /// <summary>Throws <see cref="FormatException"/> with what to tell the user.</summary>
    public static List<WatchedElsewhere> Read(byte[] file, string? name, TimeZoneInfo zone)
    {
        var (found, diary) = (new List<WatchedElsewhere>(), new List<WatchedElsewhere>());
        try
        {
            if (file.AsSpan().StartsWith("PK"u8))
            {
                using var zip = new ZipArchive(new MemoryStream(file), ZipArchiveMode.Read);
                var left = MaxUnpacked;
                foreach (var entry in zip.Entries)
                {
                    var csv = entry.FullName is "diary.csv" or "watched.csv"; // the same names in "deleted" and "orphaned" aren't watched
                    if (!csv && !entry.FullName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                    using var from = entry.Open();
                    using var to = new MemoryStream();
                    var buffer = new byte[81920];
                    for (int n; (n = from.Read(buffer)) > 0; to.Write(buffer, 0, n))
                        if ((left -= n) < 0) throw new FormatException("This file holds too much to read at once. Send the files in it one at a time.");
                    if (csv) Csv(to.ToArray(), entry.FullName == "diary.csv" ? diary : found, zone);
                    else Json(to.ToArray(), found);
                }
            }
            else if (Text(file).TrimStart() is ['[' or '{', ..]) Json(file, found);
            else if (name?.Contains("watchlist", StringComparison.OrdinalIgnoreCase) == true) throw new FormatException("This is a list of what to watch, not of what was watched. Pick diary.csv or watched.csv.");
            else Csv(file, found, zone);
        }
        catch (Exception e) when (e is JsonException or InvalidDataException or NotSupportedException) { throw new FormatException("This file can't be read. It may be damaged."); }
        // the diary knows the day; watched.csv only when it was added there
        var dated = diary.Select(d => (d.Title, d.Year)).ToHashSet();
        return [.. diary, .. found.Where(f => f.TmdbId is not null || f.TvdbId is not null || !dated.Contains((f.Title, f.Year)))];
    }

    private static string Text(byte[] file) => Encoding.UTF8.GetString(file).TrimStart('\uFEFF');

    // ---- Trakt: any list of movies, shows and episodes with the time they were watched; its other files have none.
    private static void Json(byte[] file, List<WatchedElsewhere> found)
    {
        using var doc = JsonDocument.Parse(Text(file));
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return;
        foreach (var row in doc.RootElement.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            var at = At(row, "watched_at") ?? At(row, "last_watched_at");
            if (Object(row, "movie") is { } movie) { if (at is { } when) Add(movie, null, 0, when); }
            else if (Object(row, "show") is { } show)
            {
                if (Object(row, "episode") is { } episode) { if (at is { } when) Add(show, Number(episode, "season"), Number(episode, "number") ?? 0, when); }
                else foreach (var season in List(row, "seasons"))
                    foreach (var e in List(season, "episodes"))
                        if ((At(e, "last_watched_at") ?? At(e, "watched_at")) is { } when) Add(show, Number(season, "number"), Number(e, "number") ?? 0, when);
            }
        }

        void Add(JsonElement title, int? season, int episode, DateTime at)
        {
            var ids = Object(title, "ids");
            found.Add(new(title.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : "?", Number(title, "year") ?? 0,
                ids is { } i ? Number(i, "tmdb") : null, ids is { } j ? Number(j, "tvdb") : null, season, episode, at));
        }
        static JsonElement? Object(JsonElement of, string name) => of.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;
        static IEnumerable<JsonElement> List(JsonElement of, string name) => of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];
        static int? Number(JsonElement of, string name) => of.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;
        static DateTime? At(JsonElement of, string name) => of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.TryGetDateTimeOffset(out var at) ? at.UtcDateTime : null;
    }

    // ---- Letterboxd: by the names of the columns. A day without a time counts as its noon here.
    private static void Csv(byte[] file, List<WatchedElsewhere> found, TimeZoneInfo zone)
    {
        var rows = Rows(Text(file));
        var head = rows.Count > 0 ? rows[0].ConvertAll(h => h.Trim().ToLowerInvariant()) : [];
        var (title, year, day) = (head.IndexOf("name"), head.IndexOf("year"), head.IndexOf("watched date") is >= 0 and var w ? w : head.IndexOf("date"));
        if (title < 0 || year < 0 || day < 0) throw new FormatException("There is nothing watched in this file. It should be the export of Trakt or Letterboxd.");
        foreach (var row in rows.Skip(1))
            if (row.Count > Math.Max(title, Math.Max(year, day)) && row[title].Length > 0 && int.TryParse(row[year], CultureInfo.InvariantCulture, out var y)
                && DateTime.TryParseExact(row[day], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var on))
                found.Add(new(row[title], y, null, null, null, 0, TimeZoneInfo.ConvertTimeToUtc(on.AddHours(12), zone)));
    }

    private static List<List<string>> Rows(string text)
    {
        var (rows, row, field, quoted) = (new List<List<string>>(), new List<string>(), new StringBuilder(), false);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"') field.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"') quoted = true;
            else if (c is ',' or '\n')
            {
                row.Add(field.ToString().TrimEnd('\r'));
                field.Clear();
                if (c == ',') continue;
                rows.Add(row);
                row = [];
            }
            else field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0) rows.Add([.. row, field.ToString().TrimEnd('\r')]);
        return rows;
    }
}
