namespace AionDPS.Combat;

/// <summary>One boss of a dungeon run: who it was and when it went - from the first hit anyone struck it (so the failed tries, the resets and the pauses before the kill are in) to its death.</summary>
public sealed record RunBoss(int NpcId, string Name, DateTime Start, DateTime End);

/// <summary>One player of the recap: their deaths at each boss (null when they did not fight it, or when the game sent no hit points for
/// them), and over the whole run (<see cref="Total"/>, which also counts the deaths between two bosses).</summary>
public sealed record RunDeathRow(int PlayerId, IReadOnlyList<int?> PerBoss, int? Total);

/// <summary>
/// The "Morts du donjon" table (Stacy, 2026-11-09, for the first Ludra run): per player their deaths at each
/// boss of the run and in all, most deaths first. Pure: the caller says how to count the deaths of a player
/// over a span (see <see cref="Deaths"/>). Abyssal Forge: Ludra's own bosses are told apart by
/// <see cref="IsLudraBoss"/>; the last one, Eternal Ludra, closes the run (<see cref="IsFinalBoss"/>).
/// </summary>
public static class RunDeaths
{
    private const string LudraInstance = "Abyssal Forge: Ludra";
    private const string FinalBossName = "Eternal Ludra";

    /// <summary>A boss of Abyssal Forge: Ludra, Normal or Hard.</summary>
    public static bool IsLudraBoss(int npcId) =>
        Aion2.Protocol.Aion2BossCatalog.Find(npcId) is { } boss && boss.Instance.StartsWith(LudraInstance, StringComparison.Ordinal);

    /// <summary>The last boss of Ludra, Eternal Ludra: its death ends the run.</summary>
    public static bool IsFinalBoss(int npcId) =>
        Aion2.Protocol.Aion2BossCatalog.Find(npcId) is { } boss && boss.Instance.StartsWith(LudraInstance, StringComparison.Ordinal) && boss.Name == FinalBossName;

    /// <param name="bosses">The run's bosses, in the order they died.</param>
    /// <param name="players">Who to list.</param>
    /// <param name="deathsIn">A player's deaths between two moments; null when nothing is known of them there.</param>
    /// <param name="tookPart">Whether the player fought that boss: a death is only listed under a boss they fought (two groups can fight two bosses at once).</param>
    /// <param name="nameOf">Breaks ties: the same number of deaths, A to Z.</param>
    /// <param name="runStart">When the group entered the dungeon: the total then also counts the deaths in the trash before the first boss
    /// (Stacy, 2026-11-17: "toutes les morts du donjon"). Ignored when unknown or after the first boss's start.</param>
    public static List<RunDeathRow> Build(IReadOnlyList<RunBoss> bosses, IEnumerable<int> players, Func<int, DateTime, DateTime, int?> deathsIn, Func<int, RunBoss, bool> tookPart, Func<int, string> nameOf, DateTime? runStart = null)
    {
        var rows = new List<RunDeathRow>();
        if (bosses.Count == 0)
        {
            return rows;
        }

        DateTime from = bosses.Min(b => b.Start), to = bosses.Max(b => b.End);
        if (runStart is DateTime entered && entered > DateTime.MinValue && entered < from)
        {
            from = entered;
        }
        foreach (int player in players.Distinct())
        {
            var perBoss = bosses.Select(b => tookPart(player, b) ? deathsIn(player, b.Start, b.End) : null).ToList();
            rows.Add(new RunDeathRow(player, perBoss, deathsIn(player, from, to)));
        }

        // Players with unknown deaths go last: a "-" is not a clean run.
        return rows.OrderBy(r => r.Total is null).ThenByDescending(r => r.Total ?? 0).ThenBy(r => nameOf(r.PlayerId), StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}

/// <summary>How many of a player's hits really landed: a parried hit does about 0.4 of its damage (see <see cref="HitKind"/>),
/// which is what Précision is there to avoid (Stacy, 2026-11-09). The server sends no miss for a monster, so a hit that did
/// nothing is not seen: this is the share of hits that were not parried.</summary>
public static class HitRate
{
    /// <summary>Hits counted (a damage-over-time tick is not a hit) and how many were parried.</summary>
    public readonly record struct Result(int Hits, int Parried, int Crits = 0, int Perfects = 0, int Doubles = 0, int Multis = 0, int MultiKnown = 0, bool KindsKnown = false,
        long CritDamage = 0, long PerfectDamage = 0, long DoubleDamage = 0, long MultiDamage = 0)
    {
        public int Landed => Hits - Parried;

        /// <summary>Percent of the hits that were not parried; null with no hit.</summary>
        public double? LandedPercent => Hits > 0 ? 100.0 * Landed / Hits : null;

        /// <summary>The other rates a character sheet has: critical, perfect, powerful (the game's "Double Chance") and multi-hit; null when the fight does not
        /// tell (stored before the meter read it).</summary>
        public double? CritPercent => Hits > 0 ? 100.0 * Crits / Hits : null;
        public double? PerfectPercent => Hits > 0 && KindsKnown ? 100.0 * Perfects / Hits : null;
        public double? DoublePercent => Hits > 0 && KindsKnown ? 100.0 * Doubles / Hits : null;
        public double? MultiPercent => MultiKnown > 0 ? 100.0 * Multis / MultiKnown : null;
    }

    public static Result Of(IEnumerable<DamageEvent> events)
    {
        int hits = 0, parried = 0, crits = 0, perfects = 0, doubles = 0, multis = 0, multiKnown = 0;
        long critDamage = 0, perfectDamage = 0, doubleDamage = 0, multiDamage = 0; // a hit can be critical and perfect: it counts in both
        bool kinds = false;
        foreach (DamageEvent e in events)
        {
            if (e.IsHeal || e.IsTick)
            {
                continue;
            }

            hits++;
            if ((e.Kind & HitKind.Parry) != 0)
            {
                parried++;
            }

            crits += e.IsCritical ? 1 : 0;
            perfects += (e.Kind & HitKind.Perfect) != 0 ? 1 : 0;
            doubles += (e.Kind & HitKind.Double) != 0 ? 1 : 0;
            multis += e.MultiHits > 0 ? 1 : 0;
            critDamage += e.IsCritical ? e.Amount : 0;
            perfectDamage += (e.Kind & HitKind.Perfect) != 0 ? e.Amount : 0;
            doubleDamage += (e.Kind & HitKind.Double) != 0 ? e.Amount : 0;
            multiDamage += e.MultiHits > 0 ? e.Amount : 0;
            multiKnown += e.MultiHits is not null ? 1 : 0;
            kinds |= e.MultiHits is not null || (e.Kind & ~HitKind.Crit) != 0;
        }

        return new Result(hits, parried, crits, perfects, doubles, multis, multiKnown, kinds, critDamage, perfectDamage, doubleDamage, multiDamage);
    }
}
