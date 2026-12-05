using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace AionDPS.Ui;

/// <summary>
/// One line of an options list drawn in code: the label on the left and, on the right, the same switch as the settings' (a track with a
/// round knob that slides, purple when on). The whole line is the click target. Every colour is a theme brush, looked up dynamically,
/// so the line follows the theme (Stacy, 2026-12-06: « des curseurs gauche-droite comme le reste du Meter, pas juste des cases »).
/// </summary>
internal sealed class SwitchRow : Border
{
    private const double KnobTravel = 16;

    private readonly Border _track;
    private readonly Ellipse _knob;
    private readonly TextBlock _label;
    private readonly TranslateTransform _shift = new();
    private bool _on;

    public SwitchRow(string label, bool on)
    {
        _on = on;
        Cursor = Cursors.Hand;
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(12, 8, 10, 8);
        Background = Brushes.Transparent;
        this.SetResourceReference(BackgroundProperty, "Brush.Card");

        _label = new TextBlock { Text = label, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        _knob = new Ellipse
        {
            Width = 16,
            Height = 16,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(2, 0, 2, 0),
            RenderTransform = _shift,
        };
        _track = new Border
        {
            Width = 38,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0),
            Child = _knob,
        };
        var line = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_track, Dock.Right);
        line.Children.Add(_track);
        line.Children.Add(_label);
        Child = line;

        MouseEnter += (_, _) => Paint(false);
        MouseLeave += (_, _) => Paint(false);
        MouseLeftButtonUp += (_, _) =>
        {
            _on = !_on;
            Paint(true);
            Toggled?.Invoke(_on);
        };
        Paint(false);
    }

    /// <summary>Raised by a click only (never by <see cref="IsOn"/>), with the new state.</summary>
    public event Action<bool>? Toggled;

    public bool IsOn
    {
        get => _on;
        set
        {
            _on = value;
            Paint(false);
        }
    }

    private void Paint(bool animate)
    {
        this.SetResourceReference(BorderBrushProperty, _on ? "Brush.Brand" : IsMouseOver ? "Brush.FrameHover" : "Brush.Frame");
        _track.SetResourceReference(BackgroundProperty, _on ? "Brush.Brand" : "Brush.Frame");
        _track.SetResourceReference(BorderBrushProperty, _on ? "Brush.BrandEdge" : "Brush.Thumb");
        _knob.SetResourceReference(Shape.FillProperty, _on ? "Brush.OnBrand" : "Brush.BodySoft");
        _label.SetResourceReference(TextBlock.ForegroundProperty, _on ? "Brush.Body" : "Brush.Muted");

        double to = _on ? KnobTravel : 0;
        if (animate)
        {
            _shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(120)));
        }
        else
        {
            _shift.BeginAnimation(TranslateTransform.XProperty, null);
            _shift.X = to;
        }
    }
}
