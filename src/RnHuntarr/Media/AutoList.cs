using System.Text.Json;

namespace RnHuntarr.Media;

/// <summary>MEDIA-94: what the titles of a list that fills itself have in common; null: doesn't matter. Kind: "movie" or "show". Seen: "unwatched", "started" or "watched",
/// for whoever looks. Under: shorter than so many minutes, of a show an episode. Order: "added", "newest", "rating" or "title".</summary>
public sealed record ListRules(string? Kind = null, string? Genre = null, string? Seen = null, int? Under = null, int? FromYear = null, int? ToYear = null, double? MinRating = null, string? Order = null, int Limit = 100);

/// <summary>MEDIA-94: finds the titles of a list that fills itself, each time it is asked for.</summary>
public static class AutoList
{
    public const int MaxTitles = 500;
    private static readonly string[] Kinds = ["movie", "show"], Seens = ["unwatched", "started", "watched"], Orders = ["added", "newest", "rating", "title"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static ListRules? Read(string json) => json.Length == 0 ? null : JsonSerializer.Deserialize<ListRules>(json, Json);
    public static string Write(ListRules? rules) => rules is null ? "" : JsonSerializer.Serialize(rules with { Genre = string.IsNullOrWhiteSpace(rules.Genre) ? null : rules.Genre.Trim() }, Json);

    /// <summary>What is wrong with the rules, or null.</summary>
    public static string? Problem(ListRules r) =>
        r.Kind is not null && !Kinds.Contains(r.Kind) ? "Movies, shows or both."
        : r.Genre is { Length: > 200 } ? "There is no such genre."
        : r.Seen is not null && !Seens.Contains(r.Seen) ? "Watched, not watched, in progress or any."
        : r.Under is < 1 or > 1000 ? "A length is 1 to 1000 minutes."
        : r.FromYear is < 1000 or > 9999 || r.ToYear is < 1000 or > 9999 || r.FromYear > r.ToYear ? "These years can't be right."
        : r.MinRating is not null and not (>= 0 and <= 10) ? "A rating is 0 to 10."
        : r.Limit is < 1 or > MaxTitles ? $"A list that fills itself has 1 to {MaxTitles} titles."
        : r.Order is not null && !Orders.Contains(r.Order) ? "Unknown order."
        : null;

    /// <summary>In their order. <paramref name="keep"/>: this one stays although it may not fit any more, so what comes after it can be told: just watched, it has left "not watched".</summary>
    public static List<MediaTitle> Pick(IEnumerable<MediaTitle> titles, ListRules r, (Guid Instance, int Item)? keep = null)
    {
        var fit = titles.Where(t => (r.Kind is null || t.Kind == r.Kind) && t.Here && ((t.InstanceId, t.Id) == keep || Fits(t, r)));
        var ordered = r.Order switch
        {
            "newest" => fit.OrderByDescending(t => t.Year),
            "rating" => fit.OrderByDescending(t => t.Rating ?? -1),
            "title" => fit.OrderBy(_ => 0),
            _ => fit.OrderByDescending(t => t.Added ?? DateTimeOffset.MinValue),
        };
        return [.. ordered.ThenBy(t => t.Title, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.InstanceId).ThenBy(t => t.Id).Take(r.Limit)];
    }

    private static bool Fits(MediaTitle t, ListRules r) =>
        (r.Genre is null || t.Genres.Contains(r.Genre, StringComparer.OrdinalIgnoreCase))
        && (r.Seen switch { "unwatched" => !t.Watched, "started" => t.Started, "watched" => t.Watched, _ => true })
        && (r.Under is null || t.Runtime > 0 && t.Runtime < r.Under)
        && (r.FromYear is null || t.Year >= r.FromYear) && (r.ToYear is null || t.Year > 0 && t.Year <= r.ToYear)
        && (r.MinRating is null || t.Rating >= r.MinRating);
}
