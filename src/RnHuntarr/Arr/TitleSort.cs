using System.Text.RegularExpressions;

namespace RnHuntarr.Arr;

/// <summary>LIB-71: titles and artists are listed without a leading The, A or An. The UI's titleSort.ts does the same.</summary>
public static partial class TitleSort
{
    [GeneratedRegex(@"^(?:the|an?)\s+(?=\S)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Article();

    public static string Key(string? title) => Article().Replace(title ?? "", "");

    public static IOrderedEnumerable<T> OrderByTitle<T>(this IEnumerable<T> items, Func<T, string?> title) =>
        items.OrderBy(x => Key(title(x)), StringComparer.OrdinalIgnoreCase);
}
