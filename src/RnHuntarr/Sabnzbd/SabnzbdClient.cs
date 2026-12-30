using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Sabnzbd;

/// <summary>SABnzbd refused the request: a 401/403, or <c>{"status": false, "error": …}</c> from older versions.</summary>
public sealed class SabnzbdException(string message) : Exception(message);

/// <summary><paramref name="TotalItems"/> is the whole queue; <paramref name="MatchingItems"/> (SAB-21) those the search matched, on all pages (all of them without one).</summary>
public sealed record SabnzbdQueue(
    string Status, bool Paused, double KbPerSec, string SizeLeft, string TimeLeft, int TotalItems, int MatchingItems, string? Version,
    List<SabnzbdItem> Items, double LimitKb = 0); // LimitKb: SAB-26, 0: none

/// <summary>SAB-07: bytes downloaded today, this week, this month and ever (SABnzbd's <c>server_stats</c>); SAB-13: the same per news server.</summary>
public sealed record SabnzbdStats(long Day, long Week, long Month, long Total, List<SabnzbdServerStats>? Servers = null);

/// <summary>SAB-13: one news server's totals and its downloads per day (<paramref name="Daily"/>, oldest first, days with data only).</summary>
public sealed record SabnzbdServerStats(string Name, long Day, long Week, long Month, long Total, List<SabnzbdDay> Daily);

/// <summary><paramref name="Date"/> is SABnzbd's own yyyy-MM-dd; the article counts are null where SABnzbd kept none.</summary>
public sealed record SabnzbdDay(string Date, long Bytes, long? ArticlesTried, long? ArticlesSuccess);

/// <summary><paramref name="Labels"/> (SAB-12): why SABnzbd flagged or paused the job, e.g. ENCRYPTED, DUPLICATE, TOO LARGE.</summary>
public sealed record SabnzbdItem(
    string Id, string Name, string Status, int Percentage, string Size, string SizeLeft, string TimeLeft,
    string? Category, string? Priority, List<string> Labels);

/// <summary>
/// SAB-11: one of SABnzbd's categories as configured. <paramref name="Pp"/>: "" (use the default category's), "0" none,
/// "1" +Repair, "2" +Unpack, "3" +Delete. <paramref name="Priority"/>: -100 (default), -2 paused, -1 low, 0 normal, 1 high, 2 force.
/// "*" is the default category.
/// </summary>
public sealed record SabnzbdCategory(string Name, string Dir, string Pp, int Priority, int Order);

public sealed record SabnzbdCategoryFolder(string Name, string Path);

/// <summary>SAB-08: one page of SABnzbd's history, newest first. <paramref name="CurrentPage"/> is 1-based.</summary>
public sealed record SabnzbdHistoryPage(List<SabnzbdHistoryItem> Entries, int TotalEntries, int TotalPages, int CurrentPage);

/// <summary><paramref name="Completed"/> is null while SABnzbd is still post-processing the download.
/// <paramref name="CanRetry"/> (SAB-23): it failed, and SABnzbd still has what it takes to try it again.</summary>
public sealed record SabnzbdHistoryItem(
    string Id, string Name, string Status, string Size, string? Category, string? FailMessage, DateTime? Completed, string HowLongAgo, bool CanRetry);

/// <summary>
/// Talks to SABnzbd's <c>/api?mode=…&amp;output=json&amp;apikey=…</c> API (SAB-02). TLS verification and redirects
/// come from the same named HttpClients as the *arr clients (DEF-06); <c>api_timeout</c> applies per request.
/// </summary>
public sealed class SabnzbdClient(HttpClient http, string apiUrl, string apiKey, TimeSpan timeout, TimeProvider clock)
{
    public static SabnzbdClient Create(IHttpClientFactory http, SabnzbdInstance instance, GeneralSettings general, TimeProvider clock) =>
        Create(http, instance.ApiUrl, instance.ApiKey, general, clock);

    public static SabnzbdClient Create(IHttpClientFactory http, string apiUrl, string apiKey, GeneralSettings general, TimeProvider clock) =>
        new(http.CreateClient(general.SslVerify ? ArrClientFactory.Verified : ArrClientFactory.Unverified),
            apiUrl, apiKey, TimeSpan.FromSeconds(general.ApiTimeout), clock);

    /// <summary>SAB-16: one page of the queue (<paramref name="page"/> is 1-based); the totals cover the whole queue.
    /// SAB-21: with <paramref name="search"/>, only the jobs whose name has each of its words (dots, dashes and underscores part them too). That reads the whole queue: SABnzbd's own
    /// search takes "the office" literally, so it misses The.Office, and it counts neither the whole queue nor the ETAs right.</summary>
    public async Task<SabnzbdQueue> GetQueue(int page, int pageSize, CancellationToken ct, string? search = null)
    {
        var words = (search ?? "").Split([' ', '\t', '.', '-', '_'], StringSplitOptions.RemoveEmptyEntries);
        var skip = (Math.Max(1, page) - 1L) * pageSize;
        var q = (await Call(words.Length > 0 ? "mode=queue&start=0&limit=0" : $"mode=queue&start={skip}&limit={pageSize}", ct)).GetProperty("queue");
        var items = q.TryGetProperty("slots", out var slots) && slots.ValueKind == JsonValueKind.Array
            ? slots.EnumerateArray().Select(s => new SabnzbdItem(
                Str(s, "nzo_id"), Str(s, "filename"), Str(s, "status"), (int)Math.Round(Num(s, "percentage")),
                Str(s, "size"), Str(s, "sizeleft"), Str(s, "timeleft"), NullIfEmpty(Str(s, "cat")), NullIfEmpty(Str(s, "priority")),
                s.TryGetProperty("labels", out var l) && l.ValueKind == JsonValueKind.Array
                    ? l.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : [])).ToList()
            : [];
        // noofslots_total leaves out paused items (SABnzbd 5.1), so take the largest count we're given.
        var total = (int)Math.Max(items.Count, Math.Max(Num(q, "noofslots"), Num(q, "noofslots_total")));
        var matching = total;
        if (words.Length > 0)
        {
            items = items.Where(i => words.All(w => i.Name.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
            matching = items.Count;
            items = items.Skip((int)Math.Min(skip, int.MaxValue)).Take(pageSize).ToList();
        }
        return new(Str(q, "status"), q.TryGetProperty("paused", out var p) && p.ValueKind == JsonValueKind.True,
            Num(q, "kbpersec"), Str(q, "sizeleft"), Str(q, "timeleft"),
            total, matching, NullIfEmpty(Str(q, "version")), items, Num(q, "speedlimit_abs") / 1024);
    }

    /// <summary>SAB-26: until SABnzbd restarts or its own schedule changes it. 0: as fast as SABnzbd is set up for.</summary>
    public async Task SetSpeedLimit(int kb, CancellationToken ct)
    {
        var value = $"{kb}K"; // with a unit: SABnzbd takes a bare 1 to 100 as a percentage
        if (kb == 0) // 0 would also lift the line speed set in SABnzbd, and 100% is refused without one
            value = (await Call("mode=get_config&section=misc&keyword=bandwidth_max", ct)).TryGetProperty("config", out var config) && config.TryGetProperty("misc", out var misc)
                && Str(misc, "bandwidth_max").Trim() is not ("" or "0") ? "100%" : "0";
        var result = await Call($"mode=config&name=speedlimit&value={Uri.EscapeDataString(value)}", ct);
        if (!(result.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.True)) throw new SabnzbdException("SABnzbd did not change the speed limit.");
    }

    /// <summary>SAB-22: the bytes left to download in the whole queue. Added up here, as SABnzbd's own total leaves out paused jobs.</summary>
    public async Task<long> GetRemaining(CancellationToken ct)
    {
        var q = (await Call("mode=queue&start=0&limit=0", ct)).GetProperty("queue"); // limit 0: all of it
        return q.TryGetProperty("slots", out var slots) && slots.ValueKind == JsonValueKind.Array
            ? (long)(slots.EnumerateArray().Sum(s => Num(s, "mbleft")) * 1024 * 1024) : 0;
    }

    public async Task<SabnzbdStats> GetStats(CancellationToken ct)
    {
        var s = await Call("mode=server_stats", ct);
        var servers = s.TryGetProperty("servers", out var all) && all.ValueKind == JsonValueKind.Object
            ? all.EnumerateObject().Select(Server).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList() : [];
        return new((long)Num(s, "day"), (long)Num(s, "week"), (long)Num(s, "month"), (long)Num(s, "total"), servers);
    }

    private static SabnzbdServerStats Server(JsonProperty p)
    {
        var v = p.Value;
        Dictionary<string, long> Per(string name) => v.TryGetProperty(name, out var d) && d.ValueKind == JsonValueKind.Object
            ? d.EnumerateObject().ToDictionary(e => e.Name, e => (long)Num(v.GetProperty(name), e.Name)) : [];
        var (bytes, tried, success) = (Per("daily"), Per("articles_tried"), Per("articles_success"));
        var daily = bytes.Keys.Union(tried.Keys).Order(StringComparer.Ordinal)
            .Select(d => new SabnzbdDay(d, bytes.GetValueOrDefault(d), tried.TryGetValue(d, out var t) ? t : null, success.TryGetValue(d, out var ok) ? ok : null))
            .ToList();
        return new(p.Name, (long)Num(v, "day"), (long)Num(v, "week"), (long)Num(v, "month"), (long)Num(v, "total"), daily);
    }

    /// <summary><paramref name="search"/> matches names (SABnzbd's own search); <paramref name="category"/> is one category; <paramref name="failedOnly"/> hides the rest.</summary>
    public async Task<SabnzbdHistoryPage> GetHistory(int page, int pageSize, CancellationToken ct, string? search = null, string? category = null, bool failedOnly = false)
    {
        page = Math.Max(1, page);
        var filters = (search is { Length: > 0 } ? $"&search={Uri.EscapeDataString(search)}" : "")
            + (category is { Length: > 0 } ? $"&category={Uri.EscapeDataString(category)}" : "")
            + (failedOnly ? "&failed_only=1" : "");
        var h = (await Call($"mode=history&start={(page - 1) * pageSize}&limit={pageSize}{filters}", ct)).GetProperty("history");
        var now = clock.GetUtcNow();
        var items = h.TryGetProperty("slots", out var slots) && slots.ValueKind == JsonValueKind.Array
            ? slots.EnumerateArray().Select(s =>
            {
                // "completed" is a Unix time in seconds; 0 while post-processing.
                var completed = Num(s, "completed") is > 0 and var secs ? DateTimeOffset.FromUnixTimeSeconds((long)secs) : (DateTimeOffset?)null;
                return new SabnzbdHistoryItem(Str(s, "nzo_id"), Str(s, "name"), Str(s, "status"), Str(s, "size"),
                    NullIfEmpty(Str(s, "category")), NullIfEmpty(Str(s, "fail_message")), completed?.UtcDateTime,
                    completed is { } c ? HistoryEndpoints.HowLongAgo(now - c) : "",
                    Str(s, "status") == "Failed" && (!s.TryGetProperty("retry", out var r) || r.ValueKind == JsonValueKind.True || Num(s, "retry") > 0));
            }).ToList()
            : [];
        var total = (int)Math.Max(Num(h, "noofslots"), (page - 1) * pageSize + items.Count);
        return new(items, total, Math.Max(1, (total + pageSize - 1) / pageSize), page);
    }

    /// <summary>Pauses or resumes the whole queue, or one item when <paramref name="itemId"/> is given (SAB-04).</summary>
    public async Task SetPaused(bool paused, string? itemId, CancellationToken ct)
    {
        var verb = paused ? "pause" : "resume";
        var query = itemId is null ? $"mode={verb}" : $"mode=queue&name={verb}&value={Uri.EscapeDataString(itemId)}";
        var result = await Call(query, ct);
        if (!(result.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.True))
            throw new SabnzbdException($"SABnzbd did not {verb} {(itemId is null ? "the queue" : "the item")}.");
    }

    /// <summary>SAB-20: pauses or resumes every download by itself (the queue's own pause is left alone), so some can then be
    /// resumed while the rest wait. SAB-18: with <paramref name="only"/>, just those.</summary>
    public Task SetEachPaused(bool paused, IReadOnlyCollection<string>? only, CancellationToken ct) =>
        Each(paused ? "pause" : "resume", "", i => (i.Status == "Paused") != paused && only?.Contains(i.Id) != false, ct);

    /// <summary>SAB-18: removes these jobs from the queue and deletes what they downloaded so far.</summary>
    public Task DeleteQueueItems(IReadOnlyCollection<string> ids, CancellationToken ct) => Each("delete", "&del_files=1", i => ids.Contains(i.Id), ct);

    /// <summary>Asked of the jobs in the queue now, so one that has finished meanwhile is no error. In batches, to keep the URLs short.</summary>
    private async Task Each(string verb, string options, Func<SabnzbdItem, bool> which, CancellationToken ct)
    {
        foreach (var batch in (await GetQueue(1, 0, ct)).Items.Where(which).Select(i => i.Id).Chunk(50)) // limit 0: all of it
        {
            var result = await Call($"mode=queue&name={verb}&value={string.Join(',', batch.Select(Uri.EscapeDataString))}{options}", ct);
            if (!(result.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.True))
                throw new SabnzbdException($"SABnzbd did not {verb} all the downloads.");
        }
    }

    /// <summary>IMPORT-04: each category with the folder its finished downloads land in, as SABnzbd sees it
    /// (a relative category folder sits under the completed-download folder; an empty one is that folder).</summary>
    public async Task<List<SabnzbdCategoryFolder>> GetCategoryFolders(CancellationToken ct)
    {
        var config = (await Call("mode=get_config&section=misc", ct)).GetProperty("config");
        if (config.TryGetProperty("misc", out var misc)) config = misc; // {"config": {"misc": {...}}}
        var complete = Str(config, "complete_dir").TrimEnd('/', '\\');
        var sep = complete.Contains('\\') && !complete.Contains('/') ? '\\' : '/';
        return (await GetCategoryConfig(ct)).Select(c => new SabnzbdCategoryFolder(c.Name,
            c.Dir.Length == 0 ? complete
            : c.Dir.StartsWith('/') || c.Dir.StartsWith('\\') || (c.Dir.Length > 1 && c.Dir[1] == ':') ? c.Dir
            : $"{complete}{sep}{c.Dir.TrimStart('/', '\\')}")).ToList();
    }

    /// <summary>HEALTH-02: SABnzbd's warnings: <c>{warnings: [{text, type, time}]}</c>, or a list of strings from older versions.</summary>
    public async Task<List<(string Text, string? Type)>> GetWarnings(CancellationToken ct)
    {
        var json = await Call("mode=warnings", ct);
        if (!json.TryGetProperty("warnings", out var list) || list.ValueKind != JsonValueKind.Array) return [];
        return [.. list.EnumerateArray().Select(w => w.ValueKind switch
            {
                JsonValueKind.String => (w.GetString() ?? "", (string?)null),
                JsonValueKind.Object => (Str(w, "text"), w.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null),
                _ => ("", null),
            })];
    }

    /// <summary>PSRCH-03: SABnzbd's categories; "*" is its default category.</summary>
    public async Task<List<string>> GetCategories(CancellationToken ct)
    {
        var json = await Call("mode=get_cats", ct);
        return json.TryGetProperty("categories", out var cats) && cats.ValueKind == JsonValueKind.Array
            ? cats.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.String).Select(c => c.GetString()!).ToList()
            : [];
    }

    /// <summary>SAB-11: SABnzbd's categories with their settings, in SABnzbd's order ("*" first).</summary>
    public async Task<List<SabnzbdCategory>> GetCategoryConfig(CancellationToken ct)
    {
        var config = (await Call("mode=get_config&section=categories", ct)).GetProperty("config");
        // SABnzbd 4+ answers {"config": [...]}; older versions {"config": {"categories": [...]}}.
        if (config.ValueKind == JsonValueKind.Object && config.TryGetProperty("categories", out var nested)) config = nested;
        if (config.ValueKind != JsonValueKind.Array) throw new JsonException("No categories in SABnzbd's answer.");
        return config.EnumerateArray().Select(c => new SabnzbdCategory(Str(c, "name"), Str(c, "dir"), Str(c, "pp"),
            int.TryParse(Str(c, "priority"), out var p) ? p : -100, int.TryParse(Str(c, "order"), out var o) ? o : 0)).ToList();
    }

    /// <summary>SAB-11: creates the category, or updates it when it exists (SABnzbd lowercases the name).</summary>
    public async Task SaveCategory(string name, string dir, string pp, int priority, CancellationToken ct)
    {
        var result = await Call($"mode=set_config&section=categories&keyword={Uri.EscapeDataString(name)}&dir={Uri.EscapeDataString(dir)}" +
            $"&pp={Uri.EscapeDataString(pp)}&priority={priority}", ct);
        if (!result.TryGetProperty("config", out _)) throw new SabnzbdException("SABnzbd did not save the category.");
    }

    /// <summary>SAB-11: removes a category; jobs already in it keep their settings.</summary>
    public async Task DeleteCategory(string name, CancellationToken ct)
    {
        var result = await Call($"mode=del_config&section=categories&keyword={Uri.EscapeDataString(name)}", ct);
        if (!(result.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.True))
            throw new SabnzbdException("SABnzbd did not remove the category.");
    }

    /// <summary>PSRCH-04: SABnzbd fetches the NZB at <paramref name="url"/> itself and queues it in <paramref name="category"/>.</summary>
    public async Task AddUrl(string url, string name, string category, CancellationToken ct)
    {
        var result = await Call($"mode=addurl&name={Uri.EscapeDataString(url)}&nzbname={Uri.EscapeDataString(name)}&cat={Uri.EscapeDataString(category)}", ct);
        if (!(result.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.True))
            throw new SabnzbdException("SABnzbd did not accept the download.");
    }

    /// <summary>SAB-14: moves a job to <paramref name="position"/> (0 is the top) in the queue.</summary>
    public async Task MoveQueueItem(string itemId, int position, CancellationToken ct)
    {
        var result = await Call($"mode=switch&value={Uri.EscapeDataString(itemId)}&value2={position}", ct);
        if (!result.TryGetProperty("result", out var r) || r.ValueKind != JsonValueKind.Object || Num(r, "position") < 0)
            throw new SabnzbdException("SABnzbd did not move the download.");
    }

    /// <summary>SAB-14: SABnzbd sorts its whole queue by <paramref name="by"/> (avg_age, name, size or remaining).</summary>
    public async Task SortQueue(string by, bool descending, CancellationToken ct)
    {
        var result = await Call($"mode=queue&name=sort&sort={by}&dir={(descending ? "desc" : "asc")}", ct);
        if (!(result.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.True))
            throw new SabnzbdException("SABnzbd did not sort the queue.");
    }

    /// <summary>SAB-09: removes one entry from SABnzbd's history (its files are left alone).</summary>
    /// <summary>SAB-12: removes a job from the queue and deletes what it downloaded so far.</summary>
    public async Task DeleteQueueItem(string itemId, CancellationToken ct)
    {
        var result = await Call($"mode=queue&name=delete&value={Uri.EscapeDataString(itemId)}&del_files=1", ct);
        if (!(result.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.True))
            throw new SabnzbdException("SABnzbd did not delete the download.");
    }

    public async Task DeleteHistory(string itemId, CancellationToken ct)
    {
        var result = await Call($"mode=history&name=delete&value={Uri.EscapeDataString(itemId)}", ct);
        if (!(result.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.True))
            throw new SabnzbdException("SABnzbd did not delete the history entry.");
    }

    /// <summary>SAB-23: puts a failed download back in the queue; SABnzbd takes it out of its history.</summary>
    public async Task RetryHistory(string itemId, CancellationToken ct)
    {
        var result = await Call($"mode=retry&value={Uri.EscapeDataString(itemId)}", ct);
        if (!(result.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.True))
            throw new SabnzbdException("SABnzbd did not retry the download.");
    }

    private async Task<JsonElement> Call(string query, CancellationToken ct)
    {
        using var timeoutCts = new CancellationTokenSource(timeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        var url = $"{apiUrl.TrimEnd('/')}/api?{query}&output=json&apikey={Uri.EscapeDataString(apiKey)}";
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, linked.Token);
            // SABnzbd 5 answers a wrong or missing key with a plain-text 403 ("API Key Incorrect").
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                throw new SabnzbdException("The API key is wrong (SABnzbd refused it).");
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"{(int)response.StatusCode} {response.ReasonPhrase}", null, response.StatusCode);
            var json = await response.Content.ReadFromJsonAsync<JsonElement>(linked.Token);
            if (json.ValueKind != JsonValueKind.Object) throw new JsonException("Not a JSON object.");
            // A wrong key is a 200 with {"status": false, "error": "API Key Incorrect"}.
            if (json.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
                throw new SabnzbdException($"SABnzbd: {error.GetString()}");
            return json;
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"No response within {timeout.TotalSeconds:0} s.");
        }
    }

    /// <summary>A friendly, key-free message for the UI (SEC-09).</summary>
    public static string Describe(Exception e) => e is SabnzbdException ? e.Message : ArrErrors.Describe(e, "SABnzbd");

    // SABnzbd sends most numbers as strings ("45", "1234.5").
    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => v.GetRawText(),
            _ => "",
        } : "";

    private static double Num(JsonElement e, string name) =>
        double.TryParse(Str(e, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;

    private static string? NullIfEmpty(string s) => s.Length == 0 || s == "*" ? null : s;
}
