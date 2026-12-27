namespace AionDPS.Aion2;

/// <summary>
/// The safe cell of Ludra's Bingo, from the spawn frames (0x4136) of its 36 cells: the NPC id 2920771 is the safe one and 2920772
/// the other 35 (SkeeveTV). The cell is the grid square under the spawn's x, y: 600 units a square, A1 starting at x -1499, y -21950
/// (checked on the captures of 2026-11-10 to 2026-12-22, Stacy 2026-12-27: « par la position »).
/// </summary>
public static class Aion2BingoCells
{
    public const int SafeNpc = 2920771, OtherNpc = 2920772;

    /// <summary>How long before the Bingo's cast a safe-cell spawn still counts for it.</summary>
    private static readonly TimeSpan Before = TimeSpan.FromSeconds(10);

    private static readonly object Lock = new();
    private static string? _cell;
    private static DateTime _at = DateTime.MinValue;

    /// <summary>Keeps the safe cell of the latest safe-cell spawn; the other cells are not needed.</summary>
    public static void Note(int npcId, float x, float y, DateTime at)
    {
        if (npcId != SafeNpc || CellOf(x, y) is not { } cell)
        {
            return;
        }

        lock (Lock)
        {
            _cell = cell;
            _at = at;
        }
    }

    /// <summary>The safe cell (e.g. "C4") when its spawn came just before the Bingo's cast began; otherwise null.</summary>
    public static string? SafeCellFor(DateTime bingoStart)
    {
        lock (Lock)
        {
            return _cell is not null && _at >= bingoStart - Before ? _cell : null;
        }
    }

    /// <summary>The cell (column A-F, row 1-6) under a position, or null when it is outside the grid.</summary>
    public static string? CellOf(float x, float y)
    {
        double c = (x + 1499) / 600.0, r = (y + 21950) / 600.0;
        if (!(c > -0.4 && c < 5.4 && r > -0.4 && r < 5.4))
        {
            return null;
        }

        return $"{"ABCDEF"[(int)Math.Round(c)]}{(int)Math.Round(r) + 1}";
    }
}
