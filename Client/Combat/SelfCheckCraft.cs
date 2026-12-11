using AionDPS.Aion2;
using AionDPS.Aion2.Protocol;

namespace AionDPS.Combat;

/// <summary>The crafting calculator (after SkeeveTV's): the recipe table loads, intermediates break down to raw materials, the stock fills the lines, icons and names exist.</summary>
internal static class SelfCheckCraft
{
    public static bool Run()
    {
        IReadOnlyList<CraftRecipe> all = Aion2CraftData.All;
        bool loaded = all.Count > 1000;

        // a recipe one of whose materials another recipe makes (dust from a gem, an ingot from ore)
        CraftRecipe? nested = all.Where(r => r.Elyos && !r.Hidden).FirstOrDefault(r => r.Components.Any(c => Aion2CraftData.ProducerOf(c.Item, true) is { } p && p.Id != r.Id));
        bool broken = false, filled = false, flat = false;
        if (nested is not null)
        {
            var entry = new CraftEntry { Recipe = nested.Id, Count = 2 };
            List<CraftResult> empty = CraftCalc.Compute(new[] { entry }, new Dictionary<int, long>(), resolve: true, elyos: true);
            broken = empty.Count == 1 && empty[0].Intermediates.Count > 0 && empty[0].Percent == 0 && empty[0].Materials.All(m => m.Have == 0);
            // everything raw in stock: 100 %
            var stock = empty[0].Materials.ToDictionary(m => m.Item, m => m.Needed);
            List<CraftResult> full = CraftCalc.Compute(new[] { entry }, stock, resolve: true, elyos: true);
            filled = full[0].Percent == 100 && CraftCalc.Total(full).All(l => l.Missing == 0);
            // without breaking down, the intermediate itself is listed
            List<CraftResult> plain = CraftCalc.Compute(new[] { entry }, new Dictionary<int, long>(), resolve: false, elyos: true);
            flat = plain[0].Intermediates.Count == 0 && plain[0].Materials.Count == nested.Components.Select(c => c.Item).Distinct().Count();
        }

        var items = all.SelectMany(r => r.Components.Select(c => c.Item).Append(r.Product)).Distinct().ToList();
        int withIcon = items.Count(i => Aion2ItemIcons.PathFor(i) is not null);
        int withName = items.Count(i => Aion2ItemTable.NameOf(i, "fr") is { Length: > 0 });
        bool pictures = withIcon > items.Count / 2 && withName == items.Count;
        bool effect = Aion2ItemIcons.EffectPathFor(2010101) is not null;

        bool ok = loaded && broken && filled && flat && pictures && effect;
        Console.WriteLine($"[craft] recipes {all.Count}, break-down {broken}, full stock {filled}, plain {flat}, icons {withIcon}/{items.Count}, names {withName}/{items.Count}, effect icon {effect}: {ok}");
        return ok;
    }
}
