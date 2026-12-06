using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace AionDPS.Ui;

/// <summary>
/// The teasing lines shown at a boss's death (see <see cref="Combat.LowDpsTease"/>): a banner at
/// the top centre of the screen the meter is on, over the game, for a few seconds. Click-through and
/// never focused, like the overlay - it is a window of the meter on the local screen, nothing goes
/// to the game. The Shugo Festival's reminder (a setting) is the same banner in the middle of the
/// screen; the two have a place each, so neither hides the other.
/// </summary>
internal sealed class TeaseBanner : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020, WS_EX_TOOLWINDOW = 0x00000080, WS_EX_LAYERED = 0x00080000, WS_EX_NOACTIVATE = 0x08000000;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    private static readonly TimeSpan Shown = TimeSpan.FromSeconds(6);
    // The banner up at each place: the top (a boss's death), the middle (the Shugo reminder).
    private static readonly Dictionary<bool, TeaseBanner> Current = new();
    /// <summary>Where the middle alert's centre sits, as a fraction of the screen (the "Place the alert" button of Settings).</summary>
    public static double MiddleX { get; set; } = 0.5;
    public static double MiddleY { get; set; } = 0.5;
    private readonly IntPtr _meter;
    private readonly bool _middle;

    /// <summary>Shows the lines on the screen of <paramref name="meter"/>, replacing a banner still up
    /// at the same place: the top centre, or the middle of the screen with <paramref name="middle"/>.
    /// A gold line is the MVP's (or the reminder).</summary>
    public static void ShowLines(IReadOnlyList<(string Text, bool Gold)> lines, Window meter, bool middle = false, bool small = false)
    {
        if (Current.TryGetValue(middle, out TeaseBanner? up))
        {
            up.Close();
        }

        var banner = new TeaseBanner(lines, new WindowInteropHelper(meter).Handle, middle, small);
        Current[middle] = banner;
        banner.Show();
    }

    private TeaseBanner(IReadOnlyList<(string Text, bool Gold)> lines, IntPtr meter, bool middle, bool small)
    {
        _meter = meter;
        _middle = middle;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Content = BuildContent(lines, small);

        SourceInitialized += (_, _) =>
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, GWL_EXSTYLE, GetWindowLong(handle, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        };
        Loaded += (_, _) => PlaceOnMeterScreen();
        Closed += (_, _) =>
        {
            if (Current.TryGetValue(_middle, out TeaseBanner? up) && ReferenceEquals(up, this))
            {
                Current.Remove(_middle);
            }
        };

        var timer = new DispatcherTimer { Interval = Shown };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(600));
            fade.Completed += (_, _) => Close();
            BeginAnimation(OpacityProperty, fade);
        };
        timer.Start();
    }

    /// <summary>The banner's look, also rendered on its own by the replay tools.</summary>
    internal static FrameworkElement BuildContent(IReadOnlyList<(string Text, bool Gold)> lines, bool small = false)
    {
        // the panels' look (Stacy, 2026-12-06: « comme le timer, sur fond un peu foncé »): the accent purple for the lines that matter
        var gold = new SolidColorBrush(Color.FromRgb(0xB8, 0xA6, 0xFF));
        var panel = new StackPanel();
        foreach ((string line, bool isGold) in lines)
        {
            panel.Children.Add(new TextBlock
            {
                Text = line,
                Foreground = isGold ? gold : Brushes.White,
                FontSize = small ? 13 : 20,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 2, 0, 2),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
        }

        return new Border
        {
            Background = new LinearGradientBrush(Color.FromArgb(0xE6, 0x14, 0x1C, 0x24), Color.FromArgb(0xE6, 0x0B, 0x10, 0x16), 90),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x7B, 0x5C, 0xF0)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(small ? 8 : 10),
            Padding = small ? new Thickness(12, 4, 12, 5) : new Thickness(22, 10, 22, 10),
            Child = panel,
        };
    }

    /// <summary>Top centre of the monitor the meter is on (where the game is), or its middle.</summary>
    private void PlaceOnMeterScreen()
    {
        var screen = _meter != IntPtr.Zero
            ? System.Windows.Forms.Screen.FromHandle(_meter)
            : System.Windows.Forms.Screen.PrimaryScreen;
        if (screen is null)
        {
            return;
        }

        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double left = screen.Bounds.Left / dpi.DpiScaleX, top = screen.Bounds.Top / dpi.DpiScaleY;
        double width = screen.Bounds.Width / dpi.DpiScaleX, height = screen.Bounds.Height / dpi.DpiScaleY;
        Left = _middle ? left + width * MiddleX - ActualWidth / 2 : left + (width - ActualWidth) / 2;
        Top = _middle ? top + height * MiddleY - ActualHeight / 2 : top + height * 0.12;
        NativeOverlay.KeepOnTop(new WindowInteropHelper(this).Handle);
    }
}
