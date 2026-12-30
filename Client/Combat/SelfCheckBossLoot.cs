using AionDPS.Aion2;

namespace AionDPS.Combat;

/// <summary>Self-checks for the field boss list (opcode 01 91) and its reader. Run from SelfCheck.Run().</summary>
public static class SelfCheckBossLoot
{
    // Real captures of the field boss list of map 1010 (2026-10-16).
    private const string Boss315 = "01910000F2030000180089950604FCB88D46A1010000008C950650149B46A1010000018A95060034D5C600C79DC7008087435EF58A46A1010000009095069D95D446A1010000008B9506B7129346A1010000008D950681EBCC46A1010000008F9506BEC9B046A1010000008E9506A08BB746A101000000919506002160E346A101000000929506BC4CD046A1010000009D95064971DB46A101000000939506DF143447A10100000094950640C2EF46A101000000959506EE032347A101000000969506E6BAF446A101000000979506AFABE646A10100000098950600DE8C2A47A1010000009995063B0ED746A1010000009A950694461947A1010000009B95067E6EBA46A1010000009C95066799F246A1010000009E95066EDDEC46A1010000009F95068B28E846A101000000A0950645E8DC46A1010000000000";
    private const string Boss412 = "01910000F2030000180089950604FCB88D46A1010000008C950650149B46A1010000018A95060034D5C600C79DC7008087435EF58A46A1010000009095069D95D446A1010000008B9506B7129346A1010000008D950681EBCC46A1010000008F9506BEC9B046A1010000008E9506A08BB746A101000000919506002160E346A101000000929506BC4CD046A1010000009D95064971DB46A101000000939506DF143447A10100000094950640C2EF46A101000000959506EE032347A101000000969506E6BAF446A101000000979506AFABE646A10100000098950600DE8C2A47A1010000009995063B0ED746A1010000009A950694461947A1010000009B95067E6EBA46A1010000009C95066799F246A1010000009E95066EDDEC46A1010000009F95068B28E846A101000000A0950645E8DC46A101000000039FFC11EBC810004F4B4C00BE72B1460E1B0948251FEF46485FBB8346A10100009CFC11E7C810004B4B4C00CED3B946BA91D2C64A2EA646E1012DBB8346A1010000A0FC11E9C810004D4B4C00E73A33C7EFDA0848005D9D46215EBB8346A101000000";

    public static bool Run()
    {
        bool ok = true;
        ok &= RunFieldBossListScenario();
        ok &= RunFieldBossFooterScenario();
        ok &= RunFixedTimesScenario();
        ok &= RunBossRecordScenario();
        ok &= RunLootScenario();
        ok &= RunUpdateStringsScenario();
        ok &= RunDecoderHookScenario();
        return ok;
    }

    private static bool RunUpdateStringsScenario()
    {
        Console.WriteLine("[selftest] quiet update line strings");
        bool ok = true;
        string path = System.IO.Path.Combine(AppContext.BaseDirectory, "assets", "i18n", "ui_strings.json");
        if (!System.IO.File.Exists(path))
        {
            return Report("ui_strings.json found", false);
        }

        using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(path));
        foreach (string key in new[] { "Main.UpdateDownloading", "Main.UpdateStaged", "Settings.UpdateStaged" })
        {
            bool has = doc.RootElement.TryGetProperty(key, out var entry)
                && entry.TryGetProperty("fr", out var fr) && !string.IsNullOrWhiteSpace(fr.GetString())
                && entry.TryGetProperty("en", out var en) && !string.IsNullOrWhiteSpace(en.GetString());
            ok &= Report($"{key} has fr and en", has);
        }

        return ok;
    }

    private static bool RunDecoderHookScenario()
    {
        Console.WriteLine("[selftest] decoder hooks (boss list, loot)");
        bool ok = true;
        Aion2FieldBosses.ResetForTests();
        Aion2Loot.ResetForTests();
        var decoder = new AionDPS.Aion2.Protocol.Aion2FrameDecoder(AionDPS.Aion2.Protocol.Aion2Protocol.Load(), new Aion2EntityDirectory());
        DateTime t = new(2026, 10, 16, 22, 42, 29);

        decoder.Decode(Hex(Boss315), t).ToArray();
        FieldBoss? gartua = Aion2FieldBosses.Maps.SelectMany(m => m.Bosses).FirstOrDefault(b => b.Npc == 2101074);
        ok &= Report("boss frame through the decoder: Gartua has a known state",
            gartua is not null && Aion2FieldBosses.StatusOf(gartua, t).Phase != BossPhase.Unknown);

        decoder.Decode(new byte[] { 0x21, 0x36, 0, 0, 0, 0, 0xF2, 0x03, 0, 0, 0, 0, 0, 0 }, t).ToArray();
        foreach (string hex in new[] { DropA, DropB, InvA, InvB, PickA, PickB })
        {
            decoder.Decode(Hex(hex), t.AddSeconds(1)).ToArray();
        }

        ok &= Report("loot frames through the decoder reach Aion2Loot",
            Aion2Loot.Sessions.Count == 1 && Aion2Loot.Sessions[0].Maps.Any(m => m.Items.Any(i => i.ItemId == 610530014)));

        Aion2FieldBosses.ResetForTests();
        Aion2Loot.ResetForTests();
        return ok;
    }

    private static byte[] Hex(string s) => Convert.FromHexString(s);

    private static bool RunFieldBossListScenario()
    {
        Console.WriteLine("[selftest] field boss list (opcode 01 91)");
        bool ok = true;
        Aion2FieldBosses.ResetForTests();

        const long timeMs = 1792190148937;
        byte[] f315 = Hex(Boss315);
        byte[] f412 = Hex(Boss412);

        bool p315 = Aion2FieldBosses.TryParse(f315, out int map315, out var slots315);
        ok &= Report("315-byte frame parses, map 1010, 24 slots", p315 && map315 == 1010 && slots315.Count == 24);
        var s21 = slots315.Count >= 21 ? slots315.FirstOrDefault(s => s.Number == 21) : default;
        ok &= Report("slot 21 dead, time 1792190148937", s21.Number == 21 && !s21.Alive && s21.TimeMs == timeMs);
        var s2 = slots315.FirstOrDefault(s => s.Number == 2);
        ok &= Report("slot 2 alive at -27290 / -80782", s2.Number == 2 && s2.Alive && Math.Abs(s2.X - -27290) < 1 && Math.Abs(s2.Y - -80782) < 1);

        bool p412 = Aion2FieldBosses.TryParse(f412, out int map412, out var slots412);
        var t21 = slots412.FirstOrDefault(s => s.Number == 21);
        ok &= Report("412-byte frame (second list after) parses, 24 slots, same slot 21",
            p412 && map412 == 1010 && slots412.Count == 24 && !t21.Alive && t21.TimeMs == timeMs);

        Aion2FieldBosses.Update(map315, slots315);
        FieldBoss? gartua = Aion2FieldBosses.Maps.SelectMany(m => m.Bosses).FirstOrDefault(b => b.Npc == 2101074);
        DateTime back = DateTimeOffset.FromUnixTimeMilliseconds(timeMs).LocalDateTime;
        if (gartua is null)
        {
            ok &= Report("Eternal Gartua in the json", false);
        }
        else
        {
            BossStatus before = Aion2FieldBosses.StatusOf(gartua, back.AddMinutes(-10));
            BossStatus after = Aion2FieldBosses.StatusOf(gartua, back.AddMinutes(1));
            ok &= Report("10 min before: Respawn at the local time", before.Phase == BossPhase.Respawn && before.At == back);
            ok &= Report("1 min after: Now", after.Phase == BossPhase.Now);
        }

        byte[] bad = [0x01, 0x91, 0x00, 0x00, 0xDF, 0x27, 0x09, 0x00, 0x00];
        ok &= Report("map 600031 rejected", !Aion2FieldBosses.TryParse(bad, out _, out _));
        ok &= Report("315 frame cut to 200 bytes rejected", !Aion2FieldBosses.TryParse(f315.AsSpan(0, 200), out _, out _));

        Aion2FieldBosses.ResetForTests();
        return ok;
    }

    /// <summary>The fixed times since the patch of 4 November: the executors on Thursday and Saturday only (the game's own list, read on Sunday 20 December, gave
    /// Thursday 24 at 21:40 as their return), Argo the Spirit King at 10:30 and 22:30. The « Prochains boss » card lists the soonest first.</summary>
    private static bool RunFixedTimesScenario()
    {
        Aion2FieldBosses.ResetForTests();
        var bosses = Aion2FieldBosses.Maps.SelectMany(m => m.Bosses).ToList();
        FieldBoss tamasa = bosses.First(b => b.Npc == 2600096), argo = bosses.First(b => b.Npc == 2600068);
        DateTime sunday = new(2026, 12, 20, 23, 32, 0);
        bool executors = Aion2FieldBosses.StatusOf(tamasa, sunday).At == new DateTime(2026, 12, 24, 21, 30, 0);
        bool spirit = Aion2FieldBosses.StatusOf(argo, sunday).At == new DateTime(2026, 12, 21, 10, 30, 0)
            && Aion2FieldBosses.StatusOf(argo, new DateTime(2026, 12, 21, 12, 0, 0)).At == new DateTime(2026, 12, 21, 22, 30, 0);
        var next = AionDPS.Schedule.FieldBossTimers.Soonest(sunday, 5);
        bool sorted = next.Count > 0 && next.Zip(next.Skip(1)).All(p => p.First.At <= p.Second.At) && next.All(n => n.At > sunday);
        bool ok = Report("executors on Thursday and Saturday only", executors);
        ok &= Report("Argo the Spirit King at 10:30 and 22:30", spirit);
        // The middle Abyss, open since the patch of 30 December: its three bosses on Thursday and Saturday, no longer on Monday.
        bool middle = new[] { 2600520, 2600521, 2600522 }.All(npc => Aion2FieldBosses.StatusOf(bosses.First(b => b.Npc == npc), new DateTime(2027, 1, 3, 12, 0, 0)).At == new DateTime(2027, 1, 7, 21, 30, 0));
        ok &= Report("Dramos, Ducal and Marakha on Thursday and Saturday only", middle);
        ok &= Report("no target power in the Abyss Outland (fixed by class there), shown elsewhere", AionDPS.Ui.TargetPowerView.HidesPower(190) && !AionDPS.Ui.TargetPowerView.HidesPower(20) && !AionDPS.Ui.TargetPowerView.HidesPower(1010));
        ok &= Report("next bosses, the soonest first", sorted);
        return ok;
    }

    /// <summary>The own record on a boss: only kills count, it only goes up, and it outlives the fight that gave it.</summary>
    private static bool RunBossRecordScenario()
    {
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"records-{Guid.NewGuid():N}.db");
        try
        {
            DateTime t0 = new(2026, 12, 20, 20, 0, 0);
            bool rises, tries, kept;
            using (var store = new AionDPS.History.FightStore(path))
            {
                void Add(int minute, double dps, bool cleared) => store.Insert(new AionDPS.History.FightDetail(
                    new AionDPS.History.FightSummary(0, "aion2", null, t0.AddMinutes(minute), t0.AddMinutes(minute + 2), "Atiel", "overlay", 1000, 2, "Moi", cleared),
                    [new AionDPS.History.FightParticipant("Moi", "Spiritmaster", "", true, false, 500, dps, 0, 0), new AionDPS.History.FightParticipant("Autre", "Cleric", "", false, false, 500, 999_999, 0, 0)],
                    [], new Dictionary<int, string>()));
                Add(0, 50_000, true);
                Add(5, 90_000, false);
                tries = store.Bests()[("Moi", "Atiel")].Dps == 50_000;
                Add(10, 60_000, true);
                Add(15, 55_000, true);
                rises = store.Bests()[("Moi", "Atiel")] is { Dps: 60_000 } best && best.StartedAt == t0.AddMinutes(10) && !store.Bests().ContainsKey(("Autre", "Atiel"));
                store.Prune(retentionDays: 36_500, maxFights: 1);
            }

            using (var again = new AionDPS.History.FightStore(path))
            {
                kept = again.Query(null, 10).Count == 1 && again.Bests()[("Moi", "Atiel")].Dps == 60_000;
            }

            bool ok = Report("a try is no record", tries);
            ok &= Report("the record goes up only, own character only", rises);
            ok &= Report("the record outlives the fight", kept);
            return ok;
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (string suffix in new[] { "", "-wal", "-shm" })
            {
                System.IO.File.Delete(path + suffix);
            }
        }
    }

    private static bool RunFieldBossFooterScenario()
    {
        Console.WriteLine("[selftest] field boss footer, reminder, settings");
        bool ok = true;
        Aion2FieldBosses.ResetForTests();
        byte[] f315 = Hex(Boss315);
        Aion2FieldBosses.TryParse(f315, out int map, out var slots);
        Aion2FieldBosses.Update(map, slots);
        DateTime t = DateTimeOffset.FromUnixTimeMilliseconds(1792190148937).LocalDateTime;
        int[] watched = [2101074];

        var before = AionDPS.Schedule.FieldBossTimers.Footer(watched, t.AddMinutes(-72), "fr");
        ok &= Report("72 min before: one entry Gartua, Respawn, 1h12",
            before.Count == 1 && before[0].ShortName == "Gartua" && before[0].Phase == BossPhase.Respawn && before[0].Left == TimeSpan.FromMinutes(72));
        var en = AionDPS.Schedule.FieldBossTimers.Footer(watched, t.AddMinutes(-72), "en");
        ok &= Report("English short name Gartua", en.Count == 1 && en[0].ShortName == "Gartua");
        var after = AionDPS.Schedule.FieldBossTimers.Footer(watched, t.AddMinutes(1), "fr");
        ok &= Report("1 min after: Now, no countdown", after.Count == 1 && after[0].Phase == BossPhase.Now && after[0].Left is null);
        // Its respawn time gone by is only a guess (somebody may have killed it since): "devrait être là" (Stacy, 2026-10-18).
        ok &= Report("respawn passed: estimated", after[0].Estimated);
        var unknown = AionDPS.Schedule.FieldBossTimers.Footer([2101217], t, "fr");
        ok &= Report("unknown watched boss: Unknown, Left null", unknown.Count == 1 && unknown[0].Phase == BossPhase.Unknown && unknown[0].Left is null);
        // Stacy, 2026-12-22: news less than 5 minutes old comes first, then 5 minutes each, going round in the order of priority
        var ordered = AionDPS.Schedule.FieldBossTimers.Footer([2101217, 2101074], t, "fr");
        ok &= Report("a boss whose time has just come goes before an unknown one", ordered.Count == 1 && ordered[0].ShortName == "Gartua");
        string First(int[] list, double minutes, double since = -600) =>
            AionDPS.Schedule.FieldBossTimers.Footer(list, t.AddMinutes(minutes), "fr", 1, t.AddMinutes(since))[0].ShortName;
        var names = Aion2FieldBosses.Maps.SelectMany(m => m.Bosses).ToDictionary(b => b.Npc, b => AionDPS.Schedule.FieldBossTimers.ShortName(b, "fr"));
        int[] nobody = Aion2FieldBosses.Maps.SelectMany(m => m.Bosses).Where(b => b.Rule is null && b.Npc != 2101074 && Aion2FieldBosses.StatusOf(b, t).Phase == BossPhase.Unknown)
            .DistinctBy(b => names[b.Npc]).Select(b => b.Npc).Take(2).ToArray();
        string one = names[nobody[0]], two = names[nobody[1]];
        ok &= Report("no news for 5 minutes: the next one, then the one after, then round again",
            First([2101074, nobody[0], nobody[1]], 4.9) == "Gartua" && First([2101074, nobody[0], nobody[1]], 5) == one && First([2101074, nobody[0], nobody[1]], 9.9) == one
            && First([2101074, nobody[0], nobody[1]], 10) == two && First([2101074, nobody[0], nobody[1]], 15) == "Gartua" && First([2101074, nobody[0], nobody[1]], 20) == one);
        ok &= Report("nothing known at all: the order of priority from the start, 5 minutes each",
            First(nobody, 0, 0) == one && First(nobody, 4.9, 0) == one && First(nobody, 5, 0) == two && First(nobody, 10, 0) == one);
        ok &= Report("the next boss with a known time has its turn, and the line 5 minutes before it comes",
            First([2101074, nobody[0], nobody[1]], -72, -72) == one && First([2101074, nobody[0], nobody[1]], -67, -72) == two && First([2101074, nobody[0], nobody[1]], -62, -72) == "Gartua"
            && First([nobody[0], nobody[1], 2101074], -4.9, -600) == "Gartua");
        ok &= Report("a single boss without news keeps the line", First([2101074], 300) == "Gartua");
        var reordered = AionDPS.Schedule.FieldBossTimers.Footer([2101074, 2101217], t, "fr");
        ok &= Report("moved up the list, a known boss comes first", reordered.Count == 1 && reordered[0].ShortName == "Gartua");
        // Stacy, 2026-12-07: a boss killed with its time known gives way to the next one, even when it is first in the list
        var killed = AionDPS.Schedule.FieldBossTimers.Footer([2101074, 2101217], t.AddMinutes(-72), "fr");
        ok &= Report("first in the list but dead with a known time: the unknown boss comes first", killed.Count == 1 && killed[0].Phase == BossPhase.Unknown);
        var killedThree = AionDPS.Schedule.FieldBossTimers.Footer([2101074, 2101217], t.AddMinutes(-72), "fr", 3);
        ok &= Report("the dead boss still shows after it", killedThree.Count == 2 && killedThree[1].ShortName == "Gartua" && killedThree[1].Phase == BossPhase.Respawn);
        var three = AionDPS.Schedule.FieldBossTimers.Footer([2101217, 2101074], t, "fr", 3);
        ok &= Report("three entries: the news first, then the list order", three.Count == 2 && three[0].ShortName == "Gartua" && three[1].Phase == BossPhase.Unknown);

        var r4 = AionDPS.Schedule.FieldBossTimers.Reminders(watched, t.AddMinutes(-4));
        ok &= Report("4 min before: Back=false", r4.Count == 1 && r4[0] is { Back: false, Npc: 2101074 } && r4[0].Respawn == t);
        ok &= Report("6 min before: none", AionDPS.Schedule.FieldBossTimers.Reminders(watched, t.AddMinutes(-6)).Count == 0);
        var r30 = AionDPS.Schedule.FieldBossTimers.Reminders(watched, t.AddSeconds(30));
        ok &= Report("30 s after: Back=true", r30.Count == 1 && r30[0].Back);
        ok &= Report("3 min after: none", AionDPS.Schedule.FieldBossTimers.Reminders(watched, t.AddMinutes(3)).Count == 0);

        // a second boss coming back at the same time: both reminders are returned
        var mapNow = Aion2FieldBosses.Maps.First(m => m.Id == 1010);
        int otherNpc = mapNow.Bosses[1].Npc; // slot 2
        long inOneMinute = new DateTimeOffset(t.AddMinutes(1)).ToUnixTimeMilliseconds();
        Aion2FieldBosses.Update(1010, slots.Select(sl => sl.Number == 2 ? sl with { Alive = false, TimeMs = inOneMinute } : sl).ToList());
        var both = AionDPS.Schedule.FieldBossTimers.Reminders([2101074, otherNpc], t.AddMinutes(-4).AddSeconds(30));
        ok &= Report("two bosses alerting at once: both returned",
            both.Any(x => x.Npc == 2101074 && !x.Back) && both.Any(x => x.Npc == otherNpc && !x.Back));

        Aion2FieldBosses.LoadFromText("[null]");
        Aion2FieldBosses.LoadFromText("{\"Bosses\":null,\"MapIds\":null}");
        Aion2FieldBosses.LoadFromText("{\"Bosses\":{\"2101074\":null}}");
        ok &= Report("damaged boss save files: no exception", true);

        var s = System.Text.Json.JsonSerializer.Deserialize<AionDPS.Ui.MeterSettings>("{\"WatchedFieldBosses\":[2100003]}");
        ok &= Report("saved watched list replaces the default", s is not null && s.WatchedFieldBosses.SequenceEqual([2100003]));
        var d = new AionDPS.Ui.MeterSettings();
        ok &= Report("defaults: timer on, reminder off, Gartua watched",
            d.ShowFieldBossTimer && !d.FieldBossReminder && d.WatchedFieldBosses.SequenceEqual([2101074]));

        Aion2FieldBosses.ResetForTests();
        return ok;
    }

    // Real frames of the loot of a solo run in Verteron (2026-10-16 22:42:29).
    private const string DropA = "1E56017AA8000092B06CC714390948007881463CEE6CC7682409480078814609AA0000220E9300DEF263240100000002068E030000001705158C7546A1010000010301";
    private const string DropB = "1E56017AA8000092B06CC71439094800788146045E6CC7AA250948007E814609AA0000240E9300F643DE1F0100000002068E030000001705158C7546A1010000010301";
    private const string InvA = "1B56010000EFBA020000160100F643DE1F0100000000000000040000000000000000000000000000050000";
    private const string InvB = "1B56010000B6D91500001D0000DEF263240100000000000000013800000000000000000000000000050000";
    private const string PickA = "1F56017AA8000009AA0000240E9300068E03000000170500";
    private const string PickB = "1F56017AA8000009AA0000220E9300068E03000000170500";
    private const string DropOther = "1E56013771000044B453C7DAF1084800B6824648D653C79A140948009482460CAA0000321E9300F643DE1F01000000024AFB030000001705ED947646A1010000010301";
    private const string PickOther = "1F5601377100000CAA0000321E93004AFB03000000170500";
    private const string DropGone = "1E560107AB00001C376FC71209044800A48146B7636FC7D0EC034800A281462DA70000B6119300F643DE1F01000000026BAD0300000018053EC87546A1010000010301";
    private const string PickGone = "1F560107AB00002DA70000B61193006BAD03000000180501";

    private static bool RunLootScenario()
    {
        Console.WriteLine("[selftest] loot (0x1E56 / 0x1B56 / 0x1F56)");
        bool ok = true;
        Aion2Loot.ResetForTests();
        DateTime t = new(2026, 10, 16, 22, 42, 29);
        void Feed(string hex, DateTime at)
        {
            byte[] f = Hex(hex);
            Aion2Loot.Observe((f[0] << 8) | f[1], f, at);
        }

        byte[] zone = [0x21, 0x36, 0, 0, 0, 0, 0xF2, 0x03, 0, 0, 0, 0, 0, 0];
        Aion2Loot.Observe(0x2136, zone, t);
        Feed(DropA, t.AddSeconds(1));
        Feed(DropB, t.AddSeconds(1));
        Feed(InvA, t.AddSeconds(1.2));
        Feed(InvB, t.AddSeconds(1.3));
        Feed(PickA, t.AddSeconds(1.5));
        Feed(PickB, t.AddSeconds(1.6));
        var s = Aion2Loot.Sessions;
        ok &= Report("one session, map 1010, two items", s.Count == 1 && s[0].Maps.Count == 1 && s[0].Maps[0].Zone == 1010 && s[0].Maps[0].Items.Count == 2);
        var items = s.Count > 0 && s[0].Maps.Count > 0 ? s[0].Maps[0].Items : new List<LootItem>();
        ok &= Report("610530014 x1 and 534660086 x1",
            items.Any(i => i.ItemId == 610530014 && i.Count == 1) && items.Any(i => i.ItemId == 534660086 && i.Count == 1));

        Feed(DropOther, t.AddSeconds(5));
        Feed(PickOther, t.AddSeconds(5.2));
        ok &= Report("another player's drop (no inventory add): still 2 items", Aion2Loot.Sessions[0].Maps[0].Items.Count == 2);
        Feed(DropGone, t.AddSeconds(8));
        Feed(PickGone, t.AddSeconds(8.2));
        ok &= Report("vanished drop (last byte 01): still 2 items", Aion2Loot.Sessions[0].Maps[0].Items.Count == 2);

        byte[] shortDrop = Hex(DropA)[..20];
        Feed(InvA, t.AddSeconds(9));
        Aion2Loot.Observe(0x1E56, shortDrop, t.AddSeconds(9));
        ok &= Report("truncated 0x1E56 (20 bytes) ignored", Aion2Loot.Sessions[0].Maps[0].Items.Count == 2);

        // same item picked again later in the same map merges
        Feed(DropA, t.AddSeconds(20));
        Feed(InvB, t.AddSeconds(20.1));
        Feed(PickB, t.AddSeconds(20.3));
        var merged = Aion2Loot.Sessions[0].Maps[0].Items.FirstOrDefault(i => i.ItemId == 610530014);
        ok &= Report("same item, same map: counts merge (2), still one session", merged is { Count: 2 } && Aion2Loot.Sessions.Count == 1);

        // 31 minutes later: a new session
        Feed(DropA, t.AddMinutes(40));
        Feed(InvB, t.AddMinutes(40).AddSeconds(0.1));
        Feed(PickB, t.AddMinutes(40).AddSeconds(0.3));
        ok &= Report("pickup 40 min later: new session, newest first", Aion2Loot.Sessions.Count == 2 && Aion2Loot.Sessions[0].Start > Aion2Loot.Sessions[1].Start);

        ok &= Report("ZoneName(1010,fr) is Verteron", Aion2Loot.ZoneName(1010, "fr") == "Verteron");
        ok &= Report("ZoneName(600002,fr) Grotte de Krao, 0 unknown, 4242 Zone 4242",
            Aion2Loot.ZoneName(600002, "fr") == "Grotte de Krao" && Aion2Loot.ZoneName(0, "fr") == "Carte inconnue" && Aion2Loot.ZoneName(4242, "en") == "Zone 4242");
        ok &= Report("Name(110630047,en) Spiritforged Orb", Aion2ItemNames.Name(110630047, "en") == "Spiritforged Orb");
        ok &= Report("Name(999999999,fr) Objet 999999999", Aion2ItemNames.Name(999999999, "fr") == "Objet 999999999");

        Aion2Loot.LoadFromText("{not json");
        ok &= Report("garbage store loads as empty, no exception", Aion2Loot.Sessions.Count == 0);
        Aion2Loot.LoadFromText("[null]");
        ok &= Report("[null] store loads as empty, no exception", Aion2Loot.Sessions.Count == 0);
        Aion2Loot.LoadFromText("{\"x\":1}");
        ok &= Report("object store loads as empty, no exception", Aion2Loot.Sessions.Count == 0);

        Aion2Loot.ResetForTests();
        return ok;
    }

    private static bool Report(string what, bool pass)
    {
        Console.WriteLine("  -> " + what + ": " + pass);
        return pass;
    }
}
