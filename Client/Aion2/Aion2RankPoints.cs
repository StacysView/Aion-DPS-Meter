using System.Buffers.Binary;
using System.IO;
using System.Text.Json;

namespace AionDPS.Aion2;

/// <summary>
/// The Abyss ranking points of the local player (Stacy, 2026-12-08: « comptabiliser les points de classement par heure », then « tout un onglet
/// statistique » : par heure, par jour, par kill, les derniers kills). Read from two frames, found in a recording of 2026-12-08 22:51 against the
/// game's own chat lines (+3,934 then +406):
/// <para>0x73E2: <c>00 | new total u64</c>, sent at every change (gains, and losses too: -900 seen on 2026-12-05);</para>
/// <para>0x3336 (the own character, at each zone load): <c>03 21 F4 CB 1F | total u64</c>, the starting point, so the very first gain counts too.</para>
/// A gain that follows one of the player's own kills (or of their summons) within <see cref="KillGap"/> is that kill's (both gains of that
/// recording came 0.3 s and 1 s after the kill). Every change is kept in a small local file (<see cref="StorePath"/>), per character; a season
/// reset (the total falls by more than half) starts that character's history again. Local only: nothing is sent anywhere.
/// </summary>
public static class Aion2RankPoints
{
    public const int ChangeOpcode = 0x73E2;
    public const int OwnCharacterOpcode = 0x3336;
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);
    public static readonly TimeSpan KillGap = TimeSpan.FromSeconds(6);

    /// <summary>
    /// The game's ranking turns over every hour, but not on the hour: on 2026-12-13 at 16:10 its Abyss ranking said 58:03 left, so at xx:08
    /// (Stacy: « le reset par heure doit être le reset du classement du jeu »). The meter's hours start there too.
    /// </summary>
    public static readonly TimeSpan HourOffset = TimeSpan.FromMinutes(8);

    /// <summary>No single change of the total is this big (a kill brings a few thousand): one that is comes from a wrong starting point - a total
    /// of 0 read at a zone load, then the real total - and would show the whole season's points as one gain (reported on 2026-12-13: « aujourd'hui »
    /// at 57 million, a player's whole total). It only becomes the new starting point.</summary>
    public const long MaxChange = 1_000_000;

    /// <summary>The start of the game's ranking hour that holds <paramref name="at"/>.</summary>
    public static DateTime HourStart(DateTime at)
    {
        DateTime shifted = at - HourOffset;
        return new DateTime(shifted.Year, shifted.Month, shifted.Day, shifted.Hour, 0, 0, at.Kind) + HourOffset;
    }
    private const int MaxKept = 20_000;

    private static readonly byte[] TotalMarker = [0x03, 0x21, 0xF4, 0xCB, 0x1F];
    private static readonly object Gate = new();
    private static readonly List<Gain> Gains = [];
    private static readonly List<(DateTime At, string? Victim, string? VictimClass)> PendingKills = [];
    private static bool _loaded;
    private static long? _total;
    private static long _sessionStart;
    private static DateTime? _windowFrom;
    private static string _character = "";

    /// <summary>One change of the total. <see cref="Kill"/>: it followed one of the player's own kills (victim and class when known).</summary>
    public sealed record Gain(DateTime At, long Delta, long Total, string Character, bool Kill = false, string? Victim = null, string? VictimClass = null);

    /// <summary>What the overlay shows: the change within the running hour (0 once it is over), the time left in it, and the change since the meter started.</summary>
    public readonly record struct State(long Hour, TimeSpan Left, long Session);

    /// <summary>A sum over a span: the points, the kills among them and their points, the losses.</summary>
    public readonly record struct Span(DateTime From, long Points, int Kills, long KillPoints, long Lost);

    /// <summary>Raised after a change was kept (on the capture thread).</summary>
    public static event Action? Changed;

    public static string? PathOverride { get; set; }

    /// <summary>Only the live meter keeps the history on disk (a replay or a self-test must not write into the player's file).</summary>
    public static bool Persist { get; set; }

    public static string StorePath => PathOverride ?? Path.Combine(AppDataFolder.Path, "aion2-rank-points.json");

    /// <summary><paramref name="character"/>: the local player's name as the meter knows it now (the history is kept per character).</summary>
    public static void Note(int opcode, ReadOnlySpan<byte> frame, DateTime at, string? character = null)
    {
        if (opcode == ChangeOpcode && frame.Length >= 11 && frame[2] == 0)
        {
            Change((long)BinaryPrimitives.ReadUInt64LittleEndian(frame[3..]), at, character);
        }
        else if (opcode == OwnCharacterOpcode)
        {
            int i = frame.IndexOf(TotalMarker);
            if (i >= 0 && frame.Length >= i + TotalMarker.Length + 8)
            {
                Baseline((long)BinaryPrimitives.ReadUInt64LittleEndian(frame[(i + TotalMarker.Length)..]), character);
            }
        }
    }

    /// <summary>The local player (or one of their summons) killed a player: the next gain is that kill's. A gain seen just before (the game
    /// may send it first) takes the kill instead.</summary>
    public static void NoteOwnKill(DateTime at, string? victim, string? victimClass)
    {
        bool changed = false;
        lock (Gate)
        {
            EnsureLoaded();
            Gain? last = Gains.Count > 0 ? Gains[^1] : null;
            if (last is { Kill: false, Delta: > 0 } && at >= last.At && at - last.At <= TimeSpan.FromSeconds(1))
            {
                Gains[^1] = last with { Kill = true, Victim = victim, VictimClass = victimClass };
                changed = true;
            }
            else
            {
                PendingKills.RemoveAll(k => at - k.At > KillGap);
                PendingKills.Add((at, victim, victimClass));
            }
        }

        if (changed)
        {
            Save();
            Changed?.Invoke();
        }
    }

    /// <summary>Null until a change was seen: nothing to show before.</summary>
    public static State? Now(DateTime now)
    {
        lock (Gate)
        {
            if (_total is not long total || _windowFrom is null)
            {
                return null;
            }

            // the game's ranking hour (HourOffset): the changes since it began, and the time left in it
            DateTime from = HourStart(now);
            string who = Shown();
            long hour = Gains.Where(g => g.Character == who && g.At >= from && g.At <= now && Counts(g)).Sum(g => g.Delta);
            return new State(hour, from + Window - now, total - _sessionStart);
        }
    }

    /// <summary>The character whose history is shown: the one playing, else the last one kept.</summary>
    public static string Character
    {
        get
        {
            lock (Gate)
            {
                EnsureLoaded();
                return Shown();
            }
        }
    }

    /// <summary>The kept changes of the shown character, oldest first.</summary>
    public static IReadOnlyList<Gain> History()
    {
        lock (Gate)
        {
            EnsureLoaded();
            string who = Shown();
            return Gains.Where(g => g.Character == who).ToList();
        }
    }

    /// <summary>The last <paramref name="count"/> kills, newest first.</summary>
    public static IReadOnlyList<Gain> LastKills(IReadOnlyList<Gain> history, int count) =>
        history.Where(g => g.Kill).Reverse().Take(count).ToList();

    /// <summary>Sum of the changes from <paramref name="from"/> on.</summary>
    public static Span Since(IReadOnlyList<Gain> history, DateTime from) => Sum(from, history.Where(g => g.At >= from));

    /// <summary>The last <paramref name="count"/> hours (or days, <paramref name="days"/>) that saw a change, newest first.</summary>
    public static IReadOnlyList<Span> Buckets(IReadOnlyList<Gain> history, bool days, int count) =>
        history
            .Where(g => g.Delta != 0)
            .GroupBy(g => days ? g.At.Date : HourStart(g.At))
            .OrderByDescending(b => b.Key)
            .Take(count)
            .Select(b => Sum(b.Key, b))
            .ToList();

    public static void Reset()
    {
        lock (Gate)
        {
            _total = null;
            _windowFrom = null;
            _character = "";
            Gains.Clear();
            PendingKills.Clear();
            _loaded = true;
        }
    }

    private static Span Sum(DateTime from, IEnumerable<Gain> gains)
    {
        long points = 0, killPoints = 0, lost = 0;
        int kills = 0;
        foreach (Gain g in gains)
        {
            if (!Counts(g))
            {
                continue; // a wrong starting point kept by an older version
            }

            points += g.Delta;
            if (g.Delta < 0)
            {
                lost -= g.Delta;
            }

            if (g.Kill)
            {
                kills++;
                killPoints += g.Delta;
            }
        }

        return new Span(from, points, kills, killPoints, lost);
    }

    private static string Shown() => _character.Length > 0 ? _character : Gains.Count > 0 ? Gains[^1].Character : "";

    private static bool Plausible(long total) => total is >= 0 and < 1_000_000_000_000;

    private static bool Counts(Gain g) => Math.Abs(g.Delta) <= MaxChange;

    /// <summary>The total as it stands, no gain: a different one than known means another character (or a missed season reset), so the count starts again.</summary>
    private static void Baseline(long total, string? character)
    {
        lock (Gate)
        {
            EnsureLoaded();
            if (!string.IsNullOrEmpty(character))
            {
                _character = character;
            }

            if (Plausible(total) && total > 0 && _total != total)
            {
                _total = _sessionStart = total;
                _windowFrom = null;
            }
        }
    }

    private static void Change(long total, DateTime at, string? character)
    {
        bool kept = false;
        lock (Gate)
        {
            EnsureLoaded();
            if (!string.IsNullOrEmpty(character))
            {
                _character = character;
            }

            if (!Plausible(total))
            {
                return;
            }

            // nothing known yet, or the season's reset (the total falls by more than half): only the new starting point
            bool reset = _total is long before && before - total > 100_000 && total < before / 2;
            bool wrongStart = !reset && _total is long known && Math.Abs(total - known) > MaxChange;
            if (_total is not long previous || reset || wrongStart)
            {
                if (reset)
                {
                    Gains.RemoveAll(g => g.Character == _character);
                    kept = true;
                }

                _total = _sessionStart = total;
                _windowFrom = null;
            }
            else
            {
                if (total == previous)
                {
                    return;
                }

                _windowFrom ??= at; // a change was seen: something to show

                _total = total;
                long delta = total - previous;
                PendingKills.RemoveAll(k => at - k.At > KillGap || k.At > at + TimeSpan.FromSeconds(1));
                if (delta > 0 && PendingKills.Count > 0)
                {
                    var kill = PendingKills[0];
                    PendingKills.RemoveAt(0);
                    Gains.Add(new Gain(at, delta, total, _character, true, kill.Victim, kill.VictimClass));
                }
                else
                {
                    Gains.Add(new Gain(at, delta, total, _character));
                }

                if (Gains.Count > MaxKept)
                {
                    Gains.RemoveRange(0, Gains.Count - MaxKept);
                }

                kept = true;
            }
        }

        if (kept)
        {
            Save();
            Changed?.Invoke();
        }
    }

    private static void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        if (!Persist)
        {
            return;
        }

        try
        {
            if (File.Exists(StorePath) && JsonSerializer.Deserialize<List<Gain>>(File.ReadAllText(StorePath)) is { } saved)
            {
                Gains.AddRange(saved.Where(g => g is not null && g.Character is not null));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            // a damaged file: start empty, it is rewritten at the next change
        }
    }

    private static void Save()
    {
        if (!Persist)
        {
            return;
        }

        try
        {
            string json;
            lock (Gate)
            {
                json = JsonSerializer.Serialize(Gains);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            string temp = StorePath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, StorePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // tried again at the next change
        }
    }
}
