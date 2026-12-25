using System.Globalization;
using System.Text.RegularExpressions;

namespace RnHuntarr.Media;

/// <summary>REQ-28: a movie or show by its page on IMDb or TMDB, as shared from there: the link can have text around it. Only read, never opened.</summary>
public static partial class TitleLink
{
    /// <summary>Kind: null when the link doesn't say (IMDb). One of Imdb and Tmdb is set.</summary>
    public sealed record Found(string? Kind, string? Imdb, int Tmdb);

    public static Found? Of(string text) =>
        Imdb().Match(text) is { Success: true } i ? new(null, i.Groups[1].Value.ToLowerInvariant(), 0)
        : Tmdb().Match(text) is { Success: true } t && int.TryParse(t.Groups[2].Value, CultureInfo.InvariantCulture, out var id) && id > 0
            ? new(t.Groups[1].Value.Equals("tv", StringComparison.OrdinalIgnoreCase) ? "show" : "movie", null, id) : null;

    public static bool IsLink(string text) => Any().IsMatch(text);

    [GeneratedRegex(@"(?:\bimdb\.com/(?:[a-z]{2}(?:-[a-z]{2})?/)?title/|^)(tt\d{6,10})(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Imdb();
    [GeneratedRegex(@"\b(?:themoviedb|tmdb)\.org/(movie|tv)/(\d{1,9})(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Tmdb();
    [GeneratedRegex(@"\bhttps?://", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Any();
}
