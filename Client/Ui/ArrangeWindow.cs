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
        Content = BuildCard(toggles, placeAlert, Close);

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

    /// <summary>
    /// The card on top of the grid: title and hint, one switch line per window that can be shown or hidden (on = shown and kept on, off =
    /// hidden, to see the final look; a change applies at once), then the alert placement and "Done". Colours are theme brushes.
    /// Built apart from the window so the off-screen picture (arrange-shot) draws the very same card.
    /// </summary>
    internal static Border BuildCard(IReadOnlyList<(string Label, bool On, Action<bool> Set)> toggles, Action placeAlert, Action close)
    {
        LocalizationManager loc = LocalizationManager.Instance;

        var title = new TextBlock { Text = loc["Settings.Arrange.Title"], FontSize = 18, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Heading");
        var accent = new Border { Width = 30, Height = 3, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        accent.SetResourceReference(Border.BackgroundProperty, "Brush.Brand");
        var hint = new TextBlock { Text = loc["Settings.Arrange.Drag"], FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 14) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Label");

        var list = new UniformGrid { Columns = 2, Margin = new Thickness(-3, 0, -3, 0) };
        foreach ((string label, bool on, Action<bool> set) in toggles)
        {
            var row = new SwitchRow(label, on) { Margin = new Thickness(3) };
            row.Toggled += set;
            list.Children.Add(row);
        }

        // placing the alert is one more line of the list (Stacy, 2026-12-06: « un bouton comme les autres »), an arrow instead of a switch
        list.Children.Add(ActionRow(loc["Settings.AlertPlace.Button"], placeAlert));

        Border done = PillButton(loc["Settings.Arrange.Done"], primary: true, close);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(done);

        var stack = new StackPanel { Width = 540 };
        stack.Children.Add(title);
        stack.Children.Add(accent);
        stack.Children.Add(hint);
        stack.Children.Add(list);
        stack.Children.Add(buttons);

        var card = new Border
        {
            Child = stack,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 40, 0, 0),
            Padding = new Thickness(24, 18, 24, 18),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 28, ShadowDepth = 6, Opacity = 0.55, Color = Colors.Black },
        };
        card.SetResourceReference(Border.BackgroundProperty, "Brush.SurfaceTop");
        card.SetResourceReference(Border.BorderBrushProperty, "Brush.Brand");
        return card;
    }

    /// <summary>A line shaped like the switch lines that runs an action on click (an arrow on the right instead of the switch).</summary>
    private static Border ActionRow(string text, Action click)
    {
        var label = new TextBlock { Text = text, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Body");
        var arrow = new TextBlock { Text = "›", FontSize = 20, Margin = new Thickness(14, -4, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        arrow.SetResourceReference(TextBlock.ForegroundProperty, "Brush.BrandLight");
        var line = new DockPanel();
        DockPanel.SetDock(arrow, Dock.Right);
        line.Children.Add(arrow);
        line.Children.Add(label);
        var row = new Border
        {
            Child = line, Cursor = Cursors.Hand, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8, 10, 8), Margin = new Thickness(3), MinHeight = 40,
        };
        row.SetResourceReference(Border.BackgroundProperty, "Brush.Card");
        row.SetResourceReference(Border.BorderBrushProperty, "Brush.Frame");
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BorderBrushProperty, "Brush.FrameHover");
        row.MouseLeave += (_, _) => row.SetResourceReference(Border.BorderBrushProperty, "Brush.Frame");
        row.MouseLeftButtonUp += (_, _) => click();
        return row;
    }

    /// <summary>A rounded button: filled with the brand colour when it is the main one, otherwise a quiet frame.</summary>
    private static Border PillButton(string text, bool primary, Action click)
    {
        var label = new TextBlock { Text = text, FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, primary ? "Brush.OnBrand" : "Brush.Body");
        var button = new Border
        {
            Child = label,
            Cursor = Cursors.Hand,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(primary ? 22 : 16, 7, primary ? 22 : 16, 7),
        };
        void Paint(bool hover)
        {
            button.SetResourceReference(Border.BackgroundProperty, primary ? (hover ? "Brush.BrandEdge" : "Brush.Brand") : (hover ? "Brush.ControlRaised" : "Brush.Button"));
            button.SetResourceReference(Border.BorderBrushProperty, primary ? "Brush.BrandEdge" : (hover ? "Brush.FrameHover" : "Brush.ButtonEdge"));
        }

        Paint(false);
        button.MouseEnter += (_, _) => Paint(true);
        button.MouseLeave += (_, _) => Paint(false);
        button.MouseLeftButtonUp += (_, _) => click();
        return button;
    }

    /// <summary>A light veil with the grid's lines on it: a thin line every step, a stronger one every five.</summary>
    internal static Brush GridBrush()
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
