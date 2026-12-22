using System.Buffers.Binary;

namespace RnHuntarr.Watch;

/// <summary>WATCH-22: the times of an MKV's key frames, from the index at its start or end (Cues), so a big file isn't read through.</summary>
public static class MatroskaIndex
{
    private const uint Header = 0x1A45DFA3, Segment = 0x18538067, SeekHead = 0x114D9B74, Seek = 0x4DBB, SeekId = 0x53AB, SeekPosition = 0x53AC,
        Info = 0x1549A966, TimestampScale = 0x2AD7B1, Tracks = 0x1654AE6B, TrackEntry = 0xAE, TrackNumber = 0xD7, TrackType = 0x83, Cluster = 0x1F43B675,
        Cues = 0x1C53BB6B, CuePoint = 0xBB, CueTime = 0xB3, CueTrackPositions = 0xB7, CueTrack = 0xF7;
    private const int MaxElement = 32 << 20; // a long film's index is well under 1 MB

    /// <summary>In seconds, in order. Null: the file has no index RnHuntarr can read.</summary>
    public static List<double>? KeyFrames(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return KeyFrames(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return null; } // EndOfStreamException is an IOException
    }

    public static List<double>? KeyFrames(Stream file)
    {
        var (id, size) = Next(file);
        if (id != Header) return null;
        file.Position += size;
        (id, size) = Next(file);
        if (id != Segment) return null;
        var start = file.Position;
        var end = size < 0 ? file.Length : Math.Min(file.Length, start + size);

        Dictionary<uint, byte[]> found = [];
        Dictionary<uint, long> places = [];
        void Take(uint which, long length)
        {
            var body = Body(file, length);
            found.TryAdd(which, body);
            if (which != SeekHead) return;
            foreach (var (_, seek) in Children(body).Where(c => c.Id == Seek))
            {
                var parts = Children(seek).ToList();
                places.TryAdd((uint)Number(parts, SeekId, 0), start + (long)Number(parts, SeekPosition, 0));
            }
        }

        while (file.Position < end)
        {
            (id, size) = Next(file);
            if (id == Cluster || size < 0) break; // the film itself: the rest is found by its place
            if (id is SeekHead or Info or Tracks or Cues) Take(id, size);
            else file.Position += size;
        }
        foreach (var which in (uint[])[Info, Tracks, Cues])
        {
            if (found.ContainsKey(which)) continue;
            if (!places.TryGetValue(which, out var place) || place < start || place >= end) { if (which == Info) continue; return null; }
            file.Position = place;
            (id, size) = Next(file);
            if (id != which) return null;
            Take(id, size);
        }

        var video = Children(found[Tracks]).Where(c => c.Id == TrackEntry).Select(c => Children(c.Body).ToList()).FirstOrDefault(t => Number(t, TrackType, 0) == 1);
        if (video is null) return null;
        var number = Number(video, TrackNumber, 0);
        var scale = (found.TryGetValue(Info, out var info) ? Number(Children(info).ToList(), TimestampScale, 1_000_000) : 1_000_000) / 1e9;
        var times = Children(found[Cues]).Where(c => c.Id == CuePoint).Select(c => Children(c.Body).ToList())
            .Where(p => p.Any(c => c.Id == CueTrackPositions && Number(Children(c.Body).ToList(), CueTrack, 0) == number))
            .Select(p => Number(p, CueTime, 0) * scale).Distinct().Order().ToList();
        return times.Count == 0 ? null : times;
    }

    private static ulong Number(List<(uint Id, byte[] Body)> parts, uint id, ulong otherwise)
    {
        if (parts.Find(p => p.Id == id).Body is not { Length: > 0 and <= 8 } body) return otherwise;
        Span<byte> all = stackalloc byte[8];
        all.Clear();
        body.CopyTo(all[(8 - body.Length)..]);
        return BinaryPrimitives.ReadUInt64BigEndian(all);
    }

    private static IEnumerable<(uint Id, byte[] Body)> Children(byte[] body)
    {
        using var part = new MemoryStream(body);
        while (part.Position < part.Length)
        {
            var (id, size) = Next(part);
            yield return (id, Body(part, size));
        }
    }

    private static byte[] Body(Stream s, long size)
    {
        if (size is < 0 or > MaxElement || size > s.Length - s.Position) throw new InvalidDataException("Not a whole element.");
        var body = new byte[size];
        s.ReadExactly(body);
        return body;
    }

    /// <summary>An element's id and size; -1 when the size isn't known.</summary>
    private static (uint Id, long Size) Next(Stream s)
    {
        var (id, _) = Variable(s, 4, keepMarker: true);
        var (size, unknown) = Variable(s, 8, keepMarker: false);
        return ((uint)id, unknown ? -1 : size);
    }

    /// <summary>EBML's numbers: as many zero bits as bytes follow, then a 1.</summary>
    private static (long Value, bool AllOnes) Variable(Stream s, int most, bool keepMarker)
    {
        var first = s.ReadByte();
        if (first < 0) throw new EndOfStreamException();
        var length = 1;
        while (length <= most && (first & (0x100 >> length)) == 0) length++;
        if (length > most) throw new InvalidDataException("Not Matroska.");
        long value = keepMarker ? first : first & ((0x100 >> length) - 1);
        for (var i = 1; i < length; i++)
        {
            var next = s.ReadByte();
            if (next < 0) throw new EndOfStreamException();
            value = value << 8 | (uint)next;
        }
        return (value, !keepMarker && value == (1L << 7 * length) - 1);
    }
}
