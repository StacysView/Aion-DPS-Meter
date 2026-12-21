using AionDPS.Aion2;

namespace AionDPS.Schedule;

/// <summary>One watched boss in the overlay's footer: its short name, where it stands, and the time left
/// before it comes (Respawn and Fixed only).</summary>
public readonly record struct BossFooterEntry(string ShortName, BossPhase Phase, TimeSpan? Left, bool Estimated = false, int? Teleport = null);

/// <summary>A reminder about a watched boss: <see cref="Back"/> false while it is 5 minutes or less away,
/// true for 2 minutes from its return. The same boss, respawn and kind are the same alert.</summary>
public readonly record struct BossAlert(int Npc, DateTime Respawn, bool Back);

/// <summary>The watched field bosses (a setting, in the order of priority chosen in the boss window) as the overlay's footer and the mid-screen reminder show them.</summary>
public static class FieldBossTimers
{
    public static readonly TimeSpan ReminderLead = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan BackFor = TimeSpan.FromMinutes(2);

    public static IReadOnlyList<BossFooterEntry> Footer(IEnumerable<int> watched, DateTime now, string language, int take = 1)
    {
        var list = new List<BossFooterEntry>();
        foreach (int npc in watched)
        {
            if (Find(npc) is not { } boss)
            {
                continue;
            }

            BossStatus status = Aion2FieldBosses.StatusOf(boss, now);
            TimeSpan? left = status.Phase is BossPhase.Respawn or BossPhase.Fixed ? status.Remaining(now) : null;
            list.Add(new BossFooterEntry(ShortName(boss, language), status.Phase, left, status.Estimated, TeleportOf(boss)));
        }

        // The list order is the priority only while a boss is up or nothing is known of it (Stacy, 2026-12-07: « la priorité doit servir que quand on n'a
        // pas l'info »; Gartua just killed still showed « dans 10h59 » before the other bosses). A boss known dead with its time back gives way: those come
        // after, the soonest first. The reminders in the middle of the screen still come for every watched boss.
        var noInfo = list.Where(e => e.Phase is BossPhase.Now or BossPhase.Unknown);
        var timed = list.Where(e => e.Phase is not (BossPhase.Now or BossPhase.Unknown)).OrderBy(e => e.Left ?? TimeSpan.MaxValue);
        return noInfo.Concat(timed).Take(take).ToList();
    }

    /// <summary>The next bosses of all maps whose time is known, the soonest first (the « Prochains boss » card of the boss window). Bosses of the same name
    /// that come at the same moment (the three Nahma) are one line.</summary>
    public static IReadOnlyList<(FieldBossMap Map, FieldBoss Boss, DateTime At)> Soonest(DateTime now, int take) =>
        Aion2FieldBosses.Maps.SelectMany(m => m.Bosses.Select(b => (Map: m, Boss: b, Status: Aion2FieldBosses.StatusOf(b, now))))
            .Where(x => x.Status.Phase is BossPhase.Respawn or BossPhase.Fixed && x.Status.At > now)
            .Select(x => (x.Map, x.Boss, At: x.Status.At!.Value))
            .OrderBy(x => x.At)
            .DistinctBy(x => (x.Map.Key, x.Boss.NameIn("en"), x.At))
            .Take(take).ToList();

    /// <summary>Every reminder that is due now, in the order watched (two bosses can come back close together).</summary>
    public static IReadOnlyList<BossAlert> Reminders(IEnumerable<int> watched, DateTime now)
    {
        var alerts = new List<BossAlert>();
        foreach (int npc in watched)
        {
            if (Find(npc) is not { } boss)
            {
                continue;
            }

            BossStatus status = Aion2FieldBosses.StatusOf(boss, now);
            if (status.At is not { } at)
            {
                continue;
            }

            if (status.Phase is BossPhase.Respawn or BossPhase.Fixed && at - now <= ReminderLead)
            {
                alerts.Add(new BossAlert(npc, at, false));
                continue;
            }

            if (status.Phase == BossPhase.Now && now >= at && now - at < BackFor)
            {
                alerts.Add(new BossAlert(npc, at, true));
            }
        }

        return alerts;
    }

    /// <summary>"Gartua de l'éternité" and "Eternal Gartua" both become "Gartua": the first word in French, the last in the other languages.</summary>
    public static string ShortName(FieldBoss boss, string language)
    {
        string[] words = boss.NameIn(language).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? boss.NameIn(language) : language == "fr" ? words[0] : words[^1];
    }

    /// <summary>The number of the game's teleport nearest to a boss ("TP 56"), or null where the map's teleports are not numbered yet.</summary>
    public static int? TeleportOf(FieldBoss boss)
    {
        FieldBossMap? map = Aion2FieldBosses.Maps.FirstOrDefault(m => m.Bosses.Contains(boss));
        return map is null ? null : Aion2Teleports.Nearest(map.Key, boss.X, boss.Y)?.Number;
    }

    /// <summary>" - TP 56" to put after a boss line; nothing when the teleport is not known.</summary>
    public static string TeleportSuffix(int? teleport) => teleport is int n ? " - TP " + n : "";

    internal static FieldBoss? Find(int npc) =>
        Aion2FieldBosses.Maps.SelectMany(m => m.Bosses).FirstOrDefault(b => b.Npc == npc);
}
