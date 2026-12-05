using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace AionDPS.Ui;

/// <summary>
/// The small message shown just before the meter closes to install an update (Stacy, 2026-12-06: « ça se ferme et on sait pas ce qui se passe »):
/// the update is installed without Velopack's own window, so this card says what is happening. It stays up a moment, then the install starts and the
/// meter closes and opens again by itself. Colours are theme brushes.
/// </summary>
internal sealed class UpdateNoticeWindow : Window
{
    private static readonly TimeSpan Shown = TimeSpan.FromMilliseconds(1800);

    private UpdateNoticeWindow(string version)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Title = "Aion DPS - update";
        Content = BuildCard(version);
    }

    /// <summary>The card itself, built apart from the window so the off-screen picture (update-shot) draws the very same one.</summary>
    internal static Border BuildCard(string version)
    {
        LocalizationManager loc = LocalizationManager.Instance;
        var title = new TextBlock { Text = string.Format(loc["Main.UpdateInstalling"], version), FontSize = 15, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Heading");
        var hint = new TextBlock { Text = loc["Main.UpdateInstallingHint"], FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 340 };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Label");
        var bar = new ProgressBar { IsIndeterminate = true, Height = 4, Margin = new Thickness(0, 12, 0, 0) };
        bar.BorderThickness = new Thickness(0);
        bar.SetResourceReference(Control.ForegroundProperty, "Brush.Brand");
        bar.SetResourceReference(Control.BackgroundProperty, "Brush.Frame");
        var stack = new StackPanel();
        stack.Children.Add(title);
        stack.Children.Add(hint);
        stack.Children.Add(bar);
        var card = new Border
        {
            Child = stack,
            Margin = new Thickness(18),
            Padding = new Thickness(22, 16, 22, 18),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.5, Color = Colors.Black },
        };
        card.SetResourceReference(Border.BackgroundProperty, "Brush.SurfaceTop");
        card.SetResourceReference(Border.BorderBrushProperty, "Brush.Brand");
        return card;
    }

    /// <summary>Shows the card for a moment, then runs <paramref name="install"/> (which closes the meter). If the card cannot be shown the install still runs.</summary>
    public static void ShowThen(string version, Action install)
    {
        UpdateNoticeWindow? window = null;
        try
        {
            window = new UpdateNoticeWindow(version);
            window.Show();
        }
        catch (Exception)
        {
            install();
            return;
        }

        var timer = new DispatcherTimer { Interval = Shown };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            install();
            try
            {
                window.Close(); // only reached when the install did not close the meter
            }
            catch (InvalidOperationException)
            {
                // already closing
            }
        };
        timer.Start();
    }
}
