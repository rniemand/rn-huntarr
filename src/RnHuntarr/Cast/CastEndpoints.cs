using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Cast;

/// <summary>CAST-01..07: Chromecasts. Everyone sees and controls what they started themselves.</summary>
public static class CastEndpoints
{
    public sealed record DeviceOut(string Id, string Name, string? Model);
    /// <param name="Over">Though it plays something else.</param>
    /// <param name="After">The video that ended, when this is the next one: only the first page that says so starts it.</param>
    public sealed record StartBody(string Device, CastVideo? Video = null, List<CastSong>? Songs = null, string Repeat = "off", double Position = 0, bool Over = false, Guid? After = null);
    public sealed record QueueBody(List<CastSong> Songs, string Repeat = "off");
    public sealed record ControlBody(double Value = 0);

    public static void MapCastEndpoints(this IEndpointRouteBuilder app)
    {
        var cast = app.MapGroup("/api/cast");
        cast.MapGet("", (HttpContext ctx, Caster caster) => caster.Of(LikeEndpoints.UserId(ctx)));

        cast.MapGet("/devices", async ([FromQuery] bool? again, HuntarrDb db, CastDevices devices, CancellationToken ct) =>
            (await devices.All(await Addresses(db, ct), again == true, ct)).Select(d => new DeviceOut(d.Id, d.Name, d.Model)));

        cast.MapPost("", async (StartBody body, HttpContext ctx, HuntarrDb db, CastDevices devices, Caster caster, CancellationToken ct) =>
        {
            if (body.Video is null == body.Songs is null || body.Songs is { } s && !Fine(s) || !double.IsFinite(body.Position)) return Error(400, "Either a video or songs.");
            // only one that was found: the address of something else is never the request's to give
            if ((await devices.All(await Addresses(db, ct), false, ct)).Find(d => d.Id == body.Device) is not { } device) return Error(404, "That TV or speaker isn't there any more. Look again.");
            var user = LikeEndpoints.UserId(ctx);
            if (body.After is { } after && !caster.GoesOn(user, after)) return Error(409, "Another page went on already.");
            var url = await db.GeneralSettings.Select(g => g.CastUrl).SingleAsync(ct);
            var started = await caster.Start(user, device, body.Video, body.Songs ?? [], body.Repeat, Math.Max(0, body.Position), body.Over, here => Reach(url, ctx, here), ct);
            return started.Busy is { } busy ? Results.Json(new { error = $"{device.Name} plays something already: {busy}.", busy }, statusCode: StatusCodes.Status409Conflict)
                : started.Error is { } error ? Error(502, error) : Results.Ok(started.Cast);
        });

        cast.MapPut("/{id:guid}", async (Guid id, QueueBody body, HttpContext ctx, Caster caster) =>
            !Fine(body.Songs) ? Error(400, "No songs.") : await caster.Queue(LikeEndpoints.UserId(ctx), id, body.Songs, body.Repeat) is { } now ? Results.Ok(now) : Gone());

        cast.MapPost("/{id:guid}/{what}", async (Guid id, string what, ControlBody body, HttpContext ctx, Caster caster) =>
            what is not ("play" or "pause" or "stop" or "seek" or "volume" or "mute") || !double.IsFinite(body.Value) ? Results.NotFound()
                : await caster.Control(LikeEndpoints.UserId(ctx), id, what, body.Value) is { } now ? Results.Ok(now) : Gone());
    }

    private static bool Fine(List<CastSong> songs) => songs.Count is > 0 and <= Caster.MostSongs && !songs.Contains(null!);
    private static Task<string> Addresses(HuntarrDb db, CancellationToken ct) => db.GeneralSettings.Select(g => g.CastDevices).SingleAsync(ct);
    private static IResult Error(int status, string error) => Results.Json(new { error }, statusCode: status);
    private static IResult Gone() => Error(404, "That isn't playing any more.");

    /// <summary>CAST-05: the address a TV gets. It knows no "localhost", and none of the names only this network's computers know, so those become an address.</summary>
    private static async Task<(string? Url, string? Error)> Reach(string setting, HttpContext ctx, IPAddress here)
    {
        if (setting.Length > 0) return (setting, null);
        // the browser's own word for it, also behind a proxy; a page can't set it
        if (!Uri.TryCreate(ctx.Request.Headers.Origin, UriKind.Absolute, out var open) || open.Scheme is not ("http" or "https"))
            open = new($"{ctx.Request.Scheme}://{ctx.Request.Host}");
        if (open.Scheme == "https" && !open.IsLoopback) return (open.GetLeftPart(UriPartial.Authority), null); // the name is what its certificate is for
        var address = IPAddress.TryParse(open.Host.Trim('[', ']'), out var ip) ? ip : await Resolve(open.IdnHost);
        if (open.IsLoopback || address is not null && IPAddress.IsLoopback(address))
        {
            if (Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true")
                return (null, $"A TV can't reach RnHuntarr at “{open.Host}”. Open it by its address on your network, or enter that under Settings, “Address for TVs”.");
            return ($"http://{here}:{ctx.Connection.LocalPort}", null);
        }
        return ($"http://{(address is null ? open.Host : address.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{address}]" : address)}:{open.Port}", null);
    }

    private static async Task<IPAddress?> Resolve(string host)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            return (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, limit.Token)).FirstOrDefault();
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException) { return null; } // the TV may know it
    }
}
