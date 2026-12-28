using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace RnHuntarr.Watch;

/// <summary>WATCH-45: people playing the same title in step. A room has one clock, here: it runs while nobody paused it and nobody has to load. In memory: a restart ends it.</summary>
public sealed class Together(TimeProvider clock)
{
    public const int MaxRooms = 50, MaxMembers = 20;
    /// <summary>A room nobody is in any more waits this long for somebody to come back.</summary>
    public static readonly TimeSpan Empty = TimeSpan.FromMinutes(10);
    /// <summary>The others wait this long for one who has to load, then go on; that player catches up.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    public sealed record Title(string App, Guid InstanceId, int ItemId, string Name);
    public sealed record MemberOut(string Name, bool Waiting);
    /// <summary>What every player follows. Position: seconds, at the moment it was sent; Version: goes up with each change.</summary>
    public sealed record State(string Code, long Version, string App, Guid InstanceId, int ItemId, string Title, bool Paused, bool Running, double Position, List<MemberOut> Members, List<Reaction> Reactions);
    /// <summary>WATCH-66: Id: goes up with each, so a player shows it once; What: one of <see cref="Kinds"/>.</summary>
    public sealed record Reaction(long Id, string Name, string What);
    public static readonly IReadOnlySet<string> Kinds = new HashSet<string> { "heart", "laugh", "wow", "sad", "scared", "clap", "fire", "sleepy" };
    private static readonly TimeSpan Shown = TimeSpan.FromSeconds(5);
    private const int MaxShown = 20;

    private sealed class Member(string name, DateTimeOffset now)
    {
        public readonly string Name = name;
        public DateTimeOffset? Since = now; // has to load, since then
    }

    public sealed class Room
    {
        private readonly TimeProvider _clock;
        private readonly Lock _gate = new();
        private readonly Dictionary<Guid, Member> _members = [];
        private Title _title;
        private double _position;
        private DateTimeOffset _at;
        private bool _paused, _running;
        private long _version = 1, _reacted;
        private readonly List<(Reaction What, DateTimeOffset At)> _reactions = [];
        private DateTimeOffset? _empty;
        public string Code { get; }

        internal Room(string code, Title title, double position, bool paused, TimeProvider clock) =>
            (Code, _title, _position, _paused, _clock, _at, _empty) = (code, title, position, paused, clock, clock.GetUtcNow(), clock.GetUtcNow());

        /// <summary>Brings the clock up to now, and starts or stops it. After every change, and before anything is read: patience may have run out.</summary>
        private void Settle(bool changed = false)
        {
            var now = _clock.GetUtcNow();
            if (_running) _position += (now - _at).TotalSeconds;
            _at = now;
            var running = !_paused && _members.Count > 0 && !_members.Values.Any(m => m.Since is { } s && now - s < Patience);
            if (changed || running != _running) _version++;
            _running = running;
        }

        public bool Expired { get { lock (_gate) return _empty is { } since && _clock.GetUtcNow() - since > Empty; } }
        public bool Has(Guid member) { lock (_gate) return _members.ContainsKey(member); }

        public State Now()
        {
            lock (_gate)
            {
                Settle();
                return new(Code, _version, _title.App, _title.InstanceId, _title.ItemId, _title.Name, _paused, _running, Math.Round(_position, 3), [.. _members.Values.Select(m => new MemberOut(m.Name, m.Since is not null))],
                    [.. _reactions.Where(r => _at - r.At < Shown).Select(r => r.What)]);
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
                _members[id] = new(name, _clock.GetUtcNow());
                _empty = null;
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

        /// <summary>What one player did. About another title than the room's it came too late, so it counts for nothing.</summary>
        public void Change(Guid member, Guid instance, int item, bool? paused, double? position, bool? waiting)
        {
            lock (_gate)
            {
                if ((instance, item) != (_title.InstanceId, _title.ItemId) || !_members.TryGetValue(member, out var m)) return;
                Settle();
                if (position is { } p) _position = p;
                if (paused is { } stop) _paused = stop;
                if (waiting is { } w) m.Since = w ? m.Since ?? _clock.GetUtcNow() : null;
                Settle(changed: true);
            }
        }

        /// <summary>WATCH-66. The clock goes on as it was.</summary>
        public void React(Guid member, string what)
        {
            lock (_gate)
            {
                if (!_members.TryGetValue(member, out var m)) return;
                Settle();
                _reactions.RemoveAll(r => _at - r.At >= Shown);
                if (_reactions.Count >= MaxShown) return; // enough to look at
                _reactions.Add((new(++_reacted, m.Name, what), _at));
                _version++;
            }
        }

        /// <summary>Everyone goes to another title, and has to load it. The second to say so, as each player does at the end of an episode, changes nothing.</summary>
        public void Move(Title to, double position)
        {
            lock (_gate)
            {
                if ((to.InstanceId, to.ItemId) == (_title.InstanceId, _title.ItemId)) return;
                (_title, _position, _paused, _running) = (to, position, false, false);
                foreach (var m in _members.Values) m.Since = _clock.GetUtcNow();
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
    public Room? Start(Title title, double position, bool paused)
    {
        if (_rooms.Values.Count(r => !r.Expired) >= MaxRooms) return null;
        var room = new Room(RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 10), title, position, paused, clock);
        return _rooms[room.Code] = room;
    }

    /// <summary>Those with somebody in them.</summary>
    public List<State> Open() => [.. _rooms.Values.Select(r => r.Now()).Where(s => s.Members.Count > 0).OrderBy(s => s.Title, StringComparer.OrdinalIgnoreCase)];
}
