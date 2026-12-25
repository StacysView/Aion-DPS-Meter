using System.Buffers.Binary;

namespace AionDPS.Aion2;

/// <summary>
/// What each change of the own combat power came from (Stacy, 2026-12-25: "the exact combat power of every item, skill, everything"). The game sends the
/// own combat power live in the frame 0x5636 (opcode | power u64 | best ever u64) at the very moment something changes it, behind the stat updates (0x4A36)
/// and skill levels (0x1338, 0x0F38) that caused it: same instant, same capture time. A piece taken off gives two changes, its stats first and its skill
/// levels 50 ms later. Found on Stacy's test of 2026-12-25 16:06 (20 pieces off and on again: the same numbers both ways).
/// Kept in memory only, a bounded list; it leaves the PC only through <see cref="Upload.ForgeUpload.BuildPower"/>, which its own setting (on by default since 1.1.175) rules.
/// Own numbers only: no name of anybody, no chat, no recording.
/// It keeps its own stat table and levels, because it must work in a meter started in the middle of the game too (2026-12-25: Stacy updated, tested his arcana cards at once, and
/// nothing was kept: the character was not known yet). The frames it reads are about the own character only (0x4A36: one id at a time in all 40 recordings of 22 to 25 December).
/// A change with a value the meter never saw before keeps the piece, wing or board it came from and its power, without stats nor levels; with none of these it is left out.
/// </summary>
public sealed class Aion2PowerLog
{
    public const int PowerOpcode = 0x5636, EquipOpcode = 0x1C56, LineOpcode = 0x3256, InventoryOpcode = 0x1B56,
        WingOpcode = 0x95E2, PresetOpcode = 0x90E2, PetLineOpcode = 0x1890;

    /// <summary>One change: stats and skills as id to (before, after); <paramref name="Item"/> the game's id of the piece put on, taken off or changed (0 unknown);
    /// <paramref name="Line"/> a rerolled line: old stat, old skill, new stat, its value, new skill, its level; <paramref name="Source"/> what else the player
    /// changed: 1 and the wing's id, 2 with the kind of preset (1 arcana cards, 2 skills, 6 pet board) and its number, 3 and a pet's two rerolled lines (stat, value, stat, value);
    /// <paramref name="Base"/> what the totals are made of, after the change.</summary>
    public sealed record Change(DateTime At, string Name, int Server, long From, long To, IReadOnlyDictionary<int, int[]> Stats, IReadOnlyDictionary<int, int[]> Skills,
        int Item, int[]? Line, IReadOnlyDictionary<int, int> Base, int[]? Source = null);

    /// <summary>The power together with the whole stat table and the skill levels of the same moment (at each zone load).</summary>
    public sealed record Snapshot(DateTime At, string Name, int Server, long Power, IReadOnlyDictionary<int, int> Stats, IReadOnlyDictionary<int, int>? Skills);

    /// <summary>What a total is made of (ForgeUpload.Totals): sent with every change, so a percent bonus that moves can be worked out.</summary>
    public static readonly IReadOnlyList<int> BaseIds = [317, 19, 31, 33, 425, 52, 307, 426, 104, 318, 427, 116, 312, 428, 128, 429, 133, 430, 193, 196, 199, 197, 255, 432];

    /// <summary>Who plays, as far as known: <paramref name="Sure"/> when the game itself said it, not when it is the character saved from an earlier run. The saved one is
    /// taken only once a skill level of its class went by; until then the changes wait without a name.</summary>
    public readonly record struct Owner(string? Name, int Server, string? Class, bool Sure);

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
        public string Name = ""; // empty: not known yet whose
        public string? Class, Guess; // Guess: the character saved from an earlier run, when the change came
        public int Server, Item;
        public long From, To;
        public Dictionary<int, int[]> Stats = [], Skills = [];
        public int[]? Line, Source;
        public bool Partial; // some of its causes start from an unknown value: they are not told
        public Dictionary<int, int> Base = [];
    }

    private readonly object _gate = new();
    private readonly List<Draft> _changes = [];
    private readonly Dictionary<int, int[]> _stats = [], _skills = [];
    private readonly Dictionary<int, int> _table = [], _levels = [];
    private bool _tableWhole, _levelsWhole, _partial;
    private int _own;
    private string? _class;
    private DateTime _causeAt, _itemAt, _lineAt, _sourceAt, _loadAt;
    private int _item;
    private int[]? _line, _source;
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
            _partial = false;
            _causeAt = at;
        }
    }

    private void Moved(DateTime at, int id, int value, Dictionary<int, int> known, bool whole, Dictionary<int, int[]> causes)
    {
        bool seen = known.TryGetValue(id, out int before);
        known[id] = value;
        if (seen && before == value)
        {
            return;
        }

        At(at);
        if (!seen && !whole)
        {
            _partial = true; // from what to this value: not known
            return;
        }

        causes[id] = causes.TryGetValue(id, out int[]? had) ? [had[0], value] : [before, value];
    }

    /// <summary>The own character's stats that moved (0x4A36: what changed only).</summary>
    public void NoteStats(DateTime at, int entity, IReadOnlyList<(int Id, int Value)> changes)
    {
        lock (_gate)
        {
            _own = entity;
            foreach ((int id, int value) in changes)
            {
                Moved(at, id, value, _table, _tableWhole, _stats);
            }
        }
    }

    /// <summary>A level of an own skill as the game sends it (gear and arcana bonuses included), changed or not; 0 = its points were taken back.
    /// A point put in by hand gives the power first and the skill's level 50 ms later (Stacy's stigma, 2026-12-16, 22 times out of 22; what comes with the power is only the
    /// skill's variant, 16150010 for 16150000): that level goes to the change that still waits for its cause.</summary>
    public void NoteSkill(DateTime at, int id, int level)
    {
        if (id % 10000 != 0 || Protocol.Aion2SkillNames.ClassOf(id) is not { } of)
        {
            return;
        }

        lock (_gate)
        {
            _class = of;
            bool known = _levels.TryGetValue(id, out int before) || _levelsWhole;
            Moved(at, id, level, _levels, _levelsWhole, _skills);
            if (known && before != level && _changes.Count > 0 && _changes[^1] is { Partial: false, Stats.Count: 0, Skills.Count: 0 } late && at - late.At > SameMoment && at - late.At <= SamePiece)
            {
                late.Skills[id] = [before, level];
                _skills.Remove(id);
            }
        }
    }

    /// <summary>The whole skill list of a login: maybe another character, so what waits without a name stays only when it is the same class.</summary>
    public void NoteSkillList(IReadOnlyList<(int Id, int Level)> skills)
    {
        var own = skills.Where(s => s.Id % 10000 == 0 && Protocol.Aion2SkillNames.ClassOf(s.Id) is not null).ToList();
        if (own.Count == 0)
        {
            return;
        }

        lock (_gate)
        {
            _class = Protocol.Aion2SkillNames.ClassOf(own[0].Id);
            _changes.RemoveAll(c => c.Name.Length == 0 && c.Class is not null && c.Class != _class); // no class yet (wings, pet, gear only): Claim decides
            _levels.Clear();
            foreach ((int id, int level) in own)
            {
                _levels[id] = Math.Max(level, _levels.GetValueOrDefault(id));
            }

            _levelsWhole = true;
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

    private bool IsLoading(DateTime at) => at >= _loadAt && at - _loadAt < LoadAfter;

    /// <summary>The whole stat table (0x4936). Behind a zone load it gives the power with everything it is made of; elsewhere an attribute moved, and what differs is a cause.
    /// A table without the main attributes (ids 1 to 6) is a stand-in some places put on: what it leaves out is not known then.</summary>
    public void NoteSheet(DateTime at, Owner owner, IReadOnlyDictionary<int, int> stats, IReadOnlyDictionary<int, int>? skills)
    {
        lock (_gate)
        {
            bool main = stats.Keys.Any(id => id is >= 1 and <= 6);
            if (main && _tableWhole && !IsLoading(at))
            {
                foreach (int id in _table.Keys.Union(stats.Keys).ToList())
                {
                    Moved(at, id, stats.GetValueOrDefault(id), _table, true, _stats);
                }
            }
            else if (main && !IsLoading(at))
            {
                At(at);
                _partial = true;
            }

            _table.Clear();
            foreach ((int id, int value) in stats)
            {
                _table[id] = value;
            }

            _tableWhole = main;
            Claim(owner);
            if (main && _power > 0 && owner is { Sure: true, Name: { } name, Server: > 0 })
            {
                _snapshot = new Snapshot(at, name, owner.Server, _power, stats, skills);
            }
        }
    }

    /// <summary>Gives the changes that wait without a name to <paramref name="owner"/> once it is certain enough; another class's are thrown away.</summary>
    private void Claim(Owner owner)
    {
        if (owner.Name is null || owner.Server <= 0 || !owner.Sure && (_class is null || owner.Class != _class))
        {
            return;
        }

        if (owner.Sure)
        {
            // no skill level went by before the login that names the character (2026-12-25: 20 wings, 2 pet boards and 14 rerolls of a meter started in the middle of the
            // game were thrown away): taken as this character's when it is the saved one too and the power goes on from there
            bool goesOn = _changes.Count > 0 && Math.Abs(_changes[^1].To - _power) <= _power / 20;
            _changes.RemoveAll(c => c.Name.Length == 0 && (c.Class is null
                ? !goesOn || c.Guess != Key(owner)
                : owner.Class is not null && c.Class != owner.Class));
        }

        foreach (Draft c in _changes.Where(c => c.Name.Length == 0))
        {
            (c.Name, c.Server) = (owner.Name, owner.Server);
        }
    }

    /// <summary>Reads the frames this log needs itself: the power, the piece and the changed line.</summary>
    public void Observe(int opcode, ReadOnlySpan<byte> frame, DateTime at, Func<Owner> owner)
    {
        switch (opcode)
        {
            case PowerOpcode when frame.Length == 18:
                NotePower(at, BinaryPrimitives.ReadInt64LittleEndian(frame[2..]), owner);
                break;
            case EquipOpcode when TryReadEquip(frame, out int entity, out int item) && entity == _own:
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
            case WingOpcode when frame.Length == 7 && frame[2] == 3:
                NoteSource(at, [1, BinaryPrimitives.ReadInt32LittleEndian(frame[3..])]);
                break;
            case PresetOpcode when frame.Length == 8:
                NoteSource(at, [2, frame[4], frame[5]]);
                break;
            case PetLineOpcode when frame.Length == 45:
                NoteSource(at,
                [
                    3, BinaryPrimitives.ReadUInt16LittleEndian(frame[9..]), BinaryPrimitives.ReadInt32LittleEndian(frame[11..]),
                    BinaryPrimitives.ReadUInt16LittleEndian(frame[22..]), BinaryPrimitives.ReadInt32LittleEndian(frame[24..]),
                ]);
                break;
        }
    }

    /// <summary>A wing, a preset or a pet's reroll (seen on Stacy's test of 2026-12-25 17:38: 19 wings, 2 pet boards, 13 rerolls, each in the very go of the power).</summary>
    private void NoteSource(DateTime at, int[] source)
    {
        lock (_gate)
        {
            (_source, _sourceAt) = (source, at);
            foreach (Draft c in _changes.Where(c => c.Source is null && at >= c.At && at - c.At <= SameMoment))
            {
                c.Source = source;
            }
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

    private void NotePower(DateTime at, long power, Func<Owner> owner)
    {
        if (power is < 1 or > 100_000_000)
        {
            return;
        }

        Owner who = owner();
        lock (_gate)
        {
            long before = _power;
            _power = power;
            bool caused = at >= _causeAt && at - _causeAt <= SameMoment;
            if (before <= 0 || before == power || IsLoading(at))
            {
                return;
            }

            bool whole = caused && !_partial;
            var change = new Draft
            {
                Partial = caused && _partial,
                At = at, Class = _class, Guess = Key(who), From = before, To = power,
                Stats = whole ? new Dictionary<int, int[]>(_stats) : [],
                Skills = whole ? new Dictionary<int, int[]>(_skills) : [],
                Item = at - _itemAt <= SamePiece && at >= _itemAt ? _item : 0,
                Line = at - _lineAt <= SamePiece && at >= _lineAt ? _line : null,
                Source = at - _sourceAt <= SameMoment && at >= _sourceAt ? _source : null,
                Base = BaseIds.Where(_table.ContainsKey).ToDictionary(id => id, id => _table[id]),
            };
            _stats.Clear();
            _skills.Clear();
            _changes.Add(change);
            if (_changes.Count > MaxKept)
            {
                _changes.RemoveAt(0);
            }

            Claim(who);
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
            _changes.RemoveAll(c => c is { Partial: true, Item: 0, Line: null, Source: null } && now - c.At >= Settled);
            var final = _changes.Where(c => c.Name.Length > 0 && now - c.At >= Settled).ToList();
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

            return (batch.Select(c => new Change(c.At, c.Name, c.Server, c.From, c.To, c.Stats, c.Skills, c.Item, c.Line, c.Base, c.Source)).ToList(), snapshot);
        }
    }

    /// <summary>A batch that did not get through goes back in front, for the next try.</summary>
    public void PutBack(IReadOnlyList<Change> changes, Snapshot? snapshot)
    {
        lock (_gate)
        {
            _changes.InsertRange(0, changes.Select(c => new Draft
            {
                At = c.At, Name = c.Name, Server = c.Server, From = c.From, To = c.To, Class = _class, Stats = new Dictionary<int, int[]>(c.Stats), Skills = new Dictionary<int, int[]>(c.Skills),
                Item = c.Item, Line = c.Line, Source = c.Source, Base = new Dictionary<int, int>(c.Base),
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

    private static string? Key(Owner owner) => owner.Name is null ? null : $"{owner.Name}|{owner.Server}";

    private static string SnapshotKey(Snapshot s) => $"{s.Name}|{s.Server}|{s.Power}|{s.Skills is not null}";
}
