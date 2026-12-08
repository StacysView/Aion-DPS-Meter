using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AionDPS.Aion2;

namespace AionDPS.Ui;

/// <summary>
/// « Stats de classement » (App menu; Stacy, 2026-12-08: « tout un onglet statistique… par heure, par jour, par kill, les 5 derniers ou tout
/// l'historique »): the Abyss ranking points of the character, from the history the meter keeps (Aion2RankPoints). Four totals at the top, the
/// kills summed up, the last hours and days, then every kill. Read only; refreshed when the points move.
/// </summary>
public sealed class RankStatsWindow : Window
{
    private const int HoursShown = 24;
    private const int DaysShown = 7;
    private static readonly Brush GainBrush = new SolidColorBrush(Color.FromRgb(0x5B, 0xD7, 0x5B));
    private static readonly Brush LossBrush = new SolidColorBrush(Color.FromRgb(0xF0, 0x6A, 0x6A));

    private readonly StackPanel _body = new() { Margin = new Thickness(22, 16, 16, 14) };
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(20) };
    private readonly Func<IReadOnlyList<Aion2RankPoints.Gain>> _history;
    private readonly Func<string> _character;
    private readonly bool _live;

    public RankStatsWindow() : this(Aion2RankPoints.History, () => Aion2RankPoints.Character)
    {
        _live = true;
    }

    /// <summary>The preview gives its own history.</summary>
    public RankStatsWindow(Func<IReadOnlyList<Aion2RankPoints.Gain>> history, Func<string> character)
    {
        _history = history;
        _character = character;
        LocalizationManager loc = LocalizationManager.Instance;
        Title = loc["Rank.Window.Title"];
        Width = 560;
        Height = Math.Min(760, SystemParameters.WorkArea.Height - 40);
        MinWidth = 460;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(ForegroundProperty, "Brush.Body");
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        System.Windows.Documents.Typography.SetNumeralAlignment(this, FontNumeralAlignment.Tabular);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _body };
        ThemedChrome.Apply(this);
        Aion2RankPoints.Changed += OnChanged;
        _tick.Tick += (_, _) => Render();
        _tick.Start();
        Closed += (_, _) =>
        {
            _tick.Stop();
            Aion2RankPoints.Changed -= OnChanged;
        };
        Render();
    }

    private void OnChanged() => Dispatcher.BeginInvoke(Render);

    public void Render()
    {
        LocalizationManager loc = LocalizationManager.Instance;
        DateTime now = DateTime.Now;
        IReadOnlyList<Aion2RankPoints.Gain> history = _history();
        _body.Children.Clear();

        string who = _character();
        _body.Children.Add(Text(loc["Rank.Window.Title"], "Brush.Heading", 20, bold: true));
        TextBlock sub = Text(who.Length > 0 ? string.Format(loc["Rank.Window.Sub"], who) : loc["Rank.Window.SubNone"], "Brush.Muted", 12);
        sub.Margin = new Thickness(0, 2, 0, 14);
        sub.TextWrapping = TextWrapping.Wrap;
        _body.Children.Add(sub);

        if (history.Count == 0)
        {
            TextBlock empty = Text(loc["Rank.Window.Empty"], "Brush.Muted", 13);
            empty.TextWrapping = TextWrapping.Wrap;
            _body.Children.Add(Card(empty));
            return;
        }

        // the four totals
        DateTime hourStart = new(now.Year, now.Month, now.Day, now.Hour, 0, 0, now.Kind);
        var totals = new UniformGrid4();
        // "this hour" = the same running hour as the footer and the small panel when the meter has one
        var hourSpan = Aion2RankPoints.Since(history, hourStart);
        if (_live && Aion2RankPoints.Now(now) is { Left.Ticks: > 0 } running)
        {
            hourSpan = Aion2RankPoints.Since(history, now - (Aion2RankPoints.Window - running.Left));
        }

        totals.Add(Tile(loc["Rank.ThisHourShort"], hourSpan));
        totals.Add(Tile(loc["Rank.Today"], Aion2RankPoints.Since(history, now.Date)));
        totals.Add(Tile(loc["Rank.Week"], Aion2RankPoints.Since(history, now.Date.AddDays(-6))));
        totals.Add(Tile(loc["Rank.All"], Aion2RankPoints.Since(history, DateTime.MinValue)));
        _body.Children.Add(totals.Panel);

        // the kills summed up
        var all = Aion2RankPoints.Since(history, DateTime.MinValue);
        long others = history.Where(g => !g.Kill && g.Delta > 0).Sum(g => g.Delta);
        var kills = new StackPanel();
        kills.Children.Add(Section(loc["Rank.PerKill"]));
        kills.Children.Add(Row(loc["Rank.Kills"], RankText.Number(all.Kills), null));
        kills.Children.Add(Row(loc["Rank.KillAverage"], all.Kills > 0 ? RankText.Signed(all.KillPoints / all.Kills) : "—", all.Kills > 0 ? GainBrush : null));
        kills.Children.Add(Row(loc["Rank.KillBest"], history.Where(g => g.Kill).Select(g => g.Delta).DefaultIfEmpty(0).Max() is long best and > 0 ? RankText.Signed(best) : "—", null));
        kills.Children.Add(Row(loc["Rank.FromKills"], RankText.Signed(all.KillPoints), null));
        kills.Children.Add(Row(loc["Rank.FromOthers"], RankText.Signed(others), null, loc["Rank.FromOthersTip"]));
        kills.Children.Add(Row(loc["Rank.Lost"], all.Lost > 0 ? RankText.Signed(-all.Lost) : "0", all.Lost > 0 ? LossBrush : null, loc["Rank.LostTip"]));
        _body.Children.Add(Card(kills));

        _body.Children.Add(Card(Table(loc["Rank.PerHour"], Aion2RankPoints.Buckets(history, false, HoursShown), s => s.From.ToString(s.From.Date == now.Date ? "HH:00" : "ddd HH:00", RankText.Culture))));
        _body.Children.Add(Card(Table(loc["Rank.PerDay"], Aion2RankPoints.Buckets(history, true, DaysShown), s => s.From.ToString("dddd d MMM", RankText.Culture))));

        // every kill, newest first
        var list = new StackPanel();
        list.Children.Add(Section(loc["Rank.AllKills"]));
        var every = Aion2RankPoints.LastKills(history, int.MaxValue);
        if (every.Count == 0)
        {
            list.Children.Add(Text(loc["Rank.NoKill"], "Brush.Muted", 12));
        }

        foreach (var kill in every)
        {
            string when = kill.At.Date == now.Date ? kill.At.ToString("HH:mm", RankText.Culture) : kill.At.ToString("dd/MM HH:mm", RankText.Culture);
            list.Children.Add(Row(when + "   " + RankText.Victim(kill), RankText.Signed(kill.Delta), GainBrush));
        }

        _body.Children.Add(Card(list));
    }

    private static UIElement Table(string title, IReadOnlyList<Aion2RankPoints.Span> spans, Func<Aion2RankPoints.Span, string> label)
    {
        LocalizationManager loc = LocalizationManager.Instance;
        var stack = new StackPanel();
        stack.Children.Add(Section(title));
        if (spans.Count == 0)
        {
            stack.Children.Add(Text("—", "Brush.Muted", 12));
        }

        foreach (var s in spans)
        {
            string kills = s.Kills > 0 ? "   " + string.Format(loc["Rank.KillCount"], s.Kills) : "";
            stack.Children.Add(Row(label(s) + kills, RankText.Signed(s.Points), s.Points < 0 ? LossBrush : s.Points > 0 ? GainBrush : null));
        }

        return stack;
    }

    private static UIElement Tile(string label, Aion2RankPoints.Span span)
    {
        LocalizationManager loc = LocalizationManager.Instance;
        var stack = new StackPanel();
        stack.Children.Add(Text(label, "Brush.Muted", 11.5));
        TextBlock value = Text(RankText.Signed(span.Points), "Brush.Heading", 18, bold: true);
        if (span.Points != 0)
        {
            value.Foreground = span.Points < 0 ? LossBrush : GainBrush;
        }

        value.Margin = new Thickness(0, 3, 0, 1);
        stack.Children.Add(value);
        stack.Children.Add(Text(string.Format(loc["Rank.KillCount"], span.Kills), "Brush.Dim", 11));
        var border = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 9, 10, 9), Margin = new Thickness(0, 0, 8, 10), Child = stack };
        border.SetResourceReference(Border.BackgroundProperty, "Brush.Card");
        border.SetResourceReference(Border.BorderBrushProperty, "Brush.Frame");
        return border;
    }

    private static TextBlock Section(string title)
    {
        TextBlock block = Text(title, "Brush.Heading", 13.5, bold: true);
        block.Margin = new Thickness(0, 0, 0, 6);
        return block;
    }

    private static Grid Row(string label, string value, Brush? valueBrush, string? tip = null)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2), ToolTip = tip };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock left = Text(label, "Brush.Body", 12.5);
        left.TextTrimming = TextTrimming.CharacterEllipsis;
        left.Margin = new Thickness(0, 0, 14, 0);
        TextBlock right = Text(value, "Brush.Heading", 12.5, bold: true);
        right.HorizontalAlignment = HorizontalAlignment.Right;
        if (valueBrush is not null)
        {
            right.Foreground = valueBrush;
        }

        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    private static UIElement Card(UIElement child)
    {
        var border = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 11, 14, 10), Margin = new Thickness(0, 0, 0, 10), Child = child };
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

    /// <summary>Four tiles side by side.</summary>
    private sealed class UniformGrid4
    {
        public readonly System.Windows.Controls.Primitives.UniformGrid Panel = new() { Columns = 4, Rows = 1, Margin = new Thickness(0, 0, -8, 0) };

        public void Add(UIElement tile) => Panel.Children.Add(tile);
    }
}
