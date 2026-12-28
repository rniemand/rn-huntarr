using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace RnHuntarr.Watch;

/// <summary>PLAY-47: a song in a room's queue. Key: its own in the queue, given by the player that added it.</summary>
public sealed record ListenSong(string Key, Guid InstanceId, int TrackFileId, int TrackId, int ArtistId, int AlbumId, string Title, string Artist, string Album);

/// <summary>PLAY-47: people hearing the same queue, each on their own device. The room has the queue and one clock. In memory: a restart ends it.</summary>
public sealed class ListenRooms(TimeProvider clock)
{
    public const int MaxRooms = 50, MaxMembers = 20, MaxSongs = 2000;
    /// <summary>A room nobody is in any more waits this long for somebody to come back.</summary>
    public static readonly TimeSpan Empty = TimeSpan.FromMinutes(10);

    /// <summary>Position: seconds into the song at Index, at the moment it was sent. Version goes up with each change, QueueVersion with each of the songs or of which one plays.
    /// Songs: null for whoever has this QueueVersion.</summary>
    public sealed record State(string Code, long Version, long QueueVersion, int Index, bool Paused, double Position, string Title, string Artist, List<string> Members, List<ListenSong>? Songs);

    public sealed class Room
    {
        private readonly TimeProvider _clock;
        private readonly Lock _gate = new();
        private readonly Dictionary<Guid, string> _members = [];
        private List<ListenSong> _songs;
        private int _index;
        private double _position;
        private DateTimeOffset _at;
        private bool _paused, _running;
        private long _version = 1, _queue = 1;
        private DateTimeOffset? _empty;
        public string Code { get; }

        internal Room(string code, List<ListenSong> songs, int index, double position, bool paused, TimeProvider clock) =>
            (Code, _songs, _index, _position, _paused, _clock, _at, _empty) = (code, songs, index, position, paused, clock, clock.GetUtcNow(), clock.GetUtcNow());

        /// <summary>Brings the clock up to now, and starts or stops it.</summary>
        private void Settle(bool changed = false)
        {
            var now = _clock.GetUtcNow();
            if (_running) _position += (now - _at).TotalSeconds;
            _at = now;
            _running = !_paused && _members.Count > 0;
            if (changed) _version++;
        }

        public bool Expired { get { lock (_gate) return _empty is { } since && _clock.GetUtcNow() - since > Empty; } }
        public bool Has(Guid member) { lock (_gate) return _members.ContainsKey(member); }

        public State Now(long known = 0)
        {
            lock (_gate)
            {
                Settle();
                return new(Code, _version, _queue, _index, _paused, Math.Round(_position, 3), _songs[_index].Title, _songs[_index].Artist, [.. _members.Values], known == _queue ? null : _songs);
            }
        }

        /// <summary>null: full.</summary>
        public Guid? Join(string name)
        {
            lock (_gate)
            {
                if (_members.Count >= MaxMembers) return null;
                Settle();
                var id = Guid.NewGuid();
                (_members[id], _empty) = (name, null);
                Settle(changed: true);
                return id;
            }
        }

        public void Leave(Guid member)
        {
            lock (_gate)
            {
                Settle();
                if (!_members.Remove(member)) return;
                if (_members.Count == 0) _empty = _clock.GetUtcNow();
                Settle(changed: true);
            }
        }

        /// <summary>Another queue, or another song of it. False: it was changed by someone else since <paramref name="known"/>, as when everybody's song ends at once.</summary>
        public bool Queue(long known, List<ListenSong> songs, int index, double position, bool? paused = null)
        {
            lock (_gate)
            {
                if (known != _queue) return false;
                Settle();
                if (songs[index].Key != _songs[_index].Key) _position = position;
                (_songs, _index, _paused) = (songs, index, paused ?? _paused);
                _queue++;
                Settle(changed: true);
                return true;
            }
        }

        /// <summary>What was done with one song; about another than the one playing it came too late, so it counts for nothing.</summary>
        public void Change(string? key, bool? paused, double? position)
        {
            lock (_gate)
            {
                if (key != _songs[_index].Key) return;
                Settle();
                (_paused, _position) = (paused ?? _paused, position ?? _position);
                Settle(changed: true);
            }
        }
    }

    private readonly ConcurrentDictionary<string, Room> _rooms = new();

    public Room? Find(string code)
    {
        foreach (var (key, room) in _rooms) if (room.Expired) _rooms.TryRemove(key, out _);
        return _rooms.GetValueOrDefault(code);
    }

    /// <summary>null: too many.</summary>
    public Room? Start(List<ListenSong> songs, int index, double position, bool paused)
    {
        if (_rooms.Values.Count(r => !r.Expired) >= MaxRooms) return null;
        var room = new Room(RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 10), songs, index, position, paused, clock);
        return _rooms[room.Code] = room;
    }

    /// <summary>Those with somebody in them, without their songs.</summary>
    public List<State> Open() => [.. _rooms.Values.Select(r => r.Now() with { Songs = null }).Where(s => s.Members.Count > 0).OrderBy(s => s.Members[0], StringComparer.OrdinalIgnoreCase)];
}
