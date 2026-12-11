// After SkeeveTV's Aion2Artwork (SkeeveAN on GitHub, MIT licence, origin/main 2026-12-11): the item and effect icons he extracted from the client.
using System.IO;
using System.Text.Json;

namespace AionDPS.Aion2;

/// <summary>
/// The 64 px icons of items (assets/aion2/items/icons, item_icons.json maps an item id to its file), of the crafting materials (assets/aion2/craft) and of
/// the effects of usable items (potions, scrolls, food: items/effect_icons.json). Everything optional: a missing file means no icon, never an error.
/// </summary>
public static class Aion2ItemIcons
{
    private static IReadOnlyDictionary<int, string>? _items;
    private static IReadOnlyDictionary<int, string>? _craft;
    private static IReadOnlyDictionary<int, string>? _effects;

    private static string Asset(params string[] parts) => Path.Combine(new[] { AppContext.BaseDirectory, "assets", "aion2" }.Concat(parts).ToArray());

    /// <summary>The icon file of an item, or null.</summary>
    public static string? PathFor(int itemId)
    {
        _items ??= ReadMap(Asset("items", "item_icons.json"));
        if (_items.TryGetValue(itemId, out string? name) && Asset("items", "icons", name + ".png") is string path && File.Exists(path))
        {
            return path;
        }

        _craft ??= ReadMap(Asset("craft", "item_icons.json"));
        if (_craft.TryGetValue(itemId, out string? craftName) && Asset("craft", "icons", craftName + ".png") is string craftPath && File.Exists(craftPath))
        {
            return craftPath;
        }

        return null;
    }

    /// <summary>The icon of an effect (a buff of a potion, a scroll, food), tried with the id and its two shorter forms, or null.</summary>
    public static string? EffectPathFor(int effectId)
    {
        _effects ??= ReadMap(Asset("items", "effect_icons.json"));
        foreach (int id in new[] { effectId, effectId / 10, effectId / 100 })
        {
            if (id > 0 && _effects.TryGetValue(id, out string? name) && Asset("items", "icons", name + ".png") is string path && File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    private static IReadOnlyDictionary<int, string> ReadMap(string path)
    {
        var map = new Dictionary<int, string>();
        try
        {
            if (File.Exists(path))
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
                JsonElement root = doc.RootElement.TryGetProperty("icons", out JsonElement icons) ? icons : doc.RootElement;
                foreach (JsonProperty p in root.EnumerateObject())
                {
                    if (int.TryParse(p.Name, out int id) && p.Value.ValueKind == JsonValueKind.String)
                    {
                        map[id] = p.Value.GetString()!;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }

        return map;
    }
}
