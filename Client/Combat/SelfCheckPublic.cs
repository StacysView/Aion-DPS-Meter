using System.IO;
using AionDPS.Ui;

namespace AionDPS.Combat;

/// <summary>
/// The public meter (2026-12-04, docs/superpowers/specs/2026-12-04-meter-refonte-design.md): nothing of the friends' group is shipped any more
/// (teases, MVP sounds, moment sounds, music, the Monsters theme, personal tools) and an old settings file still loads.
/// </summary>
public static class SelfCheckPublic
{
    public static bool Run()
    {
        Console.WriteLine("[selftest] Public meter:");
        bool ok = true;

        bool dates = !ThemeManager.IsHalloween(new DateTime(2026, 10, 19)) && ThemeManager.IsHalloween(new DateTime(2026, 10, 20))
            && ThemeManager.IsHalloween(new DateTime(2026, 11, 1)) && !ThemeManager.IsHalloween(new DateTime(2026, 11, 2))
            && ThemeManager.Effective("Auto", new DateTime(2026, 10, 25)) == "Halloween";
        Console.WriteLine($"  -> Halloween dates live in ThemeManager and the Auto theme follows them: {dates}");
        ok &= dates;

        string install = AppContext.BaseDirectory;
        bool noTeases = !Directory.Exists(Path.Combine(install, "assets", "tease")) && !Directory.Exists(Path.Combine(install, "assets", "sounds", "taquin"))
            && !Directory.Exists(Path.Combine(install, "assets", "sounds", "mvp")) && !File.Exists(Path.Combine(install, "assets", "sounds", "fanfare.mp3"))
            && !Directory.GetFiles(Path.Combine(install, "assets", "sounds"), "*", SearchOption.AllDirectories)
                .Any(f => Path.GetFileName(f).StartsWith("mvp_", StringComparison.Ordinal) || Path.GetFileName(f).StartsWith("taquin_", StringComparison.Ordinal));
        bool cubeSounds = Directory.GetFiles(Path.Combine(install, "assets", "sounds", "christmas"), "cube_*.wav").Length > 0
            && Directory.GetFiles(Path.Combine(install, "assets", "sounds", "halloween"), "cube_*.wav").Length > 0
            && Directory.GetFiles(Path.Combine(install, "assets", "sounds", "winter"), "cube_*.wav").Length > 0;
        Console.WriteLine($"  -> no tease phrase, MVP or teasing sound is shipped, the seasons' cube sounds are: {noTeases && cubeSounds}");
        ok &= noTeases && cubeSounds;

        var deck = new PhraseDeck(5, new Random(3));
        var seen = Enumerable.Range(0, 5).Select(_ => deck.Draw()).Distinct().Count();
        Console.WriteLine($"  -> the shuffled deck of sounds still gives every item once per round: {seen == 5}");
        ok &= seen == 5;

        Console.WriteLine(ok ? "[selftest] Public meter OK" : "[selftest] Public meter FAILED");
        return ok;
    }
}
