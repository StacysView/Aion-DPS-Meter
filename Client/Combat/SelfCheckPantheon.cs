using AionDPS.Aion2;
using AionDPS.Upload;

namespace AionDPS.Combat;

/// <summary>The own Pantheon (Aion2Pantheon) with the frames of Stacy's test of 2026-12-26, and what of it goes to the forge.</summary>
public static class SelfCheckPantheon
{
    private const string Login = "AF8A270900000000B40000000034000000040C000000000D000000000E0000000020000000001F040000002B00000000EE030000002300000005B6000000007600000006360000000CEC030000003D00000000B7000000007700000001B80000000A7800000008FF0300000EBA000000007A0000000BB100000002B200000003FE03000000B300000000B500000007BB00000009E80300000DE90300000FEA03000000F003000000F503000000FD030000100904000000891300001192130000009713000000";

    public static bool Run()
    {
        Console.WriteLine("[selftest] the own Pantheon: pieces owned and placed");
        bool ok = true;
        var pantheon = new Aion2Pantheon();
        void See(string hex)
        {
            byte[] f = Convert.FromHexString(hex);
            pantheon.Note((f[0] << 8) | f[1], f);
        }

        See("B18A02B8000000002B00000003");
        pantheon.NoteCharacter();
        ok &= Report("a change without the login list says nothing", pantheon.Now is null);
        See(Login);
        ok &= Report("the login list waits for the frame that names the character", pantheon.Now is null);
        pantheon.NoteCharacter();
        ok &= Report("39 pieces owned, 17 placed, the colossus among them", pantheon.Now is { Owned.Count: 39, Placed.Count: 17 } first && first.Placed.Contains(5001) && !first.Placed.Contains(1055));
        See("B18A02FD030000001F04000010");
        ok &= Report("a statue replaced: one leaves, the other takes its place", pantheon.Now is { Placed.Count: 17 } second && second.Placed.Contains(1055) && !second.Placed.Contains(1021));
        See("B18A011027000005");
        ok &= Report("a new piece, placed at once: owned, and the piece that was there is off", pantheon.Now is { Owned.Count: 40, Placed.Count: 17 } third && third.Placed.Contains(10000));
        ok &= Report("a frame that is not such a list changes nothing", !Aion2Pantheon.TryRead(Convert.FromHexString(Login + "00"), out _)
            && !Aion2Pantheon.TryRead(Convert.FromHexString("B18A02B8000000002B00000012"), out _) && !Aion2Pantheon.TryRead(Convert.FromHexString("B18A02B800000000B800000003"), out _)
            && !Aion2Pantheon.TryRead(Convert.FromHexString("B18A00"), out _));

        var small = new Aion2Pantheon.State([9, 13, 5001], [9, 5001]);
        var sheet = new StatSnapshot(DateTime.Now, new Dictionary<int, int> { [318] = 272 });
        string json = ForgeUpload.ToJson(ForgeUpload.BuildSync("Moi", 1303, new string('a', 32), "test", null, sheet, null, null, small)!);
        ok &= Report("it goes to the forge with the stat sheet, and not at all when unknown", json.Contains("\"pantheon\":{\"owned\":[9,13,5001],\"placed\":[9,5001]}")
            && !ForgeUpload.ToJson(ForgeUpload.BuildSync("Moi", 1303, new string('a', 32), "test", null, sheet, null)!).Contains("pantheon"));
        See(Login);
        ok &= Report("another login: the old list is not taken for the new character's", pantheon.Now is null);
        return ok;
    }

    private static bool Report(string what, bool ok)
    {
        Console.WriteLine($"  -> {what} ({ok})");
        return ok;
    }
}
