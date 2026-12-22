using RnHuntarr.Subtitles;

namespace RnHuntarr.Watch;

/// <summary>WATCH-21: a sound track the player offers; Key is its stream in the file.</summary>
public sealed record WatchAudio(int Key, string? Language, string Label)
{
    public static List<WatchAudio> Of(MediaProbe probe) => [.. Tracks(probe).Select(s =>
    {
        var name = WatchSubtitle.Name(SubtitleFiles.Code(s.Language));
        var title = s.Title?.Trim() ?? "";
        // the title often repeats the language only; the codec then tells two of a language apart
        return new WatchAudio(s.Index, SubtitleFiles.Code(s.Language), $"{name} · {(title.Replace(name, "", StringComparison.OrdinalIgnoreCase).Any(char.IsLetterOrDigit) ? title : s.Codec.ToUpperInvariant())}");
    })];

    /// <summary>The track asked for, else the first in the language: the file's default before others, a commentary last. Null: neither is there.</summary>
    public static int? Pick(MediaProbe probe, int? track, string? language) =>
        Tracks(probe).FirstOrDefault(s => s.Index == track)?.Index
        ?? Tracks(probe).Where(s => language is not null && SubtitleFiles.Code(s.Language) == language)
            .OrderBy(s => s.Title?.Contains("commentary", StringComparison.OrdinalIgnoreCase) == true).ThenByDescending(s => s.Default).FirstOrDefault()?.Index;

    /// <summary>The track of an encoded copy that is the original's chosen one: the same language, and the same place among that language's. Null: the copy lacks it.</summary>
    public static int? Same(MediaProbe original, MediaProbe copy)
    {
        if (original.Audio is not { } wanted || Tracks(original).Count() == 1) return copy.DefaultAudio?.Index;
        IEnumerable<MediaStream> Alike(MediaProbe probe) => Tracks(probe).Where(s => SubtitleFiles.Code(s.Language) == SubtitleFiles.Code(wanted.Language));
        return Alike(copy).ElementAtOrDefault(Alike(original).TakeWhile(s => s.Index != wanted.Index).Count())?.Index;
    }

    private static IEnumerable<MediaStream> Tracks(MediaProbe probe) => probe.Streams.Where(s => s.Type == "audio");
}
