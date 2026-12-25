using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RnHuntarr.Cast;

/// <summary>CAST-01: a connection to one TV or speaker. It answers the TV's pings, and is over when the TV has said nothing for a while.</summary>
public sealed class CastLink : IAsyncDisposable
{
    public const string Receiver = "urn:x-cast:com.google.cast.receiver", Media = "urn:x-cast:com.google.cast.media",
        Connection = "urn:x-cast:com.google.cast.tp.connection", Heartbeat = "urn:x-cast:com.google.cast.tp.heartbeat", Discovery = "urn:x-cast:com.google.cast.receiver.discovery";
    public const string Tv = "receiver-0"; // the device itself; an app on it has its own name
    private const string Us = "sender-rnhuntarr";
    private static readonly TimeSpan Beat = TimeSpan.FromSeconds(5), Silent = TimeSpan.FromSeconds(20), Connecting = TimeSpan.FromSeconds(5);

    private readonly TcpClient _tcp;
    private readonly SslStream _stream;
    private readonly Action<string, JsonElement>? _heard;
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _asked = new();
    private readonly CancellationTokenSource _gone = new();
    private int _last;
    /// <summary>Done when the connection is over, for whatever reason.</summary>
    public Task Closed { get; }
    /// <summary>This server's own address on the network the TV is on.</summary>
    public IPAddress Here { get; }

    private CastLink(TcpClient tcp, SslStream stream, Action<string, JsonElement>? heard)
    {
        (_tcp, _stream, _heard) = (tcp, stream, heard);
        Here = ((IPEndPoint)tcp.Client.LocalEndPoint!).Address.MapToIPv4();
        Closed = Task.WhenAll(Task.Run(Read), Task.Run(Ping));
    }

    /// <param name="heard">Gets each message that isn't about the connection: its channel and content. One at a time, in order.</param>
    public static async Task<CastLink> Open(IPEndPoint to, Action<string, JsonElement>? heard, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Connecting);
        var tcp = new TcpClient(to.AddressFamily) { NoDelay = true };
        SslStream? stream = null;
        try
        {
            await tcp.ConnectAsync(to, limit.Token);
            // a Chromecast makes its own certificate, for no name: there is nothing to check it against
            stream = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = to.Address.ToString() }, limit.Token);
            var link = new CastLink(tcp, stream, heard);
            await link.Send(Connection, Tv, new() { ["type"] = "CONNECT" }, limit.Token);
            return link;
        }
        catch (Exception e)
        {
            stream?.Dispose();
            tcp.Dispose();
            if (e is OperationCanceledException && !ct.IsCancellationRequested) throw new IOException("It didn't answer.", e);
            throw e is IOException or SocketException or OperationCanceledException ? e : new IOException(e.Message, e);
        }
    }

    public async Task Send(string channel, string to, JsonObject what, CancellationToken ct = default)
    {
        var bytes = new CastMessage(Us, to, channel, what.ToJsonString()).Encode();
        await _sending.WaitAsync(ct);
        try { await _stream.WriteAsync(bytes, ct); }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { throw new IOException("The connection is closed.", e); }
        finally { _sending.Release(); }
    }

    /// <summary>Sends it and waits for the answer. IOException: none came.</summary>
    public async Task<JsonElement> Ask(string channel, string to, JsonObject what, TimeSpan wait, CancellationToken ct = default)
    {
        var (id, answer) = (Interlocked.Increment(ref _last), new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously));
        _asked[id] = answer;
        try
        {
            if (_gone.IsCancellationRequested) throw new IOException("The connection is closed.");
            what["requestId"] = id;
            await Send(channel, to, what, ct);
            return await answer.Task.WaitAsync(wait, ct);
        }
        catch (TimeoutException e) { throw new IOException("It didn't answer.", e); }
        finally { _asked.TryRemove(id, out _); }
    }

    private async Task Read()
    {
        try
        {
            var length = new byte[4];
            while (true)
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_gone.Token);
                limit.CancelAfter(Silent);
                await _stream.ReadExactlyAsync(length, limit.Token);
                var count = length[0] << 24 | length[1] << 16 | length[2] << 8 | length[3];
                if (count is < 0 or > CastMessage.Most) return;
                var body = new byte[count];
                await _stream.ReadExactlyAsync(body, limit.Token);
                if (CastMessage.Decode(body) is not { } message) continue;
                JsonElement said;
                try { said = JsonSerializer.Deserialize<JsonElement>(message.Payload); }
                catch (JsonException) { continue; }
                if (said.ValueKind != JsonValueKind.Object) continue;
                if (message.Channel == Heartbeat)
                {
                    if (Text(said, "type") == "PING") await Send(Heartbeat, message.From, new() { ["type"] = "PONG" }, limit.Token);
                    continue;
                }
                _heard?.Invoke(message.Channel, said);
                if (said.TryGetProperty("requestId", out var r) && r.TryGetInt32(out var id) && _asked.TryRemove(id, out var asked)) asked.TrySetResult(said);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
        finally { Over(); }
    }

    private async Task Ping()
    {
        try
        {
            while (true)
            {
                await Task.Delay(Beat, _gone.Token);
                await Send(Heartbeat, Tv, new() { ["type"] = "PING" }, _gone.Token);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException) { }
    }

    private void Over()
    {
        _gone.Cancel();
        _tcp.Dispose(); // the other side may be stuck
        foreach (var (_, asked) in _asked) asked.TrySetException(new IOException("The connection is closed."));
    }

    internal static string? Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public async ValueTask DisposeAsync()
    {
        Over();
        await Closed;
        await _stream.DisposeAsync();
    }
}
