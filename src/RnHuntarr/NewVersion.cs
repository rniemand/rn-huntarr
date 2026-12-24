using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr;

/// <summary>UPD-01: whether Docker Hub has a newer RnHuntarr than this one. Asked when an admin's page wants to know, at most once a day.</summary>
public sealed partial class NewVersion(IHttpClientFactory factory, TimeProvider clock, ILogger<NewVersion> log)
{
    public const string Api = "https://hub.docker.com/v2/repositories/niemandr/rn-huntarr/tags?page_size=25"; // the last pushed first

    /// <summary>UPD-02: the project's commits, the newest first. Each release is one called "v0.2.293", after those with what is in it.</summary>
    public const string Commits = "https://api.github.com/repos/rniemand/rn-huntarr/commits?per_page=100";

    private readonly SemaphoreSlim _turn = new(1, 1);
    private DateTimeOffset _askAgain;
    private Version? _latest;
    private List<string> _changes = [];

    public async Task<IResult> Get(HuntarrDb db, CancellationToken ct) =>
        Results.Ok((await db.GeneralSettings.AsNoTracking().SingleAsync(ct)).CheckForUpdates && await Newer(ct) is { } newer
            ? new { Version = (string?)newer, Changes = _changes } : new { Version = (string?)null, Changes = new List<string>() });

    private async Task<string?> Newer(CancellationToken ct)
    {
        _ = Version.TryParse(SystemEndpoints.Version.Split('+')[0], out var mine);
        await _turn.WaitAsync(ct);
        try
        {
            if (clock.GetUtcNow() >= _askAgain)
            {
                try
                {
                    _latest = await Latest(ct);
                    _askAgain = clock.GetUtcNow().AddDays(1);
                    _changes = [];
                    if (_latest is not null && mine is not null && _latest > mine)
                        try { _changes = Changes(await Read(Commits, ct), mine, _latest); }
                        catch (Exception e) when (!ct.IsCancellationRequested) { log.LogDebug("Couldn't read what is new in {Version}: {Reason}", _latest, ArrErrors.Describe(e, "GitHub")); } // the version alone will do
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    _askAgain = clock.GetUtcNow().AddHours(1);
                    log.LogDebug("Couldn't check for a new version: {Reason}", ArrErrors.Describe(e, "Docker Hub"));
                }
            }
        }
        finally { _turn.Release(); }
        return mine is not null && _latest > mine ? _latest.ToString() : null;
    }

    private async Task<Version?> Latest(CancellationToken ct) => (await Read(Api, ct)).GetProperty("results").EnumerateArray()
        .Select(t => Version.TryParse(t.GetProperty("name").GetString(), out var v) ? v : null).Max(); // not "latest"

    /// <summary>UPD-02: what the commits after <paramref name="mine"/> up to <paramref name="latest"/> say they do; empty when that version isn't among them.</summary>
    public static List<string> Changes(JsonElement commits, Version mine, Version latest)
    {
        var (changes, inside) = (new List<string>(), false);
        foreach (var commit in commits.EnumerateArray())
        {
            var subject = commit.GetProperty("commit").GetProperty("message").GetString()!.Split('\n')[0].Trim();
            if (subject.StartsWith('v') && Version.TryParse(subject[1..], out var release))
            {
                if (release <= mine) break;
                inside |= release <= latest;
            }
            else if (inside && !subject.StartsWith("Merge ", StringComparison.Ordinal)) changes.AddRange(Ids().Replace(subject, "").Split("; ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        }
        return [.. changes.Select(c => char.ToUpperInvariant(c[0]) + c[1..]).Take(50)];
    }

    /// <summary>" (UPD-01, WATCH-43)" at the end.</summary>
    [GeneratedRegex(@"\s*\([A-Z]+-\d[^()]*\)$")]
    private static partial Regex Ids();

    private async Task<JsonElement> Read(string url, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromSeconds(10));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(LrcLib.UserAgent);
        using var response = await factory.CreateClient(ArrClientFactory.Verified).SendAsync(request, linked.Token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(linked.Token);
    }
}
