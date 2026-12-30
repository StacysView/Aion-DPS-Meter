using System.IO;
using System.Text.Json;

namespace AionDPS.Aion2.Protocol;

/// <summary>Where a pet's souls can be farmed (<see cref="Aion2PetZones.SourceOf"/>).</summary>
public enum PetSource
{
    /// <summary>Monsters drop it on the Elyos side (Verteron, the Abyss), or on a map the game's list does not cover.</summary>
    Farm,

    /// <summary>Only Altgard's monsters drop it: the Asmodian side, through a rift (the game does not show it to an Elyos).</summary>
    AltgardOnly,

    /// <summary>Only monsters of dungeons (instances, sealed dungeons) drop it.</summary>
    Dungeon,

    /// <summary>Only monsters of field events (the Defence events...) drop it.</summary>
    FieldEvent,

    /// <summary>In the open world only one named monster drops it, at one or two spawn points (Elite Guardite: Divine Ansas; Elite Klaw: Bodyguard
    /// Teegant) - a boss to wait for, not a pet to farm (Stacy, 2026-11-17, after Questlog's "Bosses only").</summary>
    BossOnly,

    /// <summary>No monster drops it and the shop sells it.</summary>
    ShopOnly,

    /// <summary>Its monsters live only on maps that are not out yet (Eltnen, Morheim...): not farmable for now (Stacy, 2026-11-18, Forest Dionae).</summary>
    NotOutYet,

    /// <summary>No monster drops it and the shop does not sell it (the Black Dragon: an event or a reward).</summary>
    Other,
}

/// <summary>
/// A place where pet monsters live. <see cref="Map"/> is "World_L_A" (Verteron), "World_L_B" (Eltnen),
/// "World_L_Starter", "Abyss_Reshanta_A", "_C" or "_D" (the lower, middle and upper Abyss).
/// </summary>
public sealed record PetZone(string Key, string Map, IReadOnlyDictionary<string, string> Names, IReadOnlyList<int> Pets)
{
    /// <summary>The zone's name in <paramref name="language"/>, else English, else the key.</summary>
    public string NameIn(string language)
    {
        if (Names.TryGetValue(language, out string? name) && name.Length > 0)
        {
            return name;
        }

        return Names.TryGetValue("en", out string? english) && english.Length > 0 ? english : Key;
    }
}

/// <summary>
/// Where each pet's monsters live (Elyos side: Verteron sub-zones, the whole of Eltnen, the starter zone and the
/// Abyss), from assets/aion2/pets/{regions,spawns,monster_names}.json (data collected by SkeeveTV, MIT - see the
/// README next to the files). Loaded on first use; a missing or broken file simply yields empty results.
/// </summary>
public static class Aion2PetZones
{
    private const string TableA = "World/World_L/World_L_A";
    private const string TableB = "World/World_L/World_L_B";
    private const string TableStarter = "World/World_L/World_L_Starter";
    private const string TableAltgard = "World/World_D/World_D_A";
    private const string TableMorheim = "World/World_D/World_D_B";
    private const string TableAbyss = "Intersever/Abyss/Abyss_Reshanta_A";
    private const string TableAbyssMiddle = "Intersever/Abyss/Abyss_Reshanta_C";
    private const string TableAbyssUpper = "Intersever/Abyss/Abyss_Reshanta_D";

    private sealed record Data(
        IReadOnlyList<PetZone> Zones,
        IReadOnlyDictionary<string, IReadOnlyDictionary<int, float[]>> Spawns,
        IReadOnlyDictionary<int, IReadOnlyDictionary<string, string>> MonsterNames);

    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "assets", "aion2", "pets");
    private static Data? _cache;

    /// <summary>The maps that are not out yet on our version of the game (Stacy, 2026-11-13): the second maps Eltnen and Morheim, the starter
    /// zone and the middle Abyss (zone 22; the outer Abyss the game offers is zone 23, Reshanta D - capture of 2026-11-13). Their zones and the pets that live only there are left out of every list until the map really exists.</summary>
    private static readonly HashSet<string> UnreleasedMaps = ["World_L_B", "World_L_Starter", "World_D_B", "Abyss_Reshanta_C"];

    /// <summary>The maps that come out at a known moment (UTC): from then on they count as out by themselves, with no new version of the meter (Stacy, 2026-11-23: "mise à jour automatique
    /// mercredi 9 h"). The middle Abyss ("Middle Layer" of the season 2 roadmap) is set to Wednesday 2026-11-25 at 9:00 in Belgium; move the date here if the patch comes on another day.</summary>
    private static readonly Dictionary<string, DateTime> ReleaseAt = new() { ["Abyss_Reshanta_C"] = new DateTime(2026, 11, 25, 8, 0, 0, DateTimeKind.Utc) };

    /// <summary>The clock the release dates are read against (a test sets it).</summary>
    internal static Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <summary>Whether a map is out (a map the data does not know counts as out; a map with a release date counts as out once that moment has passed).</summary>
    public static bool IsReleased(string map) => !UnreleasedMaps.Contains(map) || (ReleaseAt.TryGetValue(map, out DateTime at) && UtcNow() >= at);

    private static IReadOnlyList<PetZone>? _released;

    /// <summary>The names of the whole maps whose sub-zones are merged into one zone.</summary>
    private static readonly Dictionary<string, Dictionary<string, string>> MapNames = new()
    {
        ["World_L_A"] = new() { ["en"] = "Verteron", ["fr"] = "Verteron", ["de"] = "Verteron" },
        ["World_D_A"] = new() { ["en"] = "Altgard", ["fr"] = "Altgard", ["de"] = "Altgard" },
        ["Abyss_Reshanta_A"] = new() { ["en"] = "Reshanta Lower Chaos", ["fr"] = "Reshanta Inférieur du Chaos", ["de"] = "Reshanta Unteres Chaos" },
    };

    /// <summary>The sub-zones of the maps that are out, as the data lists them (Verteron's and Altgard's villages, forests...).</summary>
    public static IReadOnlyList<PetZone> SubZones => Load().Zones.Where(z => IsReleased(z.Map)).ToList();

    /// <summary>One zone per map that is out (Stacy, 2026-11-14: the sub-zones say nothing to a player, only the whole map does): Verteron, Altgard,
    /// the lower and the outer Abyss, each with every pet of its sub-zones. The zone's key is the map's.</summary>
    public static IReadOnlyList<PetZone> All => Released();

    private static int _releasedMaps = -1;

    /// <summary>The zone list, built again when a map came out since (the meter can stay open for days).</summary>
    private static IReadOnlyList<PetZone> Released()
    {
        int out_ = UnreleasedMaps.Count(IsReleased);
        if (_released is null || out_ != _releasedMaps)
        {
            _releasedMaps = out_;
            _released = BuildZones();
        }

        return _released;
    }

    private static IReadOnlyList<PetZone> BuildZones() => SubZones
        .GroupBy(z => z.Map)
        .Select(g =>
        {
            // Only the pets one can really go and farm there: a monster with a spawn point on the map (Stacy, 2026-11-14: a pet the game lists
            // for a map but whose monsters have no known place is no use in the list).
            IReadOnlyDictionary<int, float[]> spawns = SpawnsOn(SpawnTableOf(g.Key));
            var pets = g.SelectMany(z => z.Pets).Distinct().Where(id => Aion2PetCatalog.MonstersOf(id).Any(spawns.ContainsKey)).OrderBy(id => id).ToList();
            return MapNames.TryGetValue(g.Key, out var names)
                ? new PetZone(g.Key, g.Key, names, pets)
                : new PetZone(g.Key, g.Key, g.Count() == 1 ? g.First().Names : new Dictionary<string, string> { ["en"] = g.Key }, pets);
        })
        .ToList();

    /// <summary>False for a pet that lives only on maps that are not out yet; true for every other pet, including those with no zone at all
    /// (shop, dungeon, event).</summary>
    public static bool IsAvailable(int petId)
    {
        var all = Load().Zones.Where(z => z.Pets.Contains(petId)).ToList();
        return all.Count == 0 || all.Any(z => IsReleased(z.Map));
    }

    /// <summary>The zones where this pet's monsters live (empty for an unknown pet or one with no spawn point).</summary>
    public static IReadOnlyList<PetZone> ZonesOf(int petId) => All.Where(z => z.Pets.Contains(petId)).ToList();

    /// <summary>The names, in <paramref name="language"/> (else English), of this pet's monsters that have a name; distinct, sorted.</summary>
    public static IReadOnlyList<string> MonsterNames(int petId, string language)
    {
        Data data = Load();
        var names = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (int npc in Aion2PetCatalog.MonstersOf(petId))
        {
            if (!data.MonsterNames.TryGetValue(npc, out IReadOnlyDictionary<string, string>? byLanguage))
            {
                continue;
            }

            if ((byLanguage.TryGetValue(language, out string? name) && name.Length > 0)
                || (byLanguage.TryGetValue("en", out name) && name.Length > 0))
            {
                names.Add(name);
            }
        }

        return names.ToList();
    }

    private static Dictionary<int, HashSet<int>>? _soulMaps;

    /// <summary>Where a pet's souls drop, from the game's own "Obtention" list (soul_places.json, SkeeveTV, 2026-10-18): Verteron or
    /// the Abyss = farmed; only Altgard = <see cref="PetSource.AltgardOnly"/>. A pet the list does not name may live on a map it does
    /// not cover (Eltnen, Morheim, the middle and upper Abyss): farmed when one of its monsters spawns there; else shop only or other.</summary>
    public static PetSource SourceOf(int petId)
    {
        if (SoulMaps().TryGetValue(petId, out HashSet<int>? maps))
        {
            // The list knows nothing of the middle and outer Abyss: a pet of Altgard whose monsters spawn there too is farmed there by an Elyos (Berserker Varg, 2026-12-30).
            bool altgardOnly = !(maps.Contains(1010) || maps.Contains(20) || !maps.Contains(1110) || LivesInNewAbyss(petId));
            // Altgard only, but none of its monsters has a spawn point there (Tog, Armadon): no monster to farm, the game's own window says chests
            // only (Stacy, 2026-11-21) - it is told as a pet with no zone below.
            if (!altgardOnly || SpawnsOn(TableAltgard).Keys.Intersect(Aion2PetCatalog.MonstersOf(petId)).Any())
            {
                if (altgardOnly)
                {
                    return PetSource.AltgardOnly;
                }

                // One named monster at one or two places in the whole open world: a boss, not a farm.
                int points = OpenWorldSpawnPoints(petId);
                return points is > 0 and <= BossOnlyMaxPoints ? PetSource.BossOnly : PetSource.Farm;
            }
        }

        IReadOnlyList<int> monsters = Aion2PetCatalog.MonstersOf(petId);
        bool onUnreleased = false;
        foreach ((string table, string map) in new[] { (TableB, "World_L_B"), (TableStarter, "World_L_Starter"), (TableMorheim, "World_D_B"), (TableAbyssMiddle, "Abyss_Reshanta_C"), (TableAbyssUpper, "Abyss_Reshanta_D") })
        {
            if (Load().Spawns.TryGetValue(table, out IReadOnlyDictionary<int, float[]>? onMap) && monsters.Any(onMap.ContainsKey))
            {
                if (IsReleased(map))
                {
                    return PetSource.Farm;
                }

                onUnreleased = true;
            }
        }

        if (onUnreleased)
        {
            return PetSource.NotOutYet; // Eltnen is not out on our version (2026-11-13): the shop is the only way for now
        }

        // The game's list names open-world places only: a pet dropped in a dungeon or a field event is not "no drop"
        // (Monstre du marais: the Defence events; Murute de fumée noire: the Fire Temple; Stacy, 2026-10-18).
        // A quest's own map (Dungeon/FieldQuest: the Togs of "Préparatifs minutieux") drops no souls.
        var tables = SpawnTablesOf(monsters).Where(t => !t.Contains("FieldQuest", StringComparison.Ordinal)).ToList();
        if (tables.Any(t => t.Contains("FieldEvent", StringComparison.Ordinal) || t.Contains("_FE_", StringComparison.Ordinal) || t.Contains("Event", StringComparison.Ordinal)))
        {
            return PetSource.FieldEvent;
        }

        // "Dungeon only" says a dungeon: the other tables (a headquarters or garrison layer, the Clusters of Growth, an Abyss map that is not out) are
        // no dungeon (Stacy, 2026-12-04: a pet labelled "donjon seulement" whose sources showed no dungeon).
        if (tables.Any(t => t.StartsWith("Dungeon", StringComparison.Ordinal)))
        {
            return PetSource.Dungeon;
        }

        return Aion2PetCatalog.InShop(petId) ? PetSource.ShopOnly : PetSource.Other;
    }

    /// <summary>At most this many spawn points in the open world: <see cref="PetSource.BossOnly"/>. Only Elite Guardite and Elite Klaw have 1;
    /// the next pet down (Biruta Herbalist, Altgard only) has 4 (2026-11-17).</summary>
    private const int BossOnlyMaxPoints = 2;

    /// <summary>Whether one of the pet's monsters spawns in the middle or the outer Abyss, when that map is out.</summary>
    private static bool LivesInNewAbyss(int petId) =>
        new[] { (TableAbyssMiddle, "Abyss_Reshanta_C"), (TableAbyssUpper, "Abyss_Reshanta_D") }
            .Any(t => IsReleased(t.Item2) && SpawnsOn(t.Item1).Keys.Intersect(Aion2PetCatalog.MonstersOf(petId)).Any());

    /// <summary>How many spawn points the pet's monsters have on the open-world maps that are out (Verteron, Altgard, the lower and outer Abyss, the middle one once it is out).</summary>
    public static int OpenWorldSpawnPoints(int petId)
    {
        IReadOnlyList<int> monsters = Aion2PetCatalog.MonstersOf(petId);
        int points = 0;
        foreach (string table in new[] { TableA, TableAltgard, TableAbyss, TableAbyssUpper }.Concat(IsReleased("Abyss_Reshanta_C") ? [TableAbyssMiddle] : []))
        {
            IReadOnlyDictionary<int, float[]> onMap = SpawnsOn(table);
            foreach (int npc in monsters)
            {
                if (onMap.TryGetValue(npc, out float[]? xy))
                {
                    points += xy.Length / 2;
                }
            }
        }

        return points;
    }

    private static Dictionary<int, List<string>>? _npcTables;

    /// <summary>Every spawn table of spawns.json (dungeons and events included) one of these monsters spawns on.</summary>
    private static List<string> SpawnTablesOf(IReadOnlyList<int> monsters)
    {
        if (_npcTables is null)
        {
            var byNpc = new Dictionary<int, List<string>>();
            try
            {
                using JsonDocument? doc = Open("spawns.json");
                if (doc is not null && doc.RootElement.TryGetProperty("maps", out JsonElement maps))
                {
                    foreach (JsonProperty table in maps.EnumerateObject())
                    {
                        foreach (JsonProperty npc in table.Value.EnumerateObject())
                        {
                            if (int.TryParse(npc.Name, out int id))
                            {
                                (byNpc.TryGetValue(id, out List<string>? list) ? list : byNpc[id] = new()).Add(table.Name);
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                byNpc.Clear();
            }

            _npcTables = byNpc;
        }

        return monsters.SelectMany(m => _npcTables.TryGetValue(m, out List<string>? t) ? t : []).Distinct().ToList();
    }

    private static Dictionary<int, HashSet<int>> SoulMaps()
    {
        if (_soulMaps is { } known)
        {
            return known;
        }

        var maps = new Dictionary<int, HashSet<int>>();
        try
        {
            using JsonDocument? doc = Open("soul_places.json");
            if (doc is not null)
            {
                foreach (JsonProperty pet in doc.RootElement.EnumerateObject())
                {
                    if (int.TryParse(pet.Name, out int id))
                    {
                        maps[id] = pet.Value.EnumerateArray().Where(p => p.GetArrayLength() > 0).Select(p => p[0].GetInt32()).ToHashSet();
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException)
        {
            maps.Clear(); // no list: every pet reads as farmed, as before
        }

        return _soulMaps = maps;
    }

    /// <summary>The spawn points (x, y, x, y... in world centimetres) of each npc id on a spawn table; empty if unknown.</summary>
    public static IReadOnlyDictionary<int, float[]> SpawnsOn(string spawnTable) =>
        Load().Spawns.TryGetValue(spawnTable, out IReadOnlyDictionary<int, float[]>? spawns) ? spawns : new Dictionary<int, float[]>();

    /// <summary>The spawn table key of a zone's <see cref="PetZone.Map"/>; the map itself if unknown.</summary>
    public static string SpawnTableOf(string map) => map switch
    {
        "World_L_A" => TableA,
        "World_L_B" => TableB,
        "World_L_Starter" => TableStarter,
        "World_D_A" => TableAltgard,
        "World_D_B" => TableMorheim,
        "Abyss_Reshanta_A" => TableAbyss,
        "Abyss_Reshanta_C" => TableAbyssMiddle,
        "Abyss_Reshanta_D" => TableAbyssUpper,
        _ => map,
    };

    private static Data Load()
    {
        if (_cache is { } cached)
        {
            return cached;
        }

        var zones = new List<PetZone>();
        var spawns = new Dictionary<string, IReadOnlyDictionary<int, float[]>>();
        var monsterNames = new Dictionary<int, IReadOnlyDictionary<string, string>>();
        try
        {
            LoadMonsterNames(monsterNames);
            LoadSpawns(spawns);
            LoadRegions(zones);
            AddWholeMapZone(zones, "Eltnen", "World_L_B", new Dictionary<string, string> { ["en"] = "Eltnen", ["fr"] = "Eltnen", ["de"] = "Eltnen" }, spawns);
            AddWholeMapZone(zones, "Starter", "World_L_Starter", new Dictionary<string, string> { ["en"] = "Starter zone", ["fr"] = "Zone de départ", ["de"] = "Startgebiet" }, spawns);
            AddWholeMapZone(zones, "Morheim", "World_D_B", new Dictionary<string, string> { ["en"] = "Morheim", ["fr"] = "Morheim", ["de"] = "Morheim" }, spawns);
            AddWholeMapZone(zones, "AbyssMiddle", "Abyss_Reshanta_C", new Dictionary<string, string> { ["en"] = "Reshanta Middle Chaos", ["fr"] = "Reshanta Intermédiaire du Chaos", ["de"] = "Reshanta Mittleres Chaos" }, spawns);
            AddWholeMapZone(zones, "AbyssUpper", "Abyss_Reshanta_D", new Dictionary<string, string> { ["en"] = "Reshanta Outer Chaos", ["fr"] = "Reshanta Extérieur du Chaos", ["de"] = "Reshanta Äußeres Chaos" }, spawns);
        }
        catch (Exception)
        {
            // Missing or broken file: no zone data, the meter keeps working.
            zones.Clear();
            spawns.Clear();
            monsterNames.Clear();
        }

        return _cache = new Data(zones, spawns, monsterNames);
    }

    private static JsonDocument? Open(string name)
    {
        string path = Path.Combine(Folder, name);
        return File.Exists(path) ? JsonDocument.Parse(File.ReadAllText(path)) : null;
    }

    private static void LoadMonsterNames(Dictionary<int, IReadOnlyDictionary<string, string>> target)
    {
        using JsonDocument? doc = Open("monster_names.json");
        if (doc is null)
        {
            return;
        }

        foreach (JsonProperty entry in doc.RootElement.EnumerateObject())
        {
            if (!int.TryParse(entry.Name, out int npc) || entry.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var names = new Dictionary<string, string>();
            foreach (JsonProperty n in entry.Value.EnumerateObject())
            {
                names[n.Name] = n.Value.GetString() ?? "";
            }

            target[npc] = names;
        }
    }

    private static void LoadSpawns(Dictionary<string, IReadOnlyDictionary<int, float[]>> target)
    {
        using JsonDocument? doc = Open("spawns.json");
        if (doc is null || !doc.RootElement.TryGetProperty("maps", out JsonElement maps))
        {
            return;
        }

        foreach (string table in new[] { TableA, TableB, TableStarter, TableAltgard, TableMorheim, TableAbyss, TableAbyssMiddle, TableAbyssUpper })
        {
            if (!maps.TryGetProperty(table, out JsonElement npcs))
            {
                continue;
            }

            var byNpc = new Dictionary<int, float[]>();
            foreach (JsonProperty entry in npcs.EnumerateObject())
            {
                if (!int.TryParse(entry.Name, out int npc))
                {
                    continue;
                }

                var xy = new List<float>();
                foreach (JsonElement point in entry.Value.EnumerateArray())
                {
                    if (point.ValueKind != JsonValueKind.Array || point.GetArrayLength() < 2
                        || point[0].ValueKind != JsonValueKind.Number || point[1].ValueKind != JsonValueKind.Number)
                    {
                        continue;
                    }

                    xy.Add(point[0].GetSingle());
                    xy.Add(point[1].GetSingle());
                }

                byNpc[npc] = xy.ToArray();
            }

            target[table] = byNpc;
        }
    }

    private static void LoadRegions(List<PetZone> target)
    {
        using JsonDocument? doc = Open("regions.json");
        if (doc is null || !doc.RootElement.TryGetProperty("groups", out JsonElement groups))
        {
            return;
        }

        foreach (JsonElement group in groups.EnumerateArray())
        {
            string? map = group.GetProperty("id").GetString() switch
            {
                "verteron" => "World_L_A",
                "altgard" => "World_D_A", // the Asmodian side, reached through the rifts
                "abyss" => "Abyss_Reshanta_A",
                _ => null,
            };
            if (map is null)
            {
                continue;
            }

            foreach (JsonElement region in group.GetProperty("regions").EnumerateArray())
            {
                var names = new Dictionary<string, string>();
                foreach (JsonProperty n in region.GetProperty("names").EnumerateObject())
                {
                    names[n.Name] = n.Value.GetString() ?? "";
                }

                var pets = region.GetProperty("pets").EnumerateArray().Select(p => p.GetInt32()).ToList();
                target.Add(new PetZone(region.GetProperty("key").GetString() ?? "", map, names, pets));
            }
        }
    }

    // One zone for a whole map: the pets of every monster that has a spawn point on that spawn table.
    private static void AddWholeMapZone(List<PetZone> zones, string key, string map, Dictionary<string, string> names,
        Dictionary<string, IReadOnlyDictionary<int, float[]>> spawns)
    {
        if (!spawns.TryGetValue(SpawnTableOf(map), out IReadOnlyDictionary<int, float[]>? onMap))
        {
            return;
        }

        var pets = Aion2PetCatalog.PetIds.Where(p => Aion2PetCatalog.MonstersOf(p).Any(onMap.ContainsKey)).ToList();
        zones.Add(new PetZone(key, map, names, pets));
    }
}
