using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Subtitles;

namespace RnHuntarr.Media;

/// <summary>MEDIA-63/64: the languages a title can be heard and read in, as codes ("en"): of its files' tracks, and the subtitle files beside them. Without the tracks that don't say.</summary>
public sealed record TrackLanguages(List<string> Audio, List<string> Subtitles)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static TrackLanguages Of(string? audio, string? subtitles, string? beside = null) => new(Known(audio), [.. Known(subtitles)
        .Union(string.IsNullOrEmpty(beside) || beside == "[]" ? [] : JsonSerializer.Deserialize<List<SubtitleFiles.Local>>(beside, Json)!.Select(f => f.Language).OfType<string>())]);
    public static TrackLanguages Of(RadarrMediaInfo? info) => Of(info?.AudioLanguages, info?.Subtitles);
    public static TrackLanguages All(IEnumerable<TrackLanguages> of) => of.Aggregate(new TrackLanguages([], []), (all, t) => new([.. all.Audio.Union(t.Audio)], [.. all.Subtitles.Union(t.Subtitles)]));

    private static List<string> Known(string? list) => [.. SubtitleFiles.All(list).Where(l => SubtitleFiles.Unwanted(l, []))]; // which is: it says a language

    /// <summary>What the media scan found, by file, of one title.</summary>
    public static async Task<Dictionary<int, TrackLanguages>> Scanned(HuntarrDb db, Guid instance, int media, CancellationToken ct) =>
        (await db.MediaFiles.AsNoTracking().Where(f => f.InstanceId == instance && f.MediaId == media && f.Error == null).Select(f => new { f.FileId, f.AudioLanguages, f.SubtitleLanguages, f.SubtitleFiles }).ToListAsync(ct))
            .ToDictionary(f => f.FileId, f => Of(f.AudioLanguages, f.SubtitleLanguages, f.SubtitleFiles));

    /// <summary>Of every title of an instance, whatever any of its files has.</summary>
    public static async Task<Dictionary<int, TrackLanguages>> Titles(HuntarrDb db, Guid instance, CancellationToken ct) =>
        (await db.MediaFiles.AsNoTracking().Where(f => f.InstanceId == instance && f.Error == null).Select(f => new { f.MediaId, f.AudioLanguages, f.SubtitleLanguages, f.SubtitleFiles }).Distinct().ToListAsync(ct))
            .GroupBy(f => f.MediaId).ToDictionary(g => g.Key, g => All(g.Select(f => Of(f.AudioLanguages, f.SubtitleLanguages, f.SubtitleFiles))));
}
