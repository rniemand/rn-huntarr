using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using Json = Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>;

namespace RnHuntarr.Plex;

/// <summary>PLEX-01/02: the Plex connection, whose plays go to whom, and how the last sync went. For admins (USERS-07).</summary>
public static class PlexEndpoints
{
    public sealed record TestRequest(string? ApiUrl, string? ApiKey);
    public sealed record AccountOut(long AccountId, string Name, int? UserId, bool Send);
    public sealed record UserOut(int Id, string Username);
    public sealed record AccountsOut(List<AccountOut> Accounts, List<UserOut> Users, string? Error, string? Details);
    public sealed record AccountIn(long AccountId, int UserId, bool Send = false);
    public sealed record AccountsIn(List<AccountIn> Accounts);
    public sealed record StopRequest(string? Reason);

    public static void MapPlexEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/plex");
        var log = app.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(PlexEndpoints));
        void Failed(string what, Exception e, bool body)
        {
            using var scope = log.BeginAppScope(Logging.Plex);
            log.LogWarning("{What} failed: {Error}\n  {Details}", what, PlexApi.Describe(e), PlexApi.Detail(e, body)); // PLEX-13
        }

        g.MapGet("/settings", (HuntarrDb db) => db.PlexSettings.Single());

        g.MapPut("/settings", (JsonObject body, HuntarrDb db, Json json, PlexSync sync) =>
        {
            var current = db.PlexSettings.Single();
            if (SettingsEndpoints.Merge(current, body, json, out var merged, m => m.Id = 1) is { Count: > 0 } errors)
                return Results.ValidationProblem(errors);
            db.Entry(current).CurrentValues.SetValues(merged);
            db.SaveChanges();
            sync.Wake();
            return Results.Ok(current);
        });

        g.MapPost("/test-connection", async (TestRequest req, HuntarrDb db, PlexApi api, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            var url = Instance.NormalizeUrl(req.ApiUrl ?? "");
            if (!Instance.IsHttpUrl(url)) errors["api_url"] = ["Must be an http:// or https:// URL."];
            var key = req.ApiKey ?? "";
            // As for the *arrs: the stored token is only sent to the saved URL (SEC-09).
            var stored = db.PlexSettings.AsNoTracking().Single();
            if (key.Length == 0 && string.Equals(stored.ApiUrl, url, StringComparison.OrdinalIgnoreCase)) key = stored.ApiKey;
            if (key.Length == 0) errors["api_key"] = ["Enter the token (a saved token is only reused for the saved URL)."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var (plex, general) = (new PlexSettings { ApiUrl = url, ApiKey = key }, db.GeneralSettings.AsNoTracking().Single());
            PlexApi.Server server;
            try { server = await api.GetServer(plex, general, ct); }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                Failed("Testing the Plex connection", e, body: false); // any address can be tried, so not what it says (SEC-09)
                return Results.Ok(new SettingsEndpoints.TestConnectionResult(false, PlexApi.Describe(e)));
            }
            try
            {
                var shared = (await api.GetShared(plex, server, general, ct)).Count;
                return Results.Ok(new SettingsEndpoints.TestConnectionResult(true, $"Connected to Plex {server.Version}, shared with {shared} other account{(shared == 1 ? "" : "s")}.", server.Version));
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                Failed("Asking plex.tv who else uses the server", e, body: true);
                return Results.Ok(new SettingsEndpoints.TestConnectionResult(false, $"The server answered, but plex.tv didn't say who else uses it: {PlexApi.Describe(e)}"));
            }
        });

        g.MapGet("/status", (PlexSync sync) => sync.Status);

        // PLEX-17
        g.MapGet("/playing", (PlexPlaying playing, CancellationToken ct) => playing.Get(ct));

        g.MapGet("/playing/{picture}", async (string picture, PlexPlaying playing, PlexArt art, Arr.CoverCache covers, HttpResponse response, CancellationToken ct) =>
        {
            if (playing.PathOf(picture) is not { } path || await art.Picture(covers, Guid.Empty, path, 240, 360, ct, episode: true) is not { } found) return Results.NotFound();
            response.Headers.CacheControl = "private, max-age=31536000, immutable"; // another version is another address
            return Results.File(found.Bytes, found.ContentType);
        });

        // PLEX-21: apart from what plays, so that a slow app holds nothing up. The page of each in the library, by the stream's id.
        g.MapGet("/playing/links", async (PlexPlaying playing, PlexArt art, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        {
            var links = new Dictionary<string, string>();
            var wanted = (await playing.Get(ct)).Streams.Where(s => s.Key > 0).Select(s => (Stream: s, Movie: s.Kind == "movie", Id: art.IdOf(s.Key, s.Kind == "movie"))).Where(s => s.Id is not null).ToList();
            if (wanted.Count == 0) return links;
            var read = await Media.MediaEndpoints.Every<Dictionary<string, string>>(db, arr, ct, async (i, _, client) =>
            {
                var movies = i.App == ArrApp.Radarr;
                var mine = wanted.Where(w => w.Movie == movies).ToList();
                if (mine.Count == 0) return ([], []);
                var ids = movies ? (await LibraryEndpoints.AllMovies(cache, i, client, false, ct)).Value.Select(m => (External: m.TmdbId, m.Id)).ToLookup(m => m.External, m => m.Id)
                    : (await LibraryEndpoints.AllSeries(cache, i, client, false, ct)).Value.Select(s => (External: s.TvdbId, s.Id)).ToLookup(s => s.External, s => s.Id);
                return ([], mine.Where(w => ids.Contains(w.Id!.Value)).ToDictionary(w => w.Stream.Id, w => movies ? $"/radarr/{i.Id}/{ids[w.Id!.Value].First()}" : $"/sonarr/{i.Id}/{ids[w.Id!.Value].First()}/{w.Stream.Season}"));
            });
            foreach (var (id, path) in read.SelectMany(r => r.Value ?? [])) links.TryAdd(id, path);
            return links;
        });

        // PLEX-22
        g.MapPost("/playing/{id}/stop", async (string id, StopRequest body, PlexPlaying playing, PlexApi api, HuntarrDb db, ILoggerFactory logs, CancellationToken ct) =>
        {
            var reason = body.Reason?.Trim() ?? "";
            if (reason.Length > 200) return Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["At most 200 characters."] });
            if (playing.Find(id) is not { Session.Length: > 0 } stream) return Results.Json(new { error = "This isn't playing any more." }, statusCode: StatusCodes.Status404NotFound);
            try
            {
                await api.Stop(await db.PlexSettings.AsNoTracking().SingleAsync(ct), stream.Session, reason, await db.GeneralSettings.AsNoTracking().SingleAsync(ct), ct);
            }
            catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound) { } // it ended by itself
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                var error = e is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden }
                    ? "Plex refused to stop it. This may need Plex Pass on the server owner's account." : PlexApi.Describe(e);
                return Results.Json(new { error }, statusCode: StatusCodes.Status502BadGateway);
            }
            playing.Stopped(id);
            logs.CreateLogger<PlexPlaying>().LogInformation("Stopped {Title} on Plex for {User}", stream.Title, stream.User);
            return Results.NoContent();
        });

        g.MapPost("/sync", (PlexSync sync) => sync.SyncNow()); // PLEX-12

        g.MapGet("/accounts", async (HuntarrDb db, PlexApi api, CancellationToken ct) =>
        {
            var plex = await db.PlexSettings.AsNoTracking().SingleAsync(ct);
            var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
            var chosen = await db.PlexAccounts.AsNoTracking().ToDictionaryAsync(a => a.AccountId, ct);
            var found = new List<(long Id, string Name)>();
            var names = new Dictionary<long, string>();
            string? error = null, details = null;
            if (plex.ApiUrl.Length > 0 && plex.HasApiKey)
                try
                {
                    var server = await api.GetServer(plex, general, ct);
                    try { names = await api.GetNames(plex, general, ct); }
                    catch (Exception) when (!ct.IsCancellationRequested) { } // only names: the list works without
                    found.Add((PlexApi.Owner, (names.GetValueOrDefault(PlexApi.Owner) ?? server.OwnerName) is { Length: > 0 } owner ? $"{owner} (owner)" : "Server owner"));
                    found.AddRange((await api.GetShared(plex, server, general, ct)).Select(u => (u.Id, Name: names.GetValueOrDefault(u.Id) ?? u.Name)).OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase));
                }
                catch (Exception e) when (!ct.IsCancellationRequested) 
                {
                    (error, details) = (PlexApi.Describe(e), PlexApi.Detail(e));
                    Failed("Reading the Plex accounts", e, body: true);
                }
            // one that can't be read now stays in the list, so saving doesn't drop it
            found.AddRange(chosen.Keys.Except(found.Select(f => f.Id)).Order().Select(id => (id, names.GetValueOrDefault(id) ?? (id == PlexApi.Owner ? "Server owner" : $"Account {id}"))));
            return new AccountsOut([.. found.Select(f => new AccountOut(f.Id, f.Name, chosen.GetValueOrDefault(f.Id)?.UserId, chosen.GetValueOrDefault(f.Id)?.SendFrom is not null))], await Users(db, ct), error, details);
        });

        // PLEX-02: the whole list; an account that isn't in it stops syncing. What was synced stays.
        g.MapPut("/accounts", async (AccountsIn body, HuntarrDb db, PlexSync sync, TimeProvider clock, CancellationToken ct) =>
        {
            var users = (await Users(db, ct)).Select(u => u.Id).ToHashSet();
            if (body.Accounts.Any(a => a is null || a.AccountId <= 0 || !users.Contains(a.UserId)) || body.Accounts.DistinctBy(a => a.AccountId).Count() != body.Accounts.Count)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["accounts"] = ["Choose an existing RnHuntarr account for each Plex account, once."] });
            if (body.Accounts.Where(a => a.Send).GroupBy(a => a.UserId).Any(g => g.Count() > 1)) // PLEX-07
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["accounts"] = ["The plays of an RnHuntarr account can be sent to one Plex account only."] });
            var now = clock.GetUtcNow().UtcDateTime;
            var rows = await db.PlexAccounts.ToDictionaryAsync(a => a.AccountId, ct);
            // everything is read for these, also what was sent for whoever had the account before (PLEX-08)
            var anew = body.Accounts.Where(a => rows.GetValueOrDefault(a.AccountId)?.UserId != a.UserId).Select(a => a.AccountId).ToList();
            db.PlexAccounts.RemoveRange(rows.Values.Where(r => body.Accounts.All(a => a.AccountId != r.AccountId)));
            foreach (var a in body.Accounts)
            {
                if (!rows.TryGetValue(a.AccountId, out var row)) db.PlexAccounts.Add(row = new() { AccountId = a.AccountId, UserId = a.UserId });
                else if (row.UserId != a.UserId) (row.UserId, row.SyncedTo, row.SendFrom) = (a.UserId, 0, null);
                row.SendFrom = a.Send ? row.SendFrom ?? now : null; // only plays from now on
            }
            await db.SaveChangesAsync(ct);
            await db.PlexSent.Where(s => anew.Contains(s.AccountId)).ExecuteDeleteAsync(ct);
            sync.Wake();
            return Results.NoContent();
        });
    }

    /// <summary>With no sign-in there may be no account yet: plays are then kept for the first one (USERS-02).</summary>
    private static async Task<List<UserOut>> Users(HuntarrDb db, CancellationToken ct)
    {
        var users = await db.Users.AsNoTracking().OrderBy(u => u.Id).Select(u => new UserOut(u.Id, u.Username)).ToListAsync(ct);
        return users.Count > 0 ? users : [new(User.FirstId, "Everyone")];
    }
}
