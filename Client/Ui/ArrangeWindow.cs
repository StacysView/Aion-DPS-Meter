using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace AionDPS.Ui;

/// <summary>
/// "Arrange the screen" (Stacy, 2026-12-05: « on met partout ce qu'on veut ... la grille »): a grid over the whole screen the meter is
/// on, with every panel over the game unlocked above it (the timers, the boss cast bar, the target's power, the pet map and list);
/// a dropped panel snaps to the grid (PetPanelWindow.SnapGrid). "Done" or Escape locks them all again where they are.
/// The meter itself and its small heal / taken windows move by their title, and snap too (Stacy, 2026-12-05: « toutes les fenêtres »).
/// </summary>
internal sealed class ArrangeWindow : Window
{
    /// <summary>The grid's step in DIPs; a stronger line every five.</summary>
    public const double Grid = 20;

    /// <summary>True while the grid is on the screen: the panels that show only a sample when placed (target power) show it.</summary>
    public static bool IsOpen { get; private set; }

    /// <summary>A meter window moved by its title (the overlay, the heal / taken windows): while the grid is up it lands on the grid's nearest line.</summary>
    public static void Snap(Window window)
    {
        if (!IsOpen)
        {
            return;
        }

        window.Left = Math.Round(window.Left / Grid) * Grid;
        window.Top = Math.Round(window.Top / Grid) * Grid;
    }

    public ArrangeWindow(Window meter, Action placeAlert, IReadOnlyList<(string Label, bool On, Action<bool> Set)> toggles)
    {
        LocalizationManager loc = LocalizationManager.Instance;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Title = "Aion DPS - arrange";

        var screen = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(meter).Handle);
        DpiScale dpi = VisualTreeHelper.GetDpi(meter);
        Left = screen.Bounds.Left / dpi.DpiScaleX;
        Top = screen.Bounds.Top / dpi.DpiScaleY;
        Width = screen.Bounds.Width / dpi.DpiScaleX;
        Height = screen.Bounds.Height / dpi.DpiScaleY;

        Background = GridBrush();

        var title = new TextBlock { Text = loc["Settings.Arrange.Title"], FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
        var hint = new TextBlock
        {
            Text = loc["Settings.Arrange.Drag"], FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xD2, 0xDC)),
            TextWrapping = TextWrapping.Wrap, MaxWidth = 460, Margin = new Thickness(0, 4, 0, 10), TextAlignment = TextAlignment.Center,
        };
        var alert = new Button { Content = loc["Settings.AlertPlace.Button"], Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand };
        var done = new Button
        {
            Content = loc["Settings.Arrange.Done"], Padding = new Thickness(18, 5, 18, 5), Cursor = Cursors.Hand, FontWeight = FontWeights.SemiBold,
            Background = new SolidColorBrush(Color.FromRgb(0x7B, 0x5C, 0xF0)), Foreground = Brushes.White, BorderThickness = new Thickness(0),
        };
        alert.Click += (_, _) => placeAlert();
        done.Click += (_, _) => Close();
        // the list of windows: tick = shown (and kept on), untick = hidden, to see the final look
        var list = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 12), HorizontalAlignment = HorizontalAlignment.Center };
        foreach ((string label, bool on, Action<bool> set) in toggles)
        {
            var box = new CheckBox { Content = label, IsChecked = on, Margin = new Thickness(10, 3, 18, 3), Foreground = Brushes.White, Cursor = Cursors.Hand, FontSize = 12.5 };
            box.Checked += (_, _) => set(true);
            box.Unchecked += (_, _) => set(false);
            list.Children.Add(box);
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        buttons.Children.Add(alert);
        buttons.Children.Add(done);
        var card = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        title.HorizontalAlignment = HorizontalAlignment.Center;
        card.Children.Add(title);
        card.Children.Add(hint);
        card.Children.Add(list);
        card.Children.Add(buttons);
        Content = new Border
        {
            Child = card,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 40, 0, 0),
            Padding = new Thickness(22, 14, 22, 14),
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromArgb(0xEE, 0x14, 0x1C, 0x24)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x7B, 0x5C, 0xF0)),
            BorderThickness = new Thickness(1),
        };

        KeyDown += (_, e) =>
        {
            if (e.Key is Key.Escape or Key.Enter)
            {
                Close();
            }
        };
        IsOpen = true;
        Closed += (_, _) => IsOpen = false;
    }

    /// <summary>A light veil with the grid's lines on it: a thin line every step, a stronger one every five.</summary>
    private static Brush GridBrush()
    {
        double big = Grid * 5;
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromArgb(0x55, 0x05, 0x08, 0x0C)), null, new RectangleGeometry(new Rect(0, 0, big, big))));
        var thin = new Pen(new SolidColorBrush(Color.FromArgb(0x30, 0xB8, 0xA6, 0xFF)), 1);
        var strong = new Pen(new SolidColorBrush(Color.FromArgb(0x70, 0xB8, 0xA6, 0xFF)), 1);
        for (int i = 0; i < 5; i++)
        {
            Pen pen = i == 0 ? strong : thin;
            double at = i * Grid + 0.5;
            group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(at, 0), new Point(at, big))));
            group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(0, at), new Point(big, at))));
        }

        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, big, big),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, big, big),
            ViewboxUnits = BrushMappingMode.Absolute,
        };
        brush.Freeze();
        return brush;
    }
}
