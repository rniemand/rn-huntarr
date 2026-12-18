using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using RnHuntarr.Arr;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>LYR-01/03: lyrics from LRCLIB, stored per Lidarr track, edited and deleted.</summary>
public sealed class LyricsTests : IAsyncLifetime
{
    private static readonly object Song = new { title = "Song (Remastered 2011)", artist = "Band", album = "Album", duration = 200 };

    private readonly TestApp _app = new();
    private readonly HttpClient _http;
    private Func<string, HttpResponseMessage> _lrclib = _ => Status(HttpStatusCode.NotFound);

    public LyricsTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(_lrclib(path));
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _app.DisposeAsync();

    private int Calls => _app.Arr.Requests.Count(r => r.Url.StartsWith(LrcLib.Api));

    private async Task<string> Url(string kind = "lidarr")
    {
        using var res = await _http.PostAsync($"/api/apps/{kind}/instances",
            JsonContent.Create(new { api_url = "http://arr:8686", api_key = "0123456789abcdef0123456789abcdef" }));
        return $"/api/instances/{JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]}/lyrics/5";
    }

    private async Task<string> Lookup(string url, object? body = null)
    {
        using var res = await _http.PostAsJsonAsync($"{url}/lookup", body ?? Song);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["text"]!.GetValue<string>();
    }

    [Fact]
    public async Task Lyrics_are_looked_up_once_then_come_from_the_database()
    {
        var url = await Url();
        _lrclib = path => path.StartsWith("/api/get?")
            ? Json("""{"duration": 200, "plainLyrics": "Hello", "syncedLyrics": "[00:01.50] Hello"}""") : Status(HttpStatusCode.NotFound);
        Assert.Equal("[00:01.50] Hello", await Lookup(url));
        Assert.Equal("[00:01.50] Hello", await Lookup(url));
        Assert.Equal(1, Calls);
        Assert.Matches(@"^rn-huntarr/\d+\.\d+\.\d+ \(https://github\.com/rniemand/rn-huntarr\)$", _app.Arr.Requests.Single(r => r.Url.StartsWith(LrcLib.Api)).UserAgent);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsJsonAsync($"{await Url("radarr")}/lookup", Song)).StatusCode);
    }

    [Fact]
    public async Task Synced_lyrics_of_a_recording_of_the_same_length_beat_plain_ones()
    {
        var url = await Url();
        _lrclib = path => path.StartsWith("/api/get?") ? Json("""{"plainLyrics": "Plain", "syncedLyrics": null}""")
            : path.StartsWith("/api/search?track_name=Song&") ? Json("""
                [{"duration": 260, "syncedLyrics": "[00:01.00] Live"}, {"duration": 201.4, "syncedLyrics": "[00:01.00] Studio"}]
                """) : Status(HttpStatusCode.NotFound);
        Assert.Equal("[00:01.00] Studio", await Lookup(url));
    }

    [Fact] // LYR-04
    public async Task Replacing_goes_through_the_other_lyrics_and_keeps_the_only_ones()
    {
        var url = await Url();
        var again = new { title = "Song", artist = "Band", duration = 200, replace = true };
        _lrclib = path => path.StartsWith("/api/get?") ? Json("""{"syncedLyrics": "[00:01.00] A"}""") : Json("""
            [{"duration": 200, "plainLyrics": "C"}, {"duration": 200, "syncedLyrics": "[00:01.00] A", "plainLyrics": "A"},
             {"duration": 201, "syncedLyrics": "[00:01.00] B"}, {"duration": 300, "syncedLyrics": "[00:01.00] Other length"}]
            """);
        Assert.Equal("[00:01.00] A", await Lookup(url));
        Assert.Equal("[00:01.00] B", await Lookup(url, again));
        Assert.Equal("[00:01.00] B", await Lookup(url)); // stored
        Assert.Equal("C", await Lookup(url, again));
        Assert.Equal("[00:01.00] A", await Lookup(url, again));

        _lrclib = path => path.StartsWith("/api/get?") ? Json("""{"syncedLyrics": "[00:01.00] A"}""") : Json("[]");
        Assert.Equal("[00:01.00] A", await Lookup(url, again));
        _lrclib = _ => Status(HttpStatusCode.NotFound);
        Assert.Equal("[00:01.00] A", await Lookup(url, again)); // nothing found doesn't lose what there is
    }

    [Fact]
    public async Task None_found_is_remembered_but_an_error_is_not()
    {
        var url = await Url();
        _lrclib = _ => Status(HttpStatusCode.InternalServerError);
        using (var res = await _http.PostAsJsonAsync($"{url}/lookup", Song))
        {
            Assert.Equal(HttpStatusCode.BadGateway, res.StatusCode);
            Assert.Contains("LRCLIB", await res.Content.ReadAsStringAsync());
        }
        _lrclib = _ => Status(HttpStatusCode.NotFound);
        Assert.Equal("", await Lookup(url));
        var calls = Calls;
        Assert.Equal("", await Lookup(url));
        Assert.Equal(calls, Calls);
    }

    [Fact]
    public async Task A_rate_limit_stops_further_requests()
    {
        var url = await Url();
        _lrclib = _ =>
        {
            var limited = Status(HttpStatusCode.TooManyRequests);
            limited.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(5));
            return limited;
        };
        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.BadGateway, (await _http.PostAsJsonAsync($"{url}/lookup", Song)).StatusCode);
        Assert.Equal(1, Calls);
    }

    [Fact] // LYR-03
    public async Task Edited_lyrics_are_kept_and_deleted_ones_stay_deleted_until_asked_for()
    {
        var url = await Url();
        _lrclib = _ => Json("""{"plainLyrics": "From LRCLIB"}""");
        Assert.Equal(HttpStatusCode.OK, (await _http.PutAsJsonAsync(url, new { text = " Mine\r\nToo " })).StatusCode);
        Assert.Equal("Mine\nToo", await Lookup(url, new { title = "Song", artist = "Band", force = true }));
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PutAsJsonAsync(url, new { text = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PutAsJsonAsync(url, new { text = new string('x', LyricsEndpoints.MaxLength + 1) })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync(url)).StatusCode);
        Assert.Equal("", await Lookup(url));
        Assert.Equal(0, Calls);
        Assert.Equal("From LRCLIB", await Lookup(url, new { title = "Song", artist = "Band", force = true }));
    }

    [Fact]
    public void Lrc_is_parsed_into_lines_in_time_order()
    {
        Assert.Equal([new(1.5, "One"), new(62, "Chorus"), new(70.25, ""), new(130, "Chorus")],
            LyricsEndpoints.Parse("[ar:Band]\n[01:02.00][02:10] Chorus\r\n[00:01.50]One\n[01:10.25]\nno stamp"));
        Assert.Equal([new(null, "One"), new(null, ""), new(null, "[Chorus]")], LyricsEndpoints.Parse("One\n\n[Chorus]"));
        Assert.Empty(LyricsEndpoints.Parse(""));
    }
}
