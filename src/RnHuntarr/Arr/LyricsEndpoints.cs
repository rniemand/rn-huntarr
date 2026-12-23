using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

/// <summary>What to look up: Duration is in seconds (0 = unknown). Force asks LRCLIB even when the lyrics were deleted or not found;
/// Replace swaps the stored lyrics for LRCLIB's next ones (LYR-04).</summary>
public sealed record LyricsLookupIn(string? Title, string? Artist, string? Album, int Duration = 0, bool Force = false, bool Replace = false);
public sealed record LyricsIn(string? Text);
/// <summary>One line to show; Time is in seconds, null in plain (unsynced) lyrics.</summary>
public sealed record LyricLine(double? Time, string Text);
/// <summary>LYR-01: a track's lyrics as stored, and as lines to show; both empty when it has none.</summary>
public sealed record LyricsOut(string Text, List<LyricLine> Lines);

/// <summary>LYR-01/03: lyrics of Lidarr tracks, found on LRCLIB or typed in, saved in RnHuntarr.</summary>
public static partial class LyricsEndpoints
{
    public const int MaxLength = 50_000;
    /// <summary>LRCLIB keeps growing, so "none found" is asked again after this.</summary>
    private static readonly TimeSpan Retry = TimeSpan.FromDays(7);

    public static void MapLyricsEndpoints(this WebApplication app)
    {
        // The stored lyrics; a track without a row is looked up on LRCLIB first and the answer stored, found or not.
        app.MapPost("/api/instances/{id:guid}/lyrics/{trackId:int}/lookup", async (Guid id, int trackId, LyricsLookupIn body, HttpContext ctx, HuntarrDb db, LrcLib lrclib,
            TimeProvider clock, CancellationToken ct) =>
        {
            if (!IsLidarr(db, id)) return Results.NotFound();
            var admin = Auth.IsAdmin(ctx); // USERS-10: everyone sees the same lyrics, so only admins swap them or bring removed ones back
            if (body.Replace && !admin) return Results.Json(new { error = "Only an admin can replace lyrics." }, statusCode: StatusCodes.Status403Forbidden);
            bool Settled(TrackLyrics? l) => !body.Replace && l is not null
                && (l.Text.Length > 0 || (l.Removed && !admin) || (!body.Force && (l.Removed || clock.GetUtcNow().UtcDateTime - l.UpdatedAt < Retry)));
            Task<TrackLyrics?> Stored() => db.TrackLyrics.AsNoTracking().SingleOrDefaultAsync(l => l.InstanceId == id && l.TrackId == trackId, ct);

            var row = await Stored();
            if (Settled(row)) return Results.Ok(Out(row!.Text));
            var (title, artist) = (body.Title?.Trim() ?? "", body.Artist?.Trim() ?? "");
            if (title.Length == 0 || artist.Length == 0) return Results.Ok(Out(""));
            await lrclib.Turn.WaitAsync(ct);
            try
            {
                if (Settled(row = await Stored())) return Results.Ok(Out(row!.Text)); // looked up while this waited
                var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                var before = row?.Text ?? "";
                var found = (await lrclib.Find(title, artist, body.Album?.Trim() ?? "", body.Duration, body.Replace, general, ct)).Where(t => t.Length <= MaxLength).ToList();
                // The one after the stored lyrics, round to the first again, so asking repeatedly goes through them all.
                var text = found.Count > 0 ? found[(found.IndexOf(before) + 1) % found.Count] : before;
                if (await Stored() is { Text.Length: > 0 } typed && typed.Text != before) return Results.Ok(Out(typed.Text)); // saved by hand meanwhile
                return Results.Ok(Save(db, id, trackId, text, false, clock));
            }
            catch (Exception e) when (e is HttpRequestException or TimeoutException or System.Text.Json.JsonException)
            {
                return Results.Json(new { error = LrcLib.Describe(e) }, statusCode: StatusCodes.Status502BadGateway);
            }
            finally
            {
                lrclib.Turn.Release();
            }
        });

        app.MapPut("/api/instances/{id:guid}/lyrics/{trackId:int}", (Guid id, int trackId, LyricsIn body, HuntarrDb db, TimeProvider clock) =>
        {
            if (!IsLidarr(db, id)) return Results.NotFound();
            var text = body.Text?.ReplaceLineEndings("\n").Trim() ?? "";
            if (text.Length is 0 or > MaxLength)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["text"] = [$"Enter lyrics of 1 to {MaxLength:N0} characters."] });
            return Results.Ok(Save(db, id, trackId, text, false, clock));
        });

        // Keeps a row, so the next play doesn't bring the same lyrics back.
        app.MapDelete("/api/instances/{id:guid}/lyrics/{trackId:int}", (Guid id, int trackId, HuntarrDb db, TimeProvider clock) =>
        {
            if (!IsLidarr(db, id)) return Results.NotFound();
            Save(db, id, trackId, "", true, clock);
            return Results.NoContent();
        });
    }

    private static bool IsLidarr(HuntarrDb db, Guid id) => db.Instances.Any(i => i.Id == id && i.DeletedAt == null && i.App == ArrApp.Lidarr);

    internal static LyricsOut Save(HuntarrDb db, Guid id, int trackId, string text, bool removed, TimeProvider clock)
    {
        var row = db.TrackLyrics.SingleOrDefault(l => l.InstanceId == id && l.TrackId == trackId);
        if (row is null) db.TrackLyrics.Add(row = new TrackLyrics { InstanceId = id, TrackId = trackId });
        (row.Text, row.Removed, row.UpdatedAt) = (text, removed, clock.GetUtcNow().UtcDateTime);
        db.SaveChanges();
        return Out(text);
    }

    private static LyricsOut Out(string text) => new(text, Parse(text));

    /// <summary>LRC ("[01:02.50][02:10.00] line", tags such as "[ar:…]" left out) as lines in time order; text without time stamps as it is.</summary>
    public static List<LyricLine> Parse(string text)
    {
        if (text.Length == 0) return [];
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var timed = lines.Select(l => Stamps().Match(l)).Where(m => m.Success)
            .SelectMany(m => m.Groups["at"].Captures.Select(c => c.Value.Split(':')).Select(t => new LyricLine(
                int.Parse(t[0], CultureInfo.InvariantCulture) * 60 + double.Parse(t[1], CultureInfo.InvariantCulture), m.Groups["text"].Value.Trim())))
            .OrderBy(l => l.Time).ToList();
        return timed.Count > 0 ? timed : lines.Select(l => new LyricLine(null, l.Trim())).ToList();
    }

    [GeneratedRegex(@"^\s*(?:\[(?<at>[0-9]{1,3}:[0-9]{1,2}(?:\.[0-9]{1,3})?)\]\s*)+(?<text>.*)$")]
    private static partial Regex Stamps();
}
