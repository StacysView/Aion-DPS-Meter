using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace AionDPS.Ui;

/// <summary>Ludra's Bingo floor as a map (north up): 6 x 6 cells, each with its coordinates (A-F from west to east, 1-6 from north
/// to south), the safe one in green. Under the boss cast bar while a Bingo names its cell (developer mode).</summary>
public sealed class BingoGridView : Border
{
    private static readonly Brush Safe = PetLook.Frozen(Color.FromRgb(0x3D, 0xDC, 0x84));
    private static readonly Brush Dark = PetLook.Frozen(Color.FromRgb(0x0B, 0x10, 0x16));
    private readonly Dictionary<string, (Border Box, TextBlock Text)> _cells = new();

    public BingoGridView()
    {
        var grid = new UniformGrid { Rows = 6, Columns = 6 };
        for (int row = 1; row <= 6; row++)
        {
            foreach (char column in "ABCDEF")
            {
                string name = $"{column}{row}";
                var text = new TextBlock { Text = name, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                var box = new Border { Child = text, Height = 30, Margin = new Thickness(1.5), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1) };
                _cells[name] = (box, text);
                grid.Children.Add(box);
            }
        }

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = "▲ N", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = BossCastView.Muted, HorizontalAlignment = HorizontalAlignment.Center });
        stack.Children.Add(grid);
        Child = stack;
        Padding = new Thickness(5, 3, 5, 5);
        Margin = new Thickness(0, 4, 0, 0);
        CornerRadius = new CornerRadius(6);
        BorderThickness = new Thickness(1);
        BorderBrush = BossCastView.RowFrame;
        Background = BossCastView.RowBack;
        Visibility = Visibility.Collapsed;
    }

    /// <summary>Lights the safe cell; null hides the grid.</summary>
    public void Show(string? safe)
    {
        Visibility = safe is null ? Visibility.Collapsed : Visibility.Visible;
        foreach (var (name, (box, text)) in _cells)
        {
            bool on = name == safe;
            box.Background = on ? Safe : BossCastView.Track;
            box.BorderBrush = on ? BossCastView.Text : BossCastView.RowFrame;
            text.Foreground = on ? Dark : BossCastView.Muted;
            text.FontSize = on ? 16 : 12;
            text.FontWeight = on ? FontWeights.Bold : FontWeights.Normal;
        }
    }
}
