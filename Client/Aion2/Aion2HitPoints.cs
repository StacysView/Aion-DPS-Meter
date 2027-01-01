namespace AionDPS.Aion2;

/// <summary>One hit-point reading of an entity, as the server sent it.</summary>
public readonly record struct HpSample(DateTime At, long Hp);

/// <summary>
/// Every entity's hit points over time, from the server's HP frame (see
/// Aion2FrameDecoder.DecodeHp), and the moments a monster came back to full health after having
/// been worn down - a wipe and retry, where the server keeps the boss's entity id. Without those
/// moments both attempts read as one fight against one target, and the damage summed over them
/// passes the boss's hit points (verified on a solo Krao Cave run, 2026-10-02: Ultimate Berk, 123,000
/// HP, 24,196 damage in the failed attempt, then back to 123,000 under the same id).
/// </summary>
public sealed class Aion2HitPoints
{
    /// <summary>A rise to the highest value seen counts as a reset only from below this share of
    /// it - small heals near full health are not a new attempt.</summary>
    private const double ResetFromBelow = 0.95;

    /// <summary>How long before the signal "in combat" the first blows of a pull can come (50 ms in the recordings).</summary>
    private static readonly TimeSpan PullLead = TimeSpan.FromSeconds(1);

    /// <summary>Readings kept per entity; a long session drops its oldest half past this.</summary>
    private const int MaxSamplesPerEntity = 20_000;

    private readonly Dictionary<int, Track> _tracks = new();
    private readonly object _gate = new();

    public void Note(int entityId, DateTime at, long hp)
    {
        lock (_gate)
        {
            if (!_tracks.TryGetValue(entityId, out Track? track))
            {
                track = new Track();
                _tracks[entityId] = track;
            }

            if (track.Samples.Count > 0 && hp >= track.HighestSeen && track.Samples[^1].Hp < track.HighestSeen * (track.LeftCombat ? 1 : ResetFromBelow))
            {
                // A boss that has just left combat is full again in the very instant of the last blows of the attempt before: the new one begins after them,
                // not when the group is back half a minute later. Any other such reading came with the first blow of the new attempt.
                track.AwaitsPull = track.LeftCombat && track.Samples[^1].Hp > 0;
                track.Resets.Add(track.AwaitsPull ? at.AddTicks(1) : at);
            }

            if (hp == 0 && (track.Samples.Count == 0 || track.Samples[^1].Hp != 0))
            {
                track.Deaths.Add(at); // kept apart from the samples: a long raid trims the samples, never its deaths
            }

            track.HighestSeen = Math.Max(track.HighestSeen, hp);
            if (hp >= track.HighestSeen)
            {
                track.LeftCombat = false;
            }

            if (track.Samples.Count >= MaxSamplesPerEntity)
            {
                track.Samples.RemoveRange(0, MaxSamplesPerEntity / 2);
            }

            track.Samples.Add(new HpSample(at, hp));
        }
    }

    /// <summary>The entity went out of combat or into it (0x218d): full health right after leaving is a new attempt, however little it had lost
    /// (SkeeveAN, Afflicted Bakarma, 2026-12-21: a pull of 14 s broken off at 97 % was counted into the kill that followed).</summary>
    public void NoteCombat(int entityId, bool inCombat, DateTime at)
    {
        lock (_gate)
        {
            if (!_tracks.TryGetValue(entityId, out Track? track))
            {
                return;
            }

            track.LeftCombat = !inCombat;

            // The attempt after a reset begins when the boss is in combat again: a straggler of the one before can hit him when he is full already, and
            // the retry would have begun with it, half a minute early (Bakarma, 2026-12-18 22:47:16). The first blows come a moment before the signal.
            if (inCombat && track.AwaitsPull)
            {
                track.AwaitsPull = false;
                DateTime pull = at - PullLead;
                if (pull > track.Resets[^1])
                {
                    track.Resets[^1] = pull;
                }
            }
        }
    }

    /// <summary>The highest value seen - the maximum once the entity has been seen at full health
    /// (at its first reading, or after a reset); a lower bound when the meter joined mid-fight.</summary>
    public long? HighestSeen(int entityId)
    {
        lock (_gate)
        {
            return _tracks.TryGetValue(entityId, out Track? track) ? track.HighestSeen : null;
        }
    }

    /// <summary>The entity's most recent reading, or null before the first one.</summary>
    public HpSample? Latest(int entityId)
    {
        lock (_gate)
        {
            return _tracks.TryGetValue(entityId, out Track? track) && track.Samples.Count > 0 ? track.Samples[^1] : null;
        }
    }

    /// <summary>When the entity came back to full health from a worn-down state, oldest first.</summary>
    public IReadOnlyList<DateTime> ResetsOf(int entityId)
    {
        lock (_gate)
        {
            return _tracks.TryGetValue(entityId, out Track? track) ? track.Resets.ToList() : Array.Empty<DateTime>();
        }
    }

    /// <summary>The readings between two moments (inclusive), oldest first, plus the last one before
    /// <paramref name="from"/> - what the entity had when that window began.</summary>
    public IReadOnlyList<HpSample> SamplesAround(int entityId, DateTime from, DateTime to)
    {
        lock (_gate)
        {
            if (!_tracks.TryGetValue(entityId, out Track? track))
            {
                return Array.Empty<HpSample>();
            }

            int before = track.Samples.FindLastIndex(s => s.At < from);
            return track.Samples.Skip(Math.Max(before, 0)).TakeWhile(s => s.At <= to).ToList();
        }
    }

    /// <summary>How many times the entity went down to 0 between two moments (inclusive); null when nothing was ever read of it.
    /// Counted from a ledger of its own, so it stays whole however long the session and however many readings were trimmed.</summary>
    public int? DeathsBetween(int entityId, DateTime from, DateTime to)
    {
        lock (_gate)
        {
            return _tracks.TryGetValue(entityId, out Track? track) ? track.Deaths.Count(d => d >= from && d <= to) : null;
        }
    }

    /// <summary>The entities that had a reading between two moments (inclusive).</summary>
    public IReadOnlyList<int> EntitiesWithReadings(DateTime from, DateTime to)
    {
        lock (_gate)
        {
            return _tracks.Where(t => t.Value.Samples.Any(s => s.At >= from && s.At <= to)).Select(t => t.Key).ToList();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _tracks.Clear();
        }
    }

    private sealed class Track
    {
        public long HighestSeen;
        public bool LeftCombat;
        public bool AwaitsPull;
        public readonly List<HpSample> Samples = new();
        public readonly List<DateTime> Resets = new();
        public readonly List<DateTime> Deaths = new();
    }
}
