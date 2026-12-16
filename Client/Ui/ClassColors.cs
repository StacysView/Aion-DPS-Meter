using System.Windows.Media;

namespace AionDPS.Ui;

/// <summary>
/// One colour per Aion 2 class, for the share bars and the stand-in icons: players are told apart
/// at a glance, as on the in-game party frames. Picked to stay distinct from each other on the
/// dark themes and the overlay's translucent black, and - chosen by the user, 2026-10-05 - close to
/// the class emblem where that keeps the pair apart: Gladiator sky blue and Templar royal blue,
/// Ranger green, Sorcerer lavender and Spiritmaster (Elementalist) deep mauve; Assassin red,
/// Cleric yellow and Chanter pink stay as they were; Brawler orange (2026-12-16).
/// </summary>
public static class ClassColors
{
    /// <summary>The colours the meter ships with (also what "Couleurs d'origine" restores).</summary>
    public static readonly IReadOnlyDictionary<string, string> Defaults = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Gladiator"] = "#46B7E1",
        ["Templar"] = "#0171E8",
        ["Assassin"] = "#E05A5A",
        ["Ranger"] = "#49DD32",
        ["Sorcerer"] = "#8C8CF2",
        ["Elementalist"] = "#903DAD",
        ["Cleric"] = "#F4D03F",
        ["Chanter"] = "#F08CC4",
        ["Brawler"] = "#FF8C1A",
    };

    private static Dictionary<string, SolidColorBrush> Brushes = Build(null);
    private static readonly SolidColorBrush Unknown = Make(Color.FromRgb(0x8A, 0x93, 0x9B));

    /// <summary>Raised after <see cref="Apply"/>: windows that already drew a bar redraw it.</summary>
    public static event Action? Changed;

    public static SolidColorBrush For(string? className) =>
        className is not null && Brushes.TryGetValue(className, out SolidColorBrush? brush) ? brush : Unknown;

    /// <summary>The colour of a class as #RRGGBB (override or default).</summary>
    public static string Hex(string className)
    {
        Color c = For(className).Color;
        return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    }

    /// <summary>Parses #RRGGBB (the # is optional); null when it is not a colour.</summary>
    public static Color? TryParse(string? text)
    {
        string t = (text ?? "").Trim().TrimStart('#');
        if (t.Length != 6 || !int.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out int v))
        {
            return null;
        }

        return Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    /// <summary>Replaces the colours by the defaults plus these overrides (class name to #RRGGBB; bad values ignored).</summary>
    public static void Apply(IDictionary<string, string>? overrides)
    {
        Brushes = Build(overrides);
        Changed?.Invoke();
    }

    private static Dictionary<string, SolidColorBrush> Build(IDictionary<string, string>? overrides)
    {
        var map = new Dictionary<string, SolidColorBrush>(StringComparer.Ordinal);
        foreach (var (name, hex) in Defaults)
        {
            Color? custom = overrides is not null && overrides.TryGetValue(name, out string? text) ? TryParse(text) : null;
            map[name] = Make(custom ?? TryParse(hex)!.Value);
        }

        return map;
    }

    private static SolidColorBrush Make(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
