using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Watch;

namespace RnHuntarr.Cast;

/// <summary>CAST-01..15: Chromecasts. Everyone sees and controls what they started themselves, and what plays on a shared one.</summary>
public static class CastEndpoints
{
    /// <param name="Shared">CAST-13: everyone has its remote.</param>
    /// <param name="Closed">CAST-14: until when nothing can be started there; null: it can now.</param>
    public sealed record DeviceOut(string Id, string Name, string? Model, bool Shared, bool Ask, TimeOnly? From, TimeOnly? Until, string? Closed);
    public sealed record RuleBody(string Id, bool Ask, TimeOnly? From, TimeOnly? Until);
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
    /// <param name="Session">A video's stream, opened for a TV just before (WATCH-58).</param>
    /// <param name="Position">Null: where the account was in the video.</param>
    public sealed record StartBody(string Device, Guid? Session = null, CastWants? Wants = null, List<CastSong>? Songs = null, string Repeat = "off", double? Position = null, bool Over = false, bool Private = false); // Private: WATCH-67
    public sealed record TracksBody(string? Subtitle, int? AudioTrack);
    public sealed record SharedBody(string Id, bool Shared);
    public sealed record QueueBody(List<CastSong> Songs, string Repeat = "off");
    /// <param name="Position">Null: where the account was in it, by then.</param>
    public sealed record LaterBody(Guid InstanceId, int ItemId, double? Position = null, CastWants? Wants = null);
    /// <param name="By">Below 0: up, above: down.</param>
    public sealed record MoveBody(int By);
    public sealed record ControlBody(double Value = 0);

    public static void MapCastEndpoints(this IEndpointRouteBuilder app)
    {
        var cast = app.MapGroup("/api/cast");
        cast.MapGet("", async (HttpContext ctx, HuntarrDb db, Caster caster, CancellationToken ct) => caster.Of(await Who(ctx, db, ct)));

        cast.MapGet("/devices", async ([FromQuery] bool? again, HttpContext ctx, HuntarrDb db, CastDevices devices, TimeProvider clock, CancellationToken ct) =>
        {
            var there = await Look(db, devices, again == true, ct);
            var shared = (await Who(ctx, db, ct)).Shared.Split(',');
            var rules = await Rules(db, ct);
            var now = clock.GetLocalNow().DateTime;
            return new DevicesOut(there.Devices.Select(d => rules.GetValueOrDefault(d.Id, new()) is var r ? new DeviceOut(d.Id, d.Name, d.Model, shared.Contains(d.Id), r.Ask, r.From, r.Until, r.Closed(now)) : null!), Auth.IsAdmin(ctx) ? there.Silent : []);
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

        // CAST-13; likewise
        cast.MapPut("/shared", async (SharedBody body, HuntarrDb db, CancellationToken ct) =>
        {
            if (body.Id.Length is 0 or > 100 || body.Id.Contains(',')) return Error(400, "That isn't a device.");
            var settings = await db.GeneralSettings.SingleAsync(ct);
            var shared = settings.CastShared.Split(',', StringSplitOptions.RemoveEmptyEntries).Where(i => i != body.Id).Concat(body.Shared ? [body.Id] : Array.Empty<string>());
            if (string.Join(',', shared) is var all && all.Length > 4000) return Error(400, "Those are too many devices.");
            settings.CastShared = all;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // CAST-14; likewise
        cast.MapPut("/rule", async (RuleBody body, HuntarrDb db, CancellationToken ct) =>
        {
            if (body.Id.Length is 0 or > 100) return Error(400, "That isn't a device.");
            var rule = new CastRule(body.Ask, body.From, body.Until);
            if (!rule.Fine) return Error(400, "Give both times, and not the same one twice.");
            var settings = await db.GeneralSettings.SingleAsync(ct);
            var rules = CastRule.Read(settings.CastRules);
            if (rule == new CastRule()) rules.Remove(body.Id);
            else rules[body.Id] = rule;
            if (CastRule.Write(rules) is var all && all.Length > 4000) return Error(400, "Those are too many devices.");
            settings.CastRules = all;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        cast.MapPost("", async (StartBody body, HttpContext ctx, HuntarrDb db, CastDevices devices, Caster caster, WatchSessions sessions, TimeProvider clock, CancellationToken ct) =>
        {
            if (body.Session is null == body.Songs is null || body.Songs is { } s && !Fine(s) || body.Position is { } at && !double.IsFinite(at)) return Error(400, "Either a video or songs.");
            // only one that was found: the address of something else is never the request's to give
            if ((await Look(db, devices, false, ct)).Devices.Find(d => d.Id == body.Device) is not { } device) return Error(404, "That TV or speaker isn't there any more. Look again.");
            CastVideo? video = null;
            if (body.Session is { } session && (video = sessions.Shown(session)) is null) return Error(404, "The video isn't there any more. Start it again.");
            var id = LikeEndpoints.UserId(ctx);
            if (!caster.Has(id, device.Id) && (await Rules(db, ct)).GetValueOrDefault(device.Id) is { } rule) // CAST-14
            {
                if (rule.Closed(clock.GetLocalNow().DateTime) is { } until) return Error(409, $"Nothing can be started on {device.Name} before {until}.");
                if (rule.Ask && !body.Over) return Results.Json(new { error = $"Somebody may be watching {device.Name}. Start this there anyway?", busy = "" }, statusCode: StatusCodes.Status409Conflict);
            }
            var user = Auth.Account(ctx) ?? await db.Users.AsNoTracking().SingleAsync(u => u.Id == id, ct);
            var url = await db.GeneralSettings.Select(g => g.CastUrl).SingleAsync(ct);
            var started = await caster.Start(user, device, video, body.Wants ?? new(), body.Songs ?? [], body.Repeat, Math.Max(0, body.Position ?? video?.Position ?? 0), body.Over, here => Reach(url, ctx, here), ct, body.Private && !Accounts.Limited(user));
            return started.Busy is { } busy ? Results.Json(new { error = $"{device.Name} plays something already: {busy}.", busy }, statusCode: StatusCodes.Status409Conflict)
                : started.Error is { } error ? Error(502, error) : Results.Ok(started.Cast);
        });

        cast.MapPut("/{id:guid}", async (Guid id, QueueBody body, HttpContext ctx, Caster caster) =>
            !Fine(body.Songs) ? Error(400, "No songs.") : await caster.Queue(LikeEndpoints.UserId(ctx), id, body.Songs, body.Repeat) is { } now ? Results.Ok(now) : Gone());

        // CAST-11
        cast.MapPut("/{id:guid}/tracks", async (Guid id, TracksBody body, HttpContext ctx, HuntarrDb db, Caster caster, CancellationToken ct) => Said(await caster.Tracks(await Who(ctx, db, ct), id, body.Subtitle, body.AudioTrack)));

        // CAST-15
        cast.MapPost("/{id:guid}/later", async (Guid id, LaterBody body, HttpContext ctx, HuntarrDb db, Caster caster, TimeProvider clock, CancellationToken ct) =>
        {
            if (body.Position is { } at && !double.IsFinite(at)) return Error(400, "That isn't a place in a video.");
            var who = await Who(ctx, db, ct);
            if (caster.Of(who).Find(c => c.Id == id && c.Over is null) is not { } now) return Gone();
            if (!caster.Has(who.Id, now.DeviceId) && (await Rules(db, ct)).GetValueOrDefault(now.DeviceId)?.Closed(clock.GetLocalNow().DateTime) is { } until)
                return Error(409, $"Nothing can be started on {now.Device} before {until}.");
            var user = Auth.Account(ctx) ?? await db.Users.AsNoTracking().SingleAsync(u => u.Id == who.Id, ct);
            var (services, cache) = (ctx.RequestServices, ctx.RequestServices.GetRequiredService<ArrCache>());
            return await LibraryEndpoints.With(null, body.InstanceId, db, services.GetRequiredService<ArrClientFactory>(), ct, async (client, i) =>
            {
                CastLater? later = null;
                CastLater Made(string title, string? detail, int media, string? rating) => new(Guid.NewGuid(), i.Id, body.ItemId, i.App.ToString().ToLowerInvariant(), title, detail, user.Username, who.Id, media, rating,
                    (body.Wants ?? new()) with { Late = null }, body.Position is { } from ? Math.Max(0, from) : null);
                // both lists are those this account may see (USERS-36)
                if (i.App == ArrApp.Radarr)
                {
                    if ((await Media.MediaEndpoints.Films(ctx, cache, i, client, false, ct)).Value.Find(m => m.Id == body.ItemId) is { HasFile: true } m) later = Made(m.Title, m.Year > 0 ? $"{m.Year}" : null, m.Id, m.Certification);
                }
                else if (i.App == ArrApp.Sonarr && await client.Get<SonarrEpisode>($"episode/{body.ItemId}", ct) is { HasFile: true } e
                    && (await Media.MediaEndpoints.Series(ctx, cache, i, client, false, ct)).Value.Find(s => s.Id == e.SeriesId) is { } s)
                    later = Made(s.Title, WatchEndpoints.Code(e.SeasonNumber, e.EpisodeNumber) + (string.IsNullOrEmpty(e.Title) ? "" : $" · {e.Title}"), s.Id, s.Certification);
                return later is null ? Error(404, "That can't be played: it isn't downloaded, or isn't there any more.") : Said(caster.Add(who, id, later));
            });
        });
        cast.MapPut("/{id:guid}/later/{key:guid}", async (Guid id, Guid key, MoveBody body, HttpContext ctx, HuntarrDb db, Caster caster, CancellationToken ct) =>
            body.By == 0 ? Error(400, "Up or down.") : Said((caster.Rearrange(await Who(ctx, db, ct), id, key, body.By), null)));
        cast.MapDelete("/{id:guid}/later/{key:guid}", async (Guid id, Guid key, HttpContext ctx, HuntarrDb db, Caster caster, CancellationToken ct) => Said((caster.Rearrange(await Who(ctx, db, ct), id, key, 0), null)));

        cast.MapPost("/{id:guid}/{what}", async (Guid id, string what, ControlBody body, HttpContext ctx, HuntarrDb db, Caster caster, CancellationToken ct) =>
            what is not ("play" or "pause" or "stop" or "seek" or "volume" or "mute" or "next" or "sleep") || !double.IsFinite(body.Value) ? Results.NotFound()
                : Said(await caster.Control(await Who(ctx, db, ct), id, what, body.Value)));
    }

    private static IResult Said((CastOut? Cast, string? Error) said) => said.Cast is null ? Gone() : said.Error is { } error ? Error(409, error) : Results.Ok(said.Cast);
    private static async Task<CastViewer> Who(HttpContext ctx, HuntarrDb db, CancellationToken ct) => new(LikeEndpoints.UserId(ctx), AgeLimit.Of(ctx), await db.GeneralSettings.Select(g => g.CastShared).SingleAsync(ct));

    internal static async Task<Dictionary<string, CastRule>> Rules(HuntarrDb db, CancellationToken ct) => CastRule.Read(await db.GeneralSettings.Select(g => g.CastRules).SingleAsync(ct));

    private static bool Fine(List<CastSong> songs) => songs.Count is > 0 and <= Caster.MostSongs && !songs.Contains(null!);
    private static Task<CastDevices.Saved> Saved(HuntarrDb db, CancellationToken ct) => db.GeneralSettings.Select(g => new CastDevices.Saved(g.CastDevices, g.CastIds)).SingleAsync(ct);

    internal static async Task<CastDevices.Looked> Look(HuntarrDb db, CastDevices devices, bool again, CancellationToken ct)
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
    internal static async Task<(string? Url, string? Error)> Reach(string setting, HttpContext ctx, IPAddress here)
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
