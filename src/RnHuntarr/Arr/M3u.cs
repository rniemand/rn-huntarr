using System.Text;
using System.Text.RegularExpressions;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

/// <summary>QUEUE-27: a song in an M3U file: its path or address, and what its <c>#EXT…</c> lines say of it.</summary>
public sealed record M3uEntry(string Path, string Name = "", string Artist = "", string Album = "", int Seconds = 0)
{
    /// <summary>What to call it when it can't be found.</summary>
    public string Shown => Name.Length > 0 ? Artist.Length > 0 && !Name.Contains(" - ", StringComparison.Ordinal) ? $"{Artist} - {Name}" : Name : Path.Split('/', '\\')[^1];
}

/// <summary>QUEUE-27: playlists as M3U files, which nearly every music player reads and writes.</summary>
public static partial class M3u
{
    public static string Write(string name, IEnumerable<M3uEntry> songs)
    {
        static string Line(string text) => text.ReplaceLineEndings(" ");
        var file = new StringBuilder("#EXTM3U\n").Append($"#PLAYLIST:{Line(name)}\n");
        foreach (var s in songs)
            file.Append($"#EXTINF:{(s.Seconds > 0 ? s.Seconds : -1)},{Line(s.Artist)} - {Line(s.Name)}\n#EXTALB:{Line(s.Album)}\n{Line(s.Path)}\n");
        return file.ToString();
    }

    public static (string? Name, List<M3uEntry> Songs) Read(string text)
    {
        string? name = null;
        var songs = new List<M3uEntry>();
        var next = new M3uEntry("");
        foreach (var line in text.Split('\n', '\r').Select(l => l.Trim('\uFEFF', ' ', '\t')).Where(l => l.Length > 0))
        {
            if (After("#PLAYLIST:") is { } called) name = called;
            else if (After("#EXTINF:") is { } info)
            {
                // "123 some="thing, else",Artist - Title"
                var said = Info().Match(info);
                next = next with { Seconds = int.TryParse(said.Groups[1].Value, out var s) && s > 0 ? s : 0, Name = said.Groups[2].Value.Trim() };
            }
            else if (After("#EXTALB:") is { } album) next = next with { Album = album };
            else if (After("#EXTART:") is { } artist) next = next with { Artist = artist };
            else if (line[0] != '#')
            {
                songs.Add(next with { Path = line.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? Uri.UnescapeDataString(line) : line });
                next = new("");
            }
            string? After(string tag) => line.StartsWith(tag, StringComparison.OrdinalIgnoreCase) ? line[tag.Length..].Trim() : null;
        }
        return (name, songs);
    }

    [GeneratedRegex("""^\s*(-?\d+)?(?:[^,"]|"[^"]*")*,?(.*)$""")]
    private static partial Regex Info();
}

/// <summary>QUEUE-27: finds the library's song for a line of an M3U file, by names: another player's paths are its own.</summary>
public sealed partial class SongMatcher
{
    private readonly Dictionary<(string Artist, string Title), List<Song>> _exact = [], _loose = [];

    public SongMatcher(IEnumerable<Song> songs)
    {
        foreach (var s in songs)
        {
            var artist = SearchQuery.Plain(s.Artist);
            Add(_exact, (artist, SearchQuery.Plain(s.Title)), s);
            Add(_loose, (artist, Loose(s.Title)), s);
        }
        static void Add(Dictionary<(string, string), List<Song>> to, (string, string) key, Song s)
        {
            if (!to.TryGetValue(key, out var list)) to[key] = list = [];
            list.Add(s);
        }
    }

    public Song? Find(M3uEntry entry)
    {
        var parts = entry.Path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        var folders = parts.SkipLast(1).TakeLast(3).Reverse().ToList();
        if (folders.Count > 0 && Disc().IsMatch(folders[0])) folders.RemoveAt(0);
        var album = SearchQuery.Plain(entry.Album.Length > 0 ? entry.Album : folders.FirstOrDefault() ?? "");
        // the names a file is given come first, then those its path suggests
        var names = Names(entry.Name, entry.Artist, folders).ToList();
        if (parts.Length > 0) names.AddRange(Names(Path.GetFileNameWithoutExtension(parts[^1]), entry.Artist, folders));
        foreach (var (known, plain) in new[] { (_exact, (Func<string, string>)SearchQuery.Plain), (_loose, Loose) })
            foreach (var (artist, title) in names)
                if (known.TryGetValue((SearchQuery.Plain(artist), plain(title)), out var found))
                    return found.OrderByDescending(s => album.Length > 0 && SearchQuery.Plain(s.Album) is { Length: > 0 } on && (on == album || $" {album} ".Contains($" {on} ", StringComparison.Ordinal)))
                        .ThenBy(s => entry.Seconds > 0 && s.DurationMs > 0 ? Math.Abs(s.DurationMs / 1000 - entry.Seconds) : 0)
                        .ThenBy(s => s.Year ?? int.MaxValue).ThenBy(s => s.TrackId).First();
        return null;
    }

    /// <summary>"Artist - Album - 01 - Title": every part of it that can be the title, with who may have made it.</summary>
    private static IEnumerable<(string Artist, string Title)> Names(string name, string artist, List<string> folders)
    {
        if (name.Length == 0) yield break;
        var parts = name.Split(" - ");
        for (var at = 0; at < parts.Length; at++)
        {
            var title = string.Join(" - ", parts[at..]);
            var numbered = Number().Replace(title, "");
            var artists = Enumerable.Range(1, at).Select(n => string.Join(" - ", parts[..n])).Reverse().Append(artist).Concat(folders).Where(a => a.Length > 0);
            foreach (var by in artists)
            {
                yield return (by, title);
                if (numbered.Length > 0 && numbered != title) yield return (by, numbered);
                if (Number().Replace(by, "") is { Length: > 0 } and var bare && bare != by) yield return (bare, numbered);
            }
        }
    }

    /// <summary>Without "(feat. …)", "[Live]" or "- Remastered 2011", which players write differently.</summary>
    private static string Loose(string title) => SearchQuery.Plain(Extra().Replace(title, "") is var bare && bare.Trim().Length > 0 ? bare : title);

    [GeneratedRegex(@"^\s*\d{1,3}([-.]\d{1,3})?[\s._-]+")]
    private static partial Regex Number();
    [GeneratedRegex(@"^(cd|disc|disk|medium|vinyl|digital media)\s*\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex Disc();
    [GeneratedRegex(@"\s*[(\[][^)\]]*[)\]]|\s+-\s+[^-]*\b(remaster(ed)?|version|mix|edit|mono|stereo)\b.*$|\s+(feat|ft)\.?\s.*$", RegexOptions.IgnoreCase)]
    private static partial Regex Extra();
}
