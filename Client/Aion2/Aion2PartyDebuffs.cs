using System.IO;
using System.Text.Json;

namespace AionDPS.Aion2;

/// <summary>
/// Debuffs running on the players around (Stacy, 2026-12-06: "un petit repère : ce perso a pris un debuff, il faut le purifier", for healers). Fed by the
/// effect frames (0x2A38 put on, 0x2B38 renewed, 0x2C38 ended; layout by SkeeveTV): an effect counts when the game lists it as a DeBuff ("D" in
/// effect_types.json, from Skeeve's fork / the Waffle meter, MIT: see effect_types.NOTICE.txt), when it lands on a player and when a non-player (a monster,
/// a boss) put it there. Thread-safe: the decoder writes from the capture thread, the window reads on its timer.
/// </summary>
public sealed class Aion2PartyDebuffs
{
    /// <summary>A debuff shorter than this is not worth a mark (it is gone before anyone could cleanse it).</summary>
    public static readonly TimeSpan MinDuration = TimeSpan.FromSeconds(3);

    /// <summary>A debuff without an end of its own ("stays on") is dropped after this, in case its end frame is missed.</summary>
    public static readonly TimeSpan OpenEnded = TimeSpan.FromSeconds(60);

    private readonly object _gate = new();
    private readonly Dictionary<int, Dictionary<int, DateTime>> _byTarget = new();

    /// <summary>How many debuffs each player took since the start (replay diagnostics).</summary>
    public Dictionary<int, int> Noted { get; } = new();

    private static Dictionary<long, string>? _types;

    /// <summary>True when the game lists the effect id (a skill id and a level digit) as a debuff; the other levels of the same skill are asked too.</summary>
    public static bool IsDebuff(long effectId)
    {
        var types = Types();
        if (types.TryGetValue(effectId, out string? kind))
        {
            return kind == "D";
        }

        long skill = effectId / 10;
        for (int level = 0; level <= 9; level++)
        {
            if (types.TryGetValue(skill * 10 + level, out kind) && kind == "D")
            {
                return true;
            }
        }

        return false;
    }

    private static Dictionary<long, string> Types()
    {
        if (_types is not null)
        {
            return _types;
        }

        var map = new Dictionary<long, string>();
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "assets", "aion2", "skills", "effect_types.json");
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                foreach (var entry in doc.RootElement.EnumerateObject())
                {
                    if (long.TryParse(entry.Name, out long key) && entry.Value.GetString() is { } kind)
                    {
                        map[key] = kind;
                    }
                }
            }
        }
        catch (Exception)
        {
            // no table: no debuff marks
        }

        return _types = map;
    }

    /// <summary>An effect put on (or renewed on) <paramref name="target"/>; kept only when it is a debuff (the caller checks who cast it on whom).</summary>
    public void NoteOn(DateTime now, int target, int instance, long effectId, int durationMs)
    {
        TimeSpan length = durationMs < 0 ? OpenEnded : TimeSpan.FromMilliseconds(durationMs);
        if (length < MinDuration || !IsDebuff(effectId))
        {
            return;
        }

        lock (_gate)
        {
            if (!_byTarget.TryGetValue(target, out var running))
            {
                running = new Dictionary<int, DateTime>();
                _byTarget[target] = running;
            }

            running[instance] = now + (length > OpenEnded ? OpenEnded : length);
            Noted[target] = Noted.GetValueOrDefault(target) + 1;
        }
    }

    /// <summary>Effects that ended on <paramref name="target"/> (by instance, as put on): cleansed, run out or the player died.</summary>
    public void NoteEnd(int target, IEnumerable<int> instances)
    {
        lock (_gate)
        {
            if (_byTarget.TryGetValue(target, out var running))
            {
                foreach (int instance in instances)
                {
                    running.Remove(instance);
                }
            }
        }
    }

    /// <summary>How many debuffs are running on <paramref name="target"/> at <paramref name="now"/>.</summary>
    public int CountOn(int target, DateTime now)
    {
        lock (_gate)
        {
            if (!_byTarget.TryGetValue(target, out var running))
            {
                return 0;
            }

            foreach (int gone in running.Where(r => r.Value <= now).Select(r => r.Key).ToList())
            {
                running.Remove(gone);
            }

            return running.Count;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _byTarget.Clear();
        }
    }
}
