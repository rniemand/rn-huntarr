using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr;

/// <summary>UPD-01: whether Docker Hub has a newer RnHuntarr than this one. Asked when an admin's page wants to know, at most once a day.</summary>
public sealed class NewVersion(IHttpClientFactory factory, TimeProvider clock, ILogger<NewVersion> log)
{
    public const string Api = "https://hub.docker.com/v2/repositories/niemandr/rn-huntarr/tags?page_size=25"; // the last pushed first

    private readonly SemaphoreSlim _turn = new(1, 1);
    private DateTimeOffset _askAgain;
    private Version? _latest;

    public async Task<IResult> Get(HuntarrDb db, CancellationToken ct) =>
        Results.Ok(new { Version = (await db.GeneralSettings.AsNoTracking().SingleAsync(ct)).CheckForUpdates ? await Newer(ct) : null });

    private async Task<string?> Newer(CancellationToken ct)
    {
        await _turn.WaitAsync(ct);
        try
        {
            if (clock.GetUtcNow() >= _askAgain)
            {
                try
                {
                    _latest = await Latest(ct);
                    _askAgain = clock.GetUtcNow().AddDays(1);
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    _askAgain = clock.GetUtcNow().AddHours(1);
                    log.LogDebug("Couldn't check for a new version: {Reason}", ArrErrors.Describe(e, "Docker Hub"));
                }
            }
        }
        finally { _turn.Release(); }
        return Version.TryParse(SystemEndpoints.Version.Split('+')[0], out var mine) && _latest > mine ? _latest.ToString() : null;
    }

    private async Task<Version?> Latest(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromSeconds(10));
        using var request = new HttpRequestMessage(HttpMethod.Get, Api);
        request.Headers.UserAgent.ParseAdd(LrcLib.UserAgent);
        using var response = await factory.CreateClient(ArrClientFactory.Verified).SendAsync(request, linked.Token);
        response.EnsureSuccessStatusCode();
        var tags = await response.Content.ReadFromJsonAsync<JsonElement>(linked.Token);
        return tags.GetProperty("results").EnumerateArray()
            .Select(t => Version.TryParse(t.GetProperty("name").GetString(), out var v) ? v : null).Max(); // not "latest"
    }
}
