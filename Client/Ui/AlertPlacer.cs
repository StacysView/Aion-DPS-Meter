using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace AionDPS.Ui;

/// <summary>
/// "Place the alert" (Stacy, 2026-12-05): a sample of the middle-of-the-screen alert that can be dragged where it should always
/// appear; the place (the centre, as a fraction of the screen the meter is on) is kept for every later alert (TeaseBanner.MiddleAt).
/// </summary>
internal sealed class AlertPlacer : Window
{
    /// <param name="inGrid">Shown by "arrange the screen": the sample alone, no hint nor button; the place is kept at each drop.</param>
    public AlertPlacer(Window meter, Action<double, double> done, bool inGrid = false)
    {
        LocalizationManager loc = LocalizationManager.Instance;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Cursor = Cursors.SizeAll;

        FrameworkElement sample = TeaseBanner.BuildContent([(loc["Settings.AlertPlace.Sample"], true)]);
        var hint = new TextBlock
        {
            Text = loc["Settings.AlertPlace.Drag"], Foreground = Brushes.White, FontSize = 12, Margin = new Thickness(0, 6, 0, 6),
            HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 340, TextAlignment = TextAlignment.Center,
        };
        var ok = new Button { Content = loc["Settings.AlertPlace.Done"], Padding = new Thickness(18, 4, 18, 4), HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand };
        var panel = new StackPanel();
        panel.Children.Add(sample);
        if (!inGrid)
        {
            panel.Children.Add(hint);
            panel.Children.Add(ok);
        }

        Content = panel;

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is not (Button or ContentPresenter or System.Windows.Documents.Run))
            {
                DragMove();
                if (inGrid)
                {
                    Keep();
                }
            }
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); } };
        void Keep()
        {
            var screen = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(meter).Handle);
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            // the sample's own centre (the banner, not the hint and the button under it)
            Point centre = sample.TranslatePoint(new Point(sample.ActualWidth / 2, sample.ActualHeight / 2), this);
            double x = (Left + centre.X) * dpi.DpiScaleX, y = (Top + centre.Y) * dpi.DpiScaleY;
            done(Math.Clamp((x - screen.Bounds.Left) / screen.Bounds.Width, 0, 1), Math.Clamp((y - screen.Bounds.Top) / screen.Bounds.Height, 0, 1));
        }

        ok.Click += (_, _) =>
        {
            Keep();
            Close();
        };
        Loaded += (_, _) =>
        {
            var screen = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(meter).Handle);
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            Point centre = sample.TranslatePoint(new Point(sample.ActualWidth / 2, sample.ActualHeight / 2), this);
            Left = (screen.Bounds.Left + screen.Bounds.Width * TeaseBanner.MiddleX) / dpi.DpiScaleX - centre.X;
            Top = (screen.Bounds.Top + screen.Bounds.Height * TeaseBanner.MiddleY) / dpi.DpiScaleY - centre.Y;
            if (!inGrid)
            {
                Activate();
            }
        };
    }
}
