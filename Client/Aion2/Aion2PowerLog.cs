using System.Buffers.Binary;

namespace AionDPS.Aion2;

/// <summary>
/// What each change of the own combat power came from (Stacy, 2026-12-25: "the exact combat power of every item, skill, everything"). The game sends the
/// own combat power live in the frame 0x5636 (opcode | power u64 | best ever u64) at the very moment something changes it, behind the stat updates (0x4A36)
/// and skill levels (0x1338, 0x0F38) that caused it: same instant, same capture time. A piece taken off gives two changes, its stats first and its skill
/// levels 50 ms later. Found on Stacy's test of 2026-12-25 16:06 (20 pieces off and on again: the same numbers both ways).
/// Kept in memory only, a bounded list; it leaves the PC only through <see cref="Upload.ForgeUpload.BuildPower"/>, which its own setting (off by default) rules.
/// Own numbers only: no name of anybody, no chat, no recording.
/// </summary>
public sealed class Aion2PowerLog
{
    public const int PowerOpcode = 0x5636, EquipOpcode = 0x1C56, LineOpcode = 0x3256, InventoryOpcode = 0x1B56;

    /// <summary>One change: stats and skills as id to (before, after); <paramref name="Item"/> the game's id of the piece put on, taken off or changed (0 unknown);
    /// <paramref name="Line"/> a rerolled line: old stat, old skill, new stat, its value, new skill, its level; <paramref name="Base"/> what the totals are made of, after the change.</summary>
    public sealed record Change(DateTime At, string Name, int Server, long From, long To, IReadOnlyDictionary<int, int[]> Stats, IReadOnlyDictionary<int, int[]> Skills,
        int Item, int[]? Line, IReadOnlyDictionary<int, int> Base);

    /// <summary>The power together with the whole stat table and the skill levels of the same moment (at each zone load).</summary>
    public sealed record Snapshot(DateTime At, string Name, int Server, long Power, IReadOnlyDictionary<int, int> Stats, IReadOnlyDictionary<int, int>? Skills);

    /// <summary>What a total is made of (ForgeUpload.Totals): sent with every change, so a percent bonus that moves can be worked out.</summary>
    public static readonly IReadOnlyList<int> BaseIds = [317, 19, 31, 33, 425, 52, 307, 426, 104, 318, 427, 116, 312, 428, 128, 429, 133, 430, 193, 196, 199, 197, 255, 432];

    /// <summary>Causes and power arrive in one go; 12 ms covers a frame cut over two segments.</summary>
    private static readonly TimeSpan SameMoment = TimeSpan.FromMilliseconds(12);

    /// <summary>The piece's own frame comes with the stats or with the skill levels 50 ms later.</summary>
    private static readonly TimeSpan SamePiece = TimeSpan.FromMilliseconds(120);

    /// <summary>A zone load takes the power down and up again in three steps, 4 to 7 s BEFORE the own character's frame 0x3336 (134 loads of 22 to 25 December): what stands
    /// this close before one, or right behind it, is no change.</summary>
    private static readonly TimeSpan LoadBefore = TimeSpan.FromSeconds(15), LoadAfter = TimeSpan.FromSeconds(3);

    /// <summary>A change is final (no load behind it any more) after this.</summary>
    public static readonly TimeSpan Settled = TimeSpan.FromSeconds(20);

    private const int MaxKept = 240;

    private sealed class Draft
    {
        public DateTime At;
        public string Name = "";
        public int Server, Item;
        public long From, To;
        public Dictionary<int, int[]> Stats = [], Skills = [];
        public int[]? Line;
        public Dictionary<int, int> Base = [];
    }

    private readonly object _gate = new();
    private readonly List<Draft> _changes = [];
    private readonly Dictionary<int, int[]> _stats = [], _skills = [];
    private DateTime _causeAt, _itemAt, _lineAt, _loadAt;
    private int _item;
    private int[]? _line;
    private long _power;
    private Snapshot? _snapshot;
    private string? _snapshotTaken;

    /// <summary>The own combat power as the game last sent it, 0 before that.</summary>
    public long Power
    {
        get
        {
            lock (_gate)
            {
                return _power;
            }
        }
    }

    private void At(DateTime at)
    {
        if (at - _causeAt > SameMoment || at < _causeAt)
        {
            _stats.Clear();
            _skills.Clear();
            _causeAt = at;
        }
    }

    /// <summary>A stat of the own character moved (0x4A36, or a whole table outside a zone load).</summary>
    public void NoteStat(DateTime at, int id, int before, int after)
    {
        lock (_gate)
        {
            At(at);
            _stats[id] = _stats.TryGetValue(id, out int[]? had) ? [had[0], after] : [before, after];
        }
    }

    /// <summary>A skill of the own character changed its level (gear and arcana bonuses included).</summary>
    public void NoteSkill(DateTime at, int id, int before, int after)
    {
        lock (_gate)
        {
            At(at);
            _skills[id] = _skills.TryGetValue(id, out int[]? had) ? [had[0], after] : [before, after];
        }
    }

    /// <summary>The own character's frame of a zone load: the steps the power took just before it are no changes.</summary>
    public void NoteLoad(DateTime at)
    {
        lock (_gate)
        {
            _loadAt = at;
            _changes.RemoveAll(c => at - c.At < LoadBefore);
        }
    }

    /// <summary>True right behind a zone load.</summary>
    public bool IsLoading(DateTime at)
    {
        lock (_gate)
        {
            return at >= _loadAt && at - _loadAt < LoadAfter;
        }
    }

    /// <summary>The whole stat table of a zone load, with the power of that moment.</summary>
    public void NoteSheet(DateTime at, string? name, int server, IReadOnlyDictionary<int, int> stats, IReadOnlyDictionary<int, int>? skills)
    {
        lock (_gate)
        {
            if (_power > 0 && name is not null && server > 0)
            {
                _snapshot = new Snapshot(at, name, server, _power, stats, skills);
            }
        }
    }

    /// <summary>Reads the frames this log needs itself: the power, the piece and the changed line. <paramref name="table"/> is the own stat table as it stands now.</summary>
    public void Observe(int opcode, ReadOnlySpan<byte> frame, DateTime at, Func<int, bool> isOwn, Func<(string? Name, int Server)> owner, Func<IReadOnlyDictionary<int, int>?> table)
    {
        switch (opcode)
        {
            case PowerOpcode when frame.Length == 18:
                NotePower(at, BinaryPrimitives.ReadInt64LittleEndian(frame[2..]), owner, table);
                break;
            case EquipOpcode when TryReadEquip(frame, out int entity, out int item) && isOwn(entity):
                NoteItem(at, item);
                break;
            case InventoryOpcode when frame.Length >= 17 && frame[2] == 1 && frame[3] == 1 && frame[4] == 1:
                NoteItem(at, BinaryPrimitives.ReadInt32LittleEndian(frame[13..]));
                break;
            case LineOpcode when frame.Length == 30 && frame[2] == 0 && frame[3] == 0:
                NoteLine(at,
                [
                    BinaryPrimitives.ReadUInt16LittleEndian(frame[12..]), BinaryPrimitives.ReadInt32LittleEndian(frame[14..]),
                    BinaryPrimitives.ReadUInt16LittleEndian(frame[19..]), BinaryPrimitives.ReadInt32LittleEndian(frame[21..]),
                    BinaryPrimitives.ReadInt32LittleEndian(frame[25..]), frame[29],
                ]);
                break;
        }
    }

    /// <summary>0x1C56: opcode | entity varint | item level u32 | count | slot | item id u32 (0 when put on: the piece stands 22 bytes further) | ...</summary>
    public static bool TryReadEquip(ReadOnlySpan<byte> frame, out int entity, out int item)
    {
        entity = item = 0;
        int p = 2, shift = 0;
        while (p < frame.Length && shift < 28)
        {
            byte b = frame[p++];
            entity |= (b & 0x7F) << shift;
            shift += 7;
            if ((b & 0x80) == 0)
            {
                break;
            }
        }

        p += 6;
        if (p + 26 > frame.Length)
        {
            return false;
        }

        item = BinaryPrimitives.ReadInt32LittleEndian(frame[p..]);
        if (item == 0)
        {
            item = BinaryPrimitives.ReadInt32LittleEndian(frame[(p + 22)..]);
        }

        return item > 0;
    }

    private void NotePower(DateTime at, long power, Func<(string? Name, int Server)> owner, Func<IReadOnlyDictionary<int, int>?> table)
    {
        if (power is < 1 or > 100_000_000)
        {
            return;
        }

        (string? name, int server) = owner();
        var now = table();
        lock (_gate)
        {
            long before = _power;
            _power = power;
            if (before <= 0 || before == power || name is null || server <= 0 || now is null || at >= _loadAt && at - _loadAt < LoadAfter)
            {
                return;
            }

            bool caused = at >= _causeAt && at - _causeAt <= SameMoment;
            var change = new Draft
            {
                At = at, Name = name, Server = server, From = before, To = power,
                Stats = caused ? new Dictionary<int, int[]>(_stats) : [],
                Skills = caused ? new Dictionary<int, int[]>(_skills) : [],
                Item = at - _itemAt <= SamePiece && at >= _itemAt ? _item : 0,
                Line = at - _lineAt <= SamePiece && at >= _lineAt ? _line : null,
                Base = BaseIds.Where(now.ContainsKey).ToDictionary(id => id, id => now[id]),
            };
            _stats.Clear();
            _skills.Clear();
            _changes.Add(change);
            if (_changes.Count > MaxKept)
            {
                _changes.RemoveAt(0);
            }
        }
    }

    private void NoteItem(DateTime at, int item)
    {
        if (item is < 100_000_000 or > 999_999_999)
        {
            return;
        }

        lock (_gate)
        {
            (_item, _itemAt) = (item, at);
            foreach (Draft c in _changes.Where(c => c.Item == 0 && at >= c.At && at - c.At <= SamePiece))
            {
                c.Item = item;
            }
        }
    }

    private void NoteLine(DateTime at, int[] line)
    {
        lock (_gate)
        {
            (_line, _lineAt) = (line, at);
            foreach (Draft c in _changes.Where(c => c.Line is null && at >= c.At && at - c.At <= SamePiece))
            {
                c.Line = line;
            }
        }
    }

    /// <summary>Forgets everything not sent yet (the setting is off); the power itself stays known.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _changes.Clear();
            _snapshot = null;
        }
    }

    /// <summary>The changes to send now, one character's at a time and at most <paramref name="max"/>, with the snapshot when it says something new; null while there is nothing
    /// or the player is still at it (waits for <paramref name="quiet"/> without a change, or for a full batch). What it returns is taken out: see <see cref="PutBack"/>.</summary>
    public (IReadOnlyList<Change> Changes, Snapshot? Snapshot)? Take(DateTime now, TimeSpan quiet, int max = 50)
    {
        lock (_gate)
        {
            var final = _changes.Where(c => now - c.At >= Settled).ToList();
            bool still = _changes.Count > 0 && now - _changes[^1].At < quiet;
            if (still && final.Count < max)
            {
                return null;
            }

            Snapshot? snapshot = _snapshot is { } s && now - s.At >= Settled && SnapshotKey(s) != _snapshotTaken ? s : null;
            if (final.Count == 0 && snapshot is null)
            {
                return null;
            }

            string name = final.Count > 0 ? final[0].Name : snapshot!.Name;
            int server = final.Count > 0 ? final[0].Server : snapshot!.Server;
            var batch = final.Where(c => c.Name == name && c.Server == server).Take(max).ToList();
            _changes.RemoveAll(batch.Contains);
            if (snapshot is not null && (snapshot.Name != name || snapshot.Server != server))
            {
                snapshot = null; // goes with the next batch, its own character's
            }

            if (snapshot is not null)
            {
                _snapshotTaken = SnapshotKey(snapshot);
            }

            return (batch.Select(c => new Change(c.At, c.Name, c.Server, c.From, c.To, c.Stats, c.Skills, c.Item, c.Line, c.Base)).ToList(), snapshot);
        }
    }

    /// <summary>A batch that did not get through goes back in front, for the next try.</summary>
    public void PutBack(IReadOnlyList<Change> changes, Snapshot? snapshot)
    {
        lock (_gate)
        {
            _changes.InsertRange(0, changes.Select(c => new Draft
            {
                At = c.At, Name = c.Name, Server = c.Server, From = c.From, To = c.To, Stats = new Dictionary<int, int[]>(c.Stats), Skills = new Dictionary<int, int[]>(c.Skills),
                Item = c.Item, Line = c.Line, Base = new Dictionary<int, int>(c.Base),
            }));
            if (_changes.Count > MaxKept)
            {
                _changes.RemoveRange(0, _changes.Count - MaxKept);
            }

            if (snapshot is not null)
            {
                _snapshotTaken = null;
            }
        }
    }

    private static string SnapshotKey(Snapshot s) => $"{s.Name}|{s.Server}|{s.Power}|{s.Skills is not null}";
}
