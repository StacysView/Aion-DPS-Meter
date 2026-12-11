using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AionDPS.Aion2;
using AionDPS.Aion2.Protocol;

namespace AionDPS.Ui;

/// <summary>An item's icon (the client's 64 px picture, after SkeeveTV) in a small frame in the colour of its grade; a plain tile when the client has no icon.</summary>
public static class ItemIconTile
{
    private static readonly Dictionary<int, ImageSource?> Icons = new();
    private static readonly Dictionary<string, ImageSource?> Files = new();

    /// <summary>The colour of a grade on the character window's scale (1 Common ... 7 Special).</summary>
    public static Color GradeColor(int itemId) => Aion2ItemTable.GradeOf(itemId) switch
    {
        2 => Color.FromRgb(0x5B, 0xD7, 0x5B),
        3 => Color.FromRgb(0x4A, 0xA3, 0xFF),
        4 => Color.FromRgb(0xF2, 0xC1, 0x4E),
        5 => Color.FromRgb(0xF0, 0x8A, 0x3C),
        6 => Color.FromRgb(0xE3, 0x5D, 0x5D),
        7 => Color.FromRgb(0xC7, 0x7D, 0xFF),
        _ => Color.FromRgb(0xA9, 0xB4, 0xC0),
    };

    public static ImageSource? Icon(int itemId)
    {
        if (!Icons.TryGetValue(itemId, out ImageSource? image))
        {
            image = Aion2ItemIcons.PathFor(itemId) is string path ? Load(path) : null;
            Icons[itemId] = image;
        }

        return image;
    }

    /// <summary>A picture file read once and frozen (any thread can draw it); null when it cannot be read.</summary>
    public static ImageSource? Load(string path)
    {
        if (Files.TryGetValue(path, out ImageSource? known))
        {
            return known;
        }

        ImageSource? image = null;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(path);
            bitmap.DecodePixelWidth = 64;
            bitmap.EndInit();
            bitmap.Freeze();
            image = bitmap;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or InvalidOperationException or UriFormatException)
        {
        }

        Files[path] = image;
        return image;
    }

    public static Border Tile(int itemId, double size)
    {
        var frame = new SolidColorBrush(GradeColor(itemId));
        frame.Freeze();
        var tile = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), BorderBrush = frame,
            Background = PetLook.Frozen(Color.FromRgb(0x10, 0x1B, 0x25)), ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center,
        };
        if (Icon(itemId) is { } image)
        {
            tile.Child = new Image { Source = image, Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(tile, BitmapScalingMode.HighQuality);
        }
        else
        {
            tile.Child = new TextBlock { Text = "◆", Foreground = frame, FontSize = size * 0.42, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        }

        return tile;
    }
}
