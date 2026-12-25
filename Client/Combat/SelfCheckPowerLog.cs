using System.Buffers.Binary;
using AionDPS.Aion2;
using AionDPS.Upload;

namespace AionDPS.Combat;

/// <summary>What each change of the own combat power came from (Aion2PowerLog) and what of it goes to the forge, with the numbers and the frames of Stacy's test of 2026-12-25.</summary>
public static class SelfCheckPowerLog
{
    public static bool Run()
    {
        Console.WriteLine("[selftest] the own combat power, change by change");
        bool ok = true;
        const int me = 0x26C3;
        DateTime t = new(2026, 12, 25, 16, 6, 58, 202);
        var log = new Aion2PowerLog();
        var table = new Dictionary<int, int> { [1] = 90, [317] = 2038, [443] = 1208, [193] = 12_000, [425] = 3300, [307] = 9000, [426] = 3010, [4242] = 7 };
        var levels = new Dictionary<int, int> { [16760000] = 23 };
        var known = new Aion2PowerLog.Owner("Moi", 1303, "Elementalist", true);
        var owner = known;

        static byte[] PowerFrame(long now)
        {
            byte[] f = new byte[18];
            (f[0], f[1]) = (0x56, 0x36);
            BinaryPrimitives.WriteInt64LittleEndian(f.AsSpan(2), now);
            BinaryPrimitives.WriteInt64LittleEndian(f.AsSpan(10), 276_189);
            return f;
        }

        void See(byte[] f, DateTime at) => log.Observe((f[0] << 8) | f[1], f, at, () => owner);
        void Stats(DateTime at, params (int, int)[] changes) => log.NoteStats(at, me, changes);

        // the helmet taken off (frame as recorded, slot 2, Nuakum Helm 210330053), its stats first, its skill level 50 ms later
        byte[] off = new byte[66];
        Convert.FromHexString("1C56C34D5C0D00000102C561890C1002").CopyTo(off, 0);
        byte[] on = new byte[66];
        Convert.FromHexString("1C56C34DD30D0000010200000000000200000000000000008C0000000000000EC561890C1002").CopyTo(on, 0);
        ok &= Report("the piece is read when it goes off and when it comes back", Aion2PowerLog.TryReadEquip(off, out int who, out int gone) && who == me && gone == 210330053
            && Aion2PowerLog.TryReadEquip(on, out _, out int back) && back == 210330053);

        log.NoteSkillList([(16760000, 23), (16760010, 5), (100011, 1)]);
        log.NoteLoad(t.AddSeconds(-61));
        See(PowerFrame(275_970), t.AddSeconds(-60));
        log.NoteSheet(t.AddSeconds(-60), owner, table, null);
        Stats(t.AddSeconds(-1), (307, 9100)); // a buff a second earlier: not a cause
        Stats(t, (317, 2000), (443, 1000));
        See(PowerFrame(271_339), t);
        See(off, t);
        log.NoteSkill(t.AddMilliseconds(49), 16760000, 22);
        See(PowerFrame(271_039), t.AddMilliseconds(49));
        ok &= Report("nothing is sent while the player is still at it", log.Take(t.AddSeconds(10), TimeSpan.FromSeconds(30)) is null && log.Take(t.AddSeconds(25), TimeSpan.FromSeconds(30)) is null);
        var taken = log.Take(t.AddSeconds(40), TimeSpan.FromSeconds(30));
        ok &= Report("the power of the zone load goes with it", taken is { Snapshot: { Power: 275_970, Stats.Count: 8 } });
        ok &= Report("a helmet off: -4,631 for its two stats, then -300 for its skill level, both named", taken is { Changes: [var stats, var skill] }
            && stats is { From: 275_970, To: 271_339, Item: 210330053, Stats.Count: 2, Skills.Count: 0 } && stats.Stats[317] is [2038, 2000]
            && skill is { From: 271_339, To: 271_039, Item: 210330053, Stats.Count: 0, Skills.Count: 1 } && skill.Skills[16760000] is [23, 22]
            && stats.Base.ContainsKey(425) && !stats.Base.ContainsKey(4242));
        ok &= Report("what was taken is not sent twice", log.Take(t.AddMinutes(5), TimeSpan.FromSeconds(30)) is null);
        log.PutBack(taken!.Value.Changes, null);
        ok &= Report("a batch that failed goes again", log.Take(t.AddMinutes(5), TimeSpan.FromSeconds(30)) is { Changes.Count: 2 });

        // a rerolled line of a ring: 168 HP -> 30 block (as recorded)
        DateTime r = t.AddMinutes(10);
        Stats(r, (193, 11_832));
        See(PowerFrame(271_036), r);
        See(Convert.FromHexString("32560000FD0D030000270100C1000000000001FF001E0000000000000000"), r.AddMilliseconds(24));
        var line = log.Take(r.AddMinutes(1), TimeSpan.FromSeconds(30));
        ok &= Report("a changed line is told: health to 30 block", line is { Changes: [{ Line: [193, 0, 255, 30, 0, 0] }] });

        // a wing, a pet board and a pet's reroll (as recorded, 17:38 and 17:39)
        DateTime w = t.AddMinutes(14);
        See(Convert.FromHexString("95E20390D8CC01"), w);
        See(PowerFrame(271_474), w);
        See(Convert.FromHexString("90E2000006020000"), w.AddSeconds(5));
        See(PowerFrame(263_301), w.AddSeconds(5));
        See(Convert.FromHexString("189000000401020103C10039000000000000000A02019A012100000000000000040A0000000000000000000000"), w.AddSeconds(9));
        See(PowerFrame(263_232), w.AddSeconds(9));
        See(PowerFrame(263_233), w.AddSeconds(12));
        var named = log.Take(w.AddMinutes(1), TimeSpan.FromSeconds(30));
        ok &= Report("a wing, a pet board and a pet's reroll are named, the next change is not", named is { Changes: [var wing, var board, var roll, { Source: null }] }
            && wing.Source is [1, 30202000] && board.Source is [2, 6, 2] && roll.Source is [3, 193, 57, 410, 33]
            && ForgeUpload.ToJson(ForgeUpload.BuildPower("k", "test", named.Value.Changes, null)!).Contains("\"source\":[1,30202000]"));

        // a zone load: the power drops and climbs in three steps 5 s before the own character's frame, then the whole table comes
        DateTime z = t.AddMinutes(20);
        See(PowerFrame(209_805), z);
        See(PowerFrame(231_861), z.AddMilliseconds(150));
        See(PowerFrame(275_970), z.AddMilliseconds(195));
        log.NoteLoad(z.AddSeconds(5.4));
        log.NoteSheet(z.AddSeconds(5.6), owner, table, levels);
        var load = log.Take(z.AddMinutes(1), TimeSpan.FromSeconds(30));
        ok &= Report("a zone load is no change, but gives the power with the whole table", load is { Changes.Count: 0, Snapshot: { Power: 275_970, Stats.Count: 8, Skills.Count: 1 } });
        log.NoteLoad(z.AddMinutes(3));
        log.NoteSheet(z.AddMinutes(3), owner, table, levels);
        ok &= Report("the same power at the next load is not sent again", log.Take(z.AddMinutes(5), TimeSpan.FromSeconds(30)) is null);

        // what leaves the PC: own numbers and the own character's name
        var payload = ForgeUpload.BuildPower(new string('a', 32), "test", taken.Value.Changes, load!.Value.Snapshot);
        string json = payload is null ? "" : ForgeUpload.ToJson(payload);
        ok &= Report("sent: the character, the changes, the table; no fight and nothing else", payload is { Fight: null, Stats: null, Power: { Id.Length: 32, Changes.Count: 2 } }
            && json.Contains("\"power\":{\"id\":") && json.Contains("\"skills\":{\"16760000\":[23,22]}") && !json.Contains("fight") && !json.Contains("\"name\":\"Copain\"")
            && ForgeUpload.BuildPower(new string('b', 32), "test", taken.Value.Changes, load.Value.Snapshot)!.Power!.Id == payload!.Power!.Id
            && ForgeUpload.BuildPower(new string('a', 32), "test", [], null) is null);
        var old = Ui.MeterSettings.Parse("{\"ForgePower\":false}", out bool dirty);
        var chosen = Ui.MeterSettings.Parse("{\"ForgePower\":false,\"ForgePowerMigrated\":true}", out _);
        ok &= Report("on by default, switched on once in settings of before 1.1.175, and an unticked box stays unticked",
            new Ui.MeterSettings().ForgePower && old is { ForgePower: true, ForgePowerMigrated: true } && dirty && chosen is { ForgePower: false });

        See(PowerFrame(270_000), z.AddMinutes(10));
        log.Clear();
        ok &= Report("switched off, nothing is kept", log.Take(z.AddMinutes(30), TimeSpan.FromSeconds(30)) is null && log.Power == 270_000);
        owner = default;
        See(PowerFrame(269_000), z.AddMinutes(31));
        ok &= Report("an unknown character sends nothing", log.Take(z.AddMinutes(40), TimeSpan.FromSeconds(30)) is null);

        ok &= PointByPoint(PowerFrame);
        ok &= MidGame(PowerFrame);
        return ok;
    }

    /// <summary>Points put in by hand (Stacy's stigma, 2026-12-16 12:43, its own numbers): the power first, the level 50 ms later; taken back, the level is 0.</summary>
    private static bool PointByPoint(Func<long, byte[]> power)
    {
        DateTime t = new(2026, 12, 16, 12, 43, 20, 517);
        var log = new Aion2PowerLog();
        var owner = new Aion2PowerLog.Owner("Moi", 1303, "Elementalist", true);
        void See(long p, DateTime at) => log.Observe(Aion2PowerLog.PowerOpcode, power(p), at, () => owner);
        log.NoteSkillList([(16150000, 20), (16010000, 14)]);
        See(242_529, t.AddSeconds(-60));
        See(230_029, t);
        log.NoteSkill(t.AddMilliseconds(46), 16150000, 0);
        See(230_129, t.AddMilliseconds(1398));
        log.NoteSkill(t.AddMilliseconds(1447), 16150000, 1);
        See(230_229, t.AddMilliseconds(1549));
        log.NoteSkill(t.AddMilliseconds(1549), 16150010, 2); // the variant, with the power: not the skill's own frame
        log.NoteSkill(t.AddMilliseconds(1598), 16150000, 2);
        log.NoteSkill(t.AddMilliseconds(1598), 16010000, 14); // sent again, nothing changed
        See(230_329, t.AddSeconds(5)); // nothing behind it
        log.NoteSkill(t.AddSeconds(6), 16010000, 15); // too late to be its cause
        var sent = log.Take(t.AddMinutes(2), TimeSpan.FromSeconds(30));
        return Report("points put in by hand: each change is named by the level that follows it, from 20 to 0, then 1, then 2; a change with nothing behind it stays without a name",
            sent is { Changes: [var off, var one, var two, { Skills.Count: 0 }] } && off.Skills.Count == 1 && off.Skills[16150000] is [20, 0]
            && one.Skills[16150000] is [0, 1] && two.Skills.Count == 1 && two.Skills[16150000] is [1, 2]);
    }

    /// <summary>A meter started in the middle of the game (Stacy, 2026-12-25 16:48: updated, tested his arcana cards at once, nothing was sent), with the frames' own numbers.</summary>
    private static bool MidGame(Func<long, byte[]> power)
    {
        bool ok = true;
        const int me = 0x13E4;
        DateTime t = new(2026, 12, 25, 16, 48, 59, 732);
        var saved = new Aion2PowerLog.Owner("Moi", 1303, "Elementalist", false);

        // a card off, on, off again: 6,957 then the levels; the first time the values before it are not known
        static void Card(Aion2PowerLog log, Func<long, byte[]> power, DateTime t, Aion2PowerLog.Owner owner, int skill)
        {
            void See(long p, DateTime at) => log.Observe(Aion2PowerLog.PowerOpcode, power(p), at, () => owner);
            See(276_297, t.AddSeconds(-5));
            log.NoteStats(t, me, [(11, 51), (56, 223), (282, 4825)]);
            See(275_000, t);
            log.NoteSkill(t.AddMilliseconds(50), skill, 18);
            See(273_720, t.AddMilliseconds(50));
            log.NoteStats(t.AddSeconds(2), me, [(11, 76), (56, 283), (282, 5075)]);
            See(275_045, t.AddSeconds(2));
            log.NoteSkill(t.AddSeconds(2.05), skill, 22);
            See(276_297, t.AddSeconds(2.05));
        }

        var log = new Aion2PowerLog();
        Card(log, power, t, saved, 16300000);
        var sent = log.Take(t.AddMinutes(1), TimeSpan.FromSeconds(30));
        ok &= Report("started in the middle of the game: the card put back is kept whole, taken off it is left out (from what is not known)",
            sent is { Snapshot: null, Changes: [{ Name: "Moi", From: 273_720, To: 275_045 } a, { From: 275_045, To: 276_297 } b] }
            && a.Stats[56] is [223, 283] && a.Stats.Count == 3 && b.Skills[16300000] is [18, 22] && !a.Base.ContainsKey(425));

        log = new Aion2PowerLog();
        Card(log, power, t, saved, 11300000);
        ok &= Report("another class than the saved character's: kept without a name", log.Take(t.AddMinutes(1), TimeSpan.FromSeconds(30)) is null);
        log.NoteLoad(t.AddMinutes(2));
        log.NoteSheet(t.AddMinutes(2), new Aion2PowerLog.Owner("Autre", 1303, "Gladiator", true), new Dictionary<int, int> { [1] = 5, [425] = 3300 }, null);
        ok &= Report("named at the next zone change", log.Take(t.AddMinutes(3), TimeSpan.FromSeconds(30)) is { Changes: [{ Name: "Autre" }, _], Snapshot.Name: "Autre" });

        log = new Aion2PowerLog();
        Card(log, power, t, saved, 11300000);
        log.NoteLoad(t.AddMinutes(2));
        log.NoteSheet(t.AddMinutes(2), new Aion2PowerLog.Owner("Moi", 1303, "Elementalist", true), new Dictionary<int, int> { [1] = 5 }, null);
        ok &= Report("never given to a character of another class", log.Take(t.AddMinutes(3), TimeSpan.FromSeconds(30)) is { Changes.Count: 0, Snapshot.Name: "Moi" });

        // wings only: no skill level goes by, so the class stays unknown until the login that follows (Stacy, 2026-12-25 17:38: all 36 changes were lost)
        Aion2PowerLog Wings(string who, long after)
        {
            var wings = new Aion2PowerLog();
            wings.Observe(Aion2PowerLog.PowerOpcode, power(276_300), t.AddSeconds(-5), () => saved);
            wings.NoteStats(t, me, [(28, 3925)]);
            wings.Observe(Aion2PowerLog.WingOpcode, [0x95, 0xE2, 3, 0xD0, 0xD2, 0xCC, 0x01], t, () => saved);
            wings.Observe(Aion2PowerLog.PowerOpcode, power(275_000), t, () => saved);
            wings.NoteStats(t.AddSeconds(2), me, [(28, 3975)]);
            wings.Observe(Aion2PowerLog.PowerOpcode, power(276_300), t.AddSeconds(2), () => saved);
            wings.Observe(Aion2PowerLog.PowerOpcode, power(after), t.AddMinutes(2).AddMilliseconds(-50), () => saved);
            wings.NoteLoad(t.AddMinutes(2));
            wings.NoteSkillList([(16300000, 22)]);
            wings.NoteSheet(t.AddMinutes(2), new Aion2PowerLog.Owner(who, 1303, "Elementalist", true), new Dictionary<int, int> { [1] = 5, [28] = 3975 }, null);
            return wings;
        }

        ok &= Report("wings only, then a zone change: kept and named", Wings("Moi", 276_300).Take(t.AddMinutes(3), TimeSpan.FromSeconds(30)) is
            { Changes: [{ Name: "Moi", To: 275_000, Stats.Count: 0, Source: [1, 30_200_528] }, { To: 276_300, Stats.Count: 1, Source: null }] });
        ok &= Report("wings only, then another character logs in: left out", Wings("Autre", 276_300).Take(t.AddMinutes(3), TimeSpan.FromSeconds(30)) is { Changes.Count: 0 }
            && Wings("Moi", 150_000).Take(t.AddMinutes(3), TimeSpan.FromSeconds(30)) is { Changes.Count: 0 });
        return ok;
    }

    private static bool Report(string what, bool pass)
    {
        Console.WriteLine("  -> " + what + ": " + pass);
        return pass;
    }
}
