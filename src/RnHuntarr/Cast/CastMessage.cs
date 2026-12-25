using System.Text;

namespace RnHuntarr.Cast;

/// <summary>CAST-01: a message of Google's Cast protocol: a small protobuf, of which only the text fields matter here. The JSON in Payload says what to do.</summary>
public sealed record CastMessage(string From, string To, string Channel, string Payload)
{
    public const int Most = 1 << 20; // a TV that says a message is longer isn't one

    /// <summary>With its length before it, as it goes over the connection.</summary>
    public byte[] Encode()
    {
        var body = new List<byte> { 1 << 3, 0 }; // the protocol's version: 0
        Text(2, From);
        Text(3, To);
        Text(4, Channel);
        body.AddRange([5 << 3, 0]); // the payload is text
        Text(6, Payload);
        return [(byte)(body.Count >> 24), (byte)(body.Count >> 16), (byte)(body.Count >> 8), (byte)body.Count, .. body];

        void Text(int field, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            body.Add((byte)(field << 3 | 2));
            var length = (uint)bytes.Length;
            for (; length > 127; length >>= 7) body.Add((byte)(length & 127 | 128));
            body.Add((byte)length);
            body.AddRange(bytes);
        }
    }

    /// <summary>Without the length before it; null: not a message.</summary>
    public static CastMessage? Decode(ReadOnlySpan<byte> body)
    {
        var fields = new string[7];
        Array.Fill(fields, "");
        while (!body.IsEmpty)
        {
            if (Number(ref body) is not { } tag) return null;
            switch (tag & 7)
            {
                case 0:
                    if (Number(ref body) is null) return null;
                    break;
                case 2:
                    if (Number(ref body) is not { } length || length > (ulong)body.Length) return null;
                    if (tag >> 3 is >= 2 and <= 6 and var field) fields[field] = Encoding.UTF8.GetString(body[..(int)length]);
                    body = body[(int)length..];
                    break;
                default: return null;
            }
        }
        return new(fields[2], fields[3], fields[4], fields[6]);
    }

    private static ulong? Number(ref ReadOnlySpan<byte> from)
    {
        ulong value = 0;
        for (var i = 0; i < 10 && i < from.Length; i++)
        {
            value |= (ulong)(from[i] & 127) << 7 * i;
            if (from[i] > 127) continue;
            from = from[(i + 1)..];
            return value;
        }
        return null;
    }
}
