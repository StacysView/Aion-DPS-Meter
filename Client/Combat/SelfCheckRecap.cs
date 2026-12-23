using System.IO;
using AionDPS.Aion2;
using AionDPS.Aion2.Protocol;

namespace AionDPS.Combat;

/// <summary>
/// The "Recap du jour" counters: the ticket frames (0x0B61 login list, 0x0C61 change), the shop counter 0x8E56, the mission head of the quest
/// list 0x1C8D and the membership frame 0x3BE3. The scenarios and their real frames (hex; debug recordings of 2026-10-13/14, character Aahz)
/// are ported from SkeeveTV's SelfCheckTickets (Aion 2 DPS Meter, MIT licence, https://github.com/SkeeveAN/Aion-DPS-Meter at d574db2f);
/// the routing through this fork's opcodes.json families is checked on top.
/// </summary>
public static class SelfCheckRecap
{
    // the login list of the character Aahz: 73 entries, 492 bytes (SkeeveTV's fixture)
    public const string SampleLogin = "0b61490c010000000a0101030000008085800100000000040400000002000600000004070000001c04080000000201090000008085800100000000040a0000000e040b00000002040c00000002010d0000008085800100000000040e0000000e040f0000000e006500000004660000000104670000000101c9000000808580010000000001ca000000808580010000000001cb000000808580010000000001cc000000808580010000000001cd000000808580010000000001ce0000008085800100000000008196980000829698000083969800008496980000859698000086969800008796980000889698000089969800008a969800008b969800008c96980004018793039c0404028793030204038793030804048793030804058793030804068793030304078793032304088793031c04098793030a040a8793030704658793030804c987930307044d8b93030704b18b93030804358f93030704998f930308041d9393030704819393030804059793030704699793030704b59b930302049d9f93030204bda29303070421a3930308048daa93030704f1aa9303080445b693030704a9b6930307042dba9303070415be93030704fdc193030704811d2c04030401b4c4040304814a5d050404824a5d050104834a5d050404844a5d050204854a5d050404864a5d0502";

    public const string SampleGain = "0c610108018793038005010a000000";
    public const string SampleUse = "0c61000c0187930319880403";
    public const string SampleRefill = "0c6100040a0000000e02";
    public const string SampleMissions = "1c8d030000000500000011150200";
    public const string SampleShop = "8e5600000126870100140000008079425da1010000";

    /// <summary>The membership frame: eight effects with one end (31 October 15:18:46 local, 16 days 20 hours left on the recording day).</summary>
    public static string SampleMembership => "3be3" + "08" + string.Concat(new[] { "22", "23", "25", "26", "27", "28", "29", "2a" }.Select(id => id + "04000000" + "a9a2aef2a0010000" + "a9c65392a1010000"));

    public static bool Run()
    {
        bool ok = true;
        ok &= RunFramesScenario();
        ok &= RunRoutingScenario();
        ok &= RunEnergyScenario();
        ok &= RunCorridorKeysScenario();
        return ok;
    }

    /// <summary>The basic Odyle energy between two readings, Ludra's weekly kill and the recharged time of the lower Abyss (Stacy, 2026-12-21; real frames).</summary>
    private static bool RunEnergyScenario()
    {
        // the game's clock itself, whatever the zone of this PC
        ServerTime.Reset();
        static DateTime Kr(int day, int hour, int minute) => new DateTime(2026, 12, day, hour, minute, 0, DateTimeKind.Utc).AddHours(-9).ToLocalTime();

        // Stacy's tooltip: 21 December 21:42:46 in Belgium = 22 December 05:42:46 in Korea, next refill in 1 h 17 (07:00)
        DateTime seen = Kr(22, 5, 42);
        bool next = Aion2Tickets.NextOdyleRefill(seen) == Kr(22, 7, 0) && Aion2Tickets.NextOdyleRefill(Kr(22, 7, 0)) == Kr(22, 10, 0) && Aion2Tickets.NextOdyleRefill(Kr(22, 23, 0)) == Kr(23, 1, 0);
        bool grows = Aion2Tickets.ExpectedOdyle(135, seen, Kr(22, 6, 59), 840) == 135 && Aion2Tickets.ExpectedOdyle(135, seen, Kr(22, 7, 0), 840) == 150
            && Aion2Tickets.ExpectedOdyle(135, seen, Kr(23, 5, 42), 840) == 255 && Aion2Tickets.ExpectedOdyle(830, seen, Kr(23, 5, 42), 840) == 840
            && Aion2Tickets.ExpectedOdyle(900, seen, Kr(23, 5, 42), 840) == 900;
        bool full = Aion2Tickets.OdyleFullAt(840, seen, 840) is null && Aion2Tickets.OdyleFullAt(825, seen, 840) == Kr(22, 7, 0) && Aion2Tickets.OdyleFullAt(824, seen, 840) == Kr(22, 10, 0);

        // the kill of Ludra on 2026-11-20 22:18:39, then the reset of the next Wednesday
        bool kill = Aion2Tickets.TryParseUpdate(Convert.FromHexString("0c610000824a5d0503"), out TicketReading ludra, out int reason, out _) && ludra.Id == Aion2Tickets.LudraId && ludra.Value.Count == 0 && reason == 3;
        TicketDef? def = Aion2Tickets.Find(Aion2Tickets.LudraId);
        bool week = def is not null && Aion2Tickets.Expected(def, 0, seen, Kr(23, 15, 0)) == 0 && Aion2Tickets.Expected(def, 0, seen, Kr(23, 17, 0)) == 1;

        // the lower Abyss: 0 of the basic time, 2:04:09 recharged
        string frame = "0c6100" + "03" + "03000000" + Convert.ToHexString(BitConverter.GetBytes(0L)) + Convert.ToHexString(BitConverter.GetBytes(7_449_000L)) + "03";
        bool abyss = Aion2Tickets.TryParseUpdate(Convert.FromHexString(frame), out TicketReading time, out _, out _) && time.Id == Aion2Tickets.AbyssTimeId && time.Value is { TimeMs: 0, ExtraMs: 7_449_000 };

        bool ok = next && grows && full && kill && week && abyss;
        Console.WriteLine($"  -> Odyle: refill hours {next}, growth {grows}, full at {full}; Ludra: kill {kill}, back on Wednesday {week}; recharged Abyss time {abyss}: {ok}");
        return ok;
    }

    /// <summary>The keys of the Abyss Corridor (real frames of 2026-12-22): 0 at the login, 5 handed out at the entry of the Abyss, one less per chest, then the next siege.</summary>
    private static bool RunCorridorKeysScenario()
    {
        const string Siege = "05E301E90300000302389CF78FA2010000C0BDACA9A201000003E9030000F1C81000020000000000000000EA030000F3C81000010000000000000000EB030000F5C81000020000000000000000";
        bool frame = Aion2Tickets.TryParseCorridorSiege(Convert.FromHexString(Siege), out long next) && !Aion2Tickets.TryParseCorridorSiege(Convert.FromHexString(Siege)[..^1], out _);
        DateTime siege = DateTimeOffset.FromUnixTimeMilliseconds(next).LocalDateTime;
        DateTime login = siege.AddDays(-3);
        static TicketReading Keys(int n) => new(Aion2Tickets.CorridorKeysId, new TicketValue(n, 0, 0));
        static int? Held(DateTime now) => Aion2Tickets.CorridorKeys(Aion2Tickets.Snapshot().First(c => c.Name == "Mirin"), now);

        Aion2Tickets.Reset();
        try
        {
            Aion2Tickets.ReceiveList([Keys(0)], login);
            Aion2Tickets.NoteCharacter("Mirin", 1303, login.AddSeconds(2), 45);
            bool collect = Held(login) is null; // 0 before the first visit: the siege's keys may still wait
            Aion2Tickets.ReceiveUpdate(Keys(5), login.AddSeconds(3));
            Aion2Tickets.NoteCorridorSiege(next, login.AddSeconds(6));
            bool five = Held(login.AddMinutes(1)) == 5;
            for (int n = 4; n >= 0; n--)
            {
                Aion2Tickets.ReceiveUpdate(Keys(n), login.AddMinutes(2));
                five &= Held(login.AddMinutes(2)) == n;
            }

            // a relog: still 0 and done; the next siege: to collect again, also after a login, until the Abyss is entered
            Aion2Tickets.ReceiveList([Keys(0)], login.AddHours(1));
            Aion2Tickets.NoteCharacter("Mirin", 1303, login.AddHours(1).AddSeconds(2), 45);
            bool relog = Held(login.AddHours(1)) == 0 && Held(siege.AddMinutes(1)) is null;
            Aion2Tickets.ReceiveList([Keys(0)], siege.AddHours(1));
            Aion2Tickets.NoteCharacter("Mirin", 1303, siege.AddHours(1).AddSeconds(2), 45);
            bool again = Held(siege.AddHours(1).AddMinutes(1)) is null;
            // entered before the character's name was known: the keys wait with the login list
            Aion2Tickets.ReceiveList([Keys(0)], siege.AddHours(2));
            Aion2Tickets.ReceiveUpdate(Keys(4), siege.AddHours(2).AddSeconds(1));
            Aion2Tickets.NoteCorridorSiege(new DateTimeOffset(siege.AddDays(2)).ToUnixTimeMilliseconds(), siege.AddHours(2).AddSeconds(1));
            Aion2Tickets.NoteCharacter("Mirin", 1303, siege.AddHours(2).AddSeconds(2), 45);
            bool pending = Held(siege.AddHours(3)) == 4 && Held(siege.AddDays(2)) is null;
            bool evenings = Aion2Tickets.NextSiege(new DateTime(2026, 12, 22, 1, 35, 0)) == new DateTime(2026, 12, 24, 21, 10, 0)
                && Aion2Tickets.NextSiege(new DateTime(2026, 12, 24, 21, 10, 0)) == new DateTime(2026, 12, 26, 21, 10, 0);
            bool ok = frame && collect && five && relog && again && pending && evenings;
            Console.WriteLine($"  -> corridor keys: frame {frame}, to collect {collect}, 5 down to 0 {five}, relog {relog}, next siege {again}, before the name {pending}, evenings {evenings}: {ok}");
            return ok;
        }
        finally
        {
            Aion2Tickets.Reset();
        }
    }

    private static bool RunFramesScenario()
    {
        Console.WriteLine("[selftest] Recap du jour: tickets (login list, changes, which character they belong to, refills; SkeeveTV's frames):");
        ServerTime.UseDatesAsServerTimes(); // the dates below are read as the game's own clock
        try
        {
            byte[] list = Convert.FromHexString(SampleLogin);
            bool parsed = Aion2Tickets.TryParseList(list, out List<TicketReading> entries);
            TicketValue odyle = entries.FirstOrDefault(e => e.Id == Aion2Tickets.OdyleId).Value;
            bool listOk = parsed && entries.Count == 73
                && odyle.Count == 540 && odyle.Bonus == 0
                && entries.First(e => e.Id == 7).Value.Count == 28
                && entries.First(e => e.Id == 60000007).Value.Count == 35
                && entries.First(e => e.Id == 3).Value.TimeMs == 25_200_000
                && entries.First(e => e.Id == 1).Value is { Count: 10, Bonus: 1 };
            bool truncated = !Aion2Tickets.TryParseList(list.AsSpan(0, list.Length - 1), out _);
            Console.WriteLine($"  -> login list: {entries.Count} entries, Odyle {odyle.Count}+{odyle.Bonus}, keys 28, boss kills 35, 7 h access time: {listOk}; a frame cut short is refused: {truncated}");

            bool gain = Aion2Tickets.TryParseUpdate(Convert.FromHexString(SampleGain), out TicketReading g, out int reasonG, out int gained)
                && g.Id == Aion2Tickets.OdyleId && g.Value.Bonus == 640 && g.Value.Count == 0 && reasonG == 1 && gained == 10;
            bool used = Aion2Tickets.TryParseUpdate(Convert.FromHexString(SampleUse), out TicketReading u, out int reasonU, out _)
                && u.Id == Aion2Tickets.OdyleId && u.Value.Count == 25 && u.Value.Bonus == 520 && reasonU == 3;
            bool refill = Aion2Tickets.TryParseUpdate(Convert.FromHexString(SampleRefill), out TicketReading r, out int reasonR, out _) && r.Id == 10 && r.Value.Count == 14 && reasonR == 2;
            Console.WriteLine($"  -> changes: gain with +10={gain}, use={used}, refill={refill}");

            // which character: the login frames between the list and the character record announce the OLD character again
            Aion2Tickets.Reset();
            var t0 = new DateTime(2026, 10, 13, 17, 11, 54);
            Aion2Tickets.NoteCharacter("Chumley", 1304, t0.AddSeconds(-600));
            Aion2Tickets.ReceiveList(entries, t0);
            Aion2Tickets.NoteCharacter("Chumley", 1304, t0.AddSeconds(-600));
            bool notYet = Aion2Tickets.Snapshot().Count == 0;
            Aion2Tickets.ReceiveUpdate(new TicketReading(Aion2Tickets.OdyleId, new TicketValue(500, 0, 0)), t0.AddSeconds(1));
            Aion2Tickets.NoteCharacter("Aahz", 1304, t0.AddSeconds(4));
            TicketCharacter? aahz = Aion2Tickets.Snapshot().FirstOrDefault(c => c.Name == "Aahz");
            bool bound = aahz is not null && Aion2Tickets.CurrentName == "Aahz" && aahz.Tickets[Aion2Tickets.OdyleId].Count == 500 && aahz.Tickets[7].Count == 28;
            Aion2Tickets.ReceiveUpdate(new TicketReading(7, new TicketValue(27, 0, 0)), t0.AddSeconds(60));
            bool changed = Aion2Tickets.Snapshot().First(c => c.Name == "Aahz").Tickets[7].Count == 27;
            Console.WriteLine($"  -> old announcement takes nothing={notYet}, list bound to the new character with the change that followed it={bound}, later change applied={changed}");

            // refills since the last reading: daily +2 up to 14 (16:00), weekly 35 on Wednesday 16:00
            TicketDef? nightmare = Aion2Tickets.Find(4);
            TicketDef? kills = Aion2Tickets.Find(60000007);
            var seen = new DateTime(2026, 10, 12, 10, 0, 0); // a Monday
            bool refills = nightmare is not null && kills is not null
                && Aion2Tickets.Expected(nightmare, 3, seen, new DateTime(2026, 10, 14, 17, 0, 0)) == 9
                && Aion2Tickets.Expected(nightmare, 13, seen, new DateTime(2026, 10, 14, 17, 0, 0)) == 14
                && Aion2Tickets.Expected(kills, 2, new DateTime(2026, 10, 14, 15, 0, 0), new DateTime(2026, 10, 14, 17, 0, 0)) == 35
                && Aion2Tickets.Expected(kills, 2, new DateTime(2026, 10, 14, 17, 0, 0), new DateTime(2026, 10, 15, 17, 0, 0)) == 2
                && Aion2Tickets.NextReset(kills, new DateTime(2026, 10, 14, 17, 0, 0)) == new DateTime(2026, 10, 21, 16, 0, 0)
                && Aion2Tickets.NextReset(nightmare, new DateTime(2026, 10, 14, 17, 0, 0)) == new DateTime(2026, 10, 15, 16, 0, 0);
            TicketDef? dungeon = Aion2Tickets.Find(101);
            bool dungeonRefill = dungeon is not null
                && Aion2Tickets.Expected(dungeon, 3, new DateTime(2026, 10, 13, 17, 0, 0), new DateTime(2026, 10, 14, 17, 0, 0)) == 14
                && Aion2Tickets.Expected(dungeon, 5, new DateTime(2026, 10, 7, 17, 0, 0), new DateTime(2026, 10, 14, 15, 0, 0)) == 5
                && Aion2Tickets.Expected(dungeon, 3, new DateTime(2026, 10, 14, 17, 0, 0), new DateTime(2026, 10, 20, 17, 0, 0)) == 3;
            TicketDef? shugo = Aion2Tickets.Find(1);
            TicketDef? awaken = Aion2Tickets.Find(80000001);
            bool rules = shugo is not null && awaken is not null && nightmare is not null
                && Aion2Tickets.Expected(shugo, 6, new DateTime(2026, 10, 13, 17, 0, 0), new DateTime(2026, 10, 14, 17, 0, 0)) == 9
                && Aion2Tickets.Expected(shugo, 19, new DateTime(2026, 10, 13, 17, 0, 0), new DateTime(2026, 10, 14, 17, 0, 0)) == 21
                && Aion2Tickets.Expected(nightmare, 1, new DateTime(2026, 10, 13, 17, 0, 0), new DateTime(2026, 10, 14, 17, 0, 0)) == 3
                && Aion2Tickets.Expected(awaken, 1, new DateTime(2026, 10, 13, 17, 0, 0), new DateTime(2026, 10, 14, 17, 0, 0)) == 3
                && Aion2Tickets.Expected(awaken, 1, new DateTime(2026, 10, 14, 17, 0, 0), new DateTime(2026, 10, 20, 17, 0, 0)) == 1;

            // the membership frame: eight effects with one end
            bool membership = Aion2Tickets.TryParseMembership(Convert.FromHexString(SampleMembership), out TicketReading member)
                && member.Id == Aion2Tickets.PremiumId && member.Value.TimeMs > 1_700_000_000_000;
            var withPremium = new TicketCharacter("Member", 1304, DateTime.UtcNow, new Dictionary<int, TicketValue> { [Aion2Tickets.PremiumId] = member.Value }, 45);
            long endMs = member.Value.TimeMs;
            bool premiumKnown = Aion2Tickets.HasPremium(withPremium, DateTimeOffset.FromUnixTimeMilliseconds(endMs - 1000).UtcDateTime) == true
                && Aion2Tickets.HasPremium(withPremium, DateTimeOffset.FromUnixTimeMilliseconds(endMs + 1000).UtcDateTime) == false
                && Aion2Tickets.HasPremium(new TicketCharacter("Old", 1304, DateTime.UtcNow, new Dictionary<int, TicketValue>()), DateTime.UtcNow) is null
                && !Aion2Tickets.TryParseMembership(Convert.FromHexString("3be30800"), out _);
            bool plainCaps = shugo is not null && Aion2Tickets.Expected(shugo, 11, new DateTime(2026, 10, 13, 17, 0, 0), new DateTime(2026, 10, 14, 17, 0, 0), premium: false) == 12;
            Console.WriteLine($"  -> membership frame read (eight effects, one end)={membership}, premium known / over / unknown={premiumKnown}, caps without it (12 keys)={plainCaps}");

            // game time is Korean time: 16:00 there is 07:00 UTC
            ServerTime.Reset();
            bool korean = ServerTime.FromLocal(new DateTime(2026, 10, 14, 7, 0, 0, DateTimeKind.Utc)) == new DateTime(2026, 10, 14, 16, 0, 0)
                && ServerTime.ToLocal(new DateTime(2026, 10, 14, 16, 0, 0)).ToUniversalTime() == new DateTime(2026, 10, 14, 7, 0, 0, DateTimeKind.Utc);
            ServerTime.UseDatesAsServerTimes();
            Console.WriteLine($"  -> Shugo +3 / Nightmare +2 daily and Ascension 3 on Wednesdays={rules}, daily dungeon back to 14 every Wednesday={dungeonRefill}, game time is Korean time={korean}");
            Console.WriteLine($"  -> refills (daily up to the cap, weekly set on Wednesday 16:00): {refills}; the table has {Aion2Tickets.Catalog.Count} tickets, French name of Odyle energy: {Aion2Tickets.Find(Aion2Tickets.OdyleId)?.NameIn("fr")}");

            // the hand-ticked part: the weekly counters stop at their caps and clear on Wednesday 16:00
            string tmp = Path.Combine(Path.GetTempPath(), $"recap-{Guid.NewGuid():N}.json");
            ChecklistManual.PathOverride = tmp;
            ChecklistManual.Reset();
            bool ticks, keptUntilReset, dailyKept, weeklyCleared, resetTimes, scrollGoods;
            try
            {
                var wed = new DateTime(2026, 10, 14, 17, 0, 0); // a Wednesday after the reset
                ChecklistManual.Step("Aahz", ChecklistManual.Counter.Verteron, 5, wed);
                ChecklistManual.Step("Aahz", ChecklistManual.Counter.Verteron, 10, wed);   // stops at 12
                ChecklistManual.Step("Aahz", ChecklistManual.Counter.Abyss, 3, wed);
                ChecklistManual.Step("Aahz", ChecklistManual.Counter.Abyss, -9, wed);      // stops at 0
                ChecklistManual.State same = ChecklistManual.Get("Aahz", wed.AddHours(1));
                ticks = same.Verteron == 12 && same.Abyss == 0;
                ChecklistManual.Reset(); // read back from the file
                keptUntilReset = ChecklistManual.Get("Aahz", new DateTime(2026, 10, 15, 15, 0, 0)).Verteron == 12;
                dailyKept = ChecklistManual.Get("Aahz", new DateTime(2026, 10, 15, 16, 1, 0)).Verteron == 12;
                ChecklistManual.State weekly = ChecklistManual.Get("Aahz", new DateTime(2026, 10, 21, 16, 1, 0));
                weeklyCleared = weekly.Verteron == 0 && weekly.Abyss == 0;
                resetTimes = ChecklistManual.LastDailyReset(new DateTime(2026, 10, 14, 15, 59, 0)) == new DateTime(2026, 10, 13, 16, 0, 0)
                    && ChecklistManual.LastWeeklyReset(new DateTime(2026, 10, 14, 15, 59, 0)) == new DateTime(2026, 10, 7, 16, 0, 0)
                    && ChecklistManual.LastWeeklyReset(new DateTime(2026, 10, 14, 16, 0, 0)) == new DateTime(2026, 10, 14, 16, 0, 0);

                // the scroll purchases read from the shop (SkeeveTV's frames of 18 November): 12 Verteron at a purchase, the week's total when the shop opens
                var thu = new DateTime(2026, 10, 22, 17, 0, 0);
                bool bought = Aion2Tickets.TryParseGoodsCounters(Convert.FromHexString("038c00065983000001fdb8ed070c000000"), out var purchase) && purchase.Count == 1 && purchase[0] == (133019901u, 12);
                bool opened = Aion2Tickets.TryParseGoodsCounters(Convert.FromHexString("018c0000aab40201fdb8ed070c000000122631efa1010000"), out var shopOpen) && shopOpen.Count == 1 && shopOpen[0] == (133019901u, 12)
                    && !Aion2Tickets.TryParseGoodsCounters(Convert.FromHexString("018c0000bee4010023127ceaa1010000"), out _);
                ChecklistManual.NoteGoods(purchase, thu, added: true);
                ChecklistManual.NoteGoods(new List<(uint, int)> { (134019901u, 4), (140019901u, 3), (134019902u, 2) }, thu, added: true); // tier 1 stops at 5
                ChecklistManual.State scrolls = ChecklistManual.Get(ChecklistManual.SharedKey, thu);
                ChecklistManual.NoteGoods(shopOpen, thu, added: false); // the shop's total replaces, it does not add
                scrollGoods = bought && opened && ChecklistManual.VerteronCount(scrolls) == 12 && ChecklistManual.AbyssCount(scrolls) == 7
                    && ChecklistManual.VerteronCount(ChecklistManual.Get(ChecklistManual.SharedKey, thu)) == 12
                    && ChecklistManual.VerteronCount(ChecklistManual.Get(ChecklistManual.SharedKey, new DateTime(2026, 10, 28, 16, 1, 0))) == 0;
                Console.WriteLine($"  -> scroll purchases 0x038C / 0x018C: {scrollGoods}");
            }
            finally
            {
                ChecklistManual.PathOverride = null;
                ChecklistManual.Reset();
                try { File.Delete(tmp); } catch (IOException) { }
            }

            Console.WriteLine($"  -> hand-ticked part: counters stop at 12 and 0={ticks}, read back from the file={keptUntilReset}, kept over the daily reset={dailyKept}, cleared next Wednesday={weeklyCleared}, reset times={resetTimes}");

            bool missionsRead = Aion2Tickets.TryParseMissions(Convert.FromHexString(SampleMissions), out TicketReading missions)
                && missions.Id == Aion2Tickets.MissionsId && missions.Value.Count == 5 && missions.Value.Bonus == 3
                && Aion2Tickets.TryParseMissions(Convert.FromHexString("1c8d090000000500000011150200"), out _) // a first number above 5 is still a head (SkeeveTV 1.3.1)
                && !Aion2Tickets.TryParseMissions(Convert.FromHexString("1c8d150000000500000011150200"), out _)
                && !Aion2Tickets.TryParseMissions(Convert.FromHexString("1c8d0300"), out _);
            bool shopRead = Aion2Tickets.TryParseShopCounters(Convert.FromHexString(SampleShop), out TicketReading shop)
                && shop.Id == Aion2Tickets.ShopOdyleId && shop.Value.Count == 20 && shop.Value.TimeMs == 1792566000000
                && !Aion2Tickets.TryParseShopCounters(Convert.FromHexString("8e5600000104870100" + "0a0000008079425da1010000"), out _)
                && !Aion2Tickets.TryParseShopCounters(Convert.FromHexString("8e560000"), out _)
                && Aion2Tickets.TryParseShopCounterList(Convert.FromHexString("8E56000001B904000001000000808974EDA1010000"), out List<TicketReading> shopChar) // 2026-11-11 capture: one purchase of each line
                && shopChar.Count == 1 && shopChar[0].Id == Aion2Tickets.ShopOdyleCharId && shopChar[0].Value.Count == 1 && shopChar[0].Value.TimeMs == 1794985200000
                && Aion2Tickets.TryParseShopCounterList(Convert.FromHexString("8E56000001BA04000001000000808974EDA1010000"), out List<TicketReading> shopServer)
                && shopServer.Count == 1 && shopServer[0].Id == Aion2Tickets.ShopOdyleServerId && shopServer[0].Value.Count == 1
                // season 2: the two purchases of Stacy's 2026-12-23 recording (11:56:08 and 11:56:11), and both in one list with a foreign counter
                && Aion2Tickets.TryParseShopCounterList(Convert.FromHexString("8E56000001F38701000400000080A1BFC5A2010000"), out List<TicketReading> shopCharS2)
                && shopCharS2.Count == 1 && shopCharS2[0].Id == Aion2Tickets.ShopOdyleCharId && shopCharS2[0].Value.Count == 4 && shopCharS2[0].Value.TimeMs == 1798614000000
                && Aion2Tickets.TryParseShopCounterList(Convert.FromHexString("8E56000001F48701001000000080A1BFC5A2010000"), out List<TicketReading> shopServerS2)
                && shopServerS2.Count == 1 && shopServerS2[0].Id == Aion2Tickets.ShopOdyleServerId && shopServerS2[0].Value.Count == 16
                && Aion2Tickets.TryParseShopCounterList(Convert.FromHexString("8E560000039104000000000000" + "80A1BFC5A2010000" + "F38701000400000080A1BFC5A2010000" + "F48701001000000080A1BFC5A2010000"), out List<TicketReading> shopLoginS2)
                && shopLoginS2.Count == 2 && shopLoginS2[0].Value.Count == 4 && shopLoginS2[1].Value.Count == 16;
            Console.WriteLine($"  -> mission counter from the quest list 0x1C8D: {missionsRead}; Odyle purchase counter 0x8E56: {shopRead}");

            // the two Odyle energy conversions: Stacy's 2026-12-11 14:49 conversion (x2, per server 10 -> 12) and a login list (per server 3, per character 4)
            DateTime convAt = new(2026, 12, 11, 14, 49, 50);
            long convReset = new DateTimeOffset(ChecklistManual.LastWeeklyReset(convAt).AddDays(7)).ToUnixTimeMilliseconds();
            bool convRead = Aion2Tickets.TryParseConversionCounters(Convert.FromHexString("8B8D0000013117DA0150053117DA0102000000020000000000000000000000000000000C00000000000000"), convAt, out List<TicketReading> conv)
                && conv.Count == 1 && conv[0].Id == Aion2Tickets.ConvertServerId && conv[0].Value.Count == 12 && conv[0].Value.TimeMs == convReset
                && convReset == 1797433200000 // Wednesday 2026-12-16, 16:00 in Korea = 08:00 in Belgium
                && Aion2Tickets.TryParseConversionCounters(Convert.FromHexString("8F8D0000" + "0000" + "02" + "3117DA0103000000" + "7159E90101000000" + "01" + "3217DA0104000000"), convAt, out List<TicketReading> login)
                && login.Count == 2 && login[0].Value.Count == 3 && login[1].Id == Aion2Tickets.ConvertCharacterId && login[1].Value.Count == 4
                && !Aion2Tickets.TryParseConversionCounters(Convert.FromHexString("8F8D000001000000"), convAt, out _)
                && !Aion2Tickets.TryParseConversionCounters(Convert.FromHexString("878D0000013117DA0151053117DA0102000000000000000000000000000000000000000A00000000000000"), convAt, out _);
            Console.WriteLine($"  -> Odyle conversions 0x8B8D / 0x8F8D: {convRead}");

            var low = new TicketCharacter("Low", 1304, DateTime.UtcNow, new Dictionary<int, TicketValue>(), 28);
            var high = low with { Level = 45 };
            var unknown = low with { Level = 0 };
            bool locks = Aion2Tickets.IsLocked(low, 101) && Aion2Tickets.IsLocked(low, 4) && Aion2Tickets.IsLocked(low, 80000001) && Aion2Tickets.IsLocked(low, 8)
                && !Aion2Tickets.IsLocked(low, Aion2Tickets.OdyleId) && !Aion2Tickets.IsLocked(low, 1) && !Aion2Tickets.IsLocked(high, 4) && !Aion2Tickets.IsLocked(unknown, 4)
                && Aion2Tickets.UnlockLevel(101) == 30 && Aion2Tickets.UnlockLevel(Aion2Tickets.OdyleId) == 22;
            Console.WriteLine($"  -> counters locked by level (daily dungeon 30, Nightmare/Ascension/Invasion 45, Odyle 22, Shugo 13)={locks}");

            bool ok = convRead && listOk && truncated && gain && used && refill && notYet && bound && changed && refills && dungeonRefill && rules && membership && premiumKnown
                && plainCaps && korean && ticks && keptUntilReset && dailyKept && weeklyCleared && resetTimes && scrollGoods && missionsRead && shopRead && locks && Aion2Tickets.Catalog.Count == 70;
            Console.WriteLine(ok ? "  -> OK" : "  -> FAILED");
            return ok;
        }
        finally
        {
            Aion2Tickets.Reset();
            ServerTime.Reset();
        }
    }

    /// <summary>The five frames go through this fork's decoder by their opcodes.json families and end up on the character named after the list.</summary>
    private static bool RunRoutingScenario()
    {
        Console.WriteLine("[selftest] Recap du jour: frames routed by the opcodes.json families into the tickets:");
        try
        {
            Aion2Protocol protocol = Aion2Protocol.Load();
            bool families = protocol.FamilyOf(0x0B61) == OpcodeFamily.TicketList && protocol.FamilyOf(0x0C61) == OpcodeFamily.TicketChange
                && protocol.FamilyOf(0x8E56) == OpcodeFamily.ShopCounters && protocol.FamilyOf(0x1C8D) == OpcodeFamily.MissionList
                && protocol.FamilyOf(0x3BE3) == OpcodeFamily.Membership;
            Aion2Tickets.Reset();
            var decoder = new Aion2FrameDecoder(protocol, new Aion2EntityDirectory());
            var t0 = new DateTime(2026, 10, 14, 12, 38, 0, DateTimeKind.Local);
            bool silent = true;
            foreach (string hex in new[] { SampleLogin, SampleMembership, SampleShop, SampleMissions, SampleUse })
            {
                silent &= !decoder.Decode(Convert.FromHexString(hex), t0.AddSeconds(1)).Any();
            }

            Aion2Tickets.NoteCharacter("Aahz", 1304, t0.AddSeconds(4), level: 45);
            TicketCharacter? aahz = Aion2Tickets.Snapshot().FirstOrDefault(c => c.Name == "Aahz");
            bool landed = aahz is not null
                && aahz.Tickets[Aion2Tickets.OdyleId] is { Count: 25, Bonus: 520 }  // the use came after the list and overrides it
                && aahz.Tickets[Aion2Tickets.ShopOdyleId].Count == 20
                && aahz.Tickets[Aion2Tickets.MissionsId].Count == 5
                && aahz.Tickets[Aion2Tickets.PremiumId].TimeMs > 1_700_000_000_000
                && aahz.Tickets[7].Count == 28 && aahz.Level == 45;
            decoder.Decode(Convert.FromHexString(SampleRefill), t0.AddSeconds(30));
            bool later = Aion2Tickets.Snapshot().First(c => c.Name == "Aahz").Tickets[10].Count == 14;
            // The class of a character is kept for the Recap's list (icon, colour, class name): a later record carrying it fills it in.
            Aion2Tickets.NoteCharacter("Aahz", 1304, t0.AddSeconds(40), level: 45, classCode: 21);
            later &= Aion2Tickets.Snapshot().First(c => c.Name == "Aahz").ClassCode == 21 && Aion2.Protocol.Aion2SkillNames.ClassFromCode(21) is not null;
            // A relog: the new login list replaces the counters it holds and keeps the others (the Odyle purchases come only when
            // the shop is opened: a relog wiped Stacy's 20/20, 2026-10-17).
            int shopBefore = Aion2Tickets.Snapshot().First(c => c.Name == "Aahz").Tickets[Aion2Tickets.ShopOdyleId].Count;
            decoder.Decode(Convert.FromHexString(SampleLogin), t0.AddSeconds(45));
            Aion2Tickets.NoteCharacter("Aahz", 1304, t0.AddSeconds(46), level: 45);
            TicketCharacter relogged = Aion2Tickets.Snapshot().First(c => c.Name == "Aahz");
            later &= shopBefore == 20 && relogged.Tickets[Aion2Tickets.ShopOdyleId].Count == 20 && relogged.ClassCode == 21;

            // The meter started while a character was already in game (no login list): the mission handed in still lands, on the
            // character of the last saved record. Head of a real 0x1c8d (2026-10-17 18:48:37 recording, the third hand-in of the day).
            Aion2Tickets.Reset();
            Aion2Tickets.NoteLikelyCharacter("Zed");
            decoder.Decode(Convert.FromHexString("1C8D00000000030000000FA600000090"), t0.AddSeconds(50));
            TicketValue zedMissions = Aion2Tickets.Snapshot().FirstOrDefault(c => c.Name == "Zed")?.Tickets[Aion2Tickets.MissionsId] ?? default;
            // the count carries the time it was read, so a relog the next day does not pass yesterday's 5/5 for today's
            bool midSession = zedMissions.Count == 3
                && zedMissions.TimeMs == new DateTimeOffset(t0.AddSeconds(50).ToUniversalTime()).ToUnixTimeMilliseconds();
            Aion2Tickets.NoteCharacter("Aahz", 1304, t0.AddSeconds(60));
            midSession &= Aion2Tickets.CurrentName == "Aahz";
            // A count with no time (stored before 2026-10-19) or read before the last daily reset is yesterday's, so the Recap shows ~0; one read since the reset is
            // today's (Stacy, 2026-10-27: a count with no time fell back to the character's last save, refreshed at every login, and stayed 5/5).
            DateTime nowLocal = DateTime.Now;
            DateTime lastReset = ChecklistManual.LastDailyReset(nowLocal);
            long LocalMs(DateTime local) => new DateTimeOffset(local).ToUnixTimeMilliseconds();
            midSession &= Aion2Tickets.MissionsStale(new TicketValue(5, 7, 0), nowLocal)
                && Aion2Tickets.MissionsStale(new TicketValue(5, 7, LocalMs(lastReset.AddHours(-1))), nowLocal)
                && !Aion2Tickets.MissionsStale(new TicketValue(5, 7, LocalMs(lastReset.AddMinutes(1))), lastReset.AddHours(2));
            // The first login of a day gets yesterday's 5 from the game (Stacy, 2026-10-28, 18:50 after the 08:00 reset): left out, the count stays stale (~0). A journal
            // reading after the login counts, and a relog the same day then keeps the game's head.
            Aion2Tickets.Reset();
            DateTime login1 = lastReset.AddHours(2);
            var listEntries = new List<TicketReading> { new(7, new TicketValue(28, 0, 0)) };
            Aion2Tickets.NoteLikelyCharacter("Qux");
            Aion2Tickets.ReceiveUpdate(new TicketReading(Aion2Tickets.MissionsId, new TicketValue(5, 7, 0)), lastReset.AddHours(-3));
            Aion2Tickets.ReceiveList(listEntries, login1);
            Aion2Tickets.ReceiveUpdate(new TicketReading(Aion2Tickets.MissionsId, new TicketValue(5, 7, 0)), login1.AddSeconds(1));
            Aion2Tickets.NoteCharacter("Qux", 1304, login1.AddSeconds(4));
            TicketValue afterFirst = Aion2Tickets.Snapshot().First(c => c.Name == "Qux").Tickets[Aion2Tickets.MissionsId];
            bool firstLogin = Aion2Tickets.MissionsStale(afterFirst, login1.AddMinutes(1));
            Aion2Tickets.ReceiveUpdate(new TicketReading(Aion2Tickets.MissionsId, new TicketValue(2, 3, 0)), login1.AddMinutes(1));
            DateTime login2 = login1.AddMinutes(10);
            Aion2Tickets.ReceiveList(listEntries, login2);
            Aion2Tickets.ReceiveUpdate(new TicketReading(Aion2Tickets.MissionsId, new TicketValue(2, 3, 0)), login2.AddSeconds(1));
            Aion2Tickets.NoteCharacter("Qux", 1304, login2.AddSeconds(4));
            TicketValue afterRelog = Aion2Tickets.Snapshot().First(c => c.Name == "Qux").Tickets[Aion2Tickets.MissionsId];
            bool relog = afterRelog.Count == 2 && !Aion2Tickets.MissionsStale(afterRelog, login2.AddMinutes(1));
            Console.WriteLine($"  -> first login of the day leaves the game's head out={firstLogin}, a relog the same day keeps it={relog}");
            midSession &= firstLogin && relog;
            // An alt's login list with a mask bit 2 entry (ticket 3: time, then one more u64) and a quest list head whose first number is 7
            // (2026-10-17 18:57:26 recording): both read, so that character is not missing from the Recap.
            bool altList = Aion2Tickets.TryParseList(Convert.FromHexString("0B61490801000000050303000000E8D815010000000080EE360000000000080400000002000600000004070000002004080000000201090000008085800100000000040A0000000E040B00000002040C0000000E010D0000008085800100000000040E0000000E040F0000000E006500000004660000000704670000000701C9000000808580010000000001CA000000808580010000000001CB000000808580010000000001CC000000808580010000000001CD000000808580010000000001CE0000008085800100000000008196980000829698000083969800008496980000859698000086969800008796980000889698000089969800008A969800008B969800008C9698000C0187930319BE0104028793030E04038793030E04048793030E04058793030E04068793031504078793032304088793031C040987930309040A8793030704658793030E04C987930307044D8B93030704B18B93030E04358F93030704998F93030E041D9393030704819393030E04059793030704699793030704B59B930304049D9F93030404BDA29303070421A393030E048DAA93030704F1AA93030E0445B693030704A9B6930307042DBA9303070415BE93030704FDC193030704811D2C04030001B4C40404814A5D050404824A5D050104834A5D050404844A5D050204854A5D050404864A5D0502"), out List<TicketReading> altEntries)
                && altEntries.Count == 73 && altEntries.Any(e => e.Id == 3 && e.Value.TimeMs == 18_209_000);
            bool altMissions = Aion2Tickets.TryParseMissions(Convert.FromHexString("1C8D070000000500000012080400008DDE13"), out TicketReading altHead)
                && altHead.Value.Count == 5;
            Console.WriteLine($"  -> families from opcodes.json={families}, no damage events={silent}, list and changes on the named character={landed}, a later change applied={later}, started mid-session={midSession}, alt list with bit 2={altList}, head 7/5={altMissions}");
            bool ok = families && silent && landed && later && midSession && altList && altMissions;
            Console.WriteLine(ok ? "  -> OK" : "  -> FAILED");
            return ok;
        }
        finally
        {
            Aion2Tickets.Reset();
        }
    }
}
