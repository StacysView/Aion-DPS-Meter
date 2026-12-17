using System.IO;
using System.Text.Json;

namespace AionDPS.Aion2.Protocol;

/// <summary>
/// Aion 2 boss NPC ids -> boss name and instance, from assets/aion2/npcs/boss_npcs.json. The game
/// sends the NPC id in the frame that announces a monster (see Aion2FrameDecoder.DecodeNpcSpawn);
/// the combat frames themselves carry only a per-spawn entity id, so this table is what turns "entity
/// 30410" into "Enhanced Harcon". Only bosses are listed - an id that is not here is an ordinary mob.
/// </summary>
public static class Aion2BossCatalog
{
    public sealed record BossInfo(int NpcId, string Name, string Instance);

    private static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "assets", "aion2", "npcs", "boss_npcs.json");
    private static IReadOnlyDictionary<int, BossInfo>? _cache;

    public static BossInfo? Find(int npcId) => Load().GetValueOrDefault(npcId);

    private static HashSet<string>? _names;

    /// <summary>True when a monster of this NPC id carries the (English) name of a boss of the table without being one: a copy a boss makes of itself (Singing Ellyde's
    /// clones use her skills) has an NPC id of its own and is no entry of the table, but what it casts is the boss's (SkeeveTV cdb9ac8d).</summary>
    public static bool IsBossNamed(int npcId)
    {
        _names ??= Load().Values.Select(b => b.Name).Where(n => n.Length > 0).ToHashSet(StringComparer.Ordinal);
        return Aion2Npcs.NameOf(npcId, "en") is { Length: > 0 } name && _names.Contains(name);
    }

    private static IReadOnlyDictionary<int, BossInfo> Load()
    {
        if (_cache is { } cached)
        {
            return cached;
        }

        var table = new Dictionary<int, BossInfo>();
        try
        {
            if (File.Exists(FilePath))
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(FilePath));
                foreach (JsonProperty entry in doc.RootElement.GetProperty("bosses").EnumerateObject())
                {
                    if (int.TryParse(entry.Name, out int id))
                    {
                        table[id] = new BossInfo(id, entry.Value.GetProperty("name").GetString() ?? "", entry.Value.GetProperty("instance").GetString() ?? "");
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // Missing or broken table: no boss is recognised, the meter keeps working.
        }

        _cache = table;
        return table;
    }
}
