using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Media;

/// <summary>PLAY-39: a song, artist or album and how often it was played. ArtistId and AlbumId: where its page is (0: none); Artist: whose song or album.</summary>
public sealed record Listened(Guid InstanceId, int ArtistId, int AlbumId, string Title, string? Artist, string? Cover, int Plays, double Seconds);
public sealed record ListenedGenre(string Name, double Seconds);
/// <summary>Months: the seconds of each, January first; Songs: how many different ones. Years: those with something, the last first.</summary>
public sealed record ListeningYear(int Year, List<int> Years, double Seconds, int Plays, int Songs, double[] Months, List<Listened> Top, List<Listened> Artists, List<Listened> Albums, List<ListenedGenre> Genres, int Streak = 0);

/// <summary>PLAY-53: a song played on a day, and how often.</summary>
public sealed record DaySong(ResolvedTrack Song, int Plays);
public sealed record ListenedOn(DateOnly Day, int Plays, List<DaySong> Songs);
/// <summary>Months: those with something ("2026-12"), the last first; More: there are earlier days.</summary>
public sealed record ListenedDays(List<ListenedOn> Days, bool More, List<string> Months, List<string> Errors);

/// <summary>PLAY-39: what music an account played in a year.</summary>
public static class Listening
{
    private const int Most = 10;
    public const int MostSongs = 50, DaysAtOnce = 7;

    /// <summary>What was counted by day, and of what was only counted (from before PLAY-39) all of it on the day it was last played.</summary>
    public static List<ListenedDay> All(IEnumerable<ListenedDay> daily, IEnumerable<TrackPlay> plays, TimeZoneInfo zone)
    {
        var all = daily.ToList();
        var known = all.Select(d => (d.InstanceId, d.TrackId)).ToHashSet();
        all.AddRange(plays.Where(p => !known.Contains((p.InstanceId, p.TrackId))).Select(p => new ListenedDay
        {
            InstanceId = p.InstanceId, TrackId = p.TrackId, Count = p.Count,
            Day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(p.LastPlayedAt, DateTimeKind.Utc), zone)),
        }));
        return all;
    }

    /// <summary>What an account played in a year (null: the last with something), and the years there are.</summary>
    private static async Task<(int Year, List<int> Years, List<ListenedDay> Rows)> Of(int user, int? year, HuntarrDb db, TimeProvider clock, CancellationToken ct)
    {
        var all = All(await db.ListenedDays.AsNoTracking().Where(d => d.UserId == user).ToListAsync(ct), await db.TrackPlays.AsNoTracking().Where(p => p.UserId == user).ToListAsync(ct), clock.LocalTimeZone);
        var years = all.Select(d => d.Day.Year).Distinct().OrderDescending().ToList();
        var shown = year ?? years.FirstOrDefault(clock.GetLocalNow().Year);
        return (shown, years, all.FindAll(d => d.Day.Year == shown));
    }

    public static void MapListeningEndpoints(this IEndpointRouteBuilder app)
    {
        // PLAY-53: what was played on which day, a week with something at a time; before: only days before that one
        app.MapGet("/api/media/listening/days", async (DateOnly? before, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, TimeProvider clock, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            var all = All(await db.ListenedDays.AsNoTracking().Where(d => d.UserId == user).ToListAsync(ct), await db.TrackPlays.AsNoTracking().Where(p => p.UserId == user).ToListAsync(ct), clock.LocalTimeZone);
            var days = all.Where(d => before is null || d.Day < before).GroupBy(d => d.Day).OrderByDescending(g => g.Key).Take(DaysAtOnce + 1).ToList();
            var shown = days.Take(DaysAtOnce).ToList();
            var ids = shown.SelectMany(g => g).Select(d => d.TrackId).Distinct().ToList();
            var known = new Dictionary<(Guid, int), Song>();
            foreach (var some in ids.Chunk(500))
                foreach (var s in await db.Songs.AsNoTracking().Where(s => some.Contains(s.TrackId)).ToListAsync(ct)) known[(s.InstanceId, s.TrackId)] = s;
            var refs = shown.SelectMany(g => g).Select(d => known.GetValueOrDefault((d.InstanceId, d.TrackId))).OfType<Song>().Distinct()
                .Select(s => new TrackRef(s.InstanceId, s.TrackId, s.ArtistId, s.AlbumId, s.Title, s.Artist, s.Album)).ToList();
            var (tracks, errors) = await TrackLookup.Resolve(refs, db, arr, ct);
            var songs = tracks.OfType<ResolvedTrack>().ToDictionary(t => (t.InstanceId, t.TrackId));
            return new ListenedDays([.. shown.Select(g => new ListenedOn(g.Key, g.Sum(d => d.Count), [.. g.Where(d => songs.ContainsKey((d.InstanceId, d.TrackId)))
                    .Select(d => new DaySong(songs[(d.InstanceId, d.TrackId)], d.Count)).OrderByDescending(s => s.Plays).ThenBy(s => s.Song.Artist, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Song.Album, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Song.TrackId)]))],
                days.Count > DaysAtOnce, [.. all.Select(d => $"{d.Day:yyyy-MM}").Distinct().OrderDescending()], errors);
        });

        // PLAY-52: the songs played most that year, to play
        app.MapGet("/api/media/listening/songs", async (int? year, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, TimeProvider clock, CancellationToken ct) =>
        {
            var (shown, _, rows) = await Of(LikeEndpoints.UserId(ctx), year, db, clock, ct);
            // twice as many: some may be gone since
            var most = rows.GroupBy(d => (d.InstanceId, d.TrackId)).Select(g => (g.Key, Count: g.Sum(d => d.Count))).OrderByDescending(s => s.Count).ThenBy(s => s.Key.TrackId).Take(2 * MostSongs).ToList();
            var ids = most.ConvertAll(s => s.Key.TrackId);
            var songs = (await db.Songs.AsNoTracking().Where(s => ids.Contains(s.TrackId)).ToListAsync(ct)).ToDictionary(s => (s.InstanceId, s.TrackId));
            var (tracks, errors) = await TrackLookup.Resolve([.. most.Select(s => songs.GetValueOrDefault(s.Key)).OfType<Song>().Select(s => new TrackRef(s.InstanceId, s.TrackId, s.ArtistId, s.AlbumId, s.Title, s.Artist, s.Album))], db, arr, ct);
            return new MixSongs($"Most played in {shown}", [.. tracks.OfType<ResolvedTrack>().Where(t => t.TrackFileId > 0).Take(MostSongs)], errors);
        });

        app.MapGet("/api/media/listening", async (int? year, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TimeProvider clock, CancellationToken ct) =>
        {
            var (shown, years, rows) = await Of(LikeEndpoints.UserId(ctx), year, db, clock, ct);
            var ids = rows.Select(d => d.TrackId).Distinct().ToList();
            var songs = new Dictionary<(Guid, int), Song>();
            foreach (var some in ids.Chunk(500))
                foreach (var s in await db.Songs.AsNoTracking().Where(s => some.Contains(s.TrackId)).ToListAsync(ct)) songs[(s.InstanceId, s.TrackId)] = s;
            // a song that is gone since counts as played, but has no name or length any more
            var heard = rows.Select(d => (d.Day, d.Count, Song: songs.GetValueOrDefault((d.InstanceId, d.TrackId)))).Select(h => (h.Day, h.Count, h.Song, Seconds: h.Count * (h.Song?.DurationMs ?? 0) / 1000.0)).ToList();
            var months = new double[12];
            foreach (var h in heard) months[h.Day.Month - 1] += h.Seconds;
            var known = heard.Where(h => h.Song is not null).Select(h => (Song: h.Song!, h.Count, h.Seconds)).ToList();
            // covers are an extra: without Lidarr the numbers still show
            var art = new Dictionary<(Guid, bool Album, int), string?>();
            foreach (var read in known.Count == 0 ? [] : await MediaEndpoints.Every<bool>(db, arr, ct, async (i, _, client) =>
            {
                var artists = await LibraryEndpoints.Artists(cache, i, client, false, ct);
                var albums = await LibraryEndpoints.AllAlbums(cache, i, client, false, ct);
                lock (art)
                {
                    foreach (var a in artists.Value) art[(i.Id, false, a.Id)] = SearchIndex.Cover(i.Id, a.Images, "poster");
                    foreach (var a in albums.Value) art[(i.Id, true, a.Id)] = SearchIndex.Cover(i.Id, a.Images, "cover");
                }
                return ([artists, albums], true);
            }, music: true)) _ = read;
            List<Listened> Top<TKey>(Func<Song, TKey> by, Func<Song, int, double, Listened> make) => [.. known.GroupBy(h => by(h.Song))
                .Select(g => make(g.First().Song, g.Sum(h => h.Count), g.Sum(h => h.Seconds))).OrderByDescending(l => l.Plays).ThenByDescending(l => l.Seconds).ThenBy(l => l.Title, StringComparer.Ordinal).Take(Most)];
            return new ListeningYear(shown, years, heard.Sum(h => h.Seconds), heard.Sum(h => h.Count), rows.Select(d => (d.InstanceId, d.TrackId)).Distinct().Count(), months,
                Top(s => (s.InstanceId, s.TrackId), (s, n, t) => new(s.InstanceId, s.ArtistId, s.AlbumId, s.Title, s.Artist, art.GetValueOrDefault((s.InstanceId, true, s.AlbumId)), n, t)),
                Top(s => (s.InstanceId, s.ArtistId), (s, n, t) => new(s.InstanceId, s.ArtistId, 0, s.Artist, null, art.GetValueOrDefault((s.InstanceId, false, s.ArtistId)), n, t)),
                Top(s => (s.InstanceId, s.AlbumId), (s, n, t) => new(s.InstanceId, s.ArtistId, s.AlbumId, s.Album, s.Artist, art.GetValueOrDefault((s.InstanceId, true, s.AlbumId)), n, t)),
                [.. known.SelectMany(h => h.Song.Genres.Split('|', StringSplitOptions.RemoveEmptyEntries).Distinct().Select(g => (Genre: g, h.Seconds))).GroupBy(g => g.Genre)
                    .Select(g => new ListenedGenre(g.Key, g.Sum(x => x.Seconds))).OrderByDescending(g => g.Seconds).ThenBy(g => g.Name, StringComparer.Ordinal).Take(Most)], Viewing.Streak(rows.Select(d => d.Day)));
        });
    }
}
