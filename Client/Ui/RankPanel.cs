using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AionDPS.Aion2;

namespace AionDPS.Ui;

/// <summary>Small helpers shared by the ranking panel and the ranking statistics window.</summary>
public static class RankText
{
    public static CultureInfo Culture => CultureInfo.GetCultureInfo(LocalizationManager.Instance.Language);

    /// <summary>"+3 934", "−900", "0".</summary>
    public static string Signed(long value) => value == 0 ? "0" : (value < 0 ? "−" : "+") + Math.Abs(value).ToString("N0", Culture);

    public static string Number(long value) => value.ToString("N0", Culture);

    /// <summary>The victim's class in the GUI language, or empty.</summary>
    public static string ClassLabel(string? className)
    {
        if (string.IsNullOrEmpty(className))
        {
            return "";
        }

        string label = LocalizationManager.Instance["Class." + className];
        return label.StartsWith("Class.", StringComparison.Ordinal) ? className : label;
    }

    /// <summary>"Moewen · Aède", "Moewen", or the word for an unknown player.</summary>
    public static string Victim(Aion2RankPoints.Gain gain)
    {
        string name = string.IsNullOrEmpty(gain.Victim) ? LocalizationManager.Instance["Rank.UnknownPlayer"] : gain.Victim;
        string cls = ClassLabel(gain.VictimClass);
        return cls.Length > 0 ? name + " · " + cls : name;
    }
}

/// <summary>
/// The Abyss ranking points in a small window over the game (Stacy, 2026-12-08: « un petit onglet que tu laisses », « pas envahissant »): the
/// points of the running hour and of the day, and the last five kills with their points. The whole history is in the « Stats de classement »
/// window (App menu). Placed like the other panels; hidden until the points move (a sample stands in while the screen is arranged).
/// </summary>
public sealed class RankPanel : PetPanelWindow
{
    private const int KillsShown = 5;
    private static readonly Brush GainBrush = PetLook.Frozen(Color.FromRgb(0x5B, 0xD7, 0x5B));
    private static readonly Brush LossBrush = PetLook.Frozen(Color.FromRgb(0xF0, 0x6A, 0x6A));
    private static readonly Brush PlainBrush = PetLook.Frozen(Color.FromRgb(0xE6, 0xEC, 0xF2));
    private static readonly TimeSpan TopGap = TimeSpan.FromSeconds(2);

    private readonly StackPanel _body = new() { MinWidth = 210 };
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _closed, _placed, _hidden;
    private DateTime _lastTop = DateTime.MinValue;

    public RankPanel() : base("Aion DPS - ranking")
    {
        FramePadding = new Thickness(11, 7, 12, 8);
        Body = _body;
        _tick.Tick += (_, _) => Refresh();
        Closed += (_, _) =>
        {
            _closed = true;
            _tick.Stop();
        };
    }

    public bool IsClosed => _closed;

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
            Point place = settings.RankPanelLeft is double l && settings.RankPanelTop is double t ? new Point(l, t) : DefaultPlace(SystemParameters.WorkArea);
            Left = place.X;
            Top = place.Y;
            _tick.Start();
        }

        Refresh();
    }

    public void SetHidden(bool hidden)
    {
        _hidden = hidden;
        Refresh();
    }

    public void ClosePanel()
    {
        if (!_closed)
        {
            Close();
        }
    }

    /// <summary>Fills the panel from a history (the tests and the preview give their own).</summary>
    public void Fill(IReadOnlyList<Aion2RankPoints.Gain> history, Aion2RankPoints.State? hour, DateTime now)
    {
        _body.Children.Clear();
        _body.Children.Add(new TextBlock { Text = Loc("Rank.Panel.Title"), FontSize = 11, Foreground = MutedText, Margin = new Thickness(0, 0, 0, 4) });
        long today = Aion2RankPoints.Since(history, now.Date).Points;
        _body.Children.Add(Line(Loc("Rank.ThisHour"), hour is { } h ? RankText.Signed(h.Hour) : "0", hour is { Hour: < 0 } ? LossBrush : GainBrush, 13, bold: true));
        _body.Children.Add(Line(Loc("Rank.Today"), RankText.Signed(today), today < 0 ? LossBrush : PlainBrush, 13, bold: true));

        var kills = Aion2RankPoints.LastKills(history, KillsShown);
        var head = new TextBlock { Text = Loc("Rank.LastKills"), FontSize = 11, Foreground = MutedText, Margin = new Thickness(0, 7, 0, 2) };
        _body.Children.Add(head);
        if (kills.Count == 0)
        {
            _body.Children.Add(new TextBlock { Text = Loc("Rank.NoKill"), FontSize = 12, Foreground = MutedText });
            return;
        }

        foreach (var kill in kills)
        {
            _body.Children.Add(Line(kill.At.ToString("HH:mm", RankText.Culture) + "  " + RankText.Victim(kill), RankText.Signed(kill.Delta), GainBrush, 12));
        }
    }

    private void Refresh()
    {
        if (_closed || !_placed)
        {
            return;
        }

        DateTime now = DateTime.Now;
        IReadOnlyList<Aion2RankPoints.Gain> history = Aion2RankPoints.History();
        Aion2RankPoints.State? hour = Aion2RankPoints.Now(now);
        bool sample = history.Count == 0 && !IsLocked;
        if (_hidden || (history.Count == 0 && !sample))
        {
            if (IsVisible)
            {
                Hide();
            }

            return;
        }

        if (sample)
        {
            history = SampleHistory(now);
            hour = new Aion2RankPoints.State(4_340, TimeSpan.FromMinutes(42), 4_340);
        }

        Fill(history, hour, now);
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

    /// <summary>What the panel shows while the screen is arranged before any point was seen.</summary>
    public static IReadOnlyList<Aion2RankPoints.Gain> SampleHistory(DateTime now) =>
    [
        new(now.AddMinutes(-18), 3_934, 2_174_796, "", true, "Moewen", "Chanter"),
        new(now.AddMinutes(-15), 406, 2_175_202, "", true, "Nekomaru", "Chanter"),
    ];

    private static Grid Line(string label, string value, Brush valueBrush, double size, bool bold = false)
    {
        var grid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new TextBlock { Text = label, FontSize = size, Foreground = PlainBrush, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 14, 0), MaxWidth = 240 };
        var right = new TextBlock { Text = value, FontSize = size, Foreground = valueBrush, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Right };
        System.Windows.Documents.Typography.SetNumeralAlignment(right, FontNumeralAlignment.Tabular);
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    protected override void SavePlace(double left, double top) => SaveSettings(s =>
    {
        s.RankPanelLeft = left;
        s.RankPanelTop = top;
    });

    protected override void ResizeBy(double dx, double dy) => _body.MinWidth = Math.Clamp(_body.MinWidth + dx, 160, 420);

    protected override void SaveSize()
    {
    }

    /// <summary>On the left of the screen, under the timers' default place.</summary>
    protected override Point DefaultPlace(Rect workArea) => new(workArea.Left + 24, workArea.Top + workArea.Height * 0.45);
}
