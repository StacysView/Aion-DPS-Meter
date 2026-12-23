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

        // Stacy's earrings (2026-12-11): the bound copies count (Wrathful Ego 1 + 3 bound = 4), the diamond earrings stay a material (their only recipe is an empty combo)
        var held = CraftStock.Fold(new Dictionary<int, long> { [610511015] = 1, [630511015] = 3, [610610016] = 4, [630610004] = 3 });
        List<Ui.CraftWindow.CardData> cards = Ui.CraftWindow.Cards(new[] { new CraftEntry { Recipe = 213023014, Count = 1 } }, held, elyos: true);
        bool bound = cards.Count == 1 && cards[0].Lines.Any(l => l.Item == 610511015 && l.Have == 4) && cards[0].Lines.Any(l => l.Item == 610610016 && l.Have == 5);
        bool earrings = cards.Count == 1 && cards[0].Lines.Any(l => l.Item == 310230013 && l.Missing == 1) && cards[0].Sub.ContainsKey(610730024) && !cards[0].Sub.ContainsKey(310230013);

        // Season 2 and the 23 December patch (2026-12-23): the heroic Noble / Celestial Dragon Lord gear and the Brawler's gauntlets are listed for both factions,
        // every tab has a text, no line stands twice, and the best gear comes last in its tab
        bool season = true;
        foreach (bool elyos in new[] { true, false })
        {
            List<CraftRecipe> list = Ui.CraftWindow.Catalogue(elyos);
            List<int> swords = list.Where(r => r.Tab == "Sword").OrderBy(Ui.CraftWindow.LevelOf).Select(r => Aion2ItemTable.GradeOf(r.Product)).ToList();
            season &= swords.Count(g => g == 5) == 3 && swords.TakeLast(3).All(g => g == 5)
                && list.Count(r => r.Tab == "Gauntlet") == list.Count(r => r.Tab == "Sword")
                && list.Where(r => r.Tab.Length > 0).All(r => Ui.CraftWindow.Tab(r) != r.Tab || LocalizationManagerHas("Craft.Tab." + r.Tab))
                && list.GroupBy(r => (r.Category, r.Tab, Name: Ui.CraftWindow.ItemName(r.Product))).All(g => g.Count() == 1);
        }

        bool ok = loaded && broken && filled && flat && pictures && effect && bound && earrings && season;
        Console.WriteLine($"[craft] recipes {all.Count}, break-down {broken}, full stock {filled}, plain {flat}, icons {withIcon}/{items.Count}, names {withName}/{items.Count}, effect icon {effect}, bound copies {bound}, earrings kept {earrings}, season 2 gear {season}: {ok}");
        return ok;
    }

    private static bool LocalizationManagerHas(string key) => Ui.LocalizationManager.Instance[key] is { Length: > 0 } text && text != key;
}
