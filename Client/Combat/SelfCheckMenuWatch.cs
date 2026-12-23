using AionDPS.Ui;

namespace AionDPS.Combat;

/// <summary>The windows of the ☰ menu step aside for a game menu, told by the mouse arrow; the arrow of the meter's own window is no menu (Stacy, 2026-12-23: the
/// recap blinked while the mouse moved over it and stayed away while it did not).</summary>
internal static class SelfCheckMenuWatch
{
    public static bool Run()
    {
        // the fault, replayed without the fix, then the same with it
        var (blinks, _) = Recap(moving: true, knowsOwnWindow: false);
        var (_, staysUp) = Recap(moving: false, knowsOwnWindow: false);
        bool fault = blinks >= 6 && !staysUp;
        bool steady = Recap(true, true) == (0, true) && Recap(false, true) == (0, true);

        // a real menu still hides the windows, also when the mouse comes from the recap, and stays open while the mouse passes over a panel of the meter
        var t0 = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
        var detector = new MenuDetector();
        bool menu = false;
        for (int ms = 0; ms <= 1000; ms += 50)
        {
            menu = detector.Update(t0.AddMilliseconds(ms), true, true, false, false, null, overOwnWindow: ms < 500);
            if (ms == 500 && menu)
            {
                return Fail("a menu at once after the recap");
            }
        }

        bool real = menu;
        bool overPanel = detector.Update(t0.AddMilliseconds(1050), true, true, false, false, null, overOwnWindow: true)
            && detector.Update(t0.AddMilliseconds(3000), true, true, false, false, null, overOwnWindow: true);
        bool closes = detector.Update(t0.AddMilliseconds(3050), true, false, false, false) && !detector.Update(t0.AddMilliseconds(3400), true, false, false, false);
        _ = GameWindow.CursorOverOwnWindow(); // only that Windows answers

        bool ok = fault && steady && real && overPanel && closes;
        Console.WriteLine($"[menu watch] old fault seen {fault} ({blinks} blinks in 10 s), recap steady {steady}, real menu {real}, over a panel {overPanel}, closes {closes}: {ok}");
        return ok;
    }

    /// <summary>Ten seconds of the game in front with the mouse where the recap is. Windows draws the arrow for the recap while it is up; once it is gone, the game
    /// takes the arrow away at the next mouse move only. Returns how often the recap came and went, and whether it is up at the end.</summary>
    private static (int Changes, bool Up) Recap(bool moving, bool knowsOwnWindow)
    {
        var detector = new MenuDetector();
        var t0 = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
        bool up = true, arrow = true;
        int changes = 0;
        for (int ms = 0; ms < 10_000; ms += 50)
        {
            if (moving)
            {
                arrow = up;
            }

            bool aside = detector.Update(t0.AddMilliseconds(ms), true, arrow, false, false, null, knowsOwnWindow && up);
            if (up == aside)
            {
                up = !aside;
                changes++;
            }
        }

        return (changes, up);
    }

    private static bool Fail(string what)
    {
        Console.WriteLine($"[menu watch] {what}: False");
        return false;
    }
}
