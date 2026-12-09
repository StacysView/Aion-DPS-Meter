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
    private readonly Dictionary<int, Dictionary<int, (long Effect, DateTime Until)>> _byTarget = new();

    /// <summary>How many debuffs each player took since the start (replay diagnostics).</summary>
    public Dictionary<int, int> Noted { get; } = new();

    /// <summary>How many times each debuff was put on a player (replay diagnostics).</summary>
    public Dictionary<long, int> NotedEffects { get; } = new();

    /// <summary>One debuff running now: on whom, and until when the longest of them lasts.</summary>
    public sealed record Running(long Effect, string Name, IReadOnlyList<int> Targets, DateTime Until)
    {
        /// <summary>See <see cref="KindOf"/>.</summary>
        public string? Kind { get; init; }
    }

    /// <summary>The debuffs running at <paramref name="now"/>, one line per debuff (same effect on several players = one line), the most widespread first.</summary>
    public IReadOnlyList<Running> Active(DateTime now)
    {
        var lines = new List<(long Effect, int Target, DateTime Until)>();
        lock (_gate)
        {
            foreach (var (target, running) in _byTarget)
            {
                foreach (int gone in running.Where(r => r.Value.Until <= now).Select(r => r.Key).ToList())
                {
                    running.Remove(gone);
                }

                lines.AddRange(running.Values.Select(r => (r.Effect, target, r.Until)));
            }
        }

        // one line per skill; the kind is read with the full id (its level digit) of the latest effect (debuff_kinds.json is keyed that way)
        return lines.GroupBy(l => l.Effect / 10)
            .Select(g => (g, Latest: g.MaxBy(l => l.Until).Effect))
            .Select(x => new Running(x.g.Key, NameOf(x.Latest), x.g.Select(l => l.Target).Distinct().ToList(), x.g.Max(l => l.Until)) { Kind = KindOf(x.Latest) })
            .OrderByDescending(r => r.Targets.Count).ThenByDescending(r => r.Until)
            .ToList();
    }

    private static readonly (string Kind, System.Text.RegularExpressions.Regex Words)[] Kinds =
    [
        ("HealCut", Rx(@"heal(ing)? reduction|recovery reduction|heal block|anti-?heal|healing (decrease|down)")),
        ("Bleed", Rx(@"bleed|lacerat|hemorrh|haemorrh|rupture")),
        ("Poison", Rx(@"poison|venom|toxi|corro|plague")),
        ("Burn", Rx(@"burn|ignit|scorch|flame|fire|blaze|inferno")),
        ("Petrify", Rx(@"petrif")),
        ("Freeze", Rx(@"freez|frost|frozen|chill|\bice\b|glacia")),
        ("Paralyze", Rx(@"paraly")),
        ("Seal", Rx(@"\bseal")),
        ("Silence", Rx(@"silenc")),
        ("Sleep", Rx(@"sleep|hibernat")),
        ("Fear", Rx(@"fear|terror")),
        ("Blind", Rx(@"\bblind\b")),
        ("Knockdown", Rx(@"knock")),
        ("Airborne", Rx(@"airborne|launch")),
        ("Stun", Rx(@"stun|stagger")),
        ("Grab", Rx(@"\bgrab|grapple|\bpull")),
        ("Root", Rx(@"\broot|\bbind|snare|immobil")),
        ("Slow", Rx(@"\bslow|speed reduction")),
        ("Curse", Rx(@"curse|\bhex")),
        ("Weaken", Rx(@"debilit|weaken|letharg|depletion|enfeeb")),
    ];

    private static System.Text.RegularExpressions.Regex Rx(string pattern) =>
        new(pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The kind of the debuff (Stacy, 2026-12-06: "saignement, poison, brûlure… et si t'as pas l'info, au moins écrire debuff"): guessed from the English
    /// effect name, then the English skill name (the game sends no kind of its own); null when neither says ("Debuff" on the card).</summary>
    public static string? KindOf(long effectId)
    {
        int skill = (int)(effectId / 10);
        // the real kind from the game's own texts first (debuff_kinds.json, 2026-12-07), the name guess only when the table has nothing
        LoadKinds();
        if (_kindByEffect!.TryGetValue(effectId, out string? known))
        {
            return known;
        }

        if (_kindBySkill!.TryGetValue(skill, out string? bySkill))
        {
            return bySkill;
        }

        if (_knownWithoutKind!.Contains(effectId))
        {
            return null;
        }

        string? effectName = AbnormalName(effectId);
        Protocol.Aion2SkillNames.Load().TryGetValue(skill, out string? skillName);
        foreach (string? text in new[] { effectName, skillName })
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            foreach (var (kind, words) in Kinds)
            {
                if (words.IsMatch(text))
                {
                    return kind;
                }
            }
        }

        return null;
    }

    private static Dictionary<long, string?>? _kindByEffect;
    private static Dictionary<int, string>? _kindBySkill;
    private static HashSet<long>? _knownWithoutKind;

    /// <summary>Kinds shown on the cards (the 20 of <see cref="Kinds"/> and those of the table's "other" with a text of their own); damage over time and delayed damage stay "Debuff".</summary>
    private static readonly HashSet<string> OtherShown = ["Knockback", "Taunt", "Polymorph", "Restrain", "NoFlight"];

    /// <summary>debuff_kinds.json: "effects" (full effect id = skill * 10 + level) and "other" first, "skills" (effect / 10) for siblings the client gives no text for.</summary>
    private static void LoadKinds()
    {
        if (_kindByEffect is not null)
        {
            return;
        }

        var byEffect = new Dictionary<long, string?>();
        var bySkill = new Dictionary<int, string>();
        var without = new HashSet<long>();
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "assets", "aion2", "skills", "debuff_kinds.json");
            if (File.Exists(path))
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
                foreach (string section in new[] { "effects", "other" })
                {
                    if (doc.RootElement.TryGetProperty(section, out JsonElement map))
                    {
                        foreach (JsonProperty entry in map.EnumerateObject())
                        {
                            if (long.TryParse(entry.Name, out long id) && entry.Value.GetString() is { } kind)
                            {
                                if (section == "effects" || OtherShown.Contains(kind))
                                {
                                    byEffect[id] = kind;
                                }
                                else
                                {
                                    without.Add(id);
                                }
                            }
                        }
                    }
                }

                if (doc.RootElement.TryGetProperty("skills", out JsonElement skills))
                {
                    foreach (JsonProperty entry in skills.EnumerateObject())
                    {
                        if (int.TryParse(entry.Name, out int id) && entry.Value.GetString() is { } kind)
                        {
                            bySkill[id] = kind;
                        }
                    }
                }
            }
        }
        catch (Exception)
        {
            // no table: the name guess alone
        }

        _knownWithoutKind = without;
        _kindBySkill = bySkill;
        _kindByEffect = byEffect;
    }

    private static Dictionary<long, string>? _abnormalNames;

    /// <summary>The debuff's name: the client's own text of its skill in the UI language, else the English effect name (abnormal_names_en.json, Skeeve, MIT), else "Debuff".</summary>
    public static string NameOf(long effectId)
    {
        int skill = (int)(effectId / 10);
        string shown = Protocol.Aion2SkillNames.DisplayOf(skill);
        if (!string.IsNullOrWhiteSpace(shown) && !long.TryParse(shown, out _) && shown != "Attack")
        {
            return shown;
        }

        return AbnormalName(effectId) ?? "Debuff";
    }

    /// <summary>The English effect name (abnormal_names_en.json, Skeeve, MIT): this level, another level of the skill, the skill; null when unknown.</summary>
    private static string? AbnormalName(long effectId)
    {
        int skill = (int)(effectId / 10);
        if (_abnormalNames is null)
        {
            var map = new Dictionary<long, string>();
            try
            {
                string path = Path.Combine(AppContext.BaseDirectory, "assets", "aion2", "skills", "abnormal_names_en.json");
                if (File.Exists(path))
                {
                    foreach (var (key, name) in JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? new())
                    {
                        if (long.TryParse(key, out long id))
                        {
                            map[id] = name;
                        }
                    }
                }
            }
            catch (Exception)
            {
                // no table: generic name
            }

            _abnormalNames = map;
        }

        if (_abnormalNames.TryGetValue(effectId, out string? exact) && exact != "???")
        {
            return exact;
        }

        for (int level = 0; level <= 9; level++)
        {
            if (_abnormalNames.TryGetValue(skill * 10L + level, out string? byLevel) && byLevel != "???")
            {
                return byLevel;
            }
        }

        return _abnormalNames.TryGetValue(skill, out string? bySkill) && bySkill != "???" ? bySkill : null;
    }

    private static Dictionary<long, string>? _types;

    /// <summary>True when the game lists the effect id (a skill id and a level digit) as a debuff; the other levels of the same skill are asked too.</summary>
    /// <summary>The game's nameless « Debuff » every player gets for one second when a boss's stagger gauge breaks (Stacy, 2026-12-09: "à la fin de sa jauge de
    /// stagger ça montre des debuffs d'une seconde sur nous"; captures of 2026-12-06: Raur, Urahum, Auldor) - nothing to react to.</summary>
    public const long StaggerBreakEffect = 10000099;

    public static bool IsDebuff(long effectId)
    {
        if (effectId == StaggerBreakEffect)
        {
            return false;
        }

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
                running = new Dictionary<int, (long, DateTime)>();
                _byTarget[target] = running;
            }

            running[instance] = (effectId, now + (length > OpenEnded ? OpenEnded : length));
            Noted[target] = Noted.GetValueOrDefault(target) + 1;
            NotedEffects[effectId] = NotedEffects.GetValueOrDefault(effectId) + 1;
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

            foreach (int gone in running.Where(r => r.Value.Until <= now).Select(r => r.Key).ToList())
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
