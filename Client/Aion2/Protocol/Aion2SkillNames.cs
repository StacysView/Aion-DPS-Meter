using System.IO;
using System.Text.Json;

namespace AionDPS.Aion2.Protocol;

/// <summary>
/// Aion 2 skill id → English name, from assets/aion2/skills/skill_names.json ({"11010000": "Cleave", …}).
/// Aion 2 skill ids are 8 digits; the last four carry level/specialisation, so a lookup falls back
/// to the base id (id rounded down to a multiple of 10000) before giving up and returning the raw
/// number - a meter that shows "12040130" is more useful than one that shows nothing.
/// </summary>
public static class Aion2SkillNames
{
    private static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "assets", "aion2", "skills", "skill_names.json");
    private static IReadOnlyDictionary<int, string>? _cache;

    public static IReadOnlyDictionary<int, string> Load()
    {
        if (_cache is { } cached)
        {
            return cached;
        }

        var table = new Dictionary<int, string>();
        try
        {
            if (File.Exists(FilePath))
            {
                var raw = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)) ?? new();
                foreach ((string key, string name) in raw)
                {
                    if (int.TryParse(key, out int id))
                    {
                        table[id] = name;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            // Missing or broken table: names degrade to numbers, the meter keeps working.
        }

        _cache = table;
        return table;
    }

    private static readonly string WatchlistPath = Path.Combine(AppContext.BaseDirectory, "assets", "aion2", "skills", "rdps_watchlist.json");
    private static IReadOnlySet<int>? _buffBases;

    /// <summary>True for ids that show up in damage frames but are not damage: consumable uses
    /// (item ids 2,000,000-2,999,999, e.g. "Life Potion" with an amount of 1) and the passive/party
    /// buffs listed in rdps_watchlist.json (e.g. "Experienced Counterstrike" with an amount of 7).
    /// The list's target debuffs are left out: they are cast on the target and hit it, and their
    /// hits are damage. Kayzia's Chain of Torment (21,818 and 4,316) and a Templar's Taunt (3,010)
    /// are exactly what the HP check found missing on four boss captures (2026-10-02/04), each one
    /// at 100.0 % once they are counted (98.8 / 99.5 / 99.5 / 99.6 % before).</summary>
    public static bool IsNonDamageEffect(int skillId)
    {
        if (skillId is >= 2_000_000 and < 3_000_000)
        {
            return true;
        }

        if (_buffBases is null)
        {
            var set = new HashSet<int>();
            try
            {
                if (File.Exists(WatchlistPath))
                {
                    using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(WatchlistPath));
                    foreach (JsonElement buff in doc.RootElement.GetProperty("buffs").EnumerateArray())
                    {
                        if (buff.TryGetProperty("kind", out JsonElement kind) && kind.GetString() == "target_debuff")
                        {
                            continue;
                        }

                        set.Add(buff.GetProperty("skillId").GetInt32() / 10000 * 10000);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                // No watchlist: only the consumable range is filtered.
            }

            _buffBases = set;
        }

        return _buffBases.Contains(skillId / 10000 * 10000);
    }

    private static readonly string HealFamiliesPath = Path.Combine(AppContext.BaseDirectory, "assets", "aion2", "skills", "heal_skill_families.json");
    private static IReadOnlySet<int>? _healBases;

    /// <summary>Whether the skill belongs to a heal family (assets/aion2/skills/heal_skill_families.json,
    /// keyed by base id = id rounded down to a multiple of 10000, like <see cref="NameOf"/>).</summary>
    public static bool IsHealFamily(int skillId)
    {
        if (_healBases is null)
        {
            var set = new HashSet<int>();
            try
            {
                if (File.Exists(HealFamiliesPath))
                {
                    using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(HealFamiliesPath));
                    if (doc.RootElement.TryGetProperty("heal", out JsonElement heal) && heal.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement e in heal.EnumerateArray())
                        {
                            if (e.TryGetInt32(out int id))
                            {
                                set.Add(id);
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                // No table: nothing is classified as a heal, everything stays damage.
            }

            _healBases = set;
        }

        return _healBases.Contains(skillId / 10000 * 10000);
    }

    /// <summary>
    /// A "heal" that is no heal: the break-free skill of each class, "Defiance" (French: Dissipation de choc), heals its caster for a few thousand - but now and then the same event
    /// arrives with exactly 100,000 on the caster (two of ten in Stacy's last twenty fights, 2026-11-02), a placeholder far above the 3,000 - 9,000 it really gives, which swelled the
    /// healing bar and every statistic built on it. Such an amount is dropped.
    /// </summary>
    /// <remarks>Same case for the Cleric's "Benevolence" (06/12/2026, capture of a friend's group): one of its effects lands exactly 20,000 on every member of the group at once,
    /// never more, never less, no crit and no healing-power scaling, unlike its real heal ticks (2,000 - 10,000). Stacy: not a real heal, it swelled every healing bar.
    /// And for the Chanter's "Healing Touch" (Stacy, 27/12/2026, ten recordings): every cast sends two heals on each member at once, the real one (~3,000, the hit points rise by it) and
    /// one of exactly 100,000 that never reaches the hit points (11,515 to 14,609 of 30,888 at 12:32:18). Capped at the missing hit points, it passed for a heal of up to a full bar.</remarks>
    public static bool IsPlaceholderHeal(int skillId, long amount) =>
        (amount == 100_000 && NameOf(skillId) is ("Defiance" or "Healing Touch")) || (amount == 20_000 && NameOf(skillId) == "Benevolence");

    private static IReadOnlySet<int>? _monsterHeals;

    /// <summary>A monster's skill that only heals (the "monster_heal" list of the same file: every skill of the client's tables whose effects have HpHeal or
    /// HpHealRatio and no damage). It arrives in the shape of a blow.</summary>
    public static bool IsMonsterHeal(int skillId)
    {
        if (_monsterHeals is null)
        {
            var set = new HashSet<int>();
            try
            {
                if (File.Exists(HealFamiliesPath))
                {
                    using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(HealFamiliesPath));
                    if (doc.RootElement.TryGetProperty("monster_heal", out JsonElement heal) && heal.ValueKind == JsonValueKind.Array)
                    {
                        set.UnionWith(heal.EnumerateArray().Where(e => e.TryGetInt32(out _)).Select(e => e.GetInt32()));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                // No table: the skill counts as a blow, as it did before.
            }

            _monsterHeals = set;
        }

        return _monsterHeals.Contains(skillId);
    }

    private static readonly string[] ClassByPrefix =
    {
        "Gladiator", "Templar", "Assassin", "Ranger", "Sorcerer", "Elementalist", "Cleric", "Chanter", "Brawler",
    };

    /// <summary>The class a player skill belongs to: its first two digits (11 = Gladiator ... 19 =
    /// Brawler, the order AionFlex's skills.json lists them in and the captured skills confirm).
    /// Null for ids outside the class ranges (NPC attacks, effects).</summary>
    public static string? ClassOf(int skillId)
    {
        int prefix = skillId / 1000000;
        return skillId >= 10000000 && prefix is >= 11 and <= 19 ? ClassByPrefix[prefix - 11] : null;
    }

    /// <summary>A class's effect that every class of the group lands: the Gladiator's "Predation" (11340028) was 3,509 of the 3,522 hits of another class than the player's own in six
    /// recordings (2026-12-31). It shows a player, not which class they play.</summary>
    public static bool IsSharedEffect(int skillId) => skillId / 10000 == 1134;

    /// <summary>The class by class id (code = 4 * id + 1..4). The Brawler is id 11 (codes 45 to 48), not 9: seen on a new character (code 46) and in NC's class list
    /// (Skeeve, 20/12/2026); ids 9 and 10 are not used. Before, a Brawler's record was dropped (no class, no own character).</summary>
    private static readonly Dictionary<int, string> ClassById = new()
    {
        [1] = "Gladiator", [2] = "Templar", [3] = "Ranger", [4] = "Assassin", [5] = "Elementalist", [6] = "Sorcerer", [7] = "Cleric", [8] = "Chanter", [11] = "Brawler",
    };

    /// <summary>True for a class id the game uses (1 to 8, and 11 for the Brawler).</summary>
    public static bool IsClassId(int id) => ClassById.ContainsKey(id);

    /// <summary>
    /// True for a summon's own attack, which only a summoned entity casts: a Spiritmaster spirit's
    /// "Fire Spirit: Leaping Slam" / "Ancient Spirit: Destruction" (the player's own casts are
    /// "Summon: ..." or have no "Spirit:" in their name), a Cleric's Divine Aura, a Sorcerer's
    /// Bittercold Wind.
    /// </summary>
    public static bool IsSummonAttack(int skillId)
    {
        string name = NameOf(skillId);
        return name is "Divine Aura" or "Bittercold Wind"
            || (name.Contains("Spirit:", StringComparison.Ordinal) && !name.StartsWith("Summon", StringComparison.Ordinal));
    }

    /// <summary>
    /// The class whose summon casts this attack, or null when it is no summon attack. A summon's
    /// class skills carry the class in their id; a spirit's basic attack does not ("Fire Spirit:
    /// Basic Attack" is 100011-100018, "Ancient Spirit: Basic Attack" 100051 and 100055), so there
    /// the spirit in its name stands for the Elementalist.
    /// </summary>
    public static string? SummonAttackClass(int skillId) =>
        !IsSummonAttack(skillId) ? null
        : ClassOf(skillId) ?? (NameOf(skillId).Contains("Spirit:", StringComparison.Ordinal) ? "Elementalist" : null);

    /// <summary>
    /// The class in a character record's class code: <c>4 * class id + faction bit</c> (Gladiator 5/6,
    /// Templar 9/10, Ranger 13/14, Assassin 17/18, Elementalist 21/22, Sorcerer 25/26, Cleric 29/30,
    /// Chanter 33/34). Verified on four known characters; null for anything outside that pattern.
    /// </summary>
    public static string? ClassFromCode(int classCode)
    {
        int id = classCode / 4;
        return classCode % 4 is 1 or 2 && ClassById.TryGetValue(id, out string? name) ? name : null;
    }

    /// <summary>
    /// The class in a party roster member's code: <c>4 * class id + 1..4</c> (Gladiator 5-8 ...
    /// Chanter 33-36). Verified on 15 members of three Draupnir/Krao Cave rosters (2026-10-02)
    /// against the classes their skills show: Gladiator 6, Templar 10, Elementalist 21/24,
    /// Sorcerer 26/27/28, Cleric 30/32, Chanter 34.
    /// </summary>
    public static string? ClassFromRosterCode(int code)
    {
        int id = (code - 1) / 4;
        return code >= 1 && ClassById.TryGetValue(id, out string? name) ? name : null;
    }

    private static readonly string LocalizedPath = Path.Combine(AppContext.BaseDirectory, "assets", "aion2", "skills", "skill_names_i18n.json");
    private static IReadOnlyDictionary<int, Dictionary<string, string>>? _localized;

    /// <summary>The UI language (an ISO 639-1 code; the UI sets it) for <see cref="Display"/>. The
    /// names in the events stay English (<see cref="NameOf"/>): they are uploaded and grouped by,
    /// and "Vent glacial" from one player and "Bittercold Wind" from another would split a skill.</summary>
    public static string Language { get; set; } = "en";

    private static IReadOnlyDictionary<string, int>? _localizedIdsByName;

    /// <summary>
    /// The name to show for an English skill name (as <see cref="NameOf"/> gives it): the client's
    /// own text in the UI language when it has the skill, else the English name.
    /// </summary>
    public static string Display(string? englishName)
    {
        if (englishName is null || Language == "en")
        {
            return englishName ?? "";
        }

        if (LocalizedIdsByName().TryGetValue(englishName, out int id)
            && LoadLocalized().TryGetValue(id, out var names)
            && names.TryGetValue(Language, out string? name) && !string.IsNullOrWhiteSpace(name))
        {
            return name;
        }

        return englishName;
    }

    /// <summary>A plain "Attack": the skill has no name of its own (the client has no text for its id, or the text is just
    /// "Attack"), so the boss cast bar leads with who casts instead (SkeeveTV's 0.47.0, MIT).</summary>
    public static bool IsGeneric(int skillId)
    {
        if (!LoadLocalized().TryGetValue(skillId, out var names) || !names.TryGetValue("en", out string? english) || string.IsNullOrWhiteSpace(english))
        {
            return NameOf(skillId) is "Attack" || !LoadLocalized().ContainsKey(skillId);
        }

        return english == "Attack";
    }

    /// <summary>The client's own text of one skill id in the UI language (English included: a monster's skill is "Attack" in
    /// <see cref="NameOf"/> but has its real name in the client), else <see cref="Display"/> of the English name (SkeeveTV's
    /// 0.45.2, MIT).</summary>
    public static string DisplayOf(int skillId)
    {
        if (LoadLocalized().TryGetValue(skillId, out var names)
            && (names.TryGetValue(Language, out string? name) || names.TryGetValue("en", out name)) && !string.IsNullOrWhiteSpace(name))
        {
            return name;
        }

        return Display(NameOf(skillId));
    }

    // English name -> the lowest skill id under that name that has localized names, the players' skills (8 digits) first: the
    // monsters' skills (7 digits, in the table since the boss cast bar) must not change how a player's skill is shown.
    private static IReadOnlyDictionary<string, int> LocalizedIdsByName()
    {
        if (_localizedIdsByName is { } cached)
        {
            return cached;
        }

        var localized = LoadLocalized();
        var byName = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach ((int id, string name) in Load().OrderBy(kv => kv.Key < 10_000_000 ? 1 : 0).ThenBy(kv => kv.Key))
        {
            if (localized.ContainsKey(id))
            {
                byName.TryAdd(name, id);
            }
        }

        _localizedIdsByName = byName;
        return byName;
    }

    /// <summary>
    /// Skill id → name per game language, from assets/aion2/skills/skill_names_i18n.json
    /// ({"15280000": {"fr": "Vent glacial", ...}}): the client's own text tables, read by the
    /// upstream project's Tools/aion2-dat (SkeeveAN/Aion-DPS-Meter, MIT). 9,176 skills (the monsters' since
    /// SkeeveTV's 0.45.2) in en, de, fr, es, ru, ja, ko and pt; a skill missing there keeps its English name.
    /// </summary>
    private static IReadOnlyDictionary<int, Dictionary<string, string>> LoadLocalized()
    {
        if (_localized is { } cached)
        {
            return cached;
        }

        var table = new Dictionary<int, Dictionary<string, string>>();
        try
        {
            if (File.Exists(LocalizedPath))
            {
                var raw = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(LocalizedPath)) ?? new();
                foreach ((string key, Dictionary<string, string> names) in raw)
                {
                    if (int.TryParse(key, out int id))
                    {
                        table[id] = names;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            // No table: English names.
        }

        _localized = table;
        return table;
    }

    /// <summary>The English name (the data model's; see <see cref="Display"/> for the UI).</summary>
    public static string NameOf(int skillId)
    {
        IReadOnlyDictionary<int, string> table = Load();
        if (table.TryGetValue(skillId, out string? exact))
        {
            return exact;
        }

        int baseId = skillId / 10000 * 10000;
        return table.TryGetValue(baseId, out string? byBase) ? byBase : skillId.ToString();
    }
}
