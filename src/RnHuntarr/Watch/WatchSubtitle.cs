using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using RnHuntarr.Subtitles;

namespace RnHuntarr.Watch;

/// <summary>WATCH-15/16: a subtitle the player offers: a stream in the video, or a file beside it (Stream null). Picture ones are drawn into the video.</summary>
public sealed partial record WatchSubtitle(string Key, string File, int? Stream, string? Language, string Label, bool Forced, bool Sdh, bool Picture)
{
    /// <summary>All of a video's subtitles that can be shown. Files that hold pictures (.sup, .sub) aren't.</summary>
    public static List<WatchSubtitle> Of(string video, MediaProbe probe, IEnumerable<string> files)
    {
        var found = new List<WatchSubtitle>();
        foreach (var s in probe.Streams.Where(s => s.Type == "subtitle"))
        {
            var picture = s.Codec is "hdmv_pgs_subtitle" or "dvd_subtitle" or "dvb_subtitle";
            if (!picture && s.Codec is not ("subrip" or "ass" or "ssa" or "webvtt" or "mov_text" or "text")) continue;
            var title = s.Title?.Trim() ?? "";
            var (code, forced, sdh) = (SubtitleFiles.Code(s.Language), s.Forced || ForcedWord().IsMatch(title), s.Sdh || SdhWord().IsMatch(title));
            // what the title says beyond the rest of the label, such as "Signs & Songs"
            var more = Name(code) is var name && ForcedWord().Replace(SdhWord().Replace(title, ""), "").Replace(name, "", StringComparison.OrdinalIgnoreCase).Any(char.IsLetter) ? title : null;
            found.Add(new($"s{s.Index}", video, s.Index, code, Describe(name, forced, sdh, more), forced, sdh, picture));
        }
        foreach (var (f, i) in SubtitleFiles.For(video, files).Where(f => Path.GetExtension(f.File).ToLowerInvariant() is ".srt" or ".ass" or ".ssa" or ".vtt" or ".smi")
            .OrderBy(f => f.File, StringComparer.Ordinal).Select((f, i) => (f, i)))
            found.Add(new($"f{i}", f.File, null, f.Language, Describe(Name(f.Language), f.Forced, f.Sdh, "subtitle file"), f.Forced, f.Sdh, false));
        return [.. found.OrderBy(t => t.Language is null).ThenBy(t => Name(t.Language), StringComparer.Ordinal)];
    }

    /// <summary>What to show in a language: the full one first, and one that isn't pictures; as `preferred` in the player.</summary>
    public static WatchSubtitle? Preferred(IEnumerable<WatchSubtitle> all, string? language) => all.Where(t => t.Language is not null && t.Language == language)
        .MinBy(t => (t.Forced ? 4 : 0) + (t.Picture ? 2 : 0) + (t.Sdh ? 1 : 0));

    /// <summary>WATCH-61: this very subtitle, wherever its file is moved to; another once the file is replaced. Null: it can't be looked at.</summary>
    public string? Mark()
    {
        try
        {
            var file = new FileInfo(File);
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{file.Length} {file.LastWriteTimeUtc.Ticks} {Stream}")))[..32];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static string Name(string? code) => code is null ? "Unknown language" : CultureInfo.GetCultureInfo(code).EnglishName;

    private static string Describe(string name, bool forced, bool sdh, string? more)
    {
        var flags = string.Join(", ", new[] { sdh ? "SDH" : null, forced ? "Forced" : null }.OfType<string>());
        return $"{name}{(flags == "" ? "" : $" ({flags})")}{(more is null ? "" : $" · {more}")}";
    }

    [GeneratedRegex(@"\bforced\b", RegexOptions.IgnoreCase)]
    private static partial Regex ForcedWord();

    [GeneratedRegex(@"\b(SDH|CC)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SdhWord();
}
