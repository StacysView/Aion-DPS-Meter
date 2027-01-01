using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AionDPS.Aion2;
using AionDPS.Aion2.Protocol;

namespace AionDPS.Ui;

/// <summary>
/// « Calculateur d'artisanat » (☰ menu; Stacy, 2026-12-11, after SkeeveTV's crafting tool, MIT): the recipes the player marked, how many of each, and what
/// the bag, the storage and the account storage hold of their materials (bound copies counted with their material, like the game does). A card per recipe:
/// the materials the game's own window lists (have / need, red while short), and under a material that is short and is itself crafted, what its own recipe
/// needs (Stacy, 2026-12-11: the scales were replaced by their essence, which looked wrong). Every recipe can be browsed by trade, kind and level, or searched.
/// "Show over the game" opens <see cref="CraftPanel"/>, the raw materials still missing.
/// </summary>
public sealed class CraftWindow : Window
{
    private static readonly Brush Short = PetLook.Frozen(Color.FromRgb(0xF0, 0x6A, 0x6A));
    private static readonly Brush Enough = PetLook.Frozen(Color.FromRgb(0x5B, 0xD7, 0x5B));
    private static readonly Brush BarBack = PetLook.Frozen(Color.FromRgb(0x23, 0x30, 0x3C));
    private static readonly Brush BarFill = PetLook.Frozen(Color.FromRgb(0x4F, 0xD1, 0xB0));

    /// <summary>The trades in the order of the game's crafting window (Forge, Armure, Artisanat, Alchimie), cooking last.</summary>
    public static readonly string[] Trades = { "Blacksmithing", "Tailoring", "Jewelcrafting", "Alchemy", "Cooking" };

    private readonly Func<Aion2EntityDirectory?> _entities;
    private readonly StackPanel _plan = new();
    private readonly StackPanel _found = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly StackPanel _browse = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBox _search = new() { Padding = new Thickness(6, 3, 6, 3), BorderThickness = new Thickness(1) };
    private readonly TextBlock _stock = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 12) };
    private readonly CheckBox _overGame = new() { Style = ThemedChrome.Switch, Margin = new Thickness(0, 0, 0, 12), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly HashSet<string> _open = new();

    public Action<bool>? OverGameChanged { get; set; }

    /// <summary>The preview gives its own plan and stock instead of the file and the game.</summary>
    public Func<(List<CraftEntry> Plan, Dictionary<int, long> Stock)>? PreviewSource { get; set; }

    public CraftWindow(Func<Aion2EntityDirectory?> entities)
    {
        _entities = entities;
        LocalizationManager loc = LocalizationManager.Instance;
        Title = loc["Craft.Title"];
        Width = 640;
        Height = Math.Min(860, SystemParameters.WorkArea.Height - 40);
        MinWidth = 500;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(ForegroundProperty, "Brush.Body");
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        System.Windows.Documents.Typography.SetNumeralAlignment(this, FontNumeralAlignment.Tabular);

        var body = new StackPanel { Margin = new Thickness(22, 16, 16, 14) };
        body.Children.Add(Text(loc["Craft.Title"], "Brush.Heading", 20, bold: true));
        _stock.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Muted");
        _stock.SetResourceReference(TextBlock.FontSizeProperty, ThemeManager.FontKey(12));
        body.Children.Add(_stock);

        _overGame.Content = Text(loc["Craft.OverGame"], "Brush.Body", 12.5);
        _overGame.IsChecked = MeterSettings.Load().CraftPanel;
        _overGame.Click += (_, _) =>
        {
            bool on = _overGame.IsChecked == true;
            MeterSettings s = MeterSettings.Load();
            s.CraftPanel = on;
            s.Save();
            OverGameChanged?.Invoke(on);
        };
        body.Children.Add(_overGame);
        body.Children.Add(_plan);

        var add = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        add.Children.Add(Text(loc["Craft.Add"], "Brush.Heading", 13.5, bold: true));
        TextBlock hint = Text(loc["Craft.AddHint"], "Brush.Muted", 11.5);
        hint.Margin = new Thickness(0, 2, 0, 6);
        hint.TextWrapping = TextWrapping.Wrap;
        add.Children.Add(hint);
        _search.SetResourceReference(BackgroundProperty, "Brush.Card");
        _search.SetResourceReference(ForegroundProperty, "Brush.Heading");
        _search.SetResourceReference(BorderBrushProperty, "Brush.Frame");
        _search.SetResourceReference(TextBox.CaretBrushProperty, "Brush.Heading");
        _search.TextChanged += (_, _) => Search();
        add.Children.Add(_search);
        add.Children.Add(_found);
        add.Children.Add(_browse);
        body.Children.Add(Card(add));

        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body };
        ThemedChrome.Apply(this);
        CraftPlan.Changed += OnChanged;
        Aion2Stock.Changed += OnChanged;
        Closed += (_, _) =>
        {
            CraftPlan.Changed -= OnChanged;
            Aion2Stock.Changed -= OnChanged;
        };
        Render();
        Browse();
    }

    public void SetOverGame(bool on) => _overGame.IsChecked = on;

    /// <summary>Opens a trade of the list (the preview shows one open).</summary>
    public void OpenTrade(string trade)
    {
        _open.Add(trade);
        Browse();
    }

    private void OnChanged() => Dispatcher.BeginInvoke(Render);

    private static string Lang => LocalizationManager.Instance.Language;

    /// <summary>An item's name in the meter's language (the client's own table first, then the loot names), or its number.</summary>
    public static string ItemName(int itemId) =>
        Aion2ItemTable.NameOf(itemId, Lang) is { Length: > 0 } name ? name : Aion2ItemNames.Name(itemId, Lang);

    public static string Character(Aion2EntityDirectory? directory) => directory?.LearnedLocalName ?? MeterSettings.Load().Aion2CharacterName ?? "";

    public static bool IsElyos(Aion2EntityDirectory? directory)
    {
        int id = directory?.LocalPlayerId ?? -1;
        return directory is null || id < 0 || directory.FactionOf(id) != "Asmodian";
    }

    /// <summary>What the bag, the storages or all of them hold, bound copies added to their material.</summary>
    public static Dictionary<int, long> Stock(StockSources sources) => CraftStock.Fold(Aion2Stock.Totals(sources));

    /// <summary>The plan of the character against everything it holds, intermediates broken down to raw materials (what the card over the game lists).</summary>
    public static List<CraftResult> Results(Aion2EntityDirectory? directory) =>
        CraftCalc.Compute(CraftPlan.For(Character(directory)), Stock(StockSources.All), resolve: true, IsElyos(directory));

    /// <summary>The level shown next to a recipe: the item level of what it makes (gear), else the recipe's level, else nothing (0).</summary>
    public static int LevelOf(CraftRecipe recipe) =>
        Aion2ItemCatalog.Find(recipe.Product) is { ItemLevel: > 0 } info ? info.ItemLevel : recipe.Level;

    /// <summary>One card: the recipe's own materials against the stock, and for a short material that is crafted, its recipe's raw materials.</summary>
    public sealed record CardData(CraftEntry Entry, CraftRecipe Recipe, List<CraftLine> Lines, Dictionary<int, (CraftRecipe Producer, long Crafts, List<CraftLine> Lines)> Sub)
    {
        public int Percent
        {
            get
            {
                long need = Lines.Sum(l => l.Needed);
                return need == 0 ? 100 : (int)(100 * Lines.Sum(l => Math.Min(l.Have, l.Needed)) / need);
            }
        }
    }

    /// <summary>The cards of a plan, one after the other against the same stock (what the first recipes use is not there for the later ones).</summary>
    public static List<CardData> Cards(IEnumerable<CraftEntry> plan, IReadOnlyDictionary<int, long> stock, bool elyos)
    {
        var spare = new Dictionary<int, long>(stock);
        var cards = new List<CardData>();
        foreach (CraftEntry entry in plan)
        {
            List<CraftResult> direct = CraftCalc.Compute(new[] { entry }, spare, resolve: false, elyos);
            if (direct.Count == 0)
            {
                continue;
            }

            List<CraftLine> lines = direct[0].Materials.ToList();
            foreach (CraftLine line in lines)
            {
                spare[line.Item] = spare.GetValueOrDefault(line.Item) - line.Have;
            }

            var sub = new Dictionary<int, (CraftRecipe, long, List<CraftLine>)>();
            foreach (CraftLine line in lines.Where(l => l.Missing > 0))
            {
                if (Aion2CraftData.ProducerOf(line.Item, direct[0].Recipe.Elyos) is { } producer && producer.Id != direct[0].Recipe.Id)
                {
                    long crafts = (line.Missing + producer.Count - 1) / producer.Count;
                    List<CraftResult> made = CraftCalc.Compute(new[] { new CraftEntry { Recipe = producer.Id, Count = (int)Math.Min(crafts, int.MaxValue) } }, spare, resolve: true, elyos);
                    if (made.Count > 0)
                    {
                        foreach (CraftLine m in made[0].Materials)
                        {
                            spare[m.Item] = spare.GetValueOrDefault(m.Item) - Math.Min(m.Have, spare.GetValueOrDefault(m.Item));
                        }

                        sub[line.Item] = (producer, crafts, made[0].Materials.ToList());
                    }
                }
            }

            cards.Add(new CardData(entry, direct[0].Recipe, lines, sub));
        }

        return cards;
    }

    public void Render()
    {
        LocalizationManager loc = LocalizationManager.Instance;
        Aion2EntityDirectory? directory = _entities();
        _plan.Children.Clear();
        List<CardData> cards;
        if (PreviewSource is { } preview)
        {
            (List<CraftEntry> plan, Dictionary<int, long> stock) = preview();
            cards = Cards(plan, stock, elyos: true);
            _stock.Text = "Boulenbouche · " + string.Format(loc["Craft.StockAt"], "15:35");
        }
        else
        {
            cards = Cards(CraftPlan.For(Character(directory)), Stock(StockSources.All), IsElyos(directory));
            _stock.Text = (Character(directory) is { Length: > 0 } who ? who + " · " : "") + StockNote();
        }

        if (cards.Count == 0)
        {
            TextBlock empty = Text(loc["Craft.Empty"], "Brush.Muted", 13);
            empty.TextWrapping = TextWrapping.Wrap;
            _plan.Children.Add(Card(empty));
            return;
        }

        foreach (CardData card in cards)
        {
            _plan.Children.Add(Card(RecipeCard(card)));
        }
    }

    private UIElement RecipeCard(CardData card)
    {
        LocalizationManager loc = LocalizationManager.Instance;
        CraftRecipe recipe = card.Recipe;
        var stack = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(ItemIconTile.Tile(recipe.Product, 34));

        var title = new StackPanel { Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        TextBlock name = Text(ItemName(recipe.Product) + (recipe.Count > 1 ? $" (×{recipe.Count})" : ""), "Brush.Heading", 13.5, bold: true);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        title.Children.Add(name);
        title.Children.Add(Text(Kind(recipe), "Brush.Muted", 11.5));
        if (Combo(recipe) is { } combo)
        {
            TextBlock comboText = Text(combo, "Brush.Muted", 11.5);
            comboText.Foreground = BarFill;
            comboText.TextTrimming = TextTrimming.CharacterEllipsis;
            title.Children.Add(comboText);
        }

        Grid.SetColumn(title, 1);
        head.Children.Add(title);

        var count = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        count.Children.Add(SmallButton("−", () => Step(card.Entry, -1)));
        TextBlock times = Text("×" + card.Entry.Count, "Brush.Heading", 13, bold: true);
        times.MinWidth = 34;
        times.TextAlignment = TextAlignment.Center;
        count.Children.Add(times);
        count.Children.Add(SmallButton("+", () => Step(card.Entry, 1)));
        count.Children.Add(SmallButton("✕", () => CraftPlan.Remove(card.Entry), loc["Craft.Remove"]));
        Grid.SetColumn(count, 2);
        head.Children.Add(count);

        int pct = card.Percent;
        TextBlock percent = Text(pct + " %", "Brush.Heading", 18, bold: true);
        percent.Foreground = pct >= 100 ? Enough : BarFill;
        Grid.SetColumn(percent, 3);
        head.Children.Add(percent);
        stack.Children.Add(head);

        var bar = new Grid { Height = 5, Margin = new Thickness(0, 9, 0, 8) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, pct), GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 100 - pct), GridUnitType.Star) });
        var back = new Border { Background = BarBack, CornerRadius = new CornerRadius(3) };
        Grid.SetColumnSpan(back, 2);
        bar.Children.Add(back);
        bar.Children.Add(new Border { Background = BarFill, CornerRadius = new CornerRadius(3) });
        stack.Children.Add(bar);

        // a transfer recipe also takes the item that is upgraded; the recipe table does not name it
        if (recipe.Type == "Succession")
        {
            TextBlock transfer = Text(loc["Craft.Transfer"], "Brush.Muted", 11.5);
            transfer.TextWrapping = TextWrapping.Wrap;
            transfer.Margin = new Thickness(0, 0, 0, 4);
            stack.Children.Add(transfer);
        }

        foreach (CraftLine line in card.Lines)
        {
            stack.Children.Add(MaterialRow(line, 22, 0));
            if (card.Sub.TryGetValue(line.Item, out var sub))
            {
                TextBlock how = Text(string.Format(loc["Craft.ForCraft"], (sub.Crafts * sub.Producer.Count).ToString("N0"), ItemName(line.Item)), "Brush.Muted", 11);
                how.Margin = new Thickness(30, 1, 0, 1);
                how.TextTrimming = TextTrimming.CharacterEllipsis;
                stack.Children.Add(how);
                foreach (CraftLine m in sub.Lines)
                {
                    stack.Children.Add(MaterialRow(m, 18, 30));
                }
            }
        }

        return stack;
    }

    private static UIElement MaterialRow(CraftLine line, double icon, double indent)
    {
        var grid = new Grid { Margin = new Thickness(indent, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(ItemIconTile.Tile(line.Item, icon));
        double size = indent > 0 ? 11.5 : 12.5;
        TextBlock name = Text(ItemName(line.Item), indent > 0 ? "Brush.Muted" : "Brush.Body", size);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.Margin = new Thickness(8, 0, 8, 0);
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);
        if (Whereabouts(line) is { Length: > 0 } where)
        {
            TextBlock place = Text(where, "Brush.Muted", 11);
            place.Margin = new Thickness(0, 0, 10, 0);
            Grid.SetColumn(place, 2);
            grid.Children.Add(place);
        }

        TextBlock have = Text($"{line.Have:N0} / {line.Needed:N0}", "Brush.Heading", size, bold: true);
        have.Foreground = line.Missing > 0 ? Short : Enough;
        have.MinWidth = 70;
        have.TextAlignment = TextAlignment.Right;
        Grid.SetColumn(have, 3);
        grid.Children.Add(have);
        return grid;
    }

    /// <summary>"sac 3 · entrepôt 1": where the material lies (bound copies included), when some of it is not in the bag.</summary>
    public static string Whereabouts(CraftLine line)
    {
        LocalizationManager loc = LocalizationManager.Instance;
        long bag = Stock(StockSources.Inventory).GetValueOrDefault(line.Item);
        long storage = Stock(StockSources.CharacterStorage).GetValueOrDefault(line.Item);
        long account = Stock(StockSources.AccountStorage).GetValueOrDefault(line.Item);
        if (storage + account == 0)
        {
            return "";
        }

        var parts = new List<string>();
        if (bag > 0) parts.Add(string.Format(loc["Craft.InBag"], bag.ToString("N0")));
        if (storage > 0) parts.Add(string.Format(loc["Craft.InStorage"], storage.ToString("N0")));
        if (account > 0) parts.Add(string.Format(loc["Craft.InAccount"], account.ToString("N0")));
        return string.Join(" · ", parts);
    }

    public static string StockNote()
    {
        LocalizationManager loc = LocalizationManager.Instance;
        if (Aion2Stock.SnapshotAt is not { } at)
        {
            return loc["Craft.NoStock"];
        }

        DateTime local = at.Kind == DateTimeKind.Utc ? at.ToLocalTime() : at;
        return string.Format(loc["Craft.StockAt"], local.ToString("HH:mm", CultureInfo.CurrentCulture));
    }

    private static string Loc(string key, string fallback)
    {
        string text = LocalizationManager.Instance[key];
        return text == key || string.IsNullOrEmpty(text) ? fallback : text;
    }

    public static string Trade(string category) => Loc("Craft.Trade." + category, category);

    /// <summary>The game's sub tab of a recipe (Boucles d'oreilles, Arcs…); materials fall under « Matériaux », the rest without a tab under « Autres ».</summary>
    public static string Tab(CraftRecipe recipe) =>
        recipe.Tab.StartsWith("Misc", StringComparison.Ordinal) ? Loc("Craft.Tab.Misc", "Materials")
        : recipe.Tab.Length > 0 ? Loc("Craft.Tab." + recipe.Tab, recipe.Tab)
        : Loc("Craft.Tab.Other", "Other");

    /// <summary>"Artisanat · Boucles d'oreilles". No level: the item levels of the data set are older than the game's (Stacy, 2026-12-11: « l'anneau 92
    /// n'existe pas, c'est 94, combo 102 »), and no public source gives the current ones; the list keeps their order, which still holds.</summary>
    private static string Kind(CraftRecipe recipe) => Trade(recipe.Category) + " · " + Tab(recipe);

    /// <summary>"Combo 25 % → Anneau éclatant du Roi dragon sage", like the game's window, or null.</summary>
    private static string? Combo(CraftRecipe recipe) =>
        recipe.ComboChance > 0 && Aion2CraftData.Find(recipe.ComboRecipe) is { } combo
            ? string.Format(LocalizationManager.Instance["Craft.Combo"], (recipe.ComboChance / 100.0).ToString("0.#", CultureInfo.CurrentCulture), ItemName(combo.Product))
            : null;

    private static void Step(CraftEntry entry, int delta)
    {
        entry.Count = Math.Clamp(entry.Count + (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? delta * 10 : delta), 1, 9999);
        CraftPlan.Touch();
    }

    private List<CraftRecipe> Catalogue() => Catalogue(IsElyos(_entities()));

    /// <summary>
    /// The recipes of a faction, one per item (the cheapest twin), without the hidden combo recipes. Since season 2 the client also lists the True / Star Dragon
    /// Lord gear a second time (another item id, same name, same materials, no combo): the one with the combo stands for both.
    /// </summary>
    public static List<CraftRecipe> Catalogue(bool elyos) =>
        Aion2CraftData.Visible(elyos).GroupBy(r => r.Product).Select(g => g.OrderBy(r => r.Level).ThenBy(r => r.Id).First())
            .GroupBy(r => ItemName(r.Product) + "|" + string.Join("|", r.Components.Select(c => c.Count + " " + ItemName(c.Item))))
            .Select(g => g.OrderByDescending(r => r.ComboChance).ThenBy(r => r.Id).First()).ToList();

    private void Search()
    {
        _found.Children.Clear();
        string text = _search.Text.Trim();
        _browse.Visibility = text.Length >= 2 ? Visibility.Collapsed : Visibility.Visible;
        if (text.Length < 2)
        {
            return;
        }

        var hits = Catalogue()
            .Select(r => (Recipe: r, Name: ItemName(r.Product)))
            .Where(h => h.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(h => h.Name.StartsWith(text, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1).ThenBy(h => LevelOf(h.Recipe)).ThenBy(h => h.Name)
            .Take(40).ToList();
        if (hits.Count == 0)
        {
            _found.Children.Add(Text(LocalizationManager.Instance["Craft.NoHit"], "Brush.Muted", 12));
            return;
        }

        foreach (var (recipe, _) in hits)
        {
            _found.Children.Add(RecipeRow(recipe, withKind: true));
        }
    }

    /// <summary>Every recipe, by trade (closed until clicked), then by the game's sub tab, then by level.</summary>
    private void Browse()
    {
        _browse.Children.Clear();
        LocalizationManager loc = LocalizationManager.Instance;
        TextBlock head = Text(loc["Craft.Browse"], "Brush.Heading", 12.5, bold: true);
        head.Margin = new Thickness(0, 0, 0, 4);
        _browse.Children.Add(head);
        List<CraftRecipe> all = Catalogue();
        string misc = Loc("Craft.Tab.Misc", "Materials"), other = Loc("Craft.Tab.Other", "Other");
        foreach (string trade in Trades)
        {
            List<CraftRecipe> recipes = all.Where(r => r.Category == trade).ToList();
            if (recipes.Count == 0)
            {
                continue;
            }

            bool open = _open.Contains(trade);
            var header = new TextBlock
            {
                Text = (open ? "▾  " : "▸  ") + Trade(trade) + $"  ({recipes.Count})", FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand, Margin = new Thickness(0, 5, 0, 3),
                Background = Brushes.Transparent,
            };
            header.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Heading");
            header.SetResourceReference(TextBlock.FontSizeProperty, ThemeManager.FontKey(13));
            string key = trade;
            header.MouseLeftButtonUp += (_, _) =>
            {
                if (!_open.Remove(key))
                {
                    _open.Add(key);
                }

                Browse();
            };
            _browse.Children.Add(header);
            if (!open)
            {
                continue;
            }

            foreach (var group in recipes.GroupBy(Tab).OrderBy(g => g.Key == misc ? 2 : g.Key == other ? 1 : 0).ThenBy(g => g.Key))
            {
                TextBlock tab = Text(group.Key, "Brush.Muted", 11.5, bold: true);
                tab.Margin = new Thickness(16, 6, 0, 2);
                _browse.Children.Add(tab);
                foreach (CraftRecipe recipe in group.OrderBy(LevelOf).ThenBy(r => ItemName(r.Product)))
                {
                    var row = RecipeRow(recipe, withKind: false);
                    row.Margin = new Thickness(16, 1, 0, 1);
                    _browse.Children.Add(row);
                }
            }
        }
    }

    private Grid RecipeRow(CraftRecipe recipe, bool withKind)
    {
        LocalizationManager loc = LocalizationManager.Instance;
        var row = new Grid { Margin = new Thickness(0, 2, 0, 2), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = loc["Craft.ClickToAdd"] };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(ItemIconTile.Tile(recipe.Product, 24));
        TextBlock label = Text(ItemName(recipe.Product), "Brush.Body", 12.5);
        label.Margin = new Thickness(8, 0, 8, 0);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        string right = withKind ? Kind(recipe) : Combo(recipe) is { } combo ? combo : "";
        TextBlock sub = Text(right, "Brush.Muted", 11);
        Grid.SetColumn(sub, 2);
        row.Children.Add(sub);
        int id = recipe.Id;
        row.MouseEnter += (_, _) => row.SetResourceReference(Panel.BackgroundProperty, "Brush.Frame");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, _) =>
        {
            CraftPlan.Add(id, Character(_entities()));
            _search.Text = "";
        };
        return row;
    }

    private static Button SmallButton(string text, Action click, string? tip = null)
    {
        var button = new Button
        {
            Content = text, Width = 24, Height = 22, Margin = new Thickness(2, 0, 2, 0), Padding = new Thickness(0), FontSize = 12, Cursor = Cursors.Hand,
            BorderThickness = new Thickness(1), ToolTip = tip,
        };
        button.SetResourceReference(BackgroundProperty, "Brush.Card");
        button.SetResourceReference(ForegroundProperty, "Brush.Heading");
        button.SetResourceReference(BorderBrushProperty, "Brush.Frame");
        button.Click += (_, _) => click();
        return button;
    }

    private static Border Card(UIElement child)
    {
        var border = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 11, 14, 10), Margin = new Thickness(0, 0, 0, 10), Child = child };
        border.SetResourceReference(Border.BackgroundProperty, "Brush.Card");
        border.SetResourceReference(Border.BorderBrushProperty, "Brush.Frame");
        return border;
    }

    private static TextBlock Text(string text, string brush, double size, bool bold = false)
    {
        var block = new TextBlock { Text = text, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        block.SetResourceReference(TextBlock.FontSizeProperty, ThemeManager.FontKey(size));
        return block;
    }
}
