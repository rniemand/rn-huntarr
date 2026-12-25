using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Watch;

namespace RnHuntarr;

/// <summary>USERS-36: an account can be kept to movies and shows for an age. Lists leave the others out (<see cref="Only{T}"/>), and what names one title
/// is stopped by <see cref="Gate"/> before its endpoint runs. A title without a rating RnHuntarr knows is left out too,
/// unless an admin said from what age it is (<see cref="TitleAges"/>).</summary>
public static partial class AgeLimit
{
    /// <summary>The highest limit there is; above it is no limit.</summary>
    public const int Highest = 17;
    public const string Refused = "This isn't available for your account.";

    /// <summary>The limit of who is asking; null: none, as for every admin.</summary>
    public static int? Of(HttpContext ctx) => Auth.Account(ctx) is { Role: UserRole.User, MaxAge: { } age } ? age : null;

    /// <summary>From what age a rating is, by the United States' and most other countries' names for them; null when it says nothing.</summary>
    public static int? AgeOf(string? certification)
    {
        var rating = (certification ?? "").Trim().ToUpperInvariant();
        return rating switch
        {
            "G" or "TV-G" or "TV-Y" or "U" or "ATP" or "AL" or "L" or "TP" or "E" or "A" or "T" or "APTA" or "BTL" or "0" => 0,
            "TV-Y7" or "TV-Y7-FV" => 7,
            "PG" or "TV-PG" => 10,
            "PG-13" => 13,
            "TV-14" => 14,
            "M" or "MA" => 15,
            "R" or "TV-MA" => 17,
            "NC-17" or "X" or "XXX" => 18,
            // "12A", "FSK 16", "MA15+", "-12"; not a longer number, which is no age
            _ => Number().Match(rating) is { Success: true } m && int.Parse(m.Value, CultureInfo.InvariantCulture) is <= 21 and var age ? age : null,
        };
    }

    /// <param name="set">USERS-37: the age an admin gave it; it goes before the rating.</param>
    public static bool Allows(int? limit, string? certification, int? set = null) => limit is not { } most || (set ?? AgeOf(certification)) is { } age && age <= most;

    /// <summary>A library list as this account may see it.</summary>
    public static CacheResult<List<T>> Only<T>(HttpContext ctx, Guid instance, CacheResult<List<T>> read, Func<T, int> id, Func<T, string?> certification)
    {
        if (Of(ctx) is not { } limit) return read;
        var ages = ctx.RequestServices.GetRequiredService<TitleAges>();
        return read with { Value = [.. read.Value.Where(t => Allows(limit, certification(t), ages.Of(instance, id(t))))] };
    }

    private const string I = "/api/instances/{id}";
    /// <summary>What the gate looks at: the endpoints open to users that give something of one title.</summary>
    public static readonly IReadOnlySet<string> OneTitle = new HashSet<string>
    {
        $"GET {I}/movies/{{movieId}}", $"GET {I}/series/{{seriesId}}", $"GET {I}/series/{{seriesId}}/episodes", $"GET {I}/series/{{seriesId}}/episodes/{{episodeId}}/picture",
        $"GET {I}/cover/{{**path}}", $"GET {I}/watch/continue", $"POST {I}/watch/{{itemId}}", $"POST {I}/videofiles/{{fileId}}/subtitles", $"GET {I}/videofiles/{{fileId}}/download",
        $"POST {I}/videofiles/{{fileId}}/phone", $"GET {I}/videofiles/{{fileId}}/phone/{{videoId}}", $"GET {I}/videofiles/{{fileId}}/phone/{{videoId}}/subtitles",
        $"GET {I}/series-lookup/{{tvdbId}}/image", $"GET {I}/series/{{seriesId}}/seasons/{{season}}/download",
        $"POST {I}/videofiles/{{fileId}}/subtitles/file", "PUT /api/media/{id}/follow/{seriesId}", "GET /api/media/{id}/coming/{itemId}", "POST /api/media/{id}/problems/{itemId}", "PUT /api/media/{id}/lists/{listId}/{itemId}",
    };

    /// <summary>After authorization, so only for endpoints open to users.</summary>
    public static async Task Gate(HttpContext ctx, Func<Task> next)
    {
        if (Of(ctx) is not { } limit || ctx.GetEndpoint() is not RouteEndpoint endpoint
            || !OneTitle.Contains(UserAccess.Name(ctx.Request.Method == "HEAD" ? "GET" : ctx.Request.Method, endpoint.RoutePattern.RawText)))
        {
            await next();
            return;
        }
        var (services, ct) = (ctx.RequestServices, ctx.RequestAborted);
        int Route(string name) => int.TryParse(ctx.Request.RouteValues[name]?.ToString(), CultureInfo.InvariantCulture, out var n) ? n : 0;
        var fine = false;
        var answer = await LibraryEndpoints.With(null, Guid.Parse(ctx.Request.RouteValues["id"]!.ToString()!), services.GetRequiredService<HuntarrDb>(), services.GetRequiredService<ArrClientFactory>(), ct,
            async (client, i) =>
            {
                if (i.App is not (ArrApp.Sonarr or ArrApp.Radarr)) fine = true; // music has no age rating
                else if (Route("tvdbId") is > 0 and var tvdb) fine = Allows(limit, (await LibraryEndpoints.LookUpTvdbShow(client, tvdb, ct)).Show?["certification"]?.GetValue<string>());
                else
                {
                    var movie = i.App == ArrApp.Radarr;
                    var id = Route(movie ? "movieId" : "seriesId");
                    if (id == 0 && movie) id = Route("seriesId"); // NOTIFY-20: following has one route
                    if (id == 0 && ctx.Request.RouteValues.ContainsKey("listId")) id = Route("itemId"); // MEDIA-47: the show itself, not an episode
                    if (id == 0 && Route("fileId") is > 0 and var file)
                        id = movie ? (await client.Get<RadarrMovieFile>($"moviefile/{file}", ct)).MovieId : (await client.Get<SonarrEpisodeFile>($"episodefile/{file}", ct)).SeriesId;
                    else if (id == 0 && Route("itemId") is > 0 and var item) id = movie ? item : (await client.Get<SonarrEpisode>($"episode/{item}", ct)).SeriesId;
                    else if (id == 0 && ctx.Request.RouteValues["path"] is string path) _ = int.TryParse(path.Split('/')[0], CultureInfo.InvariantCulture, out id);
                    else if (id == 0) _ = int.TryParse(ctx.Request.Query["series_id"], CultureInfo.InvariantCulture, out id);
                    var (cache, set) = (services.GetRequiredService<ArrCache>(), services.GetRequiredService<TitleAges>().Of(i.Id, id));
                    fine = movie ? (await LibraryEndpoints.AllMovies(cache, i, client, false, ct)).Value.Find(m => m.Id == id) is { } m && Allows(limit, m.Certification, set)
                        : (await LibraryEndpoints.AllSeries(cache, i, client, false, ct)).Value.Find(s => s.Id == id) is { } s && Allows(limit, s.Certification, set);
                }
                return Results.Json(new { error = Refused }, statusCode: StatusCodes.Status404NotFound);
            });
        if (fine) await next();
        else await answer.ExecuteAsync(ctx);
    }

    [GeneratedRegex(@"(?<!\d)\d{1,2}(?!\d)")]
    private static partial Regex Number();
}

/// <summary>USERS-37: the ages admins gave titles. In memory, as every list of an account with a limit asks for each of its titles.</summary>
public sealed class TitleAges(IServiceScopeFactory scopes)
{
    private volatile Dictionary<(Guid, int), int>? _all;

    public int? Of(Guid instance, int item)
    {
        if (_all is not { } all)
        {
            using var scope = scopes.CreateScope();
            _all = all = scope.ServiceProvider.GetRequiredService<HuntarrDb>().TitleAges.AsNoTracking().ToDictionary(t => (t.InstanceId, t.ItemId), t => t.Age);
        }
        return all.TryGetValue((instance, item), out var age) ? age : null;
    }
    public void Changed() => _all = null;
}
