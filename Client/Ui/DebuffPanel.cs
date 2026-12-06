using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AionDPS.Aion2;

namespace AionDPS.Ui;

/// <summary>
/// Healers' debuff card (Stacy, 2026-12-06, from a screenshot: « Bleed on 3 members », the class icons of who has it and the seconds left): a small dark card
/// over the game, one line per debuff that a monster put on players (the most widespread first, two at most). An option for every class, off by
/// default (Stacy, 2026-12-06); shown while a debuff runs; a sample stands in while the screen is arranged. Data: <see cref="Aion2PartyDebuffs"/>. Topmost, never takes the
/// keyboard, click-through when locked, dragged when unlocked. Like the other panels nothing here may end the meter.
/// </summary>
public sealed class DebuffPanel : PetPanelWindow
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan TopGap = TimeSpan.FromSeconds(2);
    private const int MaxLines = 2;
    private static readonly Brush Accent = PetLook.Frozen(Color.FromRgb(0x6F, 0xC3, 0xFF));
    private static readonly Brush IconBack = PetLook.Frozen(Color.FromRgb(0x8E, 0x1F, 0x24));

    private readonly Aion2EntityDirectory _entities;
    private readonly StackPanel _lines = new();
    private readonly DispatcherTimer _timer;
    private readonly ClassIconConverter _icons = new();
    private DateTime _lastTop = DateTime.MinValue;
    private bool _placed, _hidden, _closed;

    public DebuffPanel(Aion2EntityDirectory entities) : base("Aion DPS - debuffs")
    {
        _entities = entities;
        FramePadding = new Thickness(8, 5, 10, 5);
        Body = _lines;
        SizeToContent = SizeToContent.WidthAndHeight;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Tick };
        _timer.Tick += (_, _) => Refresh();
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
        };
    }

    public Aion2EntityDirectory Entities => _entities;

    public bool IsClosed => _closed;

    public bool Failed { get; private set; }

    public void Apply(MeterSettings settings)
    {
        if (_closed)
        {
            return;
        }

        try
        {
            SetLocked(settings.PetPanelsLocked);
            SetBackgroundOpacity(0.85);
            if (!_placed)
            {
                _placed = true;
                Point place = settings.DebuffLeft is double l && settings.DebuffTop is double t ? new Point(l, t) : DefaultPlace(SystemParameters.WorkArea);
                Left = place.X;
                Top = place.Y;
            }

            _timer.Start();
            Refresh();
        }
        catch (Exception e)
        {
            Fail("apply", e);
        }
    }

    public void ClosePanel()
    {
        if (_closed)
        {
            return;
        }

        _timer.Stop();
        Close();
    }

    public void SetHidden(bool hidden)
    {
        _hidden = hidden;
        if (_placed && !_closed)
        {
            Refresh();
        }
    }

    /// <summary>The card's content for a set of debuffs (also used by the off-screen preview).</summary>
    public void Fill(IReadOnlyList<(string Name, IReadOnlyList<string?> Classes, double Seconds)> rows)
    {
        _lines.Children.Clear();
        foreach (var (name, classes, seconds) in rows.Take(MaxLines))
        {
            var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            // a small dark-red square with a drop: the debuff
            var icon = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(4), Background = IconBack, VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "\U0001F4A7", FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = 12, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            grid.Children.Add(icon);
            var middle = new StackPanel { Margin = new Thickness(8, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            int count = classes.Count;
            middle.Children.Add(new TextBlock
            {
                Text = string.Format(CultureInfo.CurrentCulture, Loc(count > 1 ? "Debuff.OnMembers" : "Debuff.OnMember"), name, count),
                Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold,
            });
            var who = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            foreach (string? cls in classes.Take(8))
            {
                if (_icons.Convert(cls, typeof(ImageSource), null, CultureInfo.InvariantCulture) is ImageSource source)
                {
                    who.Children.Add(new Image { Source = source, Width = 12, Height = 12, Margin = new Thickness(0, 0, 3, 0) });
                }
            }

            if (who.Children.Count > 0)
            {
                middle.Children.Add(who);
            }

            Grid.SetColumn(middle, 1);
            grid.Children.Add(middle);
            var time = new TextBlock
            {
                Text = Math.Max(0, Math.Ceiling(seconds)).ToString("0", CultureInfo.CurrentCulture), Foreground = Accent, FontSize = 14, FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center, MinWidth = 16, TextAlignment = TextAlignment.Right,
            };
            Grid.SetColumn(time, 2);
            grid.Children.Add(time);
            _lines.Children.Add(grid);
        }
    }

    private void Refresh()
    {
        if (_closed)
        {
            return;
        }

        try
        {
            DateTime now = DateTime.Now;
            var rows = _hidden
                ? new List<(string, IReadOnlyList<string?>, double)>()
                : _entities.Debuffs.Active(now)
                    .GroupBy(d => d.Kind is { } kind ? Loc("Debuff.Kind." + kind) : Loc("Debuff.Generic")) // one line per kind (two bleeds = one line)
                    .Select(g =>
                    {
                        var targets = g.SelectMany(d => d.Targets).Distinct().ToList();
                        return (g.Key, (IReadOnlyList<string?>)targets.Select(t => _entities.ClassOf(t)).ToList(), g.Max(d => (d.Until - now).TotalSeconds));
                    })
                    .OrderByDescending(r => r.Item2.Count)
                    .ToList();
            bool placing = ArrangeWindow.IsOpen || Application.Current?.Windows.OfType<SettingsWindow>().Any() == true;
            if (rows.Count == 0 && !_hidden && !IsLocked && placing)
            {
                rows.Add((Loc("Debuff.SampleName"), new List<string?> { "Templar", "Ranger", "Cleric" }, 8));
            }

            if (rows.Count == 0)
            {
                if (IsVisible)
                {
                    Hide();
                }

                return;
            }

            Fill(rows);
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
        catch (Exception e)
        {
            Fail("refresh", e);
        }
    }

    private void Fail(string during, Exception e)
    {
        Failed = true;
        System.Diagnostics.Trace.WriteLine($"[debuffs] closed after an error in {during}: {e.GetType().Name}: {e.Message}");
        try
        {
            ClosePanel();
        }
        catch (Exception)
        {
            _closed = true;
            _timer.Stop();
        }
    }

    protected override void SavePlace(double left, double top) => SaveSettings(s =>
    {
        s.DebuffLeft = left;
        s.DebuffTop = top;
    });

    protected override void ResizeBy(double dx, double dy)
    {
    }

    protected override void SaveSize()
    {
    }

    /// <summary>Middle of the screen, a little above the centre: in the healer's line of sight without covering the boss.</summary>
    protected override Point DefaultPlace(Rect workArea) => new(workArea.Left + workArea.Width / 2 - 130, workArea.Top + workArea.Height * 0.30);
}
