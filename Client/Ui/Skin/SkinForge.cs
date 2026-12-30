using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace AionDPS.Ui.Skin;

/// <summary>
/// The life of the "La Forge" skin (Stacy, 2026-12-30: the basic theme in the look of aion2forge.app): the site's two soft lights at the top of the panel (turquoise on the left, blue
/// violet on the right), the site's anvil sitting on the middle of the top edge with its crystal breathing, the crystals of the corners glowing in turn, and a few embers rising from the
/// bottom edge. Two canvases in the skin's host, as big as the panel, redone when the panel changes size; behind the rows, never takes a click.
/// </summary>
internal static class SkinForge
{
    private const string CanvasTag = "skin-forge";

    /// <summary>How much of the anvil is above the panel's edge.</summary>
    private const double AnvilAbove = 0.74;

    private static readonly Color Ether = Color.FromRgb(0x5E, 0xE6, 0xC5);

    /// <summary>The room the anvil needs above the panel, in points.</summary>
    public static double RoomAbove(SkinPack skin) => skin.Images.TryGetValue("enclume", out SkinImage? anvil) ? anvil.H * AnvilAbove : 0;

    public static void Start(Grid host, SkinPack skin)
    {
        Stop(host);
        var back = new Canvas { IsHitTestVisible = false, Tag = CanvasTag };
        var front = new Canvas { IsHitTestVisible = false, Tag = CanvasTag };
        host.Children.Insert(0, back); // under the frame
        host.Children.Add(front); // on the frame
        back.SizeChanged += (_, _) => BuildBack(back);
        front.SizeChanged += (_, _) => BuildFront(front, skin);
        BuildBack(back);
        BuildFront(front, skin);
    }

    public static void Stop(Grid host)
    {
        foreach (Canvas canvas in host.Children.OfType<Canvas>().Where(c => c.Tag as string == CanvasTag).ToList())
        {
            canvas.Children.Clear();
            host.Children.Remove(canvas);
        }
    }

    /// <summary>How many embers rise in the host now (the tests).</summary>
    internal static int EmbersIn(Grid host) =>
        host.Children.OfType<Canvas>().Where(c => c.Tag as string == CanvasTag).SelectMany(c => c.Children.OfType<Ellipse>()).Count(e => e.Tag as string == "ember");

    private static bool Sized(Canvas canvas, out double width, out double height)
    {
        (width, height) = (canvas.ActualWidth, canvas.ActualHeight);
        return double.IsFinite(width) && double.IsFinite(height) && width >= 60 && height >= 40;
    }

    private static void BuildBack(Canvas canvas)
    {
        canvas.Children.Clear();
        if (!Sized(canvas, out double width, out double height))
        {
            return;
        }

        canvas.Children.Add(Light(width, height, new Point(width * 0.12, 0), width * 0.62, 120, Color.FromArgb(0x2C, 0x2F, 0xB8, 0x9C)));
        canvas.Children.Add(Light(width, height, new Point(width * 0.92, 0), width * 0.62, 130, Color.FromArgb(0x3E, 0x5A, 0x4F, 0xC8)));
        canvas.Children.Add(Light(width, height, new Point(width * 0.5, height), width * 0.42, 26, Color.FromArgb(0x4C, 0xFF, 0x8A, 0x2E))); // the hearth, under the last row

        var random = new Random(31);
        Color[] colors = { Color.FromRgb(0xFF, 0xB0, 0x4A), Color.FromRgb(0xFF, 0x86, 0x2E), Color.FromRgb(0xFF, 0xD0, 0x7A) };
        for (int i = 0; i < 16; i++)
        {
            double size = 1.3 + random.NextDouble() * 1.4;
            var move = new TranslateTransform();
            var ember = new Ellipse
            {
                Width = size, Height = size, Fill = Frozen(colors[i % colors.Length]), Opacity = 0, RenderTransform = move, IsHitTestVisible = false, Tag = "ember",
            };
            Canvas.SetLeft(ember, width * (0.18 + random.NextDouble() * 0.64));
            Canvas.SetTop(ember, height - 6);
            canvas.Children.Add(ember);
            double seconds = 3 + random.NextDouble() * 3;
            var begin = TimeSpan.FromSeconds(random.NextDouble() * seconds);
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, -14 - random.NextDouble() * 26, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = RepeatBehavior.Forever, BeginTime = begin });
            move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, -9 + random.NextDouble() * 18, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = RepeatBehavior.Forever, BeginTime = begin });
            var life = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, BeginTime = begin, Duration = TimeSpan.FromSeconds(seconds) };
            life.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
            life.KeyFrames.Add(new LinearDoubleKeyFrame(0.95, KeyTime.FromPercent(0.15)));
            life.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
            ember.BeginAnimation(UIElement.OpacityProperty, life);
        }
    }

    private static void BuildFront(Canvas canvas, SkinPack skin)
    {
        canvas.Children.Clear();
        if (!Sized(canvas, out double width, out double height))
        {
            return;
        }

        // the crystals of the corners, one after the other
        const double In = 5.2;
        Point[] crystals = { new(In, In), new(width - In, In), new(width - In, height - In), new(In, height - In) };
        for (int i = 0; i < crystals.Length; i++)
        {
            Breathe(canvas, crystals[i], 24, 0.15, 0.85, 2.2, i * 1.1);
        }

        if (skin.Get("enclume") is not (SkinImage info, BitmapSource anvil))
        {
            return;
        }

        double top = -info.H * AnvilAbove;
        var picture = new Image { Source = anvil, Width = info.W, Height = info.H, Stretch = Stretch.Uniform, IsHitTestVisible = false };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        Canvas.SetLeft(picture, (width - info.W) / 2);
        Canvas.SetTop(picture, top);
        canvas.Children.Add(picture);
        Breathe(canvas, new Point(width / 2, top + info.H * 0.18), 26, 0.1, 0.7, 1.9, 0);
    }

    /// <summary>A soft turquoise light that comes and goes on a crystal.</summary>
    private static void Breathe(Canvas canvas, Point centre, double size, double from, double to, double seconds, double delay)
    {
        var brush = new RadialGradientBrush(Color.FromArgb(0xA0, 0x9F, 0xFF, 0xE6), Color.FromArgb(0, Ether.R, Ether.G, Ether.B));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x48, Ether.R, Ether.G, Ether.B), 0.35));
        brush.Freeze();
        var glow = new Ellipse { Width = size, Height = size, Fill = brush, Opacity = (from + to) / 2, IsHitTestVisible = false };
        Canvas.SetLeft(glow, centre.X - size / 2);
        Canvas.SetTop(glow, centre.Y - size / 2);
        canvas.Children.Add(glow);
        glow.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds))
        {
            AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay), EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        });
    }

    /// <summary>A light lying on the panel, cut at the panel's edges.</summary>
    private static Rectangle Light(double width, double height, Point centre, double radiusX, double radiusY, Color color)
    {
        var brush = new RadialGradientBrush(color, Color.FromArgb(0, color.R, color.G, color.B))
        {
            MappingMode = BrushMappingMode.Absolute, Center = centre, GradientOrigin = centre, RadiusX = radiusX, RadiusY = radiusY,
        };
        brush.Freeze();
        return new Rectangle { Width = width, Height = height, RadiusX = 9, RadiusY = 9, Fill = brush, IsHitTestVisible = false };
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
