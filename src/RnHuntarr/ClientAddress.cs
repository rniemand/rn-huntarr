using System.Net;
using System.Net.Sockets;

namespace RnHuntarr;

/// <summary>
/// SEC-04 / AUTH-01: who the client really is. Forwarding headers (<c>Forwarded</c>, else <c>X-Forwarded-For</c>) are
/// believed only when the socket peer is a trusted proxy, walking the hops right to left past further trusted
/// proxies. A request that carries forwarding headers from an untrusted peer is never local.
/// </summary>
public static class ClientAddress
{
    private static readonly IPNetwork[] LocalNetworks =
    [
        IPNetwork.Parse("127.0.0.0/8"), IPNetwork.Parse("10.0.0.0/8"), IPNetwork.Parse("172.16.0.0/12"), IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("::1/128"), IPNetwork.Parse("fc00::/7"), IPNetwork.Parse("fe80::/10"),
    ];

    /// <summary>The client address to use, and whether it may count as local.</summary>
    public static (IPAddress? Client, bool MayBeLocal) Resolve(IPAddress? socket, string? forwarded, string? xForwardedFor, IReadOnlyList<string> trusted)
    {
        socket = Normalise(socket);
        var hops = !string.IsNullOrWhiteSpace(forwarded) ? ForwardedFor(forwarded) : Split(xForwardedFor);
        if (hops.Count == 0) return (socket, true);
        var proxies = Networks(trusted);
        if (socket is null || !IsIn(socket, proxies)) return (socket, false); // headers from a peer we don't trust

        for (var i = hops.Count - 1; i >= 0; i--)
        {
            if (!TryParse(hops[i], out var hop)) return (socket, false); // obfuscated or garbage: can't vouch for it
            if (i > 0 && IsIn(hop, proxies)) continue;                   // another proxy of ours; look further left
            return (hop, true);
        }
        return (socket, false); // not reached: the first hop (i == 0) always returns
    }

    public static bool IsLocal(IPAddress? address) => Normalise(address) is { } a && IsIn(a, LocalNetworks);

    private static IPAddress? Normalise(IPAddress? a) => a is { IsIPv4MappedToIPv6: true } ? a.MapToIPv4() : a;

    private static bool IsIn(IPAddress a, IEnumerable<IPNetwork> networks) => networks.Any(n => n.Contains(a));

    private static List<IPNetwork> Networks(IReadOnlyList<string> entries) =>
        entries.Select(e => IPNetwork.TryParse(e, out var n) ? n
                : IPAddress.TryParse(e, out var ip) ? new IPNetwork(Normalise(ip)!, ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128)
                : (IPNetwork?)null)
            .OfType<IPNetwork>().ToList();

    private static List<string> Split(string? header) =>
        header is null ? [] : header.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();

    /// <summary>RFC 7239: the <c>for=</c> value of each element, e.g. <c>for=192.0.2.60;proto=http, for="[2001:db8::1]:4711"</c>.</summary>
    private static List<string> ForwardedFor(string header) =>
        Split(header).Select(element => element.Split(';', StringSplitOptions.TrimEntries)
                .FirstOrDefault(p => p.StartsWith("for=", StringComparison.OrdinalIgnoreCase))?[4..].Trim('"') ?? "")
            .ToList();

    /// <summary>A hop: an address with an optional port, IPv6 possibly in brackets.</summary>
    private static bool TryParse(string hop, out IPAddress address)
    {
        if (hop.StartsWith('[') && hop.IndexOf(']') is var end and > 0) hop = hop[1..end];
        else if (hop.Count(c => c == ':') == 1) hop = hop[..hop.IndexOf(':')]; // IPv4 with a port
        var ok = IPAddress.TryParse(hop, out var parsed);
        address = Normalise(parsed) ?? IPAddress.None;
        return ok;
    }
}
