using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Media;
using RnHuntarr.Watch;

namespace RnHuntarr;

/// <summary>USERS-45: a movie or show by the numbers every RnHuntarr knows it by.</summary>
public sealed record DataTitle(string? Kind, string? Title, int Year, int? Tmdb, int? Tvdb);
/// <summary>Watched: false: only as far as Position. Season and Episode: of a show.</summary>
public sealed record DataViewing(DataTitle? Of, int? Season, int? Episode, DateTimeOffset At, bool Watched, double Position, double Duration);
public sealed record DataThumb(DataTitle? Of, bool Up, DateTimeOffset At);
public sealed record DataList(string? Name, ListRules? Rules, List<DataTitle>? Titles, string? Mix = null);
public sealed record DataSong(string? Title, string? Artist, string? Album);
public sealed record DataPlaylist(string? Name, AutoRules? Rules, List<DataSong>? Songs);
public sealed record DataLike(DataSong? Song, DateTimeOffset At);
public sealed record DataFile(string? App, int Version, DateTimeOffset MadeAt, List<DataViewing>? History, List<DataThumb>? Thumbs, List<DataTitle>? MyList, List<DataList>? Lists, List<DataPlaylist>? Playlists, List<DataLike>? Likes, List<DataTitle>? NotForMe);
/// <summary>How many of each are new here. Missing: titles and songs that aren't here, the first <see cref="AccountData.Named"/>.</summary>
public sealed record DataAdded(int History, int Thumbs, int MyList, int Lists, int Playlists, int Likes, int NotForMe, int MissingCount, List<string> Missing);

/// <summary>USERS-45: what an account made here as one file, and reading it back in, also in another RnHuntarr. Reading only adds.</summary>
public static class AccountData
{
    public const int MaxFile = 50 * 1024 * 1024, MaxRows = 200_000, Named = 200;
    private const string Mark = "rn-huntarr";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Every title this account may see, both ways; episodes by season and number.</summary>
    private sealed class Library
    {
        public readonly Dictionary<(Guid, int), DataTitle> Titles = [];
        public readonly Dictionary<(Guid, int), (int Season, int Episode)> Episodes = [];
        private readonly Dictionary<(string, int), (Guid Instance, int Id)> _ids = [];
        public readonly Dictionary<(Guid Instance, int Series, int Season, int Episode), int> Numbers = [];
        public void Add(Guid instance, int id, DataTitle title)
        {
            Titles[(instance, id)] = title;
            if ((title.Kind == "movie" ? title.Tmdb : title.Tvdb) is > 0 and var key) _ids.TryAdd((title.Kind!, key), (instance, id));
        }
        public (Guid Instance, int Id)? Find(DataTitle? t) => t is { Kind: "movie" or "show" } && (t.Kind == "movie" ? t.Tmdb : t.Tvdb) is { } key && _ids.TryGetValue((t.Kind, key), out var at) ? at : null;
    }

    /// <param name="shows">Whose episodes are needed.</param>
    private static async Task<(Library Library, string? Silent)> Read(HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, Func<Guid, int, DataTitle, bool> shows, CancellationToken ct)
    {
        var library = new Library();
        var read = await MediaEndpoints.Every<(List<(int Id, DataTitle Title)> Titles, List<SonarrEpisode> Episodes)>(db, arr, ct, async (i, _, client) =>
        {
            if (i.App == ArrApp.Radarr)
                return ([], ((await MediaEndpoints.Films(ctx, cache, i, client, false, ct)).Value.ConvertAll(m => (m.Id, new DataTitle("movie", m.Title, m.Year, m.TmdbId, null))), []));
            var titles = (await MediaEndpoints.Series(ctx, cache, i, client, false, ct)).Value.ConvertAll(s => (s.Id, Title: new DataTitle("show", s.Title, s.Year, s.TmdbId > 0 ? s.TmdbId : null, s.TvdbId)));
            var episodes = new List<SonarrEpisode>();
            foreach (var s in titles.Where(s => shows(i.Id, s.Id, s.Title))) episodes.AddRange((await WatchEndpoints.Show(cache, i, client, s.Id, null, ct)).Select(e => e with { SeriesId = s.Id }));
            return ([], (titles, episodes));
        });
        foreach (var r in read)
        {
            if (r.Error is not null) return (library, r.Instance.Name);
            foreach (var (id, title) in r.Value.Titles) library.Add(r.Instance.Id, id, title);
            foreach (var e in r.Value.Episodes)
            {
                library.Episodes[(r.Instance.Id, e.Id)] = (e.SeasonNumber, e.EpisodeNumber);
                library.Numbers[(r.Instance.Id, e.SeriesId, e.SeasonNumber, e.EpisodeNumber)] = e.Id;
            }
        }
        return (library, null);
    }

    // half an answer would leave things out without a word
    private static IResult NoAnswer(string name) => Results.Json(new { error = $"{name} doesn't answer, so not everything can be found. Try again later." }, statusCode: StatusCodes.Status502BadGateway);
    private static IResult Bad(string error) => Results.BadRequest(new { error });

    public static void MapDataEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/media/data", async (HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TimeProvider clock, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            var progress = Rewatch.All(await db.WatchProgress.AsNoTracking().Where(p => p.UserId == user).ToListAsync(ct), await db.PastViewings.AsNoTracking().Where(v => v.UserId == user).ToListAsync(ct))
                .FindAll(p => p.Watched || p.Position > 0);
            var seen = progress.Where(p => p.SeriesId > 0).Select(p => (p.InstanceId, p.SeriesId)).ToHashSet();
            var (library, silent) = await Read(ctx, db, arr, cache, (i, id, _) => seen.Contains((i, id)), ct);
            if (silent is not null) return NoAnswer(silent);
            DataTitle? Title(Guid instance, int id) => library.Titles.GetValueOrDefault((instance, id));
            var history = new List<DataViewing>();
            foreach (var p in progress.OrderBy(p => p.UpdatedAt))
            {
                if (Title(p.InstanceId, p.SeriesId > 0 ? p.SeriesId : p.ItemId) is not { } title) continue; // gone since: nothing names it
                if (p.SeriesId == 0) history.Add(new(title, null, null, MediaPlan.Utc(p.UpdatedAt), p.Watched, p.Position, p.Duration));
                else if (library.Episodes.TryGetValue((p.InstanceId, p.ItemId), out var e)) history.Add(new(title, e.Season, e.Episode, MediaPlan.Utc(p.UpdatedAt), p.Watched, p.Position, p.Duration));
            }
            var lists = await db.NamedLists.AsNoTracking().Where(l => l.UserId == user).OrderBy(l => l.Id).ToListAsync(ct);
            var ids = lists.ConvertAll(l => l.Id);
            var items = (await db.NamedListItems.AsNoTracking().Where(i => ids.Contains(i.ListId)).OrderBy(i => i.Place).ThenByDescending(i => i.Id).ToListAsync(ct)).ToLookup(i => i.ListId);
            var file = new DataFile(Mark, 1, clock.GetUtcNow(), history,
                [.. (await db.TitleRatings.AsNoTracking().Where(r => r.UserId == user).ToListAsync(ct)).Where(r => Title(r.InstanceId, r.ItemId) is not null).Select(r => new DataThumb(Title(r.InstanceId, r.ItemId), r.Up, MediaPlan.Utc(r.CreatedAt)))],
                [.. (await db.MediaList.AsNoTracking().Where(l => l.UserId == user).OrderBy(l => l.Place).ThenByDescending(l => l.Id).ToListAsync(ct)).Select(l => Title(l.InstanceId, l.ItemId)).OfType<DataTitle>()],
                lists.ConvertAll(l => new DataList(l.Name, AutoList.Read(l.Rules), l.Rules.Length > 0 ? null : [.. items[l.Id].Select(i => Title(i.InstanceId, i.ItemId)).OfType<DataTitle>()], l.Mix)),
                (await db.SavedQueues.AsNoTracking().Where(q => q.UserId == user).OrderBy(q => q.Id).ToListAsync(ct)).ConvertAll(q => q.RulesJson is { } rules ? new DataPlaylist(q.Name, AutoPlaylist.Read(rules), null)
                    : new(q.Name, null, SavedQueueEndpoints.Read(q).ConvertAll(t => new DataSong(t.Title, t.Artist, t.Album)))),
                [.. (await db.LikedTracks.AsNoTracking().Where(l => l.UserId == user).OrderBy(l => l.Id).ToListAsync(ct)).Select(l => new DataLike(new(l.Title, l.Artist, l.Album), MediaPlan.Utc(l.LikedAt)))],
                [.. (await db.HiddenTitles.AsNoTracking().Where(h => h.UserId == user).ToListAsync(ct)).Select(h => Title(h.InstanceId, h.ItemId)).OfType<DataTitle>()]);
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.File(JsonSerializer.SerializeToUtf8Bytes(file, Json), "application/json", $"rn-huntarr-{clock.GetLocalNow():yyyy-MM-dd}.json");
        });

        // save=false: only says what it would do; the same file is sent again to do it (as MEDIA-90).
        app.MapPost("/api/media/data", async (bool? save, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TimeProvider clock, CancellationToken ct) =>
        {
            using var sent = new MemoryStream();
            var buffer = new byte[81920];
            for (int n; (n = await ctx.Request.Body.ReadAsync(buffer, ct)) > 0; sent.Write(buffer, 0, n))
                if (sent.Length + n > MaxFile) return Bad($"This file is too large: at most {MaxFile / 1024 / 1024} MB.");
            DataFile? file;
            try { file = JsonSerializer.Deserialize<DataFile>(sent.ToArray(), Json); }
            catch (JsonException) { file = null; }
            if (file?.App != Mark) return Bad("This isn't a file RnHuntarr made. History from Trakt or Letterboxd goes in on the History page.");
            if (file.Version != 1) return Bad("A newer RnHuntarr made this file. Update this one first.");
            static List<T> Rows<T>(List<T>? rows) => rows?.FindAll(r => r is not null) ?? [];
            var (history, thumbs, mine, lists, playlists, likes) = (Rows(file.History), Rows(file.Thumbs), Rows(file.MyList), Rows(file.Lists), Rows(file.Playlists), Rows(file.Likes));
            var notForMe = Rows(file.NotForMe);
            if (history.Count + notForMe.Count + thumbs.Count + mine.Count + likes.Count + lists.Sum(l => l.Titles?.Count ?? 0) + playlists.Sum(p => p.Songs?.Count ?? 0) > MaxRows) return Bad("This file has too many entries.");

            var (user, now) = (LikeEndpoints.UserId(ctx), clock.GetUtcNow().UtcDateTime);
            var wanted = history.Where(h => h.Of is { Kind: "show", Tvdb: not null }).Select(h => h.Of!.Tvdb!.Value).ToHashSet();
            var (library, silent) = await Read(ctx, db, arr, cache, (_, _, t) => t.Tvdb is { } id && wanted.Contains(id), ct);
            if (silent is not null) return NoAnswer(silent);
            var missing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            (Guid Instance, int Id)? Find(DataTitle? t)
            {
                if (library.Find(t) is { } at) return at;
                if (!string.IsNullOrWhiteSpace(t?.Title)) missing.Add(Clip(t.Year > 0 ? $"{t.Title} ({t.Year})" : t.Title));
                return null;
            }
            DateTime When(DateTimeOffset at) => at.UtcDateTime > now ? now : at.UtcDateTime;

            var viewed = new List<Viewed>();
            foreach (var h in history)
                if (h.Position >= 0 && h.Duration >= 0 && Find(h.Of) is { } at)
                    if (h.Of!.Kind == "movie") viewed.Add(new(When(h.At), h.Watched, h.Watched ? 0 : h.Position, h.Duration, at.Instance, 0, at.Id));
                    else if (library.Numbers.TryGetValue((at.Instance, at.Id, h.Season ?? -1, h.Episode ?? -1), out var episode)) viewed.Add(new(When(h.At), h.Watched, h.Watched ? 0 : h.Position, h.Duration, at.Instance, at.Id, episode));
            var places = (await db.WatchProgress.AsNoTracking().Where(p => p.UserId == user).Select(p => new { p.InstanceId, p.ItemId, p.UpdatedAt }).ToListAsync(ct)).Select(p => (p.InstanceId, p.ItemId, p.UpdatedAt))
                .Concat((await db.PastViewings.AsNoTracking().Where(v => v.UserId == user).Select(v => new { v.InstanceId, v.ItemId, v.At }).ToListAsync(ct)).Select(v => (v.InstanceId, v.ItemId, UpdatedAt: v.At))).ToLookup(p => (p.InstanceId, p.ItemId), p => p.UpdatedAt);
            // the same viewing (Merge takes one within the gap for it), or an old place in what was played since
            viewed.RemoveAll(v => places[(v.Instance, v.Item)].Any(at => (at - v.At).Duration() <= Rewatch.Gap || !v.Watched && at > v.At));

            var rated = (await db.TitleRatings.Where(r => r.UserId == user).Select(r => new { r.InstanceId, r.ItemId }).ToListAsync(ct)).Select(r => (r.InstanceId, r.ItemId)).ToHashSet();
            var newThumbs = new List<TitleRating>();
            foreach (var t in thumbs) if (Find(t.Of) is { } at && rated.Add(at)) newThumbs.Add(new() { UserId = user, InstanceId = at.Instance, ItemId = at.Id, Up = t.Up, CreatedAt = When(t.At) });

            var listed = (await db.MediaList.Where(l => l.UserId == user).Select(l => new { l.InstanceId, l.ItemId }).ToListAsync(ct)).Select(l => (l.InstanceId, l.ItemId)).ToHashSet();
            var newMine = mine.Select(Find).OfType<(Guid Instance, int Id)>().Where(listed.Add).ToList();

            var hidden = (await db.HiddenTitles.Where(h => h.UserId == user).Select(h => new { h.InstanceId, h.ItemId }).ToListAsync(ct)).Select(h => (h.InstanceId, h.ItemId)).ToHashSet();
            var newHidden = notForMe.Select(Find).OfType<(Guid Instance, int Id)>().Where(hidden.Add).ToList();

            // one with a name that is taken stays as it is here
            var names = (await db.NamedLists.Where(l => l.UserId == user).Select(l => l.Name).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var newLists = new List<(NamedList List, List<(Guid Instance, int Id)> Items)>();
            foreach (var l in lists)
            {
                if (l.Name?.Trim() is not { Length: > 0 and <= ListEndpoints.MaxName } name || l.Rules is { } r && AutoList.Problem(r) is not null) continue;
                var items = l.Rules is null ? Rows(l.Titles).Select(Find).OfType<(Guid Instance, int Id)>().Distinct().Take(ListEndpoints.MaxItems).ToList() : [];
                if (names.Count >= ListEndpoints.MaxLists || !names.Add(name)) continue;
                newLists.Add((new() { UserId = user, Name = name, Rules = AutoList.Write(l.Rules), Mix = l.Mix is "order" or "random" ? l.Mix : "", CreatedAt = now }, items));
            }

            var lidarrs = await db.Instances.Where(i => i.App == ArrApp.Lidarr && i.DeletedAt == null).Select(i => i.Id).ToListAsync(ct);
            var matcher = new SongMatcher(playlists.Count + likes.Count == 0 ? [] : await db.Songs.AsNoTracking().Where(s => lidarrs.Contains(s.InstanceId)).ToListAsync(ct));
            Song? Song(DataSong? s)
            {
                if (string.IsNullOrWhiteSpace(s?.Title)) return null;
                var entry = new M3uEntry("", s.Title, s.Artist ?? "", s.Album ?? "");
                if (matcher.Find(entry) is { } found) return found;
                missing.Add(Clip(entry.Shown));
                return null;
            }
            var queues = (await db.SavedQueues.Where(q => q.UserId == user).Select(q => q.Name).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var newQueues = new List<SavedQueue>();
            foreach (var p in playlists)
            {
                var songs = Rows(p.Songs).Select(Song).OfType<Song>().DistinctBy(s => (s.InstanceId, s.TrackId)).Select(s => new SavedQueueTrackIn(s.InstanceId, s.TrackId, s.ArtistId, s.AlbumId, s.Title, s.Artist, s.Album)).ToList();
                if (p.Name?.Trim() is not { Length: > 0 } name || queues.Contains(name) || p.Rules is null && songs.Count == 0) continue;
                var queue = new SavedQueue { UserId = user, CreatedAt = now, RulesJson = p.Rules is null ? null : "{}" };
                if (SavedQueueEndpoints.Apply(queue, new(name, p.Rules is null ? songs : null, Rules: p.Rules), db, clock) is not null) continue;
                queues.Add(name);
                newQueues.Add(queue);
            }
            var liked = (await db.LikedTracks.Where(l => l.UserId == user).Select(l => new { l.InstanceId, l.TrackId }).ToListAsync(ct)).Select(l => (l.InstanceId, l.TrackId)).ToHashSet();
            var newLikes = new List<LikedTrack>();
            foreach (var l in likes)
                if (Song(l.Song) is { } s && liked.Add((s.InstanceId, s.TrackId))) newLikes.Add(new() { UserId = user, InstanceId = s.InstanceId, TrackId = s.TrackId, ArtistId = s.ArtistId, AlbumId = s.AlbumId, Title = s.Title, Artist = s.Artist, Album = s.Album, LikedAt = When(l.At) });

            if (save == true)
            {
                await Rewatch.Merge(db, user, viewed, ct);
                await using var all = await db.Database.BeginTransactionAsync(ct);
                var place = ListEndpoints.After(await db.MediaList.Where(l => l.UserId == user).MaxAsync(l => (int?)l.Place, ct));
                if (place == 0) newMine.Reverse(); // without an order the last added shows first
                db.MediaList.AddRange(newMine.Select((t, n) => new MediaListItem { UserId = user, InstanceId = t.Instance, ItemId = t.Id, CreatedAt = now, Place = place == 0 ? 0 : place + n }));
                db.TitleRatings.AddRange(newThumbs);
                db.HiddenTitles.AddRange(newHidden.Select(t => new HiddenTitle { UserId = user, InstanceId = t.Instance, ItemId = t.Id, CreatedAt = now }));
                db.NamedLists.AddRange(newLists.Select(l => l.List));
                db.SavedQueues.AddRange(newQueues);
                db.LikedTracks.AddRange(newLikes);
                await db.SaveChangesAsync(ct); // the lists get their ids
                db.NamedListItems.AddRange(newLists.SelectMany(l => l.Items.Select((t, n) => new NamedListItem { ListId = l.List.Id, InstanceId = t.Instance, ItemId = t.Id, CreatedAt = now, Place = n + 1 })));
                await db.SaveChangesAsync(ct);
                await all.CommitAsync(ct);
            }
            return Results.Ok(new DataAdded(viewed.Select(v => (v.Instance, v.Item, v.At)).Distinct().Count(), newThumbs.Count, newMine.Count, newLists.Count, newQueues.Count, newLikes.Count, newHidden.Count, missing.Count, [.. missing.Take(Named)]));
        });
    }

    private static string Clip(string text) => text.Length > 200 ? text[..200] : text;
}
