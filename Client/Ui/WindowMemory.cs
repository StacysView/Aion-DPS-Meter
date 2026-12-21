using System.IO;
using System.Text.Json;
using System.Windows;

namespace AionDPS.Ui;

/// <summary>Remembers where the side windows (recap, crafting, history...) were left and how big they were made, after SkeeveTV's "remembers its size" of 2026-12-18.
/// In a file of its own (window-places.json): the settings window writes its whole copy of the settings back and would undo it. Only a window the player moved or
/// resized is written, so the others keep following the built-in sizes.</summary>
internal static class WindowMemory
{
    internal sealed class Place
    {
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
    }

    private static string FilePath => Path.Combine(AppDataFolder.Path, "window-places.json");

    /// <summary>Call before Show(). <paramref name="sizeOnly"/>: the window still opens centred (several of a kind can be open at once).</summary>
    public static void Track(Window window, string key, bool sizeOnly = false)
    {
        if (!MainWindow.Headless)
        {
            Track(window, key, sizeOnly, FilePath);
        }
    }

    internal static void Track(Window window, string key, bool sizeOnly, string file)
    {
        if (Load(file).TryGetValue(key, out Place? saved))
        {
            var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            (Size size, Point? at) = Fit(saved, new Size(window.MinWidth, window.MinHeight), screen);
            window.Width = size.Width;
            window.Height = size.Height;
            if (!sizeOnly && at is Point p)
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = p.X;
                window.Top = p.Y;
            }
        }

        Rect opened = Rect.Empty, last = Rect.Empty;
        void Note()
        {
            if (window.WindowState == WindowState.Normal && !opened.IsEmpty)
            {
                last = new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight);
            }
        }

        window.ContentRendered += (_, _) =>
        {
            opened = new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight);
            last = opened;
        };
        window.SizeChanged += (_, _) => Note();
        window.LocationChanged += (_, _) => Note();
        // Closed, not Closing: it also comes when the meter itself closes with the window open
        window.Closed += (_, _) =>
        {
            if (!last.IsEmpty && last != opened)
            {
                Save(file, key, new Place { Left = last.X, Top = last.Y, Width = last.Width, Height = last.Height });
            }
        };
    }

    /// <summary>The size to open with (never under the window's minimum nor larger than the screens) and the place, or null when its title bar would be off the
    /// screens that are there now (a second screen unplugged since): the window then opens centred.</summary>
    internal static (Size Size, Point? At) Fit(Place saved, Size min, Rect screen)
    {
        double width = Math.Max(min.Width, Math.Min(saved.Width, screen.Width));
        double height = Math.Max(min.Height, Math.Min(saved.Height, screen.Height));
        bool reachable = saved.Left + width >= screen.Left + 120 && saved.Left <= screen.Right - 120 && saved.Top >= screen.Top && saved.Top <= screen.Bottom - 60;
        return (new Size(width, height), reachable ? new Point(saved.Left, saved.Top) : null);
    }

    internal static Dictionary<string, Place> Load(string path)
    {
        try
        {
            var all = File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, Place>>(File.ReadAllText(path)) : null;
            return all?.Where(p => p.Value is { Width: > 0, Height: > 0 }).ToDictionary(p => p.Key, p => p.Value) ?? new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(); // unreadable: the windows open as they always did
        }
    }

    internal static void Save(string path, string key, Place place)
    {
        try
        {
            Dictionary<string, Place> all = Load(path);
            all[key] = place;
            File.WriteAllText(path, JsonSerializer.Serialize(all));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // not remembered this time
        }
    }
}
