using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

/// <summary>One entry of an *arr's own log (<c>GET /api/{v}/log</c>).</summary>
public sealed record ArrLogEntry(long Id, DateTimeOffset Time, string? Level, string? Logger, string? Message, string? Exception);

/// <summary>ALOG-01: the newest entries of an instance's own log, for the Home card Logs tab.</summary>
public static class ArrLogEndpoints
{
    public const int PageSize = 100;

    public static void MapArrLogEndpoints(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/instances/{id:guid}/arr-logs", async (Guid id, long? after, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
        {
            if (await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id && i.DeletedAt == null, ct) is not { } i)
                return Results.NotFound();
            if (i.ApiUrl.Length == 0 || !i.HasApiKey)
                return Results.Json(new { error = "This instance has no URL or API key set." }, statusCode: StatusCodes.Status409Conflict);
            try
            {
                var page = await arr.Create(i, await db.GeneralSettings.SingleAsync(ct))
                    .Get<Page<ArrLogEntry>>($"log?page=1&pageSize={PageSize}&sortKey=time&sortDirection=descending", ct);
                // Oldest first, and only what the client hasn't got yet.
                return Results.Ok(page.Records.Where(e => e.Id > (after ?? 0)).OrderBy(e => e.Id).ToList());
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                return Results.Json(new { error = ArrErrors.Describe(e, i.App) }, statusCode: StatusCodes.Status502BadGateway);
            }
        });
}
