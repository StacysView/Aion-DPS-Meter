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
        var table = new Dictionary<int, int> { [317] = 2000, [425] = 3300, [307] = 9000, [426] = 3010, [4242] = 7 };
        (string?, int) owner = ("Moi", 1303);

        static byte[] PowerFrame(long now)
        {
            byte[] f = new byte[18];
            (f[0], f[1]) = (0x56, 0x36);
            BinaryPrimitives.WriteInt64LittleEndian(f.AsSpan(2), now);
            BinaryPrimitives.WriteInt64LittleEndian(f.AsSpan(10), 276_189);
            return f;
        }

        void See(byte[] f, DateTime at) => log.Observe((f[0] << 8) | f[1], f, at, id => id == me, () => owner, () => table);

        // the helmet taken off (frame as recorded, slot 2, Nuakum Helm 210330053), its stats first, its skill level 50 ms later
        byte[] off = new byte[66];
        Convert.FromHexString("1C56C34D5C0D00000102C561890C1002").CopyTo(off, 0);
        byte[] on = new byte[66];
        Convert.FromHexString("1C56C34DD30D0000010200000000000200000000000000008C0000000000000EC561890C1002").CopyTo(on, 0);
        ok &= Report("the piece is read when it goes off and when it comes back", Aion2PowerLog.TryReadEquip(off, out int who, out int gone) && who == me && gone == 210330053
            && Aion2PowerLog.TryReadEquip(on, out _, out int back) && back == 210330053);

        See(PowerFrame(275_970), t.AddSeconds(-60));
        log.NoteStat(t.AddSeconds(-1), 317, 1990, 2000); // a buff a second earlier: not a cause
        log.NoteStat(t, 317, 2038, 2000);
        log.NoteStat(t, 443, 1208, 1000);
        See(PowerFrame(271_339), t);
        See(off, t);
        log.NoteSkill(t.AddMilliseconds(49), 16760000, 23, 22);
        See(PowerFrame(271_039), t.AddMilliseconds(49));
        ok &= Report("nothing is sent while the player is still at it", log.Take(t.AddSeconds(10), TimeSpan.FromSeconds(30)) is null && log.Take(t.AddSeconds(25), TimeSpan.FromSeconds(30)) is null);
        var taken = log.Take(t.AddSeconds(40), TimeSpan.FromSeconds(30));
        ok &= Report("a helmet off: -4,631 for its two stats, then -300 for its skill level, both named", taken is { Changes: [var stats, var skill] }
            && stats is { From: 275_970, To: 271_339, Item: 210330053, Stats.Count: 2, Skills.Count: 0 } && stats.Stats[317] is [2038, 2000]
            && skill is { From: 271_339, To: 271_039, Item: 210330053, Stats.Count: 0, Skills.Count: 1 } && skill.Skills[16760000] is [23, 22]
            && stats.Base.ContainsKey(425) && !stats.Base.ContainsKey(4242));
        ok &= Report("what was taken is not sent twice", log.Take(t.AddMinutes(5), TimeSpan.FromSeconds(30)) is null);
        log.PutBack(taken!.Value.Changes, null);
        ok &= Report("a batch that failed goes again", log.Take(t.AddMinutes(5), TimeSpan.FromSeconds(30)) is { Changes.Count: 2 });

        // a rerolled line of a ring: 168 HP -> 30 block (as recorded)
        DateTime r = t.AddMinutes(10);
        log.NoteStat(r, 193, 12_000, 11_832);
        See(PowerFrame(271_036), r);
        See(Convert.FromHexString("32560000FD0D030000270100C1000000000001FF001E0000000000000000"), r.AddMilliseconds(24));
        var line = log.Take(r.AddMinutes(1), TimeSpan.FromSeconds(30));
        ok &= Report("a changed line is told: health to 30 block", line is { Changes: [{ Line: [193, 0, 255, 30, 0, 0] }] });

        // a zone load: the power drops and climbs in three steps 5 s before the own character's frame, then the whole table comes
        DateTime z = t.AddMinutes(20);
        See(PowerFrame(209_805), z);
        See(PowerFrame(231_861), z.AddMilliseconds(150));
        See(PowerFrame(275_970), z.AddMilliseconds(195));
        log.NoteLoad(z.AddSeconds(5.4));
        ok &= Report("the table right behind a load is the load's", log.IsLoading(z.AddSeconds(5.6)) && !log.IsLoading(z.AddSeconds(9)));
        log.NoteSheet(z.AddSeconds(5.6), "Moi", 1303, table, new Dictionary<int, int> { [16760000] = 23 });
        var load = log.Take(z.AddMinutes(1), TimeSpan.FromSeconds(30));
        ok &= Report("a zone load is no change, but gives the power with the whole table", load is { Changes.Count: 0, Snapshot: { Power: 275_970, Stats.Count: 5, Skills.Count: 1 } });
        log.NoteSheet(z.AddMinutes(3), "Moi", 1303, table, new Dictionary<int, int> { [16760000] = 23 });
        ok &= Report("the same power at the next load is not sent again", log.Take(z.AddMinutes(5), TimeSpan.FromSeconds(30)) is null);

        // what leaves the PC: own numbers and the own character's name
        var payload = ForgeUpload.BuildPower(new string('a', 32), "test", taken.Value.Changes, load!.Value.Snapshot);
        string json = payload is null ? "" : ForgeUpload.ToJson(payload);
        ok &= Report("sent: the character, the changes, the table; no fight and nothing else", payload is { Fight: null, Stats: null, Power: { Id.Length: 32, Changes.Count: 2 } }
            && json.Contains("\"power\":{\"id\":") && json.Contains("\"skills\":{\"16760000\":[23,22]}") && !json.Contains("fight") && !json.Contains("\"name\":\"Copain\"")
            && ForgeUpload.BuildPower(new string('b', 32), "test", taken.Value.Changes, load.Value.Snapshot)!.Power!.Id == payload!.Power!.Id
            && ForgeUpload.BuildPower(new string('a', 32), "test", [], null) is null);
        ok &= Report("off unless the player ticks it", !new Ui.MeterSettings().ForgePower);

        See(PowerFrame(270_000), z.AddMinutes(10));
        log.Clear();
        ok &= Report("switched off, nothing is kept", log.Take(z.AddMinutes(30), TimeSpan.FromSeconds(30)) is null && log.Power == 270_000);
        owner = (null, 0);
        See(PowerFrame(269_000), z.AddMinutes(31));
        ok &= Report("an unknown character sends nothing", log.Take(z.AddMinutes(40), TimeSpan.FromSeconds(30)) is null);
        return ok;
    }

    private static bool Report(string what, bool pass)
    {
        Console.WriteLine("  -> " + what + ": " + pass);
        return pass;
    }
}
