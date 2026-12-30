using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace AionDPS.Ui;

/// <summary>How a timer line is painted: plain, soon (the last ten minutes, accent colour), open now (green).</summary>
public enum TimerTone
{
    Plain,
    Soon,
    Open,
}

/// <summary>One line of the timers: the Rift, the Shugo Festival or a watched field boss.</summary>
/// <summary>One line of the timers: the Rift, the Shugo Festival or a watched field boss. <see cref="Text"/> is the footer's whole
/// line; the panel shows <see cref="Label"/> on the left and <see cref="When"/> on the right.</summary>
public sealed record TimerLine(string Text, TimerTone Tone, string? Tip = null, string? Label = null, string? When = null)
{
    /// <summary>Left out of the line under the meter while far off (the small window always shows it).</summary>
    public bool FooterOnlyWhenNear { get; init; }

    /// <summary>The line under the meter is cut at the overlay's width (three timers fill it): what is open comes first, then what is near, so the cut only takes the least urgent.</summary>
    public static IReadOnlyList<TimerLine> ForFooter(IEnumerable<TimerLine> lines) =>
        lines.Where(l => !l.FooterOnlyWhenNear || l.Tone != TimerTone.Plain)
            .OrderBy(l => l.Tone switch { TimerTone.Open => 0, TimerTone.Soon => 1, _ => 2 }).ToList();
}

/// <summary>
/// The timers in a small window of their own over the game (Stacy, 2026-12-05: « le minuteur, il faut créer la petite fenêtre de
/// minuteur ») instead of the overlay's footer line: one line per timer, placed anywhere like the other panels (Overlay page of the
/// settings, "Arrange the screen"). The meter hands it the lines every second (MainWindow.UpdateEventTimers); with no line it hides.
/// </summary>
public sealed class TimerPanel : PetPanelWindow
{
    private static readonly Brush OpenBrush = PetLook.Frozen(Color.FromRgb(0x5B, 0xD7, 0x5B));
    private static readonly Brush SoonBrush = PetLook.Frozen(Color.FromRgb(0xB8, 0xA6, 0xFF));
    private static readonly Brush PlainBrush = PetLook.Frozen(Color.FromRgb(0xE6, 0xEC, 0xF2));
    private static readonly TimeSpan TopGap = TimeSpan.FromSeconds(2);

    private readonly Grid _lines = new() { MinWidth = 190 };
    private bool _closed, _placed, _hidden;
    private DateTime _lastTop = DateTime.MinValue;
    private IReadOnlyList<TimerLine> _shown = [];

    public TimerPanel() : base("Aion DPS - timers")
    {
        FramePadding = new Thickness(10, 6, 12, 7);
        var title = new TextBlock { Text = Loc("Settings.TimerPanel.Title"), FontSize = 11, Foreground = MutedText, Margin = new Thickness(0, 0, 0, 3) };
        var body = new StackPanel();
        body.Children.Add(title);
        body.Children.Add(_lines);
        Body = body;
        Closed += (_, _) => _closed = true;
    }

    public bool IsClosed => _closed;

    /// <summary>Takes the settings (lock, opacity, the saved place the first time).</summary>
    public void Apply(MeterSettings settings)
    {
        if (_closed)
        {
            return;
        }

        SetLocked(settings.PetPanelsLocked);
        SetBackgroundOpacity(settings.PetPanelsOpacity);
        if (!_placed)
        {
            _placed = true;
            Point place = settings.TimerPanelLeft is double l && settings.TimerPanelTop is double t ? new Point(l, t) : DefaultPlace(SystemParameters.WorkArea);
            Left = place.X;
            Top = place.Y;
        }

        Refresh();
    }

    /// <summary>The meter is minimized: the panel goes with it, and comes back with it.</summary>
    public void SetHidden(bool hidden)
    {
        _hidden = hidden;
        Refresh();
    }

    /// <summary>The lines to show now (each second).</summary>
    public void ShowLines(IReadOnlyList<TimerLine> lines)
    {
        _shown = lines;
        Refresh();
    }

    public void ClosePanel()
    {
        if (!_closed)
        {
            Close();
        }
    }

    private void Refresh()
    {
        if (_closed || !_placed)
        {
            return;
        }

        IReadOnlyList<TimerLine> lines = _shown.Count == 0 && !IsLocked ? [new TimerLine(Loc("Settings.TimerPanel.Sample"), TimerTone.Soon, Label: Loc("Main.Timer.Shugo"), When: "12 min")] : _shown;
        if (_hidden || lines.Count == 0)
        {
            if (IsVisible)
            {
                Hide();
            }

            return;
        }

        _lines.Children.Clear();
        _lines.RowDefinitions.Clear();
        if (_lines.ColumnDefinitions.Count == 0)
        {
            _lines.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _lines.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _lines.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        for (int r = 0; r < lines.Count; r++)
        {
            TimerLine line = lines[r];
            Brush tone = line.Tone switch { TimerTone.Open => OpenBrush, TimerTone.Soon => SoonBrush, _ => MutedText };
            _lines.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var dot = new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Fill = tone, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            var label = new TextBlock
            {
                Text = line.Label ?? line.Text, FontSize = 13, Foreground = PlainBrush, Margin = new Thickness(0, 2, 14, 2),
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = line.Tip, VerticalAlignment = VerticalAlignment.Center,
            };
            var when = new TextBlock
            {
                Text = line.When ?? "", FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                Foreground = line.Tone == TimerTone.Plain ? PlainBrush : tone, HorizontalAlignment = HorizontalAlignment.Right,
            };
            System.Windows.Documents.Typography.SetNumeralAlignment(when, FontNumeralAlignment.Tabular);
            Grid.SetRow(dot, r);
            Grid.SetRow(label, r);
            Grid.SetColumn(label, 1);
            Grid.SetRow(when, r);
            Grid.SetColumn(when, 2);
            _lines.Children.Add(dot);
            _lines.Children.Add(label);
            _lines.Children.Add(when);
        }

        if (!IsVisible)
        {
            Show();
        }

        if (DateTime.UtcNow - _lastTop >= TopGap)
        {
            _lastTop = DateTime.UtcNow;
            KeepOnTop();
        }
    }

    protected override void SavePlace(double left, double top) => SaveSettings(s =>
    {
        s.TimerPanelLeft = left;
        s.TimerPanelTop = top;
    });

    protected override void ResizeBy(double dx, double dy)
    {
        _lines.MinWidth = Math.Clamp(_lines.MinWidth + dx, 120, 420);
    }

    protected override void SaveSize()
    {
    }

    /// <summary>High on the left of the screen, out of the way of the fight.</summary>
    protected override Point DefaultPlace(Rect workArea) => new(workArea.Left + 24, workArea.Top + workArea.Height * 0.30);
}
