namespace AionDPS.Combat;

/// <summary>
/// What critical, perfect, powerful (the game's "Double Chance") and multi-hits ADDED to a player's damage, next to what the same hits would have done without them (Stacy,
/// 2026-12-31: the totals of the four kinds overlap and add up to more than the damage done). The five parts always add up to the damage.
/// Measured on 158,000 hits of four recordings (strikes of one cast on one target compared with each other, 2026-12-31): powerful is x2.000 for everybody; perfect is x1.06 to 1.11 and
/// critical x1.58 to 2.33, each player their own (their attack range, their critical damage), so both are read from the fight itself; multi-hit is x1.06, 1.12, 1.17 and 1.25 for one to
/// four extra hits, a little more for some players. The factors multiply each other. Checked against the average of the plain hits alone: the normal damage is right within 2 or 3 % for
/// most players, 7 % at worst.
/// </summary>
public static class HitBonus
{
    /// <summary>The damage split; <see cref="CritFactor"/> and the others are the factors of the player's own hits (a summon has its own).</summary>
    public sealed record Result(long Normal, long Crit, long Perfect, long Double, long Multi, double CritFactor, double PerfectFactor, double MultiFactor)
    {
        public long Total => Normal + Crit + Perfect + Double + Multi;
    }

    private const double DefaultPerfect = 1.09, DefaultMulti = 1.24;

    /// <summary>Part of the four-extra-hits bonus (its logarithm) that one, two and three extra hits give: 1.060, 1.118, 1.172 against 1.247.</summary>
    private static readonly double[] MultiShare = { 0, 0.264, 0.505, 0.719, 1 };

    /// <summary>Pairs of hits needed to trust a factor: hits at most a second apart (same buffs), else ten seconds apart.</summary>
    private const int NeededClose = 20, NeededFar = 40;

    /// <summary>The split of a player's damage events, or null when it cannot be told honestly: a fight stored before the meter read the multi-hits, or too few hits to measure
    /// what this player's criticals are worth. Heals are left out; a damage-over-time tick is normal damage.</summary>
    public static Result? Of(IEnumerable<DamageEvent> events)
    {
        var damage = events.Where(e => !e.IsHeal && e.Amount > 0).ToList();
        var hits = damage.Where(e => !e.IsTick).ToList();
        if (hits.Count == 0 || hits.Any(e => e.MultiHits is null))
        {
            return null;
        }

        // The player's own hits share one set of factors, whatever the skill. A summon has its own critical damage (a spirit's critical x1.36 where its master's is x1.66, and
        // the Elementalist's summons are not all alike): each of its skills is measured apart, else all the summons together, else as the player's.
        if (FactorsOf(hits.Where(e => !e.FromSummon).ToList()) is not Factors own)
        {
            return null;
        }

        var summoned = hits.Where(e => e.FromSummon).ToList();
        Factors anySummon = summoned.Count == 0 ? own : FactorsOf(summoned) ?? own;
        var perSummon = summoned.GroupBy(e => e.SkillId).ToDictionary(g => g.Key, g => FactorsOf(g.ToList()) ?? anySummon);
        double critAdded = 0, perfectAdded = 0, doubleAdded = 0, multiAdded = 0;
        foreach (DamageEvent e in hits)
        {
            Factors f = e.FromSummon ? perSummon[e.SkillId] : own;
            double c = e.IsCritical ? Math.Log(f.Crit) : 0, p = Has(e, HitKind.Perfect) ? Math.Log(f.Perfect) : 0, d = Has(e, HitKind.Double) ? Math.Log(2) : 0, m = Math.Log(f.Multi) * MultiShare[Math.Clamp(e.MultiHits ?? 0, 0, 4)];
            double all = c + p + d + m;
            if (all <= 0)
            {
                continue;
            }

            // a hit with several of them: what they added together is shared by their weight, nothing counted twice
            double unit = e.Amount * (1 - Math.Exp(-all)) / all;
            critAdded += unit * c;
            perfectAdded += unit * p;
            doubleAdded += unit * d;
            multiAdded += unit * m;
        }

        long Whole(double value) => (long)Math.Round(value);
        long total = damage.Sum(e => e.Amount);
        return new Result(total - Whole(critAdded) - Whole(perfectAdded) - Whole(doubleAdded) - Whole(multiAdded), Whole(critAdded), Whole(perfectAdded), Whole(doubleAdded), Whole(multiAdded), own.Crit, own.Perfect, own.Multi);
    }

    private sealed record Factors(double Crit, double Perfect, double Multi);

    /// <summary>What a critical, a perfect hit and four extra hits are worth in these hits; null when they have criticals but not enough of them to measure one (no usual value to
    /// fall back on: it goes from x1.3 to x2.3).</summary>
    private static Factors? FactorsOf(List<DamageEvent> hits)
    {
        var close = Compare(hits, TimeSpan.FromSeconds(1));
        var far = new Lazy<(List<double> Crit, List<double> Perfect, List<double> Multi)>(() => Compare(hits, TimeSpan.FromSeconds(10)));
        double? Factor(Func<(List<double> Crit, List<double> Perfect, List<double> Multi), List<double>> kind, double low, double high)
        {
            List<double> found = kind(close);
            if (found.Count < NeededClose)
            {
                found = kind(far.Value);
                if (found.Count < NeededFar)
                {
                    return null;
                }
            }

            double factor = Math.Exp(Median(found));
            return factor >= low && factor <= high ? factor : null;
        }

        double crit = 1;
        if (hits.Any(e => e.IsCritical))
        {
            if (Factor(c => c.Crit, 1.15, 3.5) is not double measured)
            {
                return null;
            }

            crit = measured;
        }

        return new Factors(crit, Factor(c => c.Perfect, 1.0, 1.25) ?? DefaultPerfect, Factor(c => c.Multi, 1.18, 1.38) ?? DefaultMulti);
    }

    private static bool Has(DamageEvent e, HitKind kind) => (e.Kind & kind) != 0;

    /// <summary>Hits of one skill on one target, close in time, that differ by one thing only: the logarithm of what that thing changed.</summary>
    private static (List<double> Crit, List<double> Perfect, List<double> Multi) Compare(List<DamageEvent> hits, TimeSpan within)
    {
        List<double> crit = new(), perfect = new(), multi = new();
        foreach (var group in hits.Where(e => !Has(e, HitKind.Parry)).GroupBy(e => (e.TargetObjectId, e.SkillId, e.Skill, e.FromSummon)))
        {
            var list = group.OrderBy(e => e.Timestamp).ToList();
            for (int i = 0; i < list.Count; i++)
            {
                for (int j = i + 1; j < list.Count && j <= i + 8 && list[j].Timestamp - list[i].Timestamp <= within; j++)
                {
                    DamageEvent a = list[i], b = list[j];
                    bool otherCrit = a.IsCritical != b.IsCritical, otherPerfect = Has(a, HitKind.Perfect) != Has(b, HitKind.Perfect), otherMulti = a.MultiHits != b.MultiHits;
                    if ((otherCrit ? 1 : 0) + (otherPerfect ? 1 : 0) + (otherMulti ? 1 : 0) != 1)
                    {
                        continue;
                    }

                    double change = Math.Log((double)b.Amount / a.Amount) - ((Has(b, HitKind.Double) ? 1 : 0) - (Has(a, HitKind.Double) ? 1 : 0)) * Math.Log(2);
                    if (otherCrit)
                    {
                        crit.Add(b.IsCritical ? change : -change);
                    }
                    else if (otherPerfect)
                    {
                        perfect.Add(Has(b, HitKind.Perfect) ? change : -change);
                    }
                    else if (Math.Min(a.MultiHits ?? 0, b.MultiHits ?? 0) == 0 && Math.Max(a.MultiHits ?? 0, b.MultiHits ?? 0) == 4)
                    {
                        multi.Add(b.MultiHits == 4 ? change : -change);
                    }
                }
            }
        }

        return (crit, perfect, multi);
    }

    private static double Median(List<double> values)
    {
        values.Sort();
        int middle = values.Count / 2;
        return values.Count % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2;
    }
}
