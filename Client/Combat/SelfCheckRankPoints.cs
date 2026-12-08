using System.Buffers.Binary;
using AionDPS.Aion2;

namespace AionDPS.Combat;

/// <summary>The Abyss ranking points counter, with the numbers of the 2026-12-08 recording.</summary>
public static class SelfCheckRankPoints
{
    public static bool Run()
    {
        bool ok = true;
        DateTime t = new(2026, 12, 8, 22, 51, 0);
        static byte[] Change(long total)
        {
            byte[] f = new byte[11];
            f[0] = 0x73;
            f[1] = 0xE2;
            BinaryPrimitives.WriteUInt64LittleEndian(f.AsSpan(3), (ulong)total);
            return f;
        }

        static byte[] Own(long total)
        {
            byte[] f = [0x33, 0x36, 0x00, 0x03, 0x21, 0xF4, 0xCB, 0x1F, 0, 0, 0, 0, 0, 0, 0, 0, 0x08, 0x07];
            BinaryPrimitives.WriteUInt64LittleEndian(f.AsSpan(8), (ulong)total);
            return f;
        }

        void Feed(byte[] f, DateTime at) => Aion2RankPoints.Note((f[0] << 8) | f[1], f, at);

        Aion2RankPoints.Reset();
        Feed(Own(2_170_862), t);
        ok &= Report("rank points: nothing to show before a change", Aion2RankPoints.Now(t) is null);
        Feed(Change(2_174_796), t.AddSeconds(58));
        Feed(Change(2_175_202), t.AddSeconds(62));
        ok &= Report("rank points: +3,934 then +406 = +4,340 this hour and since the start",
            Aion2RankPoints.Now(t.AddMinutes(2)) is { Hour: 4_340, Session: 4_340 });
        Feed(Own(2_175_202), t.AddMinutes(10));
        ok &= Report("rank points: a zone change with the same total keeps the count", Aion2RankPoints.Now(t.AddMinutes(10)) is { Hour: 4_340 });
        Feed(Change(2_174_302), t.AddMinutes(20));
        ok &= Report("rank points: a loss counts (-900)", Aion2RankPoints.Now(t.AddMinutes(20)) is { Hour: 3_440, Session: 3_440 });
        ok &= Report("rank points: an hour later the hour is 0, the session stays", Aion2RankPoints.Now(t.AddMinutes(90)) is { Hour: 0, Session: 3_440 });
        Feed(Change(2_174_802), t.AddMinutes(95));
        ok &= Report("rank points: the next gain opens a new hour", Aion2RankPoints.Now(t.AddMinutes(96)) is { Hour: 500, Session: 3_940 });
        Feed(Change(1_200), t.AddMinutes(100));
        ok &= Report("rank points: the season's reset starts again", Aion2RankPoints.Now(t.AddMinutes(100)) is null);
        Feed(Own(50_000), t.AddMinutes(101));
        Feed(Change(50_406), t.AddMinutes(102));
        ok &= Report("rank points: another character starts its own count", Aion2RankPoints.Now(t.AddMinutes(102)) is { Hour: 406, Session: 406 });
        Aion2RankPoints.Reset();
        return ok;
    }

    private static bool Report(string what, bool pass)
    {
        Console.WriteLine("  -> " + what + ": " + pass);
        return pass;
    }
}
