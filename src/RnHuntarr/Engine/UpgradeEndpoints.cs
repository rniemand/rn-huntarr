using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Engine;

/// <summary>UPG-01/02, MISS-01/02: the Upgrades and Missing tabs of a Home app card: what each hunt will search, and opting items out.</summary>
public static class UpgradeEndpoints
{
    public static void MapUpgradeEndpoints(this IEndpointRouteBuilder app)
    {
        // shortcut: the whole list in one response, paged and sorted in the browser; move paging here if libraries with
        // tens of thousands of cutoff-unmet items make it slow.
        MapList(app, "upgrades", (s, c, i, now, ct) => s.Upgrades(c, i, now, ct), "upgraded (UPG-02)");
        MapList(app, "missing", (s, c, i, now, ct) => s.Missing(c, i, now, ct), "searched as missing (MISS-02)");
    }

    private static void MapList(IEndpointRouteBuilder app, string list,
        Func<IHuntStrategy, ArrClient, Instance, DateTimeOffset, CancellationToken, Task<List<UpgradeItem>>> read, string noLonger)
    {
        app.MapGet($"/api/instances/{{id:guid}}/{list}", (Guid id, HuntarrDb db, ArrClientFactory arr, IEnumerable<IHuntStrategy> strategies,
                TimeProvider clock, CancellationToken ct) =>
            WithStrategy(id, db, arr, strategies, ct, async (i, client, strategy) =>
                Results.Ok((await read(strategy, client, i, clock.GetUtcNow(), ct))
                    .Select(u => u with { Link = u.Link is null ? null : i.ApiUrl + u.Link })
                    .OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ToList())));

        app.MapPost($"/api/instances/{{id:guid}}/{list}/{{itemId:int}}/ignore", (Guid id, int itemId, HuntarrDb db, ArrClientFactory arr,
                IEnumerable<IHuntStrategy> strategies, ILoggerFactory logs, CancellationToken ct) =>
            WithStrategy(id, db, arr, strategies, ct, async (i, client, strategy) =>
            {
                await strategy.Ignore(client, itemId, ct);
                var log = logs.CreateLogger("RnHuntarr.Upgrades");
                using (log.BeginAppScope(i.App.ToString().ToLowerInvariant(), i.Name))
                    log.LogInformation("Unmonitored item {Id} so it is no longer {NoLonger}", itemId, noLonger);
                return Results.NoContent();
            }));
    }

    private static async Task<IResult> WithStrategy(Guid id, HuntarrDb db, ArrClientFactory arr, IEnumerable<IHuntStrategy> strategies,
        CancellationToken ct, Func<Instance, ArrClient, IHuntStrategy, Task<IResult>> action)
    {
        if (await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id && i.DeletedAt == null, ct) is not { } i
            || strategies.FirstOrDefault(s => s.App == i.App) is not { } strategy)
            return Results.NotFound();
        if (i.ApiUrl.Length == 0 || !i.HasApiKey)
            return Results.Json(new { error = "This instance has no URL or API key set." }, statusCode: StatusCodes.Status409Conflict);
        try
        {
            return await action(i, arr.Create(i, await db.GeneralSettings.SingleAsync(ct)), strategy);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            return Results.Json(new { error = ArrErrors.Describe(e, i.App) }, statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
