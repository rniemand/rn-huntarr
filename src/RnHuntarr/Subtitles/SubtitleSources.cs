using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Subtitles;

/// <summary>What to find a subtitle for. <paramref name="Episode"/>: null for a movie, or for a file with several episodes (<paramref name="ExactOnly"/>).</summary>
/// <param name="Release">What the *arr knows about the release: file name, scene name, group and quality.</param>
public sealed record Wanted(string Language, int TvdbId, int TmdbId, string? ImdbId, int Season, int? Episode, string Release, string? Hash, bool ExactOnly);

/// <summary>How well a subtitle fits the file: timed for this file, for the same release, or only for the same title.</summary>
public enum SubtitleMatch { Title, Release, Exact }

public sealed record Subtitle(string Source, SubtitleMatch Match, bool HearingImpaired, string Text);

/// <summary>SUBS-02: why no source could be asked. <paramref name="stop"/>: the next file would fail the same way.</summary>
public sealed class SubtitleException(string message, bool stop = true) : Exception(message)
{
    public bool Stop => stop;
}

/// <summary>SUBS-02: free subtitle sources: Gestdown (TV, no key) and OpenSubtitles.com (TV and movies, a free account).</summary>
public sealed partial class SubtitleSources(IHttpClientFactory factory, TimeProvider clock)
{
    public const string Gestdown = "https://api.gestdown.info/";
    public const string OpenSubtitles = "https://api.opensubtitles.com/api/v1/";
    private const int MaxBytes = 5_000_000;
    private const int Tries = 3; // how many of the best candidates to download before giving up
    private static readonly string UserAgent = $"RnHuntarr v{SystemEndpoints.Version.Split('+')[0]}"; // OpenSubtitles asks for this form

    private readonly SemaphoreSlim _turn = new(1, 1); // one lookup at a time, to go easy on free services
    private (string Account, DateTimeOffset Until) _quota; // OpenSubtitles' daily downloads are used up until then
    private (string Account, string Token, DateTimeOffset Until) _login;

    private sealed record Candidate(string Id, string Release, bool HearingImpaired, int Downloads, bool Exact = false);

    /// <summary>The best subtitle the sources have, or null.</summary>
    public async Task<Subtitle?> Find(ArrApp app, Wanted w, GeneralSettings general, CancellationToken ct)
    {
        var open = general.OpenSubtitlesApiKey.Length > 0;
        if (app == ArrApp.Radarr && !open)
            throw new SubtitleException("Movie subtitles come from OpenSubtitles.com: add its free API key in Settings → Subtitles.");
        await _turn.WaitAsync(ct);
        try
        {
            SubtitleException? failed = null;
            if (app == ArrApp.Sonarr && !w.ExactOnly && w is { Episode: not null, TvdbId: > 0 })
                try
                {
                    if (await FromGestdown(w, general, ct) is { } found) return found;
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    failed = e as SubtitleException ?? new($"Gestdown: {ArrErrors.Describe(e, "Gestdown")}");
                }
            if (open)
                try
                {
                    if (await FromOpenSubtitles(app, w, general, ct) is { } found) return found;
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    var error = e as SubtitleException ?? new($"OpenSubtitles: {ArrErrors.Describe(e, "OpenSubtitles")}");
                    // Sonarr's next file can still come from Gestdown
                    throw app == ArrApp.Sonarr && failed is null ? new SubtitleException(error.Message, stop: false) : error;
                }
            return failed is null ? null : throw failed;
        }
        finally
        {
            _turn.Release();
        }
    }

    private async Task<Subtitle?> FromGestdown(Wanted w, GeneralSettings general, CancellationToken ct)
    {
        if (await Json($"{Gestdown}shows/external/tvdb/{w.TvdbId}", general, ct) is not { } shows
            || List(shows, "shows").Select(s => Str(s, "id")).FirstOrDefault(i => i.Length > 0) is not { } show) return null;
        if (await Json($"{Gestdown}subtitles/get/{Uri.EscapeDataString(show)}/{w.Season}/{w.Episode}/{w.Language}", general, ct) is not { } answer) return null;
        var found = List(answer, "matchingSubtitles").Where(s => Bool(s, "completed"))
            .Select(s => new Candidate(Str(s, "subtitleId"), $"{Str(s, "version")} {Str(s, "release")}", Bool(s, "hearingImpaired"), Int(s, "downloadCount")));
        return await Best("Gestdown", found, w, async c =>
        {
            using var response = await Send(HttpMethod.Get, $"{Gestdown}subtitles/download/{Uri.EscapeDataString(c.Id)}", general, ct);
            return response.StatusCode == HttpStatusCode.NotFound ? null : await Ok(response, "Gestdown").Content.ReadAsByteArrayAsync(ct);
        });
    }

    private async Task<Subtitle?> FromOpenSubtitles(ArrApp app, Wanted w, GeneralSettings general, CancellationToken ct)
    {
        if (_quota.Account == Account(general) && clock.GetUtcNow() < _quota.Until) throw Quota();
        var parent = app == ArrApp.Sonarr ? "parent_" : "";
        var imdb = (w.ImdbId ?? "").TrimStart('t').TrimStart('0');
        if (w.TmdbId <= 0 && imdb.Length == 0) return null;
        // alphabetical, lower case and without defaults (machine translations are left out already): the API redirects anything else
        var query = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["ai_translated"] = "exclude", ["foreign_parts_only"] = "exclude",
            ["languages"] = w.Language switch { "pt" => "pt-br,pt-pt", "zh" => "zh-cn,zh-tw", _ => w.Language },
            [parent + (w.TmdbId > 0 ? "tmdb_id" : "imdb_id")] = w.TmdbId > 0 ? w.TmdbId.ToString(CultureInfo.InvariantCulture) : imdb,
        };
        if (w.Hash is not null) query["moviehash"] = w.Hash;
        if (app == ArrApp.Sonarr) query["season_number"] = w.Season.ToString(CultureInfo.InvariantCulture);
        if (w.Episode is { } episode) query["episode_number"] = episode.ToString(CultureInfo.InvariantCulture);
        if (await Json($"{OpenSubtitles}subtitles?{string.Join('&', query.Select(q => $"{q.Key}={q.Value}"))}", general, ct) is not { } answer) return null;

        var found = List(answer, "data").Select(d => d.TryGetProperty("attributes", out var a) ? a : default).Where(a => a.ValueKind == JsonValueKind.Object)
            .Select(a => (Attributes: a, Files: List(a, "files").ToList()))
            .Where(s => s.Files.Count == 1 && Int(s.Files[0], "file_id") > 0) // a two-CD rip's subtitles come in parts
            .Select(s => new Candidate(Int(s.Files[0], "file_id").ToString(CultureInfo.InvariantCulture), Str(s.Attributes, "release"),
                Bool(s.Attributes, "hearing_impaired"), Int(s.Attributes, "download_count"), Bool(s.Attributes, "moviehash_match")));
        return await Best("OpenSubtitles", found, w, async c =>
        {
            var link = await DownloadLink(int.Parse(c.Id, CultureInfo.InvariantCulture), general, ct);
            if (!Uri.TryCreate(link, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps) throw new SubtitleException("OpenSubtitles gave no download link.", stop: false);
            using var response = await Send(HttpMethod.Get, link, general, ct);
            return await Ok(response, "OpenSubtitles").Content.ReadAsByteArrayAsync(ct);
        });
    }

    /// <summary>Downloads the best candidates in turn until one is a readable subtitle.</summary>
    private static async Task<Subtitle?> Best(string source, IEnumerable<Candidate> found, Wanted w, Func<Candidate, Task<byte[]?>> download)
    {
        var ranked = found.Where(c => c.Id.Length > 0 && (c.Exact || !w.ExactOnly)).Select(c => (Candidate: c, Score: Score(w.Release, c.Release)))
            .OrderByDescending(c => c.Candidate.Exact).ThenByDescending(c => c.Score).ThenBy(c => c.Candidate.HearingImpaired).ThenByDescending(c => c.Candidate.Downloads);
        foreach (var (c, score) in ranked.Take(Tries))
            if (await download(c) is { } bytes && SubtitleFiles.Text(bytes, w.Language) is { } text)
                return new(source, c.Exact ? SubtitleMatch.Exact : score >= 2 ? SubtitleMatch.Release : SubtitleMatch.Title, c.HearingImpaired, text);
        return null;
    }

    /// <summary>2 for the same release group, 1 for the same kind of source (web, Blu-ray, TV, DVD), which mostly decide the timing.</summary>
    internal static int Score(string file, string subtitle)
    {
        var words = Word().Matches(subtitle).Select(m => m.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var group = Group().Match(file).Groups[1].Value;
        return (group.Length > 1 && words.Contains(group) ? 2 : 0) + (Kind(file) is { } kind && Kind(subtitle) == kind ? 1 : 0);
    }

    private static string? Kind(string release) =>
        Regex.IsMatch(release, @"blu-?ray|b[dr]rip|remux", RegexOptions.IgnoreCase) ? "bluray" : Regex.IsMatch(release, @"\bweb", RegexOptions.IgnoreCase) ? "web"
        : Regex.IsMatch(release, "hdtv|pdtv", RegexOptions.IgnoreCase) ? "tv" : Regex.IsMatch(release, "dvd", RegexOptions.IgnoreCase) ? "dvd" : null;

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();
    // the *arr's release group, which the endpoint puts last: "… -GROUP"
    [GeneratedRegex(@"-([\p{L}\p{N}]+)$")]
    private static partial Regex Group();

    /// <summary>Asks for a file's download link, which counts towards the account's daily downloads.</summary>
    private async Task<string> DownloadLink(int fileId, GeneralSettings general, CancellationToken ct)
    {
        for (var retry = false; ; retry = true)
        {
            var token = await Login(general, ct);
            using var response = await Send(HttpMethod.Post, $"{OpenSubtitles}download", general, ct, new { file_id = fileId, sub_format = "srt" }, token);
            if (response.StatusCode == HttpStatusCode.Unauthorized && token is not null && !retry)
            {
                _login = default; // expired early: sign in again, once
                continue;
            }
            if (response.StatusCode == HttpStatusCode.NotAcceptable)
            {
                var error = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                _quota = (Account(general), DateTimeOffset.TryParse(Str(error, "reset_time_utc"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) && at > clock.GetUtcNow()
                    ? at : clock.GetUtcNow().AddHours(1));
                throw Quota();
            }
            return Str(await Ok(response, "OpenSubtitles").Content.ReadFromJsonAsync<JsonElement>(ct), "link");
        }
    }

    private SubtitleException Quota()
    {
        var left = _quota.Until - clock.GetUtcNow();
        return new($"OpenSubtitles' free downloads for today are used up. Try again in {(left.TotalHours >= 1 ? $"{Math.Ceiling(left.TotalHours)} h" : $"{Math.Max(1, Math.Ceiling(left.TotalMinutes))} min")}.");
    }

    private static string Account(GeneralSettings g) => $"{g.OpenSubtitlesApiKey}\n{g.OpenSubtitlesUsername}\n{g.OpenSubtitlesPassword}";

    /// <summary>The account's token, kept for half a day (it lasts one); null without an account, which allows far fewer downloads.</summary>
    private async Task<string?> Login(GeneralSettings general, CancellationToken ct)
    {
        if (general.OpenSubtitlesUsername.Length == 0 || general.OpenSubtitlesPassword.Length == 0) return null;
        var account = Account(general);
        if (_login.Account == account && clock.GetUtcNow() < _login.Until) return _login.Token;
        using var response = await Send(HttpMethod.Post, $"{OpenSubtitles}login", general, ct, new { username = general.OpenSubtitlesUsername, password = general.OpenSubtitlesPassword });
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest)
            throw new SubtitleException("OpenSubtitles refused the username or password in Settings → Subtitles. Use your username, not your email address.");
        var token = Str(await Ok(response, "OpenSubtitles").Content.ReadFromJsonAsync<JsonElement>(ct), "token");
        _login = (account, token, clock.GetUtcNow().AddHours(12));
        return token;
    }

    private async Task<JsonElement?> Json(string url, GeneralSettings general, CancellationToken ct)
    {
        using var response = await Send(HttpMethod.Get, url, general, ct);
        return response.StatusCode == HttpStatusCode.NotFound ? null : await Ok(response, url.StartsWith(Gestdown, StringComparison.Ordinal) ? "Gestdown" : "OpenSubtitles").Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    private static HttpResponseMessage Ok(HttpResponseMessage response, string source) => response.StatusCode switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden when source == "OpenSubtitles" => throw new SubtitleException("OpenSubtitles refused the API key in Settings → Subtitles."),
        HttpStatusCode.TooManyRequests => throw new SubtitleException($"{source} asks to slow down. Try again in a minute."),
        HttpStatusCode.Locked => throw new SubtitleException("Gestdown is still collecting this show's subtitles. Try again in a few minutes.", stop: false),
        _ => response.IsSuccessStatusCode ? response : throw new HttpRequestException($"{(int)response.StatusCode} {response.ReasonPhrase}", null, response.StatusCode),
    };

    /// <summary>Sends a request, following a GET's redirects (the shared client doesn't, SEC-09) to https addresses only.</summary>
    private async Task<HttpResponseMessage> Send(HttpMethod method, string url, GeneralSettings general, CancellationToken ct, object? body = null, string? token = null)
    {
        for (var hops = 0; ; hops++)
        {
            var response = await SendOnce(method, url, general, ct, body, token);
            if (hops == 3 || method != HttpMethod.Get || (int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) || response.Headers.Location is not { } location
                || new Uri(new Uri(url), location) is not { Scheme: "https" } next) return response;
            response.Dispose();
            url = next.AbsoluteUri;
        }
    }

    /// <summary>The key and token go to OpenSubtitles' API only.</summary>
    private async Task<HttpResponseMessage> SendOnce(HttpMethod method, string url, GeneralSettings general, CancellationToken ct, object? body, string? token)
    {
        var http = factory.CreateClient(general.SslVerify ? ArrClientFactory.Verified : ArrClientFactory.Unverified);
        http.MaxResponseContentBufferSize = MaxBytes;
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(general.ApiTimeout), clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        using var request = new HttpRequestMessage(method, url);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        if (url.StartsWith(OpenSubtitles, StringComparison.Ordinal))
        {
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.Add("Api-Key", general.OpenSubtitlesApiKey);
            if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        if (body is not null) request.Content = JsonContent.Create(body);
        try
        {
            return await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, linked.Token);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"No response within {general.ApiTimeout} s.");
        }
    }

    private static IEnumerable<JsonElement> List(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];
    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;
    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
