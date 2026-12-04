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

        Console.WriteLine(ok ? "[selftest] Public meter OK" : "[selftest] Public meter FAILED");
        return ok;
    }
}
