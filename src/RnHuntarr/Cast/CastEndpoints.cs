using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Cast;

/// <summary>CAST-01..09: Chromecasts. Everyone sees and controls what they started themselves.</summary>
public static class CastEndpoints
{
    public sealed record DeviceOut(string Id, string Name, string? Model);
    /// <param name="Silent">Saved addresses where nothing answers; for admins.</param>
    public sealed record DevicesOut(IEnumerable<DeviceOut> Devices, List<string> Silent);
    /// <param name="Near">An address on the network to look in; null: those RnHuntarr knows.</param>
    public sealed record FindBody(string? Near = null);
    public sealed record FoundOut(string Id, string Name, string? Model, string Address, bool Saved);
    /// <param name="Networks">Where it looked: "192.168.0.1 – 192.168.1.254".</param>
    public sealed record FindOut(List<string> Networks, IEnumerable<FoundOut> Devices);
    public sealed record KeptDevice(string Address, string Id);
    public sealed record KeepBody(List<KeptDevice> Add, List<string> Remove);
    /// <param name="Over">Though it plays something else.</param>
    /// <param name="After">The video that ended, when this is the next one: only the first page that says so starts it.</param>
    public sealed record StartBody(string Device, CastVideo? Video = null, List<CastSong>? Songs = null, string Repeat = "off", double Position = 0, bool Over = false, Guid? After = null);
    public sealed record QueueBody(List<CastSong> Songs, string Repeat = "off");
    public sealed record ControlBody(double Value = 0);

    public static void MapCastEndpoints(this IEndpointRouteBuilder app)
    {
        var cast = app.MapGroup("/api/cast");
        cast.MapGet("", (HttpContext ctx, Caster caster) => caster.Of(LikeEndpoints.UserId(ctx)));

        cast.MapGet("/devices", async ([FromQuery] bool? again, HttpContext ctx, HuntarrDb db, CastDevices devices, CancellationToken ct) =>
        {
            var there = await Look(db, devices, again == true, ct);
            return new DevicesOut(there.Devices.Select(d => new DeviceOut(d.Id, d.Name, d.Model)), Auth.IsAdmin(ctx) ? there.Silent : []);
        });

        // CAST-08; admins only, as they aren't in UserAccess
        cast.MapPost("/find", async (FindBody body, HttpContext ctx, HuntarrDb db, CastDevices devices, CancellationToken ct) =>
        {
            IPAddress? near = null;
            if (body.Near is not null && (!IPAddress.TryParse(body.Near.Trim(), out near) || !CastDevices.AtHome(near)))
                return Error(400, "That isn't an address on a home network. It looks like 192.168.1.20.");
            var saved = await Saved(db, ct);
            var networks = CastDevices.Networks(near is not null ? [near] : await AtHome(saved, ctx, db, ct));
            var (at, ids) = (CastDevices.Parse(saved.Addresses).ToHashSet(), CastDevices.Known(saved.Ids));
            return Results.Ok(new FindOut([.. networks.Select(CastDevices.Range)], (await devices.Around(networks, ct))
                .Select(d => new FoundOut(d.Id, d.Name, d.Model, CastDevices.Write(d.At), at.Contains(d.At) || ids.Contains(d.Id)))));
        });
        cast.MapPut("/saved", async (KeepBody body, HuntarrDb db, CancellationToken ct) =>
        {
            var add = body.Add.Select(k => (At: CastDevices.Parse(k.Address).ToList(), k.Id)).ToList();
            var remove = body.Remove.SelectMany(CastDevices.Parse).ToList();
            if (add.Exists(a => a.At is not [not null] || a.Id.Length is 0 or > 100 || a.Id.AsSpan().ContainsAny("=, ")) || remove.Contains(null)) return Error(400, "Those aren't addresses of devices.");
            var settings = await db.GeneralSettings.SingleAsync(ct);
            var kept = CastDevices.Keep(new(settings.CastDevices, settings.CastIds), add.DistinctBy(a => a.At[0]).ToDictionary(a => a.At[0]!, a => a.Id), [.. remove.Select(r => r!)]);
            if (kept.Addresses.Length > 1000 || kept.Ids.Length > 4000) return Error(400, "Those are too many devices.");
            (settings.CastDevices, settings.CastIds) = (kept.Addresses, kept.Ids);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { cast_devices = kept.Addresses });
        });

        cast.MapPost("", async (StartBody body, HttpContext ctx, HuntarrDb db, CastDevices devices, Caster caster, CancellationToken ct) =>
        {
            if (body.Video is null == body.Songs is null || body.Songs is { } s && !Fine(s) || !double.IsFinite(body.Position)) return Error(400, "Either a video or songs.");
            // only one that was found: the address of something else is never the request's to give
            if ((await Look(db, devices, false, ct)).Devices.Find(d => d.Id == body.Device) is not { } device) return Error(404, "That TV or speaker isn't there any more. Look again.");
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
    private static Task<CastDevices.Saved> Saved(HuntarrDb db, CancellationToken ct) => db.GeneralSettings.Select(g => new CastDevices.Saved(g.CastDevices, g.CastIds)).SingleAsync(ct);

    private static async Task<CastDevices.Looked> Look(HuntarrDb db, CastDevices devices, bool again, CancellationToken ct)
    {
        var before = await Saved(db, ct);
        var there = await devices.All(before, again, ct);
        if (there.Saved != before) // CAST-09; not when they were changed meanwhile
            await db.GeneralSettings.Where(g => g.CastDevices == before.Addresses).ExecuteUpdateAsync(s => s.SetProperty(g => g.CastDevices, there.Saved.Addresses).SetProperty(g => g.CastIds, there.Saved.Ids), ct);
        return there;
    }

    /// <summary>CAST-08: addresses that tell which network is the home's, the surest first. In a container its own say nothing about that.</summary>
    private static async Task<List<IPAddress?>> AtHome(CastDevices.Saved saved, HttpContext ctx, HuntarrDb db, CancellationToken ct)
    {
        List<string?> hosts = [.. ctx.Request.Headers["X-Forwarded-For"].ToString().Split(',', StringSplitOptions.TrimEntries), ctx.Connection.RemoteIpAddress?.ToString()];
        List<string> urls = [ctx.Request.Headers.Origin.ToString(), await db.GeneralSettings.Select(g => g.CastUrl).SingleAsync(ct), .. await db.Instances.Select(i => i.ApiUrl).ToListAsync(ct)];
        hosts.AddRange(urls.Select(u => Uri.TryCreate(u, UriKind.Absolute, out var url) ? url.Host : null));
        var contained = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true";
        var all = hosts.Select(h => IPAddress.TryParse(h, out var ip) ? ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip : null);
        if (!contained) all = all.Concat(System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address));
        return [.. CastDevices.Parse(saved.Addresses).Select(a => a?.Address), .. all.Where(a => a is null || !CastDevices.InDocker(a))];
    }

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
