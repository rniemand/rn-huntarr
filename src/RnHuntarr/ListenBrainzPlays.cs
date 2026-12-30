using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr;

/// <summary>PLAY-54: sends the songs an account plays to its ListenBrainz, for who gave a token. One at a time, tried again while ListenBrainz or the database is away. What waits is in the database, so a restart loses nothing.</summary>
public sealed class ListenBrainzPlays(IServiceScopeFactory scopes, IHttpClientFactory http, TimeProvider clock, ILogger<ListenBrainzPlays> log) : BackgroundService
{
    public const string Api = "https://api.listenbrainz.org/1/";
    /// <summary>Told that something waits; one word is enough for any number of songs.</summary>
    private readonly Channel<bool> _more = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly ConcurrentDictionary<int, string> _problems = new();

    /// <summary>Why this account's last song wasn't taken; null: it was.</summary>
    public string? Problem(int user) => _problems.GetValueOrDefault(user);
    public void Forget(int user) => _problems.TryRemove(user, out _);

    /// <param name="counted">When the play counted (PLAY-29), which is 30 seconds in, or halfway a short song; ListenBrainz wants its start.</param>
    public void Add(HuntarrDb db, int user, Guid instance, int trackId, DateTime counted)
    {
        if (!db.Users.Any(u => u.Id == user && u.ListenBrainzToken != "")) return;
        if (db.Songs.AsNoTracking().FirstOrDefault(s => s.InstanceId == instance && s.TrackId == trackId) is not { Title.Length: > 0, Artist.Length: > 0 } song) return; // not read yet (SONG-02)
        var heard = song.DurationMs > 0 ? Math.Min(30_000, song.DurationMs / 2) : 30_000;
        db.WaitingListens.Add(new() { UserId = user, Title = song.Title, Artist = song.Artist, Album = song.Album, DurationMs = song.DurationMs, At = counted.AddMilliseconds(-heard) });
        db.SaveChanges();
        _more.Writer.TryWrite(true);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        do // first what the last run left
            for (var minutes = 1; ; minutes = Math.Min(minutes * 2, 15))
            {
                try
                {
                    if (await SendAll(() => minutes = 1, ct)) break;
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    log.LogWarning("Couldn't send a song to ListenBrainz; trying again in {Minutes} min: {Reason}", minutes, ListenBrainz.Describe(e));
                }
                await Task.Delay(TimeSpan.FromMinutes(minutes), clock, ct);
            }
        while (await _more.Reader.ReadAsync(ct));
    }

    /// <summary>Everything that waits, the oldest first. False: try again later.</summary>
    private async Task<bool> SendAll(Action sent, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        while (await db.WaitingListens.AsNoTracking().OrderBy(l => l.Id).FirstOrDefaultAsync(ct) is { } next)
        {
            if (!await Send(db, next, ct)) return false;
            await db.WaitingListens.Where(l => l.Id == next.Id).ExecuteDeleteAsync(ct); // sent twice, ListenBrainz keeps one: the same song at the same time
            sent();
        }
        return true;
    }

    /// <summary>False: try again later.</summary>
    private async Task<bool> Send(HuntarrDb db, WaitingListen l, CancellationToken ct)
    {
        var token = await db.Users.Where(u => u.Id == l.UserId).Select(u => u.ListenBrainzToken).SingleOrDefaultAsync(ct);
        if (string.IsNullOrEmpty(token)) return true; // disconnected meanwhile
        var info = new Dictionary<string, object> { ["media_player"] = "RnHuntarr", ["submission_client"] = "RnHuntarr" };
        if (l.DurationMs > 0) info["duration_ms"] = l.DurationMs;
        var track = new Dictionary<string, object> { ["artist_name"] = l.Artist, ["track_name"] = l.Title, ["additional_info"] = info };
        if (l.Album.Length > 0) track["release_name"] = l.Album;
        var body = new { listen_type = "single", payload = new[] { new { listened_at = new DateTimeOffset(DateTime.SpecifyKind(l.At, DateTimeKind.Utc)).ToUnixTimeSeconds(), track_metadata = track } } };
        var status = await Ask(http, await db.GeneralSettings.AsNoTracking().SingleAsync(ct), token, HttpMethod.Post, "submit-listens", JsonContent.Create(body), r => Task.FromResult(r.StatusCode), clock, ct);
        if ((int)status is >= 200 and < 300) { Forget(l.UserId); return true; }
        if (status is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout || (int)status >= 500) return false;
        _problems[l.UserId] = status == HttpStatusCode.Unauthorized ? "ListenBrainz doesn't take the token any more. Connect again with a new one." : $"ListenBrainz refused the last song ({(int)status}).";
        log.LogWarning("ListenBrainz refused a song: {Status}", (int)status);
        return true;
    }

    /// <summary>The name of the token's account there; null: the token isn't one.</summary>
    public static Task<string?> NameOf(IHttpClientFactory http, GeneralSettings general, string token, TimeProvider clock, CancellationToken ct) =>
        Ask(http, general, token, HttpMethod.Get, "validate-token", null, async r =>
        {
            r.EnsureSuccessStatusCode();
            var answer = await r.Content.ReadFromJsonAsync<JsonElement>(ct);
            return answer.TryGetProperty("valid", out var ok) && ok.ValueKind == JsonValueKind.True && answer.TryGetProperty("user_name", out var name) ? name.GetString() : null;
        }, clock, ct);

    private static async Task<T> Ask<T>(IHttpClientFactory factory, GeneralSettings general, string token, HttpMethod method, string path, HttpContent? content, Func<HttpResponseMessage, Task<T>> read, TimeProvider clock, CancellationToken ct)
    {
        using var over = new CancellationTokenSource(TimeSpan.FromSeconds(general.ApiTimeout), clock);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, over.Token);
        using var request = new HttpRequestMessage(method, Api + path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Token", token);
        try
        {
            using var response = await factory.CreateClient(general.SslVerify ? ArrClientFactory.Verified : ArrClientFactory.Unverified).SendAsync(request, either.Token);
            return await read(response);
        }
        catch (OperationCanceledException) when (over.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"No response within {general.ApiTimeout} s.");
        }
    }
}
