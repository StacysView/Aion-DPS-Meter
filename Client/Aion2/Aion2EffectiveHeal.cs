using AionDPS.Combat;

namespace AionDPS.Aion2;

/// <summary>
/// Turns heals into useful heals: the part that filled missing hit points, not the overheal on a
/// target already full. Heal frames carry the raw amount only, but the server sends every party
/// member's hit points about once a second (Aion2FrameDecoder.DecodeHp), right after the heals that
/// changed them. Measured on a Borgoth run with two healers (2026-12-05, 1,717 heal groups): the
/// next reading equals min(previous + heals, maximum) on two thirds of them, and the rest had a
/// blow in between. Raw heals were 7.09 M, useful heals 4.27 M (60 %).
/// So each target's hit points are followed from its last reading, minus the blows it took, plus
/// the useful part of each heal; a heal counts only up to the hit points missing at that moment.
/// Without a recent reading (an entity outside the party, the first seconds) the heal stays raw.
/// </summary>
public sealed class Aion2EffectiveHeal
{
    /// <summary>A reading older than this no longer says how full the target is.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(5);

    private readonly Aion2HitPoints _hitPoints;
    private readonly Func<int, bool> _isPlayer;
    private readonly Dictionary<int, (long Hp, DateTime At)> _now = new();

    /// <param name="isPlayer">Only heals on players are cut: a monster healing itself (a boss back to full) stays whole, the fight's hit-point check counts on it.</param>
    public Aion2EffectiveHeal(Aion2HitPoints hitPoints, Func<int, bool> isPlayer)
    {
        _hitPoints = hitPoints;
        _isPlayer = isPlayer;
    }

    /// <summary>Raw heal total seen, before capping (diagnostics).</summary>
    public long RawHealed { get; private set; }

    /// <summary>A hit-point reading from the server: the target's true value again.</summary>
    public void NoteReading(int entityId, DateTime at, long hp) => _now[entityId] = (hp, at);

    /// <summary>The events of one frame with each heal cut to its useful part (dropped when nothing of it was useful); blows lower the followed hit points.</summary>
    public IEnumerable<DamageEvent> Apply(IEnumerable<DamageEvent> events)
    {
        List<DamageEvent>? result = null;
        foreach (DamageEvent e in events)
        {
            result ??= new List<DamageEvent>();
            if (!e.IsHeal)
            {
                if (_now.TryGetValue(e.TargetObjectId, out var known))
                {
                    _now[e.TargetObjectId] = (Math.Max(0, known.Hp - e.Amount), known.At);
                }

                result.Add(e);
                continue;
            }

            RawHealed += e.Amount;
            long useful = Useful(e.TargetObjectId, e.Timestamp, e.Amount);
            if (useful > 0)
            {
                result.Add(useful == e.Amount ? e : e with { Amount = useful });
            }
        }

        return result ?? (IEnumerable<DamageEvent>)Array.Empty<DamageEvent>();
    }

    private long Useful(int target, DateTime at, long amount)
    {
        if (!_isPlayer(target) || !_now.TryGetValue(target, out var known) || at - known.At > Fresh || _hitPoints.HighestSeen(target) is not long max || max <= 0)
        {
            return amount;
        }

        // A dead target takes no heal; a revive comes with its own reading.
        if (known.Hp == 0)
        {
            return 0;
        }

        long useful = Math.Clamp(max - known.Hp, 0, amount);
        _now[target] = (known.Hp + useful, known.At);
        return useful;
    }
}
