using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace RnHuntarr.Cast;

/// <summary>CAST-02: a Chromecast, a TV with it built in, a speaker, or a group of speakers (which has a port of its own).</summary>
public sealed record CastDevice(string Id, string Name, string? Model, IPEndPoint At);

/// <summary>Looks for them on the network; apart, so tests don't.</summary>
public interface ICastFinder { Task<List<CastDevice>> Find(CancellationToken ct); }

/// <summary>CAST-02: the TVs and speakers there are: those that answer on the network, and those whose address is in the settings, as a Docker container
/// on its own network hears none of the first.</summary>
public sealed class CastDevices(ICastFinder finder, TimeProvider clock)
{
    private static readonly TimeSpan Kept = TimeSpan.FromMinutes(1), Forgotten = TimeSpan.FromMinutes(30);
    private readonly SemaphoreSlim _looking = new(1, 1);
    private readonly Dictionary<string, (CastDevice Device, DateTimeOffset Seen)> _known = [];
    private (DateTimeOffset At, string Addresses) _looked = (DateTimeOffset.MinValue, "");

    /// <param name="addresses">From the settings.</param>
    /// <param name="again">Look now, though it was done just before.</param>
    public async Task<List<CastDevice>> All(string addresses, bool again, CancellationToken ct)
    {
        await _looking.WaitAsync(ct);
        try
        {
            var now = clock.GetUtcNow();
            if (!again && _looked.Addresses == addresses && now - _looked.At < Kept) return Now();
            if (_looked.Addresses != addresses) _known.Clear(); // one may have been taken out
            var (found, named) = (finder.Find(ct), Task.WhenAll(Addresses(addresses).Select(a => Named(a, ct))));
            foreach (var device in (await found).Concat((await named).OfType<CastDevice>())) _known[device.Id] = (device, now); // the same one found twice has one id
            foreach (var id in _known.Where(k => now - k.Value.Seen > Forgotten).Select(k => k.Key).ToList()) _known.Remove(id); // one that didn't answer once is still there
            _looked = (now, addresses);
            return Now();
        }
        finally { _looking.Release(); }

        List<CastDevice> Now() => [.. _known.Values.Select(k => k.Device).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>"192.168.1.20, 192.168.1.21:32187" as the settings have them; null for a part that is no address.</summary>
    public static IEnumerable<IPEndPoint?> Parse(string addresses) => addresses.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries)
        .Select(a => IPEndPoint.TryParse(a, out var at) ? new IPEndPoint(at.Address, at.Port == 0 ? 8009 : at.Port) : null);
    private static IEnumerable<IPEndPoint> Addresses(string addresses) => Parse(addresses).OfType<IPEndPoint>();

    /// <summary>Asks the one at an address for its name; null: nothing there.</summary>
    private static async Task<CastDevice?> Named(IPEndPoint at, CancellationToken ct)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(4));
            await using var link = await CastLink.Open(at, null, limit.Token);
            var info = await link.Ask(CastLink.Discovery, CastLink.Tv, new JsonObject { ["type"] = "GET_DEVICE_INFO" }, TimeSpan.FromSeconds(3), limit.Token);
            return new(CastLink.Text(info, "deviceId") ?? at.ToString(), CastLink.Text(info, "friendlyName") ?? at.Address.ToString(), CastLink.Text(info, "deviceModel"), at);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException && !ct.IsCancellationRequested) { return null; }
    }
}

/// <summary>CAST-02: asks every network this server is on, by multicast DNS, as a phone does.</summary>
public sealed class MdnsFinder(ILogger<MdnsFinder> log) : ICastFinder
{
    private static readonly IPEndPoint Everyone = new(IPAddress.Parse("224.0.0.251"), 5353);

    public async Task<List<CastDevice>> Find(CancellationToken ct)
    {
        var here = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.SupportsMulticast && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address).Where(a => a.AddressFamily == AddressFamily.InterNetwork);
        return [.. (await Task.WhenAll(here.Select(a => Ask(a, ct)))).SelectMany(d => d).DistinctBy(d => d.Id)];
    }

    private async Task<List<CastDevice>> Ask(IPAddress from, CancellationToken ct)
    {
        List<CastDevice> found = [];
        try
        {
            using var udp = new UdpClient(new IPEndPoint(from, 0));
            udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, from.GetAddressBytes());
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(2.5));
            await udp.SendAsync(Question, Everyone, limit.Token);
            var again = Task.Delay(700, limit.Token).ContinueWith(_ => udp.SendAsync(Question, Everyone, limit.Token).AsTask(), limit.Token, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default).Unwrap(); // the first one gets lost at times
            try { while (true) { var answer = await udp.ReceiveAsync(limit.Token); found.AddRange(Read(answer.Buffer, answer.RemoteEndPoint.Address)); } }
            finally { try { await again; } catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { } }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { } // the time is over
        catch (SocketException e) { log.LogDebug("Can't look for Chromecasts from {Address}: {Reason}", from, e.Message); }
        return found;
    }

    /// <summary>"Who is _googlecast._tcp.local? Answer me alone."</summary>
    private static readonly byte[] Question = [0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 11, .. "_googlecast"u8, 4, .. "_tcp"u8, 5, .. "local"u8, 0, 0, 12, 0x80, 1];

    /// <summary>The devices in an answer: each has its port (SRV) and its id, name and model (TXT) under a name of its own.</summary>
    public static List<CastDevice> Read(byte[] packet, IPAddress from)
    {
        var (ports, texts) = (new Dictionary<string, int>(), new Dictionary<string, Dictionary<string, string>>());
        try
        {
            var at = 12;
            int Short(int i) => BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(i));
            for (var n = Short(4); n > 0; n--) { Name(ref at); at += 4; }
            for (var n = Short(6) + Short(8) + Short(10); n > 0; n--)
            {
                var name = Name(ref at);
                var (type, length) = (Short(at), Short(at + 8));
                at += 10;
                if (type == 33) ports[name] = Short(at + 4);
                if (type == 16)
                {
                    var text = texts[name] = [];
                    for (var i = at; i < at + length; i += packet[i] + 1)
                        if (Encoding.UTF8.GetString(packet, i + 1, packet[i]).Split('=', 2) is [var key, var value]) text[key] = value;
                }
                at += length;
            }
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException) { } // cut off, or something else altogether
        return [.. texts.Where(t => t.Key.Contains("._googlecast.", StringComparison.OrdinalIgnoreCase) && t.Value.ContainsKey("id"))
            .Select(t => new CastDevice(t.Value["id"], t.Value.GetValueOrDefault("fn") is { Length: > 0 } called ? called : from.ToString(), t.Value.GetValueOrDefault("md"), new(from, ports.GetValueOrDefault(t.Key, 8009))))];

        string Name(ref int at)
        {
            var (name, i, jumps) = (new StringBuilder(), at, 0);
            var end = -1;
            while (packet[i] != 0)
            {
                if (packet[i] >= 0xC0) // the rest is somewhere before
                {
                    if (++jumps > 20) throw new ArgumentException("A name that goes round.");
                    if (end < 0) end = i + 2;
                    i = (packet[i] & 0x3F) << 8 | packet[i + 1];
                    continue;
                }
                name.Append(Encoding.UTF8.GetString(packet, i + 1, packet[i])).Append('.');
                i += packet[i] + 1;
            }
            at = end < 0 ? i + 1 : end;
            return name.ToString();
        }
    }
}
