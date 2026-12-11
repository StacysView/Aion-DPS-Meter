using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AionDPS.Aion2;

namespace AionDPS.Ui;

/// <summary>
/// The crafting tool over the game (after SkeeveTV's CraftOverlay, MIT): « Il te manque », the materials the marked recipes still lack, the biggest gap first,
/// with their icon and "have / need". Shown while something is missing; topmost, never takes the keyboard, click-through when locked, dragged when unlocked.
/// Like the other panels nothing here may end the meter.
/// </summary>
public sealed class CraftPanel : PetPanelWindow
{
    private const int MaxLines = 8;
    private static readonly Brush Short = PetLook.Frozen(Color.FromRgb(0xF0, 0x6A, 0x6A));
    private static readonly TimeSpan TopGap = TimeSpan.FromSeconds(2);

    private readonly Func<Aion2EntityDirectory?> _entities;
    private readonly StackPanel _lines = new();
    private readonly DispatcherTimer _timer;
    private DateTime _lastTop = DateTime.MinValue;
    private bool _placed, _hidden, _closed, _dirty = true;

    public CraftPanel(Func<Aion2EntityDirectory?> entities) : base("Aion DPS - artisanat")
    {
        _entities = entities;
        FramePadding = new Thickness(10, 7, 12, 8);
        Body = _lines;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Refresh();
        CraftPlan.Changed += MarkDirty;
        Aion2Stock.Changed += MarkDirty;
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            CraftPlan.Changed -= MarkDirty;
            Aion2Stock.Changed -= MarkDirty;
        };
    }

    public bool IsClosed => _closed;

    public bool Failed { get; private set; }

    private void MarkDirty() => _dirty = true;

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
                Point place = settings.CraftLeft is double l && settings.CraftTop is double t ? new Point(l, t) : DefaultPlace(SystemParameters.WorkArea);
                Left = place.X;
                Top = place.Y;
            }

            _dirty = true;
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
        if (!_closed)
        {
            _timer.Stop();
            Close();
        }
    }

    public void SetHidden(bool hidden)
    {
        _hidden = hidden;
        _dirty = true;
        if (_placed && !_closed)
        {
            Refresh();
        }
    }

    /// <summary>The card's content for a list of materials (also used by the off-screen preview).</summary>
    public void Fill(IReadOnlyList<CraftLine> missing)
    {
        _lines.Children.Clear();
        _lines.Children.Add(new TextBlock
        {
            Text = LocalizationManager.Instance["Craft.Missing"], Foreground = MutedText, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4),
        });
        foreach (CraftLine line in missing.Take(MaxLines))
        {
            var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(ItemIconTile.Tile(line.Item, 20));
            var name = new TextBlock
            {
                Text = CraftWindow.ItemName(line.Item), Foreground = Brushes.White, FontSize = 12, Margin = new Thickness(7, 0, 14, 0), MaxWidth = 210,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(name, 1);
            grid.Children.Add(name);
            var count = new TextBlock
            {
                Text = $"{line.Have:N0} / {line.Needed:N0}", Foreground = Short, FontSize = 12, FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right, MinWidth = 54,
            };
            Grid.SetColumn(count, 2);
            grid.Children.Add(count);
            _lines.Children.Add(grid);
        }

        if (missing.Count > MaxLines)
        {
            _lines.Children.Add(new TextBlock { Text = string.Format(LocalizationManager.Instance["Craft.More"], missing.Count - MaxLines), Foreground = MutedText, FontSize = 11 });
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
            if (_dirty)
            {
                _dirty = false;
                List<CraftLine> missing = _hidden ? new() : CraftCalc.Total(CraftWindow.Results(_entities())).Where(l => l.Missing > 0).ToList();
                if (missing.Count == 0)
                {
                    if (IsVisible)
                    {
                        Hide();
                    }

                    return;
                }

                Fill(missing);
                if (!IsVisible)
                {
                    Show();
                }
            }

            if (IsVisible && DateTime.UtcNow - _lastTop >= TopGap)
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
        System.Diagnostics.Trace.WriteLine($"[craft panel] closed after an error in {during}: {e.GetType().Name}: {e.Message}");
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
        s.CraftLeft = left;
        s.CraftTop = top;
    });

    protected override void ResizeBy(double dx, double dy)
    {
    }

    protected override void SaveSize()
    {
    }

    /// <summary>Right side, a third down: out of the way of the meter and the debuff card (top left).</summary>
    protected override Point DefaultPlace(Rect workArea) => new(workArea.Right - 320, workArea.Top + workArea.Height * 0.32);
}
