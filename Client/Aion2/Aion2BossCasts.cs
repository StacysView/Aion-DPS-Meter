namespace AionDPS.Aion2;

/// <summary>A skill a monster (or a player) has begun to wind up: the game's windup frame (0x0938). It names the caster,
/// the skill, whom it is aimed at and how long the cast takes; the damage follows a moment after the cast has ended.
/// Layout learnt by SkeeveTV (Aion-DPS-Meter, MIT), see Aion2FrameDecoder.DecodeWindup.</summary>
public readonly record struct CastNotice(int Actor, int SkillId, int Target, DateTime Start, int DurationMs)
{
    public DateTime End => Start.AddMilliseconds(DurationMs);
}

/// <summary>
/// The skills being wound up right now, for the boss cast bar (Ui/BossCastBar.cs; SkeeveTV's cast bar, MIT). Written on
/// the capture thread by the decoder, read by the bar's timer on the UI thread: everything sits behind one lock. Only
/// what the windup frame says is kept - no learning of areas or landing times as upstream does.
/// </summary>
public sealed class Aion2BossCasts
{
    /// <summary>A cast is forgotten this long after it ended.</summary>
    private static readonly TimeSpan Linger = TimeSpan.FromSeconds(12); // the cast bar shows some skills when they land, up to 11.3 s after

    private const int MaxActive = 200;

    private readonly object _gate = new();
    private readonly List<(CastNotice Notice, bool Stopped)> _active = new();

    public void Clear()
    {
        lock (_gate)
        {
            _active.Clear();
        }
    }

    /// <summary>A windup frame came in (capture thread): the raid alerts listen.</summary>
    public event Action<CastNotice>? Windup;

    public void NoteWindup(CastNotice cast)
    {
        try
        {
            Windup?.Invoke(cast);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NullReferenceException)
        {
            // a listener's failure never stops the capture
        }

        lock (_gate)
        {
            Prune(cast.Start);
            // a boss can wind up two skills at once (Ultimate Berk: 1800150 and 1800050 50 ms apart, Krao Cave 2026-10-02):
            // only the same frame twice is dropped
            _active.RemoveAll(a => a.Notice.Actor == cast.Actor && a.Notice.SkillId == cast.SkillId && a.Notice.Start == cast.Start);
            if (_active.Count >= MaxActive)
            {
                _active.RemoveAt(0);
            }

            _active.Add((cast, false));
        }
    }

    /// <summary>
    /// A mechanic the boss does not wind up (an effect put on players, monsters that appear), shown on the bar like a cast under an id of our own.
    /// The same one within <paramref name="same"/> is one mechanic: the first stays, unless the new one is aimed at the local player.
    /// </summary>
    public void NoteShown(CastNotice cast, int local, TimeSpan same)
    {
        lock (_gate)
        {
            int at = _active.FindIndex(a => a.Notice.SkillId == cast.SkillId && (cast.Start - a.Notice.Start).Duration() < same);
            if (at >= 0)
            {
                if (cast.Target == local && _active[at].Notice.Target != local && !_active[at].Stopped)
                {
                    _active[at] = (_active[at].Notice with { Target = local }, false);
                }

                return;
            }
        }

        NoteWindup(cast);
    }

    /// <summary>A mechanic of <see cref="NoteShown"/> is over before its time.</summary>
    public void EndShown(int skillId)
    {
        lock (_gate)
        {
            for (int i = 0; i < _active.Count; i++)
            {
                if (_active[i].Notice.SkillId == skillId)
                {
                    _active[i] = (_active[i].Notice, true);
                }
            }
        }
    }

    /// <summary>The entity died or left (0x4236): its cast is over, it does not run on to the end.</summary>
    public void NoteGone(int entity)
    {
        lock (_gate)
        {
            for (int i = 0; i < _active.Count; i++)
            {
                if (_active[i].Notice.Actor == entity)
                {
                    _active[i] = (_active[i].Notice, true);
                }
            }
        }
    }

    /// <summary>The casts running at <paramref name="now"/> (begun, not ended for more than <paramref name="grace"/>, the caster
    /// still there), soonest to end first.</summary>
    public IReadOnlyList<CastNotice> Running(DateTime now, TimeSpan grace)
    {
        lock (_gate)
        {
            Prune(now);
            return _active.Where(a => !a.Stopped && now >= a.Notice.Start.AddMilliseconds(-500) && now <= a.Notice.End + grace)
                .Select(a => a.Notice).OrderBy(c => c.End).ToList();
        }
    }

    private void Prune(DateTime now) => _active.RemoveAll(a => now > a.Notice.End + Linger);
}
