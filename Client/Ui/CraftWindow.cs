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
/// the bag, the storage and the account storage hold of their materials; intermediates broken down to raw materials. A card per recipe (percent, then
/// "have / need" per material, red while short); a search adds recipes. "Show over the game" opens <see cref="CraftPanel"/>, the short list of what is missing.
/// </summary>
public sealed class CraftWindow : Window
{
    private static readonly Brush Short = PetLook.Frozen(Color.FromRgb(0xF0, 0x6A, 0x6A));
    private static readonly Brush Enough = PetLook.Frozen(Color.FromRgb(0x5B, 0xD7, 0x5B));
    private static readonly Brush BarBack = PetLook.Frozen(Color.FromRgb(0x23, 0x30, 0x3C));
    private static readonly Brush BarFill = PetLook.Frozen(Color.FromRgb(0x4F, 0xD1, 0xB0));

    private readonly Func<Aion2EntityDirectory?> _entities;
    private readonly StackPanel _plan = new();
    private readonly StackPanel _found = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBox _search = new() { Padding = new Thickness(6, 3, 6, 3), BorderThickness = new Thickness(1) };
    private readonly TextBlock _stock = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 12) };
    private readonly CheckBox _overGame = new() { Margin = new Thickness(0, 0, 0, 12) };

    public Action<bool>? OverGameChanged { get; set; }

    /// <summary>The preview gives its own plan and stock instead of the file and the game.</summary>
    public Func<List<CraftResult>>? ResultsOverride { get; set; }

    public CraftWindow(Func<Aion2EntityDirectory?> entities)
    {
        _entities = entities;
        LocalizationManager loc = LocalizationManager.Instance;
        Title = loc["Craft.Title"];
        Width = 600;
        Height = Math.Min(820, SystemParameters.WorkArea.Height - 40);
        MinWidth = 480;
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
    }

    public void SetOverGame(bool on) => _overGame.IsChecked = on;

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

    /// <summary>The plan of the character worked out against everything it holds (bag, storage, account storage), intermediates broken down.</summary>
    public static List<CraftResult> Results(Aion2EntityDirectory? directory) =>
        CraftCalc.Compute(CraftPlan.For(Character(directory)), Aion2Stock.Totals(StockSources.All), resolve: true, IsElyos(directory));

    public void Render()
    {
        LocalizationManager loc = LocalizationManager.Instance;
        Aion2EntityDirectory? directory = _entities();
        _stock.Text = (Character(directory) is { Length: > 0 } who ? who + " · " : "") + StockNote();
        _plan.Children.Clear();
        List<CraftResult> results = ResultsOverride?.Invoke() ?? Results(directory);
        if (results.Count == 0)
        {
            TextBlock empty = Text(loc["Craft.Empty"], "Brush.Muted", 13);
            empty.TextWrapping = TextWrapping.Wrap;
            _plan.Children.Add(Card(empty));
            return;
        }

        foreach (CraftResult result in results)
        {
            _plan.Children.Add(Card(RecipeCard(result)));
        }
    }

    private UIElement RecipeCard(CraftResult result)
    {
        LocalizationManager loc = LocalizationManager.Instance;
        var stack = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(ItemIconTile.Tile(result.Recipe.Product, 34));

        var title = new StackPanel { Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        TextBlock name = Text(ItemName(result.Recipe.Product) + (result.Recipe.Count > 1 ? $" (×{result.Recipe.Count})" : ""), "Brush.Heading", 13.5, bold: true);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        title.Children.Add(name);
        title.Children.Add(Text(string.Format(loc["Craft.Sub"], Trade(result.Recipe.Category), result.Recipe.Level), "Brush.Muted", 11.5));
        Grid.SetColumn(title, 1);
        head.Children.Add(title);

        // how many times: − 3 +
        var count = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        count.Children.Add(SmallButton("−", () => Step(result.Entry, -1)));
        TextBlock times = Text("×" + result.Entry.Count, "Brush.Heading", 13, bold: true);
        times.MinWidth = 34;
        times.TextAlignment = TextAlignment.Center;
        count.Children.Add(times);
        count.Children.Add(SmallButton("+", () => Step(result.Entry, 1)));
        count.Children.Add(SmallButton("✕", () => CraftPlan.Remove(result.Entry), loc["Craft.Remove"]));
        Grid.SetColumn(count, 2);
        head.Children.Add(count);

        TextBlock percent = Text(result.Percent + " %", "Brush.Heading", 18, bold: true);
        percent.Foreground = result.Percent >= 100 ? Enough : BarFill;
        Grid.SetColumn(percent, 3);
        head.Children.Add(percent);
        stack.Children.Add(head);

        var bar = new Grid { Height = 5, Margin = new Thickness(0, 9, 0, 8) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, result.Percent), GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 100 - result.Percent), GridUnitType.Star) });
        var fill = new Border { Background = BarFill, CornerRadius = new CornerRadius(3) };
        var back = new Border { Background = BarBack, CornerRadius = new CornerRadius(3) };
        Grid.SetColumnSpan(back, 2);
        bar.Children.Add(back);
        bar.Children.Add(fill);
        stack.Children.Add(bar);

        foreach (CraftLine line in result.Materials.OrderByDescending(l => l.Missing > 0).ThenByDescending(l => l.Missing))
        {
            stack.Children.Add(MaterialRow(line));
        }

        if (result.Intermediates.Count > 0)
        {
            string made = string.Join(", ", result.Intermediates.Select(m =>
            {
                CraftRecipe? producer = Aion2CraftData.ProducerOf(m.Item, result.Recipe.Elyos);
                return $"{ItemName(m.Item)} ×{m.Crafts * (producer?.Count ?? 1):N0}";
            }));
            TextBlock first = Text(string.Format(loc["Craft.MakeFirst"], made), "Brush.Muted", 11.5);
            first.TextWrapping = TextWrapping.Wrap;
            first.Margin = new Thickness(0, 6, 0, 0);
            stack.Children.Add(first);
        }

        return stack;
    }

    private static UIElement MaterialRow(CraftLine line)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(ItemIconTile.Tile(line.Item, 22));
        TextBlock name = Text(ItemName(line.Item), "Brush.Body", 12.5);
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

        TextBlock have = Text($"{line.Have:N0} / {line.Needed:N0}", "Brush.Heading", 12.5, bold: true);
        have.Foreground = line.Missing > 0 ? Short : Enough;
        have.MinWidth = 70;
        have.TextAlignment = TextAlignment.Right;
        Grid.SetColumn(have, 3);
        grid.Children.Add(have);
        return grid;
    }

    /// <summary>"bag 2 · storage 3 · account 1": where the material lies, when it is not all in the bag.</summary>
    public static string Whereabouts(CraftLine line)
    {
        LocalizationManager loc = LocalizationManager.Instance;
        long bag = Aion2Stock.Count(line.Item, StockSources.Inventory);
        long storage = Aion2Stock.Count(line.Item, StockSources.CharacterStorage);
        long account = Aion2Stock.Count(line.Item, StockSources.AccountStorage);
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

    private static string Trade(string category)
    {
        string key = "Craft.Trade." + category;
        string text = LocalizationManager.Instance[key];
        return text == key || string.IsNullOrEmpty(text) ? category : text;
    }

    private static void Step(CraftEntry entry, int delta)
    {
        entry.Count = Math.Clamp(entry.Count + (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? delta * 10 : delta), 1, 9999);
        CraftPlan.Touch();
    }

    private void Search()
    {
        _found.Children.Clear();
        string text = _search.Text.Trim();
        if (text.Length < 2)
        {
            return;
        }

        bool elyos = IsElyos(_entities());
        string who = Character(_entities());
        var hits = Aion2CraftData.Visible(elyos)
            .Select(r => (Recipe: r, Name: ItemName(r.Product)))
            .Where(h => h.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))
            .GroupBy(h => h.Recipe.Product).Select(g => g.OrderBy(h => h.Recipe.Level).First())
            .OrderBy(h => h.Name.StartsWith(text, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1).ThenBy(h => h.Recipe.Level).ThenBy(h => h.Name)
            .Take(25).ToList();
        if (hits.Count == 0)
        {
            _found.Children.Add(Text(LocalizationManager.Instance["Craft.NoHit"], "Brush.Muted", 12));
            return;
        }

        foreach (var (recipe, name) in hits)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(ItemIconTile.Tile(recipe.Product, 24));
            TextBlock label = Text(name, "Brush.Body", 12.5);
            label.Margin = new Thickness(8, 0, 8, 0);
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            TextBlock sub = Text(string.Format(LocalizationManager.Instance["Craft.Sub"], Trade(recipe.Category), recipe.Level), "Brush.Muted", 11);
            Grid.SetColumn(sub, 2);
            row.Children.Add(sub);
            int id = recipe.Id;
            row.MouseLeftButtonUp += (_, _) =>
            {
                CraftPlan.Add(id, who);
                _search.Text = "";
            };
            _found.Children.Add(row);
        }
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
