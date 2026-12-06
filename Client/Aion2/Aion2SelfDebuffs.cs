namespace AionDPS.Aion2;

/// <summary>
/// The debuffs running on the local player (Stacy, 2026-12-06, from a screenshot of a game's « Stunned · 41 seconds »: "juste pour nous dire quand on est stun,
/// silence, scellé… en PvP en tout cas, et plus largement"). Fed by the own effect frames (0x2A38 on, 0x2B38 renewed, 0x2C38 ended; see
/// Aion2FrameDecoder.DecodeOwnEffect): an effect counts when the game lists it as a debuff, when it lasts a second or more and has an end, and when the player did
/// not put it on himself (his own skills leave endless side states). Unlike the healers' card, players count as casters too: PvP is the point. SkeeveTV's
/// DebuffSelfView (MIT) shows the same from monsters only. Thread-safe: the decoder writes from the capture thread, the panel reads on its timer.
/// </summary>
public sealed class Aion2SelfDebuffs
{
    /// <summary>Shorter than this is gone before it could be read (a knock-back of 0.2 s).</summary>
    public static readonly TimeSpan MinDuration = TimeSpan.FromSeconds(1);

    /// <summary>A longer debuff is a lasting state (a death penalty...), not a moment to react to.</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(2);

    private readonly object _gate = new();
    private readonly Dictionary<int, (long Effect, DateTime Start, DateTime Until)> _running = new();

    /// <summary>One debuff on the player now: the effect, its kind (see <see cref="Aion2PartyDebuffs.KindOf"/>, null = unknown), its English name, when it ends and how long it lasts.</summary>
    public sealed record Running(long Effect, string? Kind, string Name, DateTime Until, TimeSpan Length);

    public void NoteOn(DateTime now, int instance, long effectId, uint durationMs, bool endless, bool fromSelf)
    {
        if (endless || fromSelf || durationMs == uint.MaxValue)
        {
            return;
        }

        TimeSpan length = TimeSpan.FromMilliseconds(durationMs);
        if (length < MinDuration || length > MaxDuration || !Aion2PartyDebuffs.IsDebuff(effectId))
        {
            return;
        }

        lock (_gate)
        {
            _running[instance] = (effectId, now, now + length);
        }
    }

    public void NoteEnd(IEnumerable<int> instances)
    {
        lock (_gate)
        {
            foreach (int instance in instances)
            {
                _running.Remove(instance);
            }
        }
    }

    /// <summary>The player died: every effect on him goes.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _running.Clear();
        }
    }

    /// <summary>The debuffs running at <paramref name="now"/>, one per effect (the latest of the same effect), the one that ends last first.</summary>
    public IReadOnlyList<Running> Active(DateTime now)
    {
        List<(long Effect, DateTime Start, DateTime Until)> lines;
        lock (_gate)
        {
            foreach (int gone in _running.Where(r => r.Value.Until <= now).Select(r => r.Key).ToList())
            {
                _running.Remove(gone);
            }

            lines = _running.Values.ToList();
        }

        return lines.GroupBy(l => l.Effect / 10)
            .Select(g => g.OrderByDescending(l => l.Until).First())
            .OrderByDescending(l => l.Until)
            .Select(l => new Running(l.Effect, Aion2PartyDebuffs.KindOf(l.Effect), Aion2PartyDebuffs.NameOf(l.Effect), l.Until, l.Until - l.Start))
            .ToList();
    }
}
