// Ported from SkeeveTV's Aion 2 DPS meter (SkeeveAN on GitHub, MIT licence, https://github.com/SkeeveAN/Aion-DPS-Meter) - Client/Aion2/Aion2Tickets.cs at d574db2f.
// Frame layouts, ticket table and reset rules are his work; adapted for this fork's "Recap du jour" window.

using System.Buffers.Binary;
using System.IO;
using System.Text.Json;

namespace AionDPS.Aion2;

/// <summary>One counted thing of the account-status frames: the game calls them contents tickets. Entry counts, reward counts, boss kill counts,
/// access times and the Odyle energy ("loot energy") are all tickets with an id (assets/aion2/tickets/tickets.json, built by
/// Tools/aion2-dat/build_tickets.py: the names are the game's own texts in every language).</summary>
public sealed record TicketDef(
    int Id, string Internal, IReadOnlyDictionary<string, string> Names, int Max, int SubscribeMax, bool PerServer, bool IsTime,
    string? DailyAt, int DailyCount, string? WeeklyAt, int WeeklyCount, DayOfWeek WeeklyDay, IReadOnlyDictionary<string, string>? ShortNames = null)
{
    public string NameIn(string language) => Names.GetValueOrDefault(language) ?? Names.GetValueOrDefault("en") ?? "#" + Id;

    /// <summary>The short name of the content ("Albtraum", "Täglicher Dungeon: Mysteriöser Riss"); the full name where there is none.</summary>
    public string ShortIn(string language) => ShortNames?.GetValueOrDefault(language) ?? ShortNames?.GetValueOrDefault("en") ?? NameIn(language);
}

/// <summary>What the game reports for one ticket: how many are left, the bonus (Odyle energy: the part from stones), the time left in milliseconds
/// (access-time tickets), and for the lower Abyss the time from recharges (« Temps d'utilisation rechargé », the game counts it apart and uses it once the
/// basic one is gone; -1 = not read yet). A field the frame leaves out is zero.</summary>
public readonly record struct TicketValue(int Count, int Bonus, long TimeMs, long ExtraMs = 0);

/// <summary>One entry of a frame.</summary>
public readonly record struct TicketReading(int Id, TicketValue Value);

/// <summary>What was last seen of one character's tickets.</summary>
public sealed record TicketCharacter(string Name, int ServerId, DateTime SavedAt, IReadOnlyDictionary<int, TicketValue> Tickets, int Level = 0, int ClassCode = 0);

/// <summary>
/// The tickets of the characters (Tools > Checklist; no overlay). The server sends them twice:
/// <list type="bullet">
/// <item><c>0x0b61</c> at login (within 0.1 s of the login record 0x2036, a few seconds <i>before</i> the character record names the character):
/// <c>n (u8) | n x (mask u8 | id u32 | fields)</c>;</item>
/// <item><c>0x0c61</c> for a change: <c>flag u8 | mask u8 | id u32 | fields | reason u8 | (flag 1: gained u32)</c>; reason 2 = the regular refill,
/// 3 = something was used, 1 = something was gained (the Odyle bonus: 630 -> 640 comes with 10).</item>
/// </list>
/// The fields are chosen by the mask: bit 1 = time left (u64 ms), bit 4 = count (varint), bit 8 = bonus (varint); a field that is not there is zero.
/// Verified on 25 login lists and 56 changes of the debug recordings of 2026-10-10 to 13: every frame reads to its last byte, the caps in the lists
/// are the table's caps (28 keys, 35 boss kills, 14 and 7 reward counts, 540 of 560 Odyle energy).
/// The last list of every character is kept in %AppData%\Aion DPS Meter (Stacy)\aion2-tickets.json (local only, never sent anywhere).
/// </summary>
public static class Aion2Tickets
{
    public const int OdyleId = 60000001;

    /// <summary>The kills of Ludra left this week: "[Sanctuary] Abyssal Forge Final Boss Kill Count", 1 every Wednesday. The game sends the change at the
    /// kill (capture of 2026-11-20 22:18:39: 90000002 = 0, reason 3).</summary>
    public const int LudraId = 90000002;

    /// <summary>The access time of the lower Abyss: the basic time and the recharged one.</summary>
    public const int AbyssTimeId = 3;

    /// <summary>The basic Odyle energy grows by itself: 15 every 3 hours, at 01:00, 04:00 ... on the server's clock (23:00, 02:00 ... in Belgium in winter). Measured on
    /// nine recordings of October to December 2026 (the change frame comes within 40 s of the hour) and on the game's tooltip of 2026-12-21 21:42 (next in 1 h 17).
    /// The Global guides give the same 15 without the membership, which only raises the cap.</summary>
    public const int OdylePerRefill = 15;
    private const int OdyleEveryHours = 3;

    /// <summary>The next refill of the basic Odyle energy after <paramref name="now"/> (local time).</summary>
    public static DateTime NextOdyleRefill(DateTime now)
    {
        DateTime server = ServerTime.FromLocal(now);
        DateTime at = server.Date.AddHours(1);
        while (at <= server)
        {
            at = at.AddHours(OdyleEveryHours);
        }

        return ServerTime.ToLocal(at);
    }

    /// <summary>The basic energy now, from what was read at <paramref name="seenAt"/> (local time) and the refills since, up to the cap.</summary>
    public static int ExpectedOdyle(int count, DateTime seenAt, DateTime now, int cap)
    {
        if (count >= cap || now <= seenAt)
        {
            return count;
        }

        DateTime first = ServerTime.FromLocal(NextOdyleRefill(seenAt));
        DateTime server = ServerTime.FromLocal(now);
        long refills = first > server ? 0 : 1 + (long)((server - first).TotalHours / OdyleEveryHours);
        return (int)Math.Min(cap, count + refills * OdylePerRefill);
    }

    /// <summary>When the basic energy reaches the cap if nothing is spent; null = it is full.</summary>
    public static DateTime? OdyleFullAt(int count, DateTime now, int cap)
    {
        if (count >= cap)
        {
            return null;
        }

        int refills = (cap - count + OdylePerRefill - 1) / OdylePerRefill;
        return ServerTime.ToLocal(ServerTime.FromLocal(NextOdyleRefill(now)).AddHours((refills - 1) * OdyleEveryHours));
    }

    /// <summary>The character level a counter starts at (what the client's ContentsUnlock table says; below it nothing is counted or collected).
    /// Shugo Festival: the quest of level 13 ("Erscheinung im Rauch" / "Verspätete Verfolgung"); the Odyle energy: the level 22 story quest
    /// ("Handelsgilde Brisenwind" / "Der Daeva, der im Traum verweilte"), here taken as level 22; the daily dungeon 30; Nightmare, Ascension rite,
    /// Dimensional Invasion and the Abyss 45.</summary>
    private static readonly Dictionary<int, int> UnlockLevels = new()
    {
        [1] = 13, [7] = 13, [OdyleId] = 22, [101] = 30, [4] = 45, [8] = 45, [80000001] = 45, [3] = 45, [LudraId] = 45, [CorridorKeysId] = 45,
    };

    /// <summary>The level the counter needs; 0 = no known limit.</summary>
    public static int UnlockLevel(int ticketId) => UnlockLevels.GetValueOrDefault(ticketId);

    /// <summary>True when the character's level is known and below what the counter needs (a character seen before levels were saved counts as unlocked).</summary>
    public static bool IsLocked(TicketCharacter character, int ticketId) => character.Level > 0 && UnlockLevel(ticketId) > character.Level;

    /// <summary>
    /// The keys of the Abyss Corridor (Stacy, 2026-12-22, his recording): the game's ticket 208, one per chest. A siege of the artifacts (Thursday and Saturday
    /// evening) earns 2 per corridor captured and 1 per corridor lost, and the game hands them out only when the character enters the Abyss: until then the login
    /// list says 0. The time field is ours: the start of the next siege (ms since 1970, from <see cref="TryParseCorridorSiege"/>), up to which the count holds.
    /// </summary>
    public const int CorridorKeysId = 208;

    /// <summary>The start of the next artifact siege after <paramref name="now"/> (local time, EU servers): Thursday and Saturday 21:10. Only for what the game has not told yet.</summary>
    public static DateTime NextSiege(DateTime now)
    {
        DateTime d = now.Date.AddHours(21).AddMinutes(10);
        while (d <= now || d.DayOfWeek is not (DayOfWeek.Thursday or DayOfWeek.Saturday))
        {
            d = d.AddDays(1);
        }

        return d;
    }

    /// <summary>The corridor keys the character holds; null = a siege's keys are still to be collected (the character has not entered the Abyss since).</summary>
    public static int? CorridorKeys(TicketCharacter character, DateTime now)
    {
        if (!character.Tickets.TryGetValue(CorridorKeysId, out TicketValue keys))
        {
            return null;
        }

        // keys in hand whose siege is not known (they were there at the login): good up to the first siege after that reading
        DateTime? until = keys.TimeMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(keys.TimeMs).LocalDateTime
            : keys.Count > 0 ? NextSiege(character.SavedAt.ToLocalTime()) : null;
        return until is { } end && now < end ? keys.Count : null;
    }

    /// <summary>The frame <c>0x05e3</c> (at every entry of the lower Abyss, after the keys were handed out; read after SkeeveTV's corridor holders, MIT): <c>u8 | 1001 u32 | 2 bytes |
    /// end of the last siege (ms) | start of the next one (ms) | n u8 | n x 17 bytes</c>. The frame must read to its last byte.</summary>
    public static bool TryParseCorridorSiege(ReadOnlySpan<byte> frame, out long nextSiegeMs)
    {
        nextSiegeMs = 0;
        const int Head = 25;
        if (frame.Length <= Head || BinaryPrimitives.ReadUInt32LittleEndian(frame[3..]) != 1001 || frame.Length != Head + 1 + 17 * frame[Head])
        {
            return false;
        }

        nextSiegeMs = BinaryPrimitives.ReadInt64LittleEndian(frame[17..]);
        return true;
    }

    /// <summary>The character entered the Abyss: the count of its corridor keys is now the true one, up to the next siege.</summary>
    public static void NoteCorridorSiege(long nextSiegeMs, DateTime at)
    {
        long ms = new DateTimeOffset(at.ToUniversalTime()).ToUnixTimeMilliseconds();
        if (nextSiegeMs <= ms || nextSiegeMs > ms + 8L * 86_400_000)
        {
            return;
        }

        TicketValue keys = default;
        lock (Gate)
        {
            IReadOnlyDictionary<int, TicketValue>? tickets = _awaitingName ? _pending : _current is { } name && Characters.TryGetValue(name, out TicketCharacter? who) ? who.Tickets : null;
            tickets?.TryGetValue(CorridorKeysId, out keys);
        }

        ReceiveUpdate(new TicketReading(CorridorKeysId, keys with { TimeMs = nextSiegeMs }), at);
    }

    /// <summary>The Quai premium membership as a ticket of our own: the time field holds the end of the membership as milliseconds since 1970 (0 = none). The id is no game id.</summary>
    public const int PremiumId = 99000002;

    /// <summary>The mandatory daily tasks ("Missions" of the journal: five a day) as a ticket of our own: count = handed in, bonus = taken. The id is no game id.</summary>
    public const int MissionsId = 99000001;
    public const int MissionsPerDay = 5;

    /// <summary>The quests a character can hold at once: a quest list head above it is no head (SkeeveTV 1.3.1).</summary>
    public const int MaxTakenMissions = 20;

    /// <summary>The weekly purchase of Odyle energy in the Brisenwind trade guild (limit 20 a week per character) as a ticket of our own: count = bought, time = the
    /// game's reset time (ms since 1970; an older one means the week is over). The id is no game id; the game's own counter id is <see cref="ShopOdyleCounter"/>.</summary>
    public const int ShopOdyleId = 99000003;
    public const int ShopOdyleCounter = 100134;
    public const int ShopOdyleMax = 20;

    /// <summary>Since 11 November 2026 the game counts the two lines of the Odyle energy in the shop apart (capture of that day: one purchase of each
    /// sent counter 1209 then 1210, reset Wednesday 08:00 Belgian time). Which line is which is taken from the order of the shop and of the purchases
    /// (character line first), not proven: the ids below are ours, the game's are <see cref="ShopOdyleCharCounter"/> and <see cref="ShopOdyleServerCounter"/>.</summary>
    public const int ShopOdyleCharId = 99000004;
    public const int ShopOdyleServerId = 99000005;
    public const int ShopOdyleCharCounter = 1209;
    public const int ShopOdyleServerCounter = 1210;

    /// <summary>Season 2 (16 December 2026) gave the two lines new counters; 1209 and 1210 are no longer sent, so the Recap stood still. Proven on Stacy's
    /// recording of 2026-12-23: 11:56:08 100339 = 4 (per character), 11:56:11 100340 = 16 (per server), both 0 in the login list before and 4 / 16 in the one after.</summary>
    public const int ShopOdyleCharCounterS2 = 100339;
    public const int ShopOdyleServerCounterS2 = 100340;
    public const int ShopOdyleCharMax = 4;
    public const int ShopOdyleServerMax = 16;
    public const int MaxCharacters = 40;

    /// <summary>The two weekly conversions of Odyle energy in the Transmutation (recipe 31070001 / 32070001 = 16 a week per server, 31070002 / 32070002 = 4 a week
    /// per character; Elyos / Asmodians), after SkeeveTV's Aion2Tickets (MIT, origin/main of 2026-12-10). Ids of our own (Skeeve's 99000005/6 are taken here);
    /// the time is the next weekly reset in ms, as for the shop lines. Checked on Stacy's recordings: 2026-12-09 12:31 (login list, 60 + 90 entries, x4 at 4)
    /// and 2026-12-11 14:49 (2 converted: per server 10 -> 12, as the game's window said).</summary>
    public const int ConvertServerId = 99000105;
    public const int ConvertCharacterId = 99000106;
    public const int ConvertServerMax = 16;
    public const int ConvertCharacterMax = 4;

    /// <summary>The purchase counters of shop goods (after SkeeveTV, MIT): <c>0x038c</c> after a purchase (<c>00 06 | u32 | n (u8) | n x (goods id u32, amount of this purchase u32)</c>, added up)
    /// and <c>0x018c</c> when the shop opens (<c>00 00 | u24 | n (u8) | n x (goods id, bought) | server time u64</c>). The 12 Verteron scrolls bought in one go gave 133019901 = 12.</summary>
    public static bool TryParseGoodsCounters(ReadOnlySpan<byte> frame, out List<(uint Goods, int Bought)> list)
    {
        list = new List<(uint, int)>();
        int countAt;
        int first;
        int tail;
        if (frame.Length >= 2 && frame[0] == 0x03 && frame[1] == 0x8c)
        {
            countAt = 8;
            first = 9;
            tail = 0;
        }
        else if (frame.Length >= 2 && frame[0] == 0x01 && frame[1] == 0x8c)
        {
            countAt = 7;
            first = 8;
            tail = 8;
        }
        else
        {
            return false;
        }

        if (frame.Length <= countAt)
        {
            return false;
        }

        int n = frame[countAt];
        if (n == 0 || n > 60 || frame.Length != first + 8 * n + tail)
        {
            return false;
        }

        for (int i = 0; i < n; i++)
        {
            ReadOnlySpan<byte> entry = frame.Slice(first + 8 * i, 8);
            uint bought = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
            if (bought > 100_000)
            {
                list.Clear();
                return false;
            }

            list.Add((BinaryPrimitives.ReadUInt32LittleEndian(entry), (int)bought));
        }

        return true;
    }

    /// <summary>The conversion counters: <c>0x8f8d</c> (all at the login: <c>00 00 | 2 bytes | n varint | n x (recipe u32, count per server u32) | m varint | m x (recipe u32,
    /// count per character u32)</c>) and <c>0x8b8d</c> (after a conversion: <c>00 00 | n varint | n x (recipe u32 | 26 bytes | per server u32 | per character u32)</c>).
    /// Each frame must read to its last byte; Elyos and Asmodians each have their own recipe, the larger count wins.</summary>
    public static bool TryParseConversionCounters(ReadOnlySpan<byte> frame, DateTime now, out List<TicketReading> readings)
    {
        readings = new List<TicketReading>();
        if (frame.Length < 5 || (frame[0] != 0x8f && frame[0] != 0x8b) || frame[1] != 0x8d || frame[2] != 0 || frame[3] != 0)
        {
            return false;
        }

        bool full = frame[0] == 0x8f;
        int at = full ? 6 : 4;
        int server = -1;
        int character = -1;
        void Note(uint recipe, uint count, bool perServer)
        {
            if (count > 1000)
            {
                return;
            }

            if (perServer && recipe is 31070001 or 32070001)
            {
                server = Math.Max(server, (int)count);
            }
            else if (!perServer && recipe is 31070002 or 32070002)
            {
                character = Math.Max(character, (int)count);
            }
        }

        if (full)
        {
            for (int list = 0; list < 2; list++)
            {
                if (!TryReadVarint(frame, ref at, out long n) || n > 4096 || at + 8 * n > frame.Length)
                {
                    return false;
                }

                for (int i = 0; i < n; i++, at += 8)
                {
                    Note(BinaryPrimitives.ReadUInt32LittleEndian(frame[at..]), BinaryPrimitives.ReadUInt32LittleEndian(frame[(at + 4)..]), list == 0);
                }
            }

            if (at != frame.Length)
            {
                return false;
            }
        }
        else
        {
            if (!TryReadVarint(frame, ref at, out long n) || n > 4096 || at + 38 * n != frame.Length)
            {
                return false;
            }

            for (int i = 0; i < n; i++, at += 38)
            {
                uint recipe = BinaryPrimitives.ReadUInt32LittleEndian(frame[at..]);
                Note(recipe, BinaryPrimitives.ReadUInt32LittleEndian(frame[(at + 30)..]), true);
                Note(recipe, BinaryPrimitives.ReadUInt32LittleEndian(frame[(at + 34)..]), false);
            }
        }

        long reset = new DateTimeOffset(ChecklistManual.LastWeeklyReset(now).AddDays(7)).ToUnixTimeMilliseconds();
        if (server >= 0)
        {
            readings.Add(new TicketReading(ConvertServerId, new TicketValue(server, 0, reset)));
        }

        if (character >= 0)
        {
            readings.Add(new TicketReading(ConvertCharacterId, new TicketValue(character, 0, reset)));
        }

        return readings.Count > 0;
    }

    private sealed class Saved
    {
        public List<SavedCharacter> Characters { get; set; } = new();
    }

    private sealed class SavedCharacter
    {
        public string Name { get; set; } = "";
        public int ServerId { get; set; }
        public long SavedMs { get; set; }
        public int Level { get; set; }
        public int ClassCode { get; set; }
        public Dictionary<int, long[]> Tickets { get; set; } = new();
    }

    private static readonly object Gate = new();
    private static List<TicketDef>? _catalog;
    private static readonly Dictionary<string, TicketCharacter> Characters = new(StringComparer.Ordinal);
    private static string? _current;
    private static bool _awaitingName;
    private static Dictionary<int, TicketValue>? _pending;
    private static DateTime _pendingAt;
    private static bool _persist;
    private static bool _dirty;
    private static DateTime _savedAt = DateTime.MinValue;

    /// <summary>Raised (on the capturing thread) when a frame changed what is known.</summary>
    public static event Action? Changed;

    public static string StorePath => Path.Combine(Path.GetDirectoryName(Aion2CharacterStore.DefaultPath)!, "aion2-tickets.json");

    public static IReadOnlyList<TicketDef> Catalog
    {
        get
        {
            lock (Gate)
            {
                return _catalog ??= LoadCatalog();
            }
        }
    }

    public static TicketDef? Find(int id) => Catalog.FirstOrDefault(t => t.Id == id);

    /// <summary>The meter (not the replay tools) keeps the characters in a file between two starts.</summary>
    public static void EnablePersistence()
    {
        lock (Gate)
        {
            _persist = true;
            Load();
        }
    }

    /// <summary>The characters seen so far, the one logged in last first.</summary>
    public static IReadOnlyList<TicketCharacter> Snapshot()
    {
        lock (Gate)
        {
            return Characters.Values.OrderByDescending(c => c.SavedAt).ToList();
        }
    }

    /// <summary>The name of the character logged in now (null until the game named one).</summary>
    public static string? CurrentName
    {
        get
        {
            lock (Gate)
            {
                return _current;
            }
        }
    }

    /// <summary>Removes one character from the list (Stacy, 2026-12-05: « pouvoir supprimer des personnages »): a deleted or old alt.
    /// Logging in with it again brings it back.</summary>
    public static void Forget(string name)
    {
        lock (Gate)
        {
            if (!Characters.Remove(name))
            {
                return;
            }

            _dirty = true;
        }

        Flush(force: true);
        Changed?.Invoke();
    }

    /// <summary>Forget everything (a test, a replay).</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            Characters.Clear();
            _current = null;
            _awaitingName = false;
            _pending = null;
            _dirty = false;
        }
    }

    // ---- frames ----

    /// <summary>The login list <c>0x0b61</c>. The frame (opcode included) must read to its last byte.</summary>
    public static bool TryParseList(ReadOnlySpan<byte> frame, out List<TicketReading> entries)
    {
        entries = new List<TicketReading>();
        if (frame.Length < 3)
        {
            return false;
        }

        int count = frame[2];
        int p = 3;
        for (int i = 0; i < count; i++)
        {
            if (!TryReadEntry(frame, ref p, out TicketReading reading))
            {
                return false;
            }

            entries.Add(reading);
        }

        return p == frame.Length;
    }

    /// <summary>The membership frame <c>0xe33b</c>: <c>count (u8)</c> then 21 bytes each (effect id, a flag word, start and end as milliseconds since 1970). The effects 34 to 42 are the
    /// benefits of the Quai premium membership (remote storage, market, Odyle energy 840, 21 Shugo Festa keys ...): they come together with one end, which is the one the
    /// membership page of the game shows (16 days 20 hours left on the day of the recording = 31 October 15:18). No such effect, or one that is over, means no membership.</summary>
    public static bool TryParseMembership(ReadOnlySpan<byte> frame, out TicketReading reading)
    {
        reading = default;
        if (frame.Length < 3 || frame.Length != 3 + 21 * frame[2])
        {
            return false;
        }

        long end = 0;
        for (int i = 0; i < frame[2]; i++)
        {
            ReadOnlySpan<byte> entry = frame.Slice(3 + 21 * i, 21);
            ulong stop = BinaryPrimitives.ReadUInt64LittleEndian(entry[13..]);
            if (entry[0] is >= 34 and <= 42 && stop is > 1_500_000_000_000 and < 4_000_000_000_000)
            {
                end = Math.Max(end, (long)stop);
            }
        }

        reading = new TicketReading(PremiumId, new TicketValue(0, 0, end));
        return true;
    }

    /// <summary>True/false when the membership is known (read at login), null when this character was saved before it was read.</summary>
    public static bool? HasPremium(TicketCharacter character, DateTime utcNow) =>
        character.Tickets.TryGetValue(PremiumId, out TicketValue value) ? value.TimeMs > new DateTimeOffset(utcNow, TimeSpan.Zero).ToUnixTimeMilliseconds() : null;

    /// <summary>The quest list <c>0x1c8d</c> (right after the login list and again at every hand-in): its head holds how many of the day's five missions are
    /// taken and how many are handed in. Seen in the recordings of 12 to 14 October: 0/0 at the start of the day, the second number counts 1 to 5 with every hand-in.</summary>
    public static bool TryParseMissions(ReadOnlySpan<byte> frame, out TicketReading reading)
    {
        reading = default;
        if (frame.Length < 14)
        {
            return false;
        }

        uint taken = BinaryPrimitives.ReadUInt32LittleEndian(frame[2..]);
        uint done = BinaryPrimitives.ReadUInt32LittleEndian(frame[6..]);
        // The first number is not the count of accepted missions: it reaches 6 or 7 with five accepted (SkeeveTV 1.3.1; 7 on the
        // 2026-10-17 18:57:26 recording), and the head was then thrown away. Only a number beyond what a character can hold is no head.
        if (taken > MaxTakenMissions || done > MaxTakenMissions)
        {
            return false;
        }

        reading = new TicketReading(MissionsId, new TicketValue((int)Math.Min(done, MissionsPerDay), (int)taken, 0));
        return true;
    }

    /// <summary>Whether the missions count is from before the last daily reset, so the 5 are to be done again (Stacy, 2026-10-27: the Recap kept saying 5/5 until the
    /// journal was opened). The game sends the count only at a login, at an accept or a hand-in and when the journal is opened, never at the reset itself, so what the
    /// meter holds is yesterday's until then. A reading with no time (one stored before 2026-10-19) is of an unknown, so old, day: it is stale too. It used to fall back to
    /// the character's last save, which every login refreshes: the count then looked read today for ever.</summary>
    public static bool MissionsStale(TicketValue missions, DateTime now) =>
        missions.TimeMs <= 0 || DateTimeOffset.FromUnixTimeMilliseconds(missions.TimeMs).LocalDateTime < ChecklistManual.LastDailyReset(now);

    /// <summary>The shop purchase counters <c>0x8e56</c> (the whole list a little after the login, one entry again after every purchase):
    /// <c>00 00 | n (u8) | n x ( counter id u32 | bought u32 | reset time u64 ms )</c>. Seen on 14 October: counter 100134 = 20 after the 20 purchases of Odyle energy
    /// (100,000 Kinah each), the reset of Wednesday 16:00 Korean time. Only the Odyle counter is read.</summary>
    public static bool TryParseShopCounters(ReadOnlySpan<byte> frame, out TicketReading reading)
    {
        bool ok = TryParseShopCounterList(frame, out List<TicketReading> all);
        reading = ok ? all[0] : default;
        return ok;
    }

    /// <summary>Every Odyle counter the frame holds (the old one and the two lines of the shop), each as a ticket of ours.</summary>
    public static bool TryParseShopCounterList(ReadOnlySpan<byte> frame, out List<TicketReading> readings)
    {
        readings = new List<TicketReading>();
        if (frame.Length < 5 || frame.Length != 5 + 16 * frame[4])
        {
            return false;
        }

        for (int i = 0; i < frame[4]; i++)
        {
            ReadOnlySpan<byte> entry = frame.Slice(5 + 16 * i, 16);
            uint counter = BinaryPrimitives.ReadUInt32LittleEndian(entry);
            int id = counter == ShopOdyleCounter ? ShopOdyleId
                : counter is ShopOdyleCharCounter or ShopOdyleCharCounterS2 ? ShopOdyleCharId
                : counter is ShopOdyleServerCounter or ShopOdyleServerCounterS2 ? ShopOdyleServerId
                : 0;
            if (id == 0)
            {
                continue;
            }

            uint bought = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
            ulong reset = BinaryPrimitives.ReadUInt64LittleEndian(entry[8..]);
            if (bought > 1000 || reset is < 1_500_000_000_000 or > 4_000_000_000_000)
            {
                readings.Clear();
                return false;
            }

            readings.Add(new TicketReading(id, new TicketValue((int)bought, 0, (long)reset)));
        }

        return readings.Count > 0;
    }

    /// <summary>A change <c>0x0c61</c>. <paramref name="reason"/>: 2 refill, 3 used, 1 gained.</summary>
    public static bool TryParseUpdate(ReadOnlySpan<byte> frame, out TicketReading reading, out int reason, out int gained)
    {
        reading = default;
        reason = 0;
        gained = 0;
        if (frame.Length < 3)
        {
            return false;
        }

        int flag = frame[2];
        int p = 3;
        if (!TryReadEntry(frame, ref p, out reading) || p >= frame.Length)
        {
            return false;
        }

        reason = frame[p++];
        if ((flag & 1) != 0)
        {
            if (p + 4 > frame.Length)
            {
                return false;
            }

            gained = (int)BinaryPrimitives.ReadUInt32LittleEndian(frame[p..]);
            p += 4;
        }

        return p == frame.Length;
    }

    private static bool TryReadEntry(ReadOnlySpan<byte> frame, ref int p, out TicketReading reading)
    {
        reading = default;
        if (p + 5 > frame.Length)
        {
            return false;
        }

        int mask = frame[p++];
        if ((mask & ~0x0f) != 0)
        {
            return false;
        }

        int id = (int)BinaryPrimitives.ReadUInt32LittleEndian(frame[p..]);
        p += 4;
        long time = 0;
        long extra = 0;
        long count = 0;
        long bonus = 0;
        if ((mask & 1) != 0)
        {
            if (p + 8 > frame.Length)
            {
                return false;
            }

            time = (long)BinaryPrimitives.ReadUInt64LittleEndian(frame[p..]);
            p += 8;
        }

        // Bit 2: one more u64 after the time (3,600,000 = an hour for ticket 3 on the 2026-10-17 18:57:26 recording, an alt's
        // login list): the recharged time, which stays while the basic one runs (recordings of 2026-11-15 and 12-08, 1 h and 4 h).
        if ((mask & 2) != 0)
        {
            if (p + 8 > frame.Length)
            {
                return false;
            }

            extra = (long)BinaryPrimitives.ReadUInt64LittleEndian(frame[p..]);
            p += 8;
        }

        if ((mask & 4) != 0 && !TryReadVarint(frame, ref p, out count))
        {
            return false;
        }

        if ((mask & 8) != 0 && !TryReadVarint(frame, ref p, out bonus))
        {
            return false;
        }

        if (count < 0 || count > 10_000_000 || bonus < 0 || bonus > 10_000_000)
        {
            return false;
        }

        reading = new TicketReading(id, new TicketValue((int)count, (int)bonus, time, extra));
        return true;
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> frame, ref int p, out long value)
    {
        value = 0;
        int shift = 0;
        while (p < frame.Length && shift < 35)
        {
            byte b = frame[p++];
            value |= (long)(b & 0x7f) << shift;
            if ((b & 0x80) == 0)
            {
                return true;
            }

            shift += 7;
        }

        return false;
    }

    // ---- state ----

    /// <summary>The login list arrived. It belongs to the character that is logging in, whose name the game sends a few seconds later
    /// (<see cref="NoteCharacter"/>): until then it waits, and so do the changes that follow it.</summary>
    public static void ReceiveList(IReadOnlyList<TicketReading> entries, DateTime at)
    {
        lock (Gate)
        {
            _pending = entries.GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.Last().Value);
            _pendingAt = at;
            _awaitingName = true;
        }
    }

    /// <summary>How long after a login list a missions head still counts as the login's own (the head follows the list by a second or two).</summary>
    private static readonly TimeSpan LoginHeadWindow = TimeSpan.FromSeconds(15);

    /// <summary>Whether a missions head sent at a login is to be left out: the first login of a day (nothing read since the last daily reset) gets yesterday's
    /// 5 from the game, which only sends the true count when the journal is opened or a mission is taken or handed in (Stacy, 2026-10-28: 5/5 at 18:50 after
    /// the 08:00 reset). The count then stays at 0 from the reset, as the Recap shows it; a relog the same day has a reading since the reset and keeps the game's. A character the meter
    /// has never seen has no reading to go by: it takes the head.</summary>
    private static bool FirstLoginOfDay(TicketCharacter? before, DateTime at) =>
        before is not null && (!before.Tickets.TryGetValue(MissionsId, out TicketValue old) || MissionsStale(old, at.ToUniversalTime().ToLocalTime()));

    public static void ReceiveUpdate(TicketReading reading, DateTime at)
    {
        // The missions' head carries no time of its own: it gets the time it was read, so the Recap knows whether a daily
        // reset came since (a relog keeps it, and the login does not always send it again: Stacy, 2026-10-19).
        if (reading.Id == MissionsId && reading.Value.TimeMs == 0)
        {
            reading = reading with { Value = reading.Value with { TimeMs = new DateTimeOffset(at.ToUniversalTime()).ToUnixTimeMilliseconds() } };
        }

        bool changed = false;
        lock (Gate)
        {
            if (reading.Id == CorridorKeysId && reading.Value.TimeMs == 0)
            {
                // the game's own change carries no siege: it keeps the one known, or takes the usual evening
                TicketValue old = default;
                (_awaitingName ? _pending : _current is { } holder && Characters.TryGetValue(holder, out TicketCharacter? own) ? own.Tickets : null)?.TryGetValue(CorridorKeysId, out old);
                long ms = new DateTimeOffset(at.ToUniversalTime()).ToUnixTimeMilliseconds();
                long until = old.TimeMs > ms ? old.TimeMs : new DateTimeOffset(NextSiege(at.ToUniversalTime().ToLocalTime())).ToUnixTimeMilliseconds();
                reading = reading with { Value = reading.Value with { TimeMs = until } };
            }

            if (_awaitingName && _pending is not null)
            {
                _pending[reading.Id] = reading.Value;
            }
            else if (_current is { } name && Characters.TryGetValue(name, out TicketCharacter? known))
            {
                if (reading.Id == MissionsId && at - _pendingAt >= TimeSpan.Zero && at - _pendingAt < LoginHeadWindow && FirstLoginOfDay(known, at))
                {
                    return;
                }

                var tickets = new Dictionary<int, TicketValue>(known.Tickets) { [reading.Id] = reading.Value };
                Characters[name] = known with { SavedAt = DateTime.UtcNow, Tickets = tickets };
                _dirty = true;
                changed = true;
            }
            else if (_current is { } newName)
            {
                // A character the meter has no login list for (it started while this one was already in game): what comes
                // in is still its own, the rest stays unread.
                Characters[newName] = new TicketCharacter(newName, 0, DateTime.UtcNow, new Dictionary<int, TicketValue> { [reading.Id] = reading.Value });
                _dirty = true;
                changed = true;
                Trim();
            }
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>The character most likely in game when the meter starts while one already is (its last saved record): the changes that come
    /// (a mission handed in, an Odyle purchase) go to it until a live record names the character (<see cref="NoteCharacter"/> overrides it).
    /// Without it they were dropped, and the Recap's count stayed at its login value (Stacy, 2026-10-17).</summary>
    public static void NoteLikelyCharacter(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        lock (Gate)
        {
            if (_current is null && !_awaitingName)
            {
                _current = name;
            }
        }
    }

    /// <summary>The game named the character that is logged in (a live record, not one restored from disk); <paramref name="receivedAt"/> is when the
    /// character record came. The login frames between the list and that record announce the old character again: only a record received after
    /// the list names the one the list belongs to.</summary>
    public static void NoteCharacter(string name, int serverId, DateTime receivedAt, int level = 0, int classCode = 0)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        bool changed = false;
        lock (Gate)
        {
            bool named = !_awaitingName || receivedAt >= _pendingAt;
            if (named)
            {
                _current = name;
            }

            if (_awaitingName && _pending is not null && receivedAt >= _pendingAt)
            {
                // A new login list does not hold what other frames told (the Odyle purchases come only when the shop is opened, the
                // membership on its own frame): the character keeps those (Stacy, 2026-10-17: a relog wiped his 20/20).
                var tickets = new Dictionary<int, TicketValue>(_pending);
                Characters.TryGetValue(name, out TicketCharacter? before);
                if (tickets.ContainsKey(MissionsId) && FirstLoginOfDay(before, receivedAt))
                {
                    tickets.Remove(MissionsId);
                }

                // the login list tells the corridor keys but not whether the last siege's were handed out: that comes from the last visit of the Abyss
                if (tickets.TryGetValue(CorridorKeysId, out TicketValue keys) && keys.TimeMs == 0 && before is not null && before.Tickets.TryGetValue(CorridorKeysId, out TicketValue oldKeys))
                {
                    long ms = new DateTimeOffset(receivedAt.ToUniversalTime()).ToUnixTimeMilliseconds();
                    tickets[CorridorKeysId] = keys with { TimeMs = oldKeys.TimeMs > ms ? oldKeys.TimeMs : 0 };
                }

                if (before is not null)
                {
                    foreach ((int id, TicketValue value) in before.Tickets)
                    {
                        tickets.TryAdd(id, value);
                    }
                }

                Characters[name] = new TicketCharacter(name, serverId, DateTime.UtcNow, tickets, level, classCode > 0 ? classCode : before?.ClassCode ?? 0);
                _pending = null;
                _awaitingName = false;
                _dirty = true;
                changed = true;
                Trim();
            }
            else if (Characters.TryGetValue(name, out TicketCharacter? known) && ((serverId > 0 && known.ServerId != serverId) || (level > 0 && known.Level != level)
                || (classCode > 0 && known.ClassCode != classCode)))
            {
                Characters[name] = known with
                {
                    ServerId = serverId > 0 ? serverId : known.ServerId,
                    Level = level > 0 ? level : known.Level,
                    ClassCode = classCode > 0 ? classCode : known.ClassCode,
                };
                _dirty = true;
            }
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    private static void Trim()
    {
        while (Characters.Count > MaxCharacters)
        {
            string oldest = Characters.Values.OrderBy(c => c.SavedAt).First().Name;
            Characters.Remove(oldest);
        }
    }

    // ---- what is to come ----

    /// <summary>The next refill of the ticket after <paramref name="now"/>: its daily time (every day) or its weekly one (the weekday at that time); null = none.
    /// The game's times are the server's local time; for the EU servers that is the player's own clock.</summary>
    public static DateTime? NextReset(TicketDef def, DateTime now)
    {
        DateTime? onServer = NextResetOnServer(def, ServerTime.FromLocal(now));
        return onServer is { } at ? ServerTime.ToLocal(at) : null;
    }

    private static DateTime? NextResetOnServer(TicketDef def, DateTime now)
    {
        DateTime? best = null;
        if (TimeSpan.TryParse(def.DailyAt, out TimeSpan daily) && def.DailyCount > 0)
        {
            DateTime d = now.Date + daily;
            best = d > now ? d : d.AddDays(1);
        }

        if (TimeSpan.TryParse(def.WeeklyAt, out TimeSpan weekly) && def.WeeklyCount > 0)
        {
            DateTime w = now.Date + weekly;
            while (w <= now || w.DayOfWeek != def.WeeklyDay)
            {
                w = w.AddDays(1);
            }

            best = best is { } b && b < w ? b : w;
        }

        return best;
    }

    /// <summary>What the count should be now, from what was reported at <paramref name="seenAt"/> (local time) and the refills since: a daily
    /// refill adds its amount up to the cap, a weekly one sets the weekly amount. A guess, not what the game says: the window marks it with "~".</summary>
    public static int Expected(TicketDef def, int count, DateTime seenAt, DateTime now, bool premium = true)
    {
        // the refills run on the game's clock (Korean time): both moments are looked at there
        seenAt = ServerTime.FromLocal(seenAt);
        now = ServerTime.FromLocal(now);
        int cap = premium ? Math.Max(def.Max, def.SubscribeMax) : def.Max; // the member's cap (Shugo Festival keys 21) or the plain one (12)
        int value = count;
        if (TimeSpan.TryParse(def.WeeklyAt, out TimeSpan weekly) && def.WeeklyCount > 0)
        {
            DateTime w = seenAt.Date + weekly;
            while (w <= seenAt || w.DayOfWeek != def.WeeklyDay)
            {
                w = w.AddDays(1);
            }

            if (w <= now)
            {
                value = def.WeeklyCount;
            }
        }

        if (TimeSpan.TryParse(def.DailyAt, out TimeSpan daily) && def.DailyCount > 0)
        {
            DateTime d = seenAt.Date + daily;
            if (d <= seenAt)
            {
                d = d.AddDays(1);
            }

            for (; d <= now && value < cap; d = d.AddDays(1))
            {
                value = Math.Min(cap, value + def.DailyCount);
            }
        }

        return value;
    }

    // ---- catalog and file ----

    private static List<TicketDef> LoadCatalog()
    {
        var list = new List<TicketDef>();
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "assets", "aion2", "tickets", "tickets.json");
            if (!File.Exists(path))
            {
                return list;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            foreach (JsonElement t in doc.RootElement.GetProperty("tickets").EnumerateArray())
            {
                var names = new Dictionary<string, string>();
                foreach (JsonProperty n in t.GetProperty("names").EnumerateObject())
                {
                    names[n.Name] = n.Value.GetString() ?? "";
                }

                string? dailyAt = null;
                int dailyCount = 0;
                if (t.TryGetProperty("daily", out JsonElement daily))
                {
                    dailyAt = daily.GetProperty("at").GetString();
                    dailyCount = daily.GetProperty("count").GetInt32();
                }

                string? weeklyAt = null;
                int weeklyCount = 0;
                var weeklyDay = DayOfWeek.Wednesday;
                if (t.TryGetProperty("weekly", out JsonElement weekly))
                {
                    weeklyAt = weekly.GetProperty("at").GetString();
                    weeklyCount = weekly.GetProperty("count").GetInt32();
                    Enum.TryParse(weekly.GetProperty("day").GetString(), out weeklyDay);
                }

                Dictionary<string, string>? shortNames = null;
                if (t.TryGetProperty("short", out JsonElement shortElement))
                {
                    shortNames = new Dictionary<string, string>();
                    foreach (JsonProperty n in shortElement.EnumerateObject())
                    {
                        shortNames[n.Name] = n.Value.GetString() ?? "";
                    }
                }

                list.Add(new TicketDef(
                    t.GetProperty("id").GetInt32(), t.GetProperty("internal").GetString() ?? "", names,
                    t.GetProperty("max").GetInt32(), t.GetProperty("subscribeMax").GetInt32(),
                    t.GetProperty("perServer").GetBoolean(), t.GetProperty("time").GetBoolean(),
                    dailyAt, dailyCount, weeklyAt, weeklyCount, weeklyDay, shortNames));
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // a missing or broken table: the window then shows the ids; the meter keeps working
        }

        return list;
    }

    private static void Load()
    {
        try
        {
            if (!File.Exists(StorePath))
            {
                return;
            }

            Saved? saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(StorePath));
            if (saved is null)
            {
                return;
            }

            foreach (SavedCharacter c in saved.Characters)
            {
                var tickets = c.Tickets.Where(t => t.Value.Length is 3 or 4)
                    .ToDictionary(t => t.Key, t => new TicketValue((int)t.Value[0], (int)t.Value[1], t.Value[2],
                        t.Value.Length > 3 ? t.Value[3] : t.Key == AbyssTimeId ? -1 : 0)); // a file from before the recharged time was kept: not read yet
                Characters[c.Name] = new TicketCharacter(c.Name, c.ServerId, DateTime.SpecifyKind(DateTimeOffset.FromUnixTimeMilliseconds(c.SavedMs).DateTime, DateTimeKind.Utc), tickets, c.Level, c.ClassCode);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // unreadable file: start empty
        }
    }

    /// <summary>Writes the file when something changed (at most every few seconds; the meter calls it on a timer and on exit).</summary>
    public static void Flush(bool force = false)
    {
        Saved saved;
        lock (Gate)
        {
            if (!_persist || !_dirty || (!force && DateTime.UtcNow - _savedAt < TimeSpan.FromSeconds(5)))
            {
                return;
            }

            saved = new Saved
            {
                Characters = Characters.Values.Select(c => new SavedCharacter
                {
                    Name = c.Name,
                    ServerId = c.ServerId,
                    SavedMs = new DateTimeOffset(c.SavedAt, TimeSpan.Zero).ToUnixTimeMilliseconds(),
                    Level = c.Level,
                    ClassCode = c.ClassCode,
                    Tickets = c.Tickets.ToDictionary(t => t.Key, t => t.Key == AbyssTimeId && t.Value.ExtraMs >= 0
                        ? new[] { t.Value.Count, t.Value.Bonus, t.Value.TimeMs, t.Value.ExtraMs }
                        : new[] { (long)t.Value.Count, t.Value.Bonus, t.Value.TimeMs }),
                }).ToList(),
            };
            _dirty = false;
            _savedAt = DateTime.UtcNow;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllText(StorePath, JsonSerializer.Serialize(saved));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // not saved this time; the next change tries again
        }
    }
}
