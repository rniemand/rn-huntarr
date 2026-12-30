using System.Text.RegularExpressions;
using RnHuntarr.Data;

namespace RnHuntarr;

/// <summary>USERS-07: what a user account may call. Everything else is for admins, so a new endpoint is closed until it is added here
/// (and to docs/USERS.md §4). Route parameters are written without their type.</summary>
public static partial class UserAccess
{
    private const string I = "/api/instances/{id}";

    public static readonly IReadOnlySet<string> OpenToUsers = new HashSet<string>
    {
        "GET /api/user", "GET /api/accounts", "PUT /api/user/look", "GET /api/user/thumbs", "PUT /api/user/thumbs", "PUT /api/user/username", ChangePassword, "POST /api/user/2fa/setup", "POST /api/user/2fa/verify", "POST /api/user/2fa/disable",
        "GET /api/user/sessions", "DELETE /api/user/sessions", "DELETE /api/user/sessions/{sessionId}", "GET /api/user/passkeys", "POST /api/user/passkeys", "POST /api/user/passkeys/challenge", "DELETE /api/user/passkeys/{passkeyId}", "GET /api/user/tv/{code}", "POST /api/user/tv/{code}", // AUTH-08, 09
        "GET /api/prefs", "PUT /api/prefs",
        "GET /api/search", "GET /api/songs", $"GET {I}/cover/{{**path}}",
        // My Media
        "GET /api/media/sources", "GET /api/media/titles", "GET /api/media/codecs", "GET /api/media/languages", "GET /api/media/{id}/coming/{itemId}", "GET /api/media/home", "GET /api/media/because", "GET /api/media/collections", "GET /api/media/people", "GET /api/media/people/{personId}", "GET /api/media/history", "DELETE /api/media/history", "POST /api/media/history/restore", "DELETE /api/media/{id}/history", "GET /api/media/{id}/more/{itemId}",
        "GET /api/media/{id}/rating/{itemId}", "PUT /api/media/{id}/rating/{itemId}", "DELETE /api/media/{id}/rating/{itemId}", "GET /api/media/viewing", "GET /api/media/listening/days", "GET /api/media/listening", "GET /api/media/listening/songs", "GET /api/media/ratings",
        "PUT /api/media/{id}/hidden/{itemId}", "DELETE /api/media/{id}/hidden/{itemId}", // MEDIA-97
        "GET /api/media/nights", "GET /api/media/nights/past", "POST /api/media/nights", "PUT /api/media/nights/{nightId}", "DELETE /api/media/nights/{nightId}", "POST /api/media/nights/{nightId}/answer", "POST /api/media/nights/{nightId}/start", // MEDIA-99
        "GET /api/players", "PUT /api/players/{playerId}", "DELETE /api/players/{playerId}", "POST /api/players/{playerId}/take", "POST /api/players/{playerId}/give", // PLAY-49
        "GET /api/media/data", "POST /api/media/data", // USERS-45
        "GET /api/user/pin", "PUT /api/user/pin", // AUTH-15
        "GET /api/user/listenbrainz", "PUT /api/user/listenbrainz", "DELETE /api/user/listenbrainz", // PLAY-54
        "GET /api/guests", "POST /api/guests", "DELETE /api/guests", "POST /api/guests/take", // PLAY-51
        "GET /api/wake-ups", "POST /api/wake-ups", "PUT /api/wake-ups/{wakeUpId}", "DELETE /api/wake-ups/{wakeUpId}", "POST /api/wake-ups/{wakeUpId}/skip", "POST /api/wake-ups/{wakeUpId}/try", "POST /api/wake-ups/{wakeUpId}/restore", // CAST-17
        "GET /api/media/{id}/list/{itemId}", "PUT /api/media/{id}/list/{itemId}", "DELETE /api/media/{id}/list/{itemId}",
        "GET /api/media/screen-time", "POST /api/media/screen-time/ask", // USERS-38, 40
        "GET /api/media/lines", // MEDIA-78
        "GET /api/cast", "GET /api/cast/devices", "POST /api/cast", "PUT /api/cast/{id}", "PUT /api/cast/{id}/tracks", "POST /api/cast/{id}/{what}", "POST /api/cast/{id}/later", "PUT /api/cast/{id}/later/{key}", "DELETE /api/cast/{id}/later/{key}", // CAST-01..15
        "PUT /api/media/{id}/history", "POST /api/media/{id}/history/move", "POST /api/media/{id}/again/{seriesId}", // WATCH-56
        "PUT /api/media/lists/{listId}/order", "GET /api/media/lists/{listId}/next", // MEDIA-68
        "GET /api/media/{id}/artists/{artistId}/more", "GET /api/media/mixes", "GET /api/media/mixes/{key}", // MEDIA-69, 70
        "GET /api/media/lists", "POST /api/media/lists", "PUT /api/media/lists/{listId}", "DELETE /api/media/lists/{listId}", "POST /api/media/lists/{listId}/restore", "PUT /api/media/{id}/lists/{listId}/{itemId}", "DELETE /api/media/{id}/lists/{listId}/{itemId}", // MEDIA-47
        "DELETE /api/media/{id}/continue/{itemId}", "PUT /api/media/{id}/continue/{itemId}", "PUT /api/media/{id}/watched",
        // what an admin set a day for, which anyone can keep; the shows a user follows; reports, which an admin solves
        "GET /api/media/{id}/leaving/{itemId}", "POST /api/media/{id}/leaving/{itemId}/keep", "GET /api/media/{id}/follow/{seriesId}", "PUT /api/media/{id}/follow/{seriesId}", "DELETE /api/media/{id}/follow/{seriesId}", "GET /api/media/following", $"GET {I}/calendar",
        "POST /api/media/{id}/problems/{itemId}", "GET /api/media/problems", "POST /api/media/problems/seen", "DELETE /api/media/problems/{problemId}", "POST /api/media/problems/{problemId}/restore", "POST /api/media/problems/{problemId}/messages",
        // requests; answering them is for admins
        "GET /api/media/requests", "GET /api/media/requests/search", "GET /api/media/requests/suggestions", "GET /api/media/requests/rules", "POST /api/media/requests", "DELETE /api/media/requests/{requestId}", "POST /api/media/requests/{requestId}/restore", $"GET {I}/series-lookup/{{tvdbId}}/image",
        $"GET {I}/artist-discover/{{mbid}}/image", $"GET {I}/album-lookup/{{mbid}}/image",
        $"GET {I}/movies/{{movieId}}", $"GET {I}/series/{{seriesId}}", $"GET {I}/series/{{seriesId}}/episodes",
        $"GET {I}/series/{{seriesId}}/episodes/{{episodeId}}/picture",
        // messages to their own browsers
        "GET /api/push", "POST /api/push", "POST /api/push/remove", "POST /api/push/test", "GET /api/push/choices", "PUT /api/push/choices",
        // NOTIFY-23, MEDIA-67: the same in the app, and what they recommend to each other
        "GET /api/messages", "GET /api/messages/recommended", "POST /api/messages/{messageId}/reply", "GET /api/media/{id}/watched-with/{itemId}", "POST /api/media/{id}/watched-with/{itemId}",
        "GET /api/media/calendar-link", "POST /api/media/calendar-link", "DELETE /api/media/calendar-link", "GET /api/messages/count", "POST /api/messages/read", "DELETE /api/messages", "DELETE /api/messages/{messageId}", "POST /api/messages/{messageId}/restore", "GET /api/media/{id}/recommend/{itemId}", "POST /api/media/{id}/recommend/{itemId}",
        // video
        $"POST {I}/watch/{{itemId}}", $"PUT {I}/watch/{{itemId}}/progress", $"GET {I}/watch", $"GET {I}/watch/continue",
        "GET /api/watch/{session}/file", "GET /api/watch/{session}/index.m3u8", "GET /api/watch/{session}/{n}.ts",
        "GET /api/watch/{session}/subtitles", "GET /api/watch/{session}/subtitles/{key}", "PUT /api/watch/{session}/subtitles/{key}/late", "DELETE /api/watch/{session}", "GET /api/watch/{session}/picture",
        "GET /api/phone-videos", "DELETE /api/phone-videos/{videoId}", $"POST {I}/videofiles/{{fileId}}/phone", $"GET {I}/videofiles/{{fileId}}/phone/{{videoId}}", $"GET {I}/videofiles/{{fileId}}/phone/{{videoId}}/subtitles", // MEDIA-74
        "GET /api/media/picks", "POST /api/media/picks", "POST /api/media/picks/{code}/join", "GET /api/media/picks/{code}", "POST /api/media/picks/{code}/vote", "POST /api/media/picks/{code}/again", "POST /api/media/picks/{code}/watch", "DELETE /api/media/picks/{code}/members/{member}", // MEDIA-77
        "GET /api/media/invite/{what}/{code}", "POST /api/media/invite/{what}/{code}", // MEDIA-83
        "GET /api/watch-together", "POST /api/watch-together", "POST /api/watch-together/{code}", "POST /api/watch-together/{code}/react", "GET /api/watch-together/{code}/events",
        "GET /api/media/moments", "POST /api/media/moments", "PUT /api/media/moments/{momentId}", "DELETE /api/media/moments/{momentId}", "POST /api/media/moments/{momentId}/restore", // WATCH-65
        "POST /api/media/history/import", // MEDIA-90
        "GET /api/listen-together", "POST /api/listen-together", "POST /api/listen-together/{code}", "GET /api/listen-together/{code}/events", // PLAY-47
        $"POST {I}/videofiles/{{fileId}}/subtitles", $"POST {I}/videofiles/{{fileId}}/subtitles/file", $"GET {I}/videofiles/{{fileId}}/download", $"GET {I}/series/{{seriesId}}/seasons/{{season}}/download",
        // music
        "GET /api/media/artists", "GET /api/media/albums", "GET /api/media/albums/all", "GET /api/media/{id}/artists/{artistId}", "GET /api/media/{id}/albums/{albumId}",
        $"GET {I}/trackfiles/{{fileId}}/stream", $"GET {I}/trackfiles/{{fileId}}/loudness", $"POST {I}/trackfiles/{{fileId}}/speaker", $"GET {I}/albums/{{albumId}}/download", $"GET {I}/artists/{{artistId}}/tracks",
        $"GET {I}/shuffle", $"GET {I}/song-filters", $"GET {I}/songs/{{trackId}}/genres", $"POST {I}/lyrics/{{trackId}}/lookup",
        // songs lists
        "GET /api/likes", "GET /api/likes/tracks", $"PUT {I}/likes/{{trackId}}", $"DELETE {I}/likes/{{trackId}}",
        "GET /api/dislikes", "GET /api/dislikes/tracks", $"PUT {I}/dislikes/{{trackId}}", $"DELETE {I}/dislikes/{{trackId}}",
        "GET /api/ratings", "GET /api/ratings/tracks", $"PUT {I}/ratings/{{trackId}}", $"DELETE {I}/ratings/{{trackId}}",
        "GET /api/plays", $"POST {I}/plays/{{trackId}}",
        "GET /api/skipped-artists", $"PUT {I}/skipped-artists/{{artistId}}", $"DELETE {I}/skipped-artists/{{artistId}}",
        "GET /api/skipped-albums", $"PUT {I}/skipped-albums/{{albumId}}", $"DELETE {I}/skipped-albums/{{albumId}}",
        "GET /api/saved-queues", "GET /api/saved-queues/{id}", "POST /api/saved-queues", "PUT /api/saved-queues/{id}",
        "POST /api/saved-queues/{id}/tracks", "DELETE /api/saved-queues/{id}", "POST /api/saved-queues/{id}/restore", "GET /api/saved-queues/{id}/m3u", "PUT /api/saved-queues/{id}/cover", "POST /api/saved-queues/m3u",
    };

    /// <summary>USERS-18: the one endpoint for an account that must change its password.</summary>
    public const string ChangePassword = "PUT /api/user/password";

    /// <summary>The page fallback: the UI's index.html, which holds no data.</summary>
    private const string Pages = "{*path:nonfile}";

    /// <summary>"GET /api/instances/{id}/watch/{itemId}" for a request's or a route's method and pattern.</summary>
    public static string Name(string method, string? pattern) => $"{method} {ParameterType().Replace((pattern ?? "").TrimEnd('/'), "}")}";

    /// <summary>The fallback policy (AUTH-01, USERS-07, USERS-18), for a request that is signed in or let in by a bypass.</summary>
    public static bool Allows(HttpContext ctx)
    {
        if (ctx.GetEndpoint() is not { } endpoint) return true; // nothing there: 404
        var pattern = (endpoint as RouteEndpoint)?.RoutePattern.RawText;
        if (pattern == Pages) return true;
        var name = Name(ctx.Request.Method == "HEAD" ? "GET" : ctx.Request.Method, pattern);
        if (ApiKeys.Of(ctx) is { } key) return ApiKeys.Allows(key, name); // AUTH-17
        if (Auth.Account(ctx) is { MustChangePassword: true }) return name == ChangePassword;
        return Auth.IsAdmin(ctx) || OpenToUsers.Contains(name);
    }

    /// <summary>USERS-11: a message that names a folder or repeats a tool's own words is for admins; a user gets <paramref name="plain"/>.</summary>
    public static string Message(HttpContext ctx, string full, string plain) => Auth.IsAdmin(ctx) ? full : plain;

    public const string FileGone = "The server can't find this file. Tell the person who runs it.";

    [GeneratedRegex(@":[a-z]+\}")]
    private static partial Regex ParameterType();
}
