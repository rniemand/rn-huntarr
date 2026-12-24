using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace RnHuntarr.Subtitles;

/// <summary>SUBS-01/03: the subtitle files beside a video, named as Plex and VLC read them: <c>Film (2020).en.srt</c>.</summary>
public static partial class SubtitleFiles
{
    /// <summary>A subtitle file, its language ("en"; null: its name doesn't say), and whether it only covers foreign dialogue or also describes sounds.</summary>
    public sealed record Local(string File, string? Language, bool Forced, bool Sdh);

    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".srt", ".ass", ".ssa", ".vtt", ".sub", ".smi", ".sup" };
    private static readonly string[] Folders = ["Subs", "Subtitles"]; // Plex and VLC look in these too

    // ISO 639-2's bibliographic codes, which files still use; .NET knows only the others (deu, fra…)
    private static readonly Dictionary<string, string> Bibliographic = new()
    {
        ["alb"] = "sq", ["arm"] = "hy", ["baq"] = "eu", ["bur"] = "my", ["chi"] = "zh", ["cze"] = "cs", ["dut"] = "nl", ["fre"] = "fr", ["geo"] = "ka", ["ger"] = "de",
        ["gre"] = "el", ["ice"] = "is", ["mac"] = "mk", ["may"] = "ms", ["per"] = "fa", ["rum"] = "ro", ["slo"] = "sk", ["wel"] = "cy",
        ["no"] = "no", ["nor"] = "no", ["nb"] = "no", ["nob"] = "no", ["norwegian"] = "no",
    };
    private static readonly Dictionary<string, string> Codes = Languages();

    private static Dictionary<string, string> Languages()
    {
        var codes = new Dictionary<string, string>(Bibliographic);
        foreach (var c in CultureInfo.GetCultures(CultureTypes.NeutralCultures).Where(c => c.TwoLetterISOLanguageName is { Length: 2 } and not "iv").OrderBy(c => c.Name.Length))
            foreach (var name in new[] { c.TwoLetterISOLanguageName, c.ThreeLetterISOLanguageName, c.EnglishName.Split(" (")[0] })
                codes.TryAdd(name.ToLowerInvariant(), c.TwoLetterISOLanguageName);
        return codes;
    }

    /// <summary>A language's two-letter code from any way of writing it: "en", "eng", "en-US" or "English"; null when it's none.</summary>
    public static string? Code(string? language) => Codes.GetValueOrDefault((language ?? "").Trim().ToLowerInvariant().Split('-', '_')[0]);

    /// <summary>The same, or the file's own word for a language that has no such code ("fil"); null when it says nothing.</summary>
    public static string? Named(string? language) => Code(language) ?? (Unwanted(language, []) ? language!.Trim().ToLowerInvariant() : null);

    /// <summary>The languages in an *arr's media info: "eng/fre" or "English / French".</summary>
    public static List<string> All(string? list) => [.. (list ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(l => Code(l) ?? l.ToLowerInvariant()).Distinct()];

    /// <summary>SUBS-17: the codes of the languages to keep, from the setting (or from codes: "en,fr"). Never none: everything would go.</summary>
    public static List<string> Kept(string languages) => [.. languages.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Code).OfType<string>().DefaultIfEmpty("en").Distinct()];

    /// <summary>"English" for "en"; the code itself when .NET doesn't know it.</summary>
    public static string Name(string code)
    {
        try { return CultureInfo.GetCultureInfo(code).EnglishName; }
        catch (CultureNotFoundException) { return code; }
    }

    /// <summary>SUBS-07, 17: a language that isn't one of those to keep; not when nothing says which it is.</summary>
    public static bool Unwanted(string? language, IReadOnlyCollection<string> keep) => Code(language) is { } code ? !keep.Contains(code)
        : (language ?? "").Trim().ToLowerInvariant() is not ("" or "und" or "unk" or "unknown" or "undetermined" or "mis" or "mul" or "zxx");

    /// <summary>The same for a file beside the video. ".hi" alone stays: it can mean Hindi, but often English for the hearing impaired.</summary>
    public static bool Unwanted(Local file, IReadOnlyCollection<string> keep) => file.Language is { } language and not "hi" && !keep.Contains(language);

    /// <summary>SUBS-08: the subtitle files of <paramref name="video"/> in other languages than those to keep, without those of another video whose name starts the same ("Film.Extended.mkv").</summary>
    public static List<string> UnwantedBeside(string video, IReadOnlyCollection<string> keep)
    {
        var folder = Path.GetDirectoryName(video)!;
        var name = Path.GetFileNameWithoutExtension(video) + ".";
        var others = Directory.EnumerateFiles(folder).Where(f => Transcode.EncodePaths.VideoExtensions.Contains(Path.GetExtension(f)))
            .Select(f => Path.GetFileNameWithoutExtension(f) + ".").Where(n => n.Length > name.Length && n.StartsWith(name, StringComparison.OrdinalIgnoreCase)).ToList();
        return [.. For(video, In(folder) ?? []).Where(l => Unwanted(l, keep)).Select(l => l.File)
            .Where(f => !others.Exists(o => Path.GetFileName(f).StartsWith(o, StringComparison.OrdinalIgnoreCase)))];
    }

    /// <summary>The subtitle files in a video folder and its subtitle folders; null when RnHuntarr can't see the folder.</summary>
    public static List<string>? In(string folder)
    {
        try
        {
            if (folder == "") return null;
            // listed once: over a network share each look takes a while
            var all = new DirectoryInfo(folder).EnumerateFileSystemInfos().ToList();
            return [.. all.OfType<FileInfo>().Select(f => f.FullName)
                .Concat(all.OfType<DirectoryInfo>().Where(d => Folders.Contains(d.Name, StringComparer.OrdinalIgnoreCase)).SelectMany(d => Directory.EnumerateFiles(d.FullName)))
                .Where(f => Extensions.Contains(Path.GetExtension(f)))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Which of a folder's subtitle files belong to <paramref name="video"/>, by name.</summary>
    public static List<Local> For(string video, IEnumerable<string> files)
    {
        var name = Path.GetFileNameWithoutExtension(video);
        return [.. files.Where(f => Path.GetFileName(f).StartsWith(name + ".", StringComparison.OrdinalIgnoreCase)).Select(n =>
        {
            var tags = Path.GetFileNameWithoutExtension(n)[Math.Min(name.Length, Path.GetFileNameWithoutExtension(n).Length)..]
                .ToLowerInvariant().Split('.', StringSplitOptions.RemoveEmptyEntries);
            // the first tag that is a language: in "en.hi" hi means hearing impaired, alone it's Hindi
            var language = Array.FindIndex(tags, t => Code(t) is not null);
            return new Local(n, language < 0 ? null : Code(tags[language]), tags.Any(t => t is "forced" or "foreign"),
                tags.Any(t => t is "sdh" or "cc") || Array.LastIndexOf(tags, "hi") > language);
        })];
    }

    /// <summary>SUBS-03: the text of a downloaded SRT file, whatever its encoding; null when it isn't one.</summary>
    public static string? Text(byte[] bytes, string language) => Decode(bytes, language) is var text && Cue().IsMatch(text) ? text : null;

    /// <summary>A subtitle file's text, whatever its encoding.</summary>
    public static string Decode(byte[] bytes, string language)
    {
        try
        {
            using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, throwOnInvalidBytes: true)); // honours a UTF-16 mark
            return reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            // older files are in their language's Windows code page
            return CodePagesEncodingProvider.Instance.GetEncoding(CultureInfo.GetCultureInfo(language).TextInfo.ANSICodePage)?.GetString(bytes) ?? Encoding.Latin1.GetString(bytes);
        }
    }

    /// <summary>SUBS-03: writes UTF-8 beside the video, whole or not at all, never over a file that's there. Returns its name.
    /// <paramref name="beside"/>: SUBS-23: with a number in the name when one in this language is there.</summary>
    public static async Task<string> Save(string video, string language, bool hearingImpaired, string text, CancellationToken ct, bool beside = false)
    {
        string Named(string more) => $"{Path.ChangeExtension(video, null)}.{language}{more}{(hearingImpaired ? ".sdh" : "")}.srt";
        var path = Named("");
        for (var n = 2; beside && n < 10 && File.Exists(path); n++) path = Named($".{n}");
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(temp, text, ct);
            File.Move(temp, path, overwrite: false);
        }
        finally
        {
            File.Delete(temp); // gone already when moved
        }
        return Path.GetFileName(path);
    }

    /// <summary>OpenSubtitles' hash of a video: its size plus the sums of its first and last 64 KB. Finds subtitles timed for this very file.</summary>
    public static async Task<string?> Hash(string video, CancellationToken ct)
    {
        const int chunk = 65536;
        await using var file = File.OpenRead(video);
        if (file.Length < chunk) return null;
        var hash = (ulong)file.Length;
        var buffer = new byte[chunk];
        foreach (var at in new[] { 0, file.Length - chunk })
        {
            file.Position = at;
            await file.ReadExactlyAsync(buffer, ct);
            for (var i = 0; i < chunk; i += 8) hash = unchecked(hash + System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(i)));
        }
        return hash.ToString("x16");
    }

    [GeneratedRegex(@"\d+:\d{2}:\d{2}[,.]\d+\s*-->")]
    private static partial Regex Cue();
}
