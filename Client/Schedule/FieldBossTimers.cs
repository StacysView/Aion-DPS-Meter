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

    /// <summary>How long a boss keeps the line without news of it before the next one takes over (Stacy, 2026-12-22: « au bout de 5 minutes, sans info sur le
    /// boss, ça passe au prochain »; in the Abyss the line stayed on a boss surely dead and never told the next one).</summary>
    public static readonly TimeSpan TurnFor = TimeSpan.FromMinutes(5);

    private static readonly DateTime Started = DateTime.Now;

    /// <summary>The watched bosses for the overlay, the first one on the line:
    /// <list type="number">
    /// <item>those with news less than <see cref="TurnFor"/> old (seen there, or their time has just come), in the order of priority;</item>
    /// <item>the known ones that come within <see cref="ReminderLead"/>, the soonest first;</item>
    /// <item>the ones without fresh news, <see cref="TurnFor"/> each in the order of priority, going round; the next boss whose time is known has its turn
    /// after them;</item>
    /// <item>the other known ones, the soonest first (Stacy, 2026-12-07: a boss just killed gives way).</item>
    /// </list>
    /// The round starts after the boss whose news went stale last, or at the top of the list when nothing was known since <paramref name="since"/> (the start
    /// of the meter).</summary>
    public static IReadOnlyList<BossFooterEntry> Footer(IEnumerable<int> watched, DateTime now, string language, int take = 1, DateTime? since = null)
    {
        var fresh = new List<BossFooterEntry>();
        var round = new List<(BossFooterEntry Entry, DateTime? Stale)>();
        var timed = new List<BossFooterEntry>();
        foreach (int npc in watched)
        {
            if (Find(npc) is not { } boss)
            {
                continue;
            }

            BossStatus status = Aion2FieldBosses.StatusOf(boss, now);
            TimeSpan? left = status.Phase is BossPhase.Respawn or BossPhase.Fixed ? status.Remaining(now) : null;
            var entry = new BossFooterEntry(ShortName(boss, language), status.Phase, left, status.Estimated, TeleportOf(boss));
            if (status.Phase is not (BossPhase.Now or BossPhase.Unknown))
            {
                timed.Add(entry);
                continue;
            }

            // the last news: the game's list said something of it, or its time has come
            DateTime? news = status.Phase == BossPhase.Now ? new[] { status.At, status.SeenAt }.Where(d => d <= now).Max() : null;
            if (now - news < TurnFor)
            {
                fresh.Add(entry);
            }
            else
            {
                round.Add((entry, news + TurnFor));
            }
        }

        timed = timed.OrderBy(e => e.Left ?? TimeSpan.MaxValue).ToList();
        var soon = timed.Where(e => e.Left <= ReminderLead).ToList();
        timed.RemoveAll(soon.Contains);

        DateTime from = since ?? Started;
        int start = 0;
        for (int i = 0; i < round.Count; i++)
        {
            if (round[i].Stale is { } stale && stale > from)
            {
                from = stale;
                start = i + 1;
            }
        }

        var turns = round.Select(r => r.Entry).ToList();
        if (turns.Count > 0 && timed.Count > 0)
        {
            turns.Add(timed[0]);
            timed.RemoveAt(0);
        }

        if (turns.Count > 0)
        {
            int first = (int)((start + Math.Max(0, (long)((now - from) / TurnFor))) % turns.Count);
            turns = [.. turns.Skip(first), .. turns.Take(first)];
        }

        return fresh.Concat(soon).Concat(turns).Concat(timed).Take(take).ToList();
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
