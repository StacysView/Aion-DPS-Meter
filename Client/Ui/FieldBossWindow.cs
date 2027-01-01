using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AionDPS.Aion2;
using AionDPS.Schedule;

namespace AionDPS.Ui;

/// <summary>
/// The field bosses of the world map: for each map where the game's boss list was seen, every boss with
/// "là" or the time it comes back; the other maps are folded under their name. A star marks the bosses the
/// overlay's footer and reminder follow (MeterSettings.WatchedFieldBosses). Code-built, in the look of
/// FightHistoryWindow. Texts are updated in place every second; the tree is rebuilt only when the order or
/// the known / unknown state of a map changes. The list reader and data are SkeeveAN's (MIT).
/// </summary>
public sealed class FieldBossWindow : Window
{
    // The theme's own colours (Stacy, 2027-01-01: this window kept its grey cards and violet numbers when the others took the Forge look).
    private static Brush Muted => Themed("Brush.Muted");
    private static Brush Quiet => Themed("Brush.Body");
    private static Brush Lit => Themed("Brush.BrandText");
    private static Brush Heading => Themed("Brush.Heading");
    private static readonly Brush Green = Frozen(0x5B, 0xD7, 0x5B); // the overlay's EventOpenBrush

    private static Brush Themed(string key) => Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;

    private static Border Card(UIElement child, Thickness padding)
    {
        var card = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = padding, Margin = new Thickness(12, 4, 8, 6), Child = child };
        card.SetResourceReference(Border.BackgroundProperty, "Brush.Card");
        card.SetResourceReference(Border.BorderBrushProperty, "Brush.Frame");
        return card;
    }

    private readonly StackPanel _list = new();
    private readonly ScrollViewer _scroll;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly HashSet<string> _opened = [];
    private readonly List<Action<DateTime>> _updaters = [];
    private HashSet<int> _watched = [];
    private List<int> _order = [];
    private string _signature = "";

    public FieldBossWindow(IEnumerable<int>? watchedForShot = null)
    {
        Title = LocalizationManager.Instance["FieldBosses.Title"];
        Width = 460;
        Height = 620;
        MinWidth = 380;
        MinHeight = 320;
        FontSize = 13;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(ForegroundProperty, "Brush.Body");
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        System.Windows.Documents.Typography.SetNumeralAlignment(this, FontNumeralAlignment.Tabular);
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag);

        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list, Padding = new Thickness(0, 0, 4, 0) };
        Content = _scroll;
        ThemedChrome.Apply(this);

        if (watchedForShot is not null)
        {
            _order = [.. watchedForShot]; // the off-screen picture (boss-shot): an invented list, never the user's
            _watched = [.. _order];
        }
        else
        try
        {
            _order = [.. MeterSettings.Load().WatchedFieldBosses];
            _watched = [.. _order];
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            // keep the list empty
        }

        Aion2FieldBosses.Changed += OnChanged;
        _timer.Tick += (_, _) => Tick();
        Closed += (_, _) =>
        {
            _timer.Stop();
            Aion2FieldBosses.Changed -= OnChanged;
        };
        Loaded += (_, _) =>
        {
            Tick();
            _timer.Start();
        };
    }

    /// <summary>Raised after a star was toggled and the setting saved; MainWindow reloads its watched list.</summary>
    public event Action? WatchedChanged;

    private void OnChanged() => Dispatcher.BeginInvoke(new Action(Tick));

    private void Tick()
    {
        DateTime now = DateTime.Now;
        string language = LocalizationManager.Instance.Language;

        var maps = Aion2FieldBosses.Maps.Select(m => (Map: m, Known: m.Bosses.Any(b => Aion2FieldBosses.StatusOf(b, now).Phase != BossPhase.Unknown)))
            .OrderByDescending(x => x.Known).ToList();
        string signature = language + "|" + string.Join(";", maps.Select(x => x.Map.Key + (x.Known ? "+" : "-")))
            + "|" + string.Join(",", _order);
        if (signature != _signature)
        {
            _signature = signature;
            double offset = _scroll.VerticalOffset;
            Build(maps, language);
            _scroll.ScrollToVerticalOffset(offset);
        }

        foreach (var update in _updaters)
        {
            update(now);
        }
    }

    private void Build(List<(FieldBossMap Map, bool Known)> maps, string language)
    {
        var loc = LocalizationManager.Instance;
        Title = loc["FieldBosses.Title"];
        _list.Children.Clear();
        _updaters.Clear();

        _list.Children.Add(new TextBlock
        {
            Text = loc["FieldBosses.Help"], TextWrapping = TextWrapping.Wrap, Foreground = Muted, FontSize = 12, Margin = new Thickness(18, 14, 14, 8),
        });

        _list.Children.Add(BuildNext(language));

        if (BuildOrder(language) is { } order)
        {
            _list.Children.Add(order);
        }

        foreach (var (map, known) in maps)
        {
            _list.Children.Add(BuildMap(map, known, language));
        }

        _list.Children.Add(new TextBlock
        {
            Text = loc["FieldBosses.Credit"], Foreground = Muted, FontSize = 12, Margin = new Thickness(18, 6, 14, 14),
        });
    }

    /// <summary>"Coming next": the three soonest bosses of all maps whose time is known, worked out anew every second; hidden while nothing is known.</summary>
    private UIElement BuildNext(string language)
    {
        var loc = LocalizationManager.Instance;
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = loc["FieldBosses.Next.Title"], FontWeight = FontWeights.SemiBold, Foreground = Heading });
        stack.Children.Add(new TextBlock { Text = loc["FieldBosses.Next.Hint"], TextWrapping = TextWrapping.Wrap, Foreground = Muted, FontSize = 12, Margin = new Thickness(0, 2, 0, 4) });
        var lines = Enumerable.Range(0, 3).Select(_ =>
        {
            var name = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 10, 0) };
            var when = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            var row = new DockPanel { Height = 26 };
            DockPanel.SetDock(when, Dock.Right);
            row.Children.Add(when);
            row.Children.Add(name);
            stack.Children.Add(row);
            return (Row: row, Name: name, When: when);
        }).ToList();
        var card = Card(stack, new Thickness(12, 9, 12, 8));
        _updaters.Add(now =>
        {
            IReadOnlyList<(FieldBossMap Map, FieldBoss Boss, DateTime At)> next = FieldBossTimers.Soonest(now, lines.Count);
            card.Visibility = next.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            for (int i = 0; i < lines.Count; i++)
            {
                lines[i].Row.Visibility = i < next.Count ? Visibility.Visible : Visibility.Collapsed;
                if (i >= next.Count)
                {
                    continue;
                }

                TimeSpan left = next[i].At - now;
                bool soon = left <= TimeSpan.FromMinutes(10);
                lines[i].Name.Text = Aion2FieldBosses.DisplayName(next[i].Map, next[i].Boss, language) + "  ·  " + next[i].Map.NameIn(language)
                    + FieldBossTimers.TeleportSuffix(FieldBossTimers.TeleportOf(next[i].Boss));
                lines[i].When.Text = string.Format(loc["FieldBosses.Next.In"], GameEventTimers.Countdown(left), Clock(next[i].At, now, language));
                lines[i].When.Foreground = soon ? Lit : Quiet;
                lines[i].When.FontWeight = soon ? FontWeights.SemiBold : FontWeights.Normal;
            }
        });
        return card;
    }

    /// <summary>"21:30" for today and the coming night, "jeu. 21:30" from the day after on.</summary>
    internal static string Clock(DateTime at, DateTime now, string language) =>
        at - now < TimeSpan.FromHours(20) ? at.ToString("HH:mm", CultureInfo.InvariantCulture) : at.ToString("ddd HH:mm", CultureInfo.GetCultureInfo(language));

    /// <summary>
    /// "Display order": the followed bosses as a numbered list the user reorders by dragging a line up or down; the first one is shown first in the footer
    /// and the timers window (Stacy, 2026-12-06). Shown as soon as one boss is followed (it joins the list at once, at the end).
    /// </summary>
    private UIElement? BuildOrder(string language)
    {
        var loc = LocalizationManager.Instance;
        var known = _order.Select(npc => (Npc: npc, Map: Aion2FieldBosses.Maps.FirstOrDefault(m => m.Bosses.Any(b => b.Npc == npc)))).Where(x => x.Map is not null).ToList();
        if (known.Count < 1)
        {
            return null;
        }

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = loc["FieldBosses.Order.Title"], FontWeight = FontWeights.SemiBold, Foreground = Heading });
        stack.Children.Add(new TextBlock { Text = loc["FieldBosses.Order.Hint"], TextWrapping = TextWrapping.Wrap, Foreground = Muted, FontSize = 12, Margin = new Thickness(0, 2, 0, 6) });

        for (int i = 0; i < known.Count; i++)
        {
            (int npc, FieldBossMap? map) = known[i];
            FieldBoss boss = map!.Bosses.First(b => b.Npc == npc);
            var grip = new TextBlock { Text = "⠿", FontSize = 16, Foreground = Muted, Width = 22, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };
            var number = new TextBlock { Text = (i + 1).ToString(CultureInfo.InvariantCulture), Foreground = Lit, FontWeight = FontWeights.SemiBold, Width = 20, VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { Text = Aion2FieldBosses.DisplayName(map, boss, language), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var line = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(grip, Dock.Left);
            DockPanel.SetDock(number, Dock.Left);
            line.Children.Add(grip);
            line.Children.Add(number);
            line.Children.Add(name);
            var row = new Border
            {
                Child = line, Height = 28, Margin = new Thickness(0, 1, 0, 1), Padding = new Thickness(4, 0, 6, 0), CornerRadius = new CornerRadius(6),
                Background = Themed("Brush.Button"), BorderThickness = new Thickness(0, 2, 0, 0), BorderBrush = Brushes.Transparent, Cursor = Cursors.SizeNS, AllowDrop = true,
            };
            Point? start = null;
            row.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(row);
            row.PreviewMouseLeftButtonUp += (_, _) => start = null;
            row.MouseMove += (_, e) =>
            {
                if (e.LeftButton == MouseButtonState.Pressed && start is { } from && (e.GetPosition(row) - from).Length > 4)
                {
                    start = null;
                    DragDrop.DoDragDrop(row, new DataObject("forge.boss", npc), DragDropEffects.Move);
                }
            };
            row.DragEnter += (_, e) => row.BorderBrush = Lit;
            row.DragLeave += (_, _) => row.BorderBrush = Brushes.Transparent;
            row.DragOver += (_, e) =>
            {
                e.Effects = e.Data.GetDataPresent("forge.boss") ? DragDropEffects.Move : DragDropEffects.None;
                e.Handled = true;
            };
            row.Drop += (_, e) =>
            {
                row.BorderBrush = Brushes.Transparent;
                if (e.Data.GetData("forge.boss") is int moved)
                {
                    MoveBefore(moved, npc);
                }

                e.Handled = true;
            };
            stack.Children.Add(row);
        }

        return Card(stack, new Thickness(12, 9, 12, 8));
    }

    /// <summary>Puts <paramref name="moved"/> just above <paramref name="target"/> in the list, saves it and tells the meter.</summary>
    private void MoveBefore(int moved, int target)
    {
        if (moved == target)
        {
            return;
        }

        MeterSettings settings = MeterSettings.Load();
        var list = settings.WatchedFieldBosses.ToList();
        list = Reorder(list, moved, target);
        settings.WatchedFieldBosses = list;
        settings.Save();
        _order = list;
        _watched = [.. list];
        WatchedChanged?.Invoke();
        Tick();
    }

    /// <summary>The list with <paramref name="moved"/> taken out and put right before <paramref name="target"/> (unchanged if either is missing).</summary>
    internal static List<int> Reorder(List<int> list, int moved, int target)
    {
        if (!list.Contains(moved) || !list.Contains(target) || moved == target)
        {
            return list;
        }

        var result = list.Where(n => n != moved).ToList();
        result.Insert(result.IndexOf(target), moved);
        return result;
    }

    private UIElement BuildMap(FieldBossMap map, bool known, string language)
    {
        var loc = LocalizationManager.Instance;
        var bosses = map.Bosses.OrderByDescending(b => _watched.Contains(b.Npc)).ToList(); // stable: the map's own order otherwise

        var body = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        var seenText = new TextBlock { FontSize = 12, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        _updaters.Add(now =>
        {
            DateTime? seen = map.Bosses.Select(b => Aion2FieldBosses.StatusOf(b, now).SeenAt).Where(s => s is not null).DefaultIfEmpty(null).Max();
            seenText.Text = seen is { } at ? string.Format(loc["FieldBosses.Seen"], at) : "";
        });

        foreach (FieldBoss boss in bosses)
        {
            body.Children.Add(BuildBoss(map, boss, language));
        }

        bool open = known || _opened.Contains(map.Key);
        body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;

        var arrow = new TextBlock { Text = open ? "▾" : "▸", Foreground = Muted, Width = 16, VerticalAlignment = VerticalAlignment.Center };
        var head = new DockPanel { Background = Brushes.Transparent, Cursor = known ? Cursors.Arrow : Cursors.Hand };
        if (!known)
        {
            DockPanel.SetDock(arrow, Dock.Left);
            head.Children.Add(arrow);
        }

        DockPanel.SetDock(seenText, Dock.Right);
        head.Children.Add(seenText);
        head.Children.Add(new TextBlock
        {
            Text = map.NameIn(language), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            Foreground = known ? Heading : Quiet, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (!known)
        {
            head.MouseLeftButtonUp += (_, _) =>
            {
                bool nowOpen = body.Visibility != Visibility.Visible;
                body.Visibility = nowOpen ? Visibility.Visible : Visibility.Collapsed;
                arrow.Text = nowOpen ? "▾" : "▸";
                if (nowOpen)
                {
                    _opened.Add(map.Key);
                }
                else
                {
                    _opened.Remove(map.Key);
                }
            };
        }

        var stack = new StackPanel();
        stack.Children.Add(head);
        stack.Children.Add(body);
        return Card(stack, new Thickness(12, 9, 12, 7));
    }

    private UIElement BuildBoss(FieldBossMap map, FieldBoss boss, string language)
    {
        var loc = LocalizationManager.Instance;
        bool watched = _watched.Contains(boss.Npc);
        var star = new TextBlock
        {
            Text = watched ? "★" : "☆", FontSize = 17, Foreground = watched ? Lit : Muted, Cursor = Cursors.Hand, Background = Brushes.Transparent,
            Width = 26, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, ToolTip = loc["FieldBosses.Watch"],
        };
        star.MouseLeftButtonUp += (_, e) =>
        {
            Toggle(boss.Npc);
            e.Handled = true;
        };

        var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
        _updaters.Add(now =>
        {
            BossStatus s = Aion2FieldBosses.StatusOf(boss, now);
            TimeSpan? left = s.Remaining(now);
            if (s.Phase == BossPhase.Now && s.Estimated)
            {
                // a guess: its time has come or the game saw it alive a while ago; when the list was last read
                status.Text = s.SeenAt is { } seenAt
                    ? string.Format(loc["FieldBosses.Maybe"], GameEventTimers.Countdown(now - seenAt))
                    : loc["FieldBosses.MaybeNoSeen"];
                status.Foreground = Muted;
                status.FontWeight = FontWeights.Normal;
            }
            else if (s.Phase == BossPhase.Now)
            {
                status.Text = loc["FieldBosses.Here"];
                status.Foreground = Green;
                status.FontWeight = FontWeights.SemiBold;
            }
            else if (s.Phase is BossPhase.Respawn or BossPhase.Fixed && s.At is { } at && left is { } l)
            {
                status.Text = string.Format(loc["FieldBosses.Back"], GameEventTimers.Countdown(l), Clock(at, now, language));
                status.Foreground = l <= TimeSpan.FromMinutes(10) ? Lit : Quiet;
                status.FontWeight = l <= TimeSpan.FromMinutes(10) ? FontWeights.SemiBold : FontWeights.Normal;
            }
            else
            {
                status.Text = loc["FieldBosses.Unknown"];
                status.Foreground = Muted;
                status.FontWeight = FontWeights.Normal;
            }
        });

        var row = new DockPanel { Height = 30 };
        DockPanel.SetDock(star, Dock.Left);
        DockPanel.SetDock(status, Dock.Right);
        row.Children.Add(star);
        row.Children.Add(status);
        row.Children.Add(new TextBlock
        {
            Text = Aion2FieldBosses.DisplayName(map, boss, language), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(2, 0, 10, 0), FontWeight = watched ? FontWeights.SemiBold : FontWeights.Normal,
        });
        return row;
    }

    private void Toggle(int npc)
    {
        MeterSettings settings = MeterSettings.Load();
        var list = settings.WatchedFieldBosses.ToList();
        if (!list.Remove(npc))
        {
            list.Add(npc);
        }

        settings.WatchedFieldBosses = list;
        settings.Save();
        _order = list;
        _watched = [.. list];
        WatchedChanged?.Invoke();
        Tick();
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b) => Frozen(0xFF, r, g, b);

    private static SolidColorBrush Frozen(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}
