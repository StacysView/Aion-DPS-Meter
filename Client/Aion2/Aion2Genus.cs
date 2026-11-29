using System.Buffers.Binary;

namespace AionDPS.Aion2;

/// <summary>One rolled line of a Genus board: preset page 1..3, slot 0..8 (opened by board levels 1..9), the stat id (names on the site,
/// Skeeve's species_stats.json), the value as the game sends it (a percent stat in hundredths: 145 = 1.45 %) and the grade
/// (1 white / common, 2 green / rare, 3 blue / epic, 4 gold / unique, 5 orange / heroic; 0 when not sent).</summary>
public sealed record Aion2GenusLine(int Page, int Slot, int StatId, long Value, int Grade);

/// <summary>One Genus Insight board (the pet window's species knowledge): id 2 Cognia, 3 Fera, 4 Natura, 5 Varia, 6 Specia, its level
/// (1..10), the progress towards the next one and the rolled lines of its three preset pages (empty slots left out).</summary>
public sealed record Aion2GenusBoard(int Id, int Level, long Progress, IReadOnlyList<Aion2GenusLine> Lines)
{
    /// <summary>The board's key as the site and Skeeve's species_stats.json name it.</summary>
    public string Key => Id switch { 2 => "cognia", 3 => "fera", 4 => "natura", 5 => "varia", 6 => "specia", _ => "species" + Id };
}

/// <summary>
/// The local player's Genus Insight, read from the login frame 0x0090 (the same frame as the pet list). Layout learned by SkeeveTV
/// (Aion-DPS-Meter, MIT: Aion2FrameDecoder.DecodeSpecies, checked by him against the pet window on 2026-10-05): five blocks with ids 2..6 in a
/// row, found by their header. A block is: id (u8) twice, level (u32), progress (u64), page count (u8), then per page: page number (u8),
/// slot count (u8) and that many 12 byte slots (slot u8, grade u8, stat id u16, value u64; an empty slot is all zero). The stream puts a
/// stray byte of 0x2a or more in front of some page and slot numbers, which is skipped. Which page is active, and which slots are locked,
/// is not in what is known of the frame.
/// </summary>
public static class Aion2Genus
{
    /// <summary>The five boards of the frame, or null when they are not all found.</summary>
    public static IReadOnlyList<Aion2GenusBoard>? Parse(ReadOnlySpan<byte> frame)
    {
        for (int start = 2; start + 14 < frame.Length; start++)
        {
            if (frame[start] != 2 || frame[start + 1] != 2)
            {
                continue;
            }

            var found = new List<Aion2GenusBoard>();
            int p = start;
            for (int id = 2; id <= 6; id++)
            {
                if (id > 2 && p < frame.Length && frame[p] > 9)
                {
                    p++; // a stray byte between two blocks
                }

                if (!TryReadBoard(frame, id, ref p, out Aion2GenusBoard? board))
                {
                    break;
                }

                found.Add(board!);
            }

            if (found.Count == 5)
            {
                return found;
            }
        }

        return null;
    }

    private static bool TryReadBoard(ReadOnlySpan<byte> frame, int id, ref int p, out Aion2GenusBoard? board)
    {
        board = null;
        if (p + 15 > frame.Length || frame[p] != id || frame[p + 1] != id)
        {
            return false;
        }

        uint level = BinaryPrimitives.ReadUInt32LittleEndian(frame[(p + 2)..]);
        ulong progress = BinaryPrimitives.ReadUInt64LittleEndian(frame[(p + 6)..]);
        int pages = frame[p + 14];
        if (level is < 1 or > 99 || pages is < 1 or > 5)
        {
            return false;
        }

        p += 15;
        var lines = new List<Aion2GenusLine>();
        for (int page = 1; page <= pages; page++)
        {
            if (p < frame.Length && frame[p] > 9)
            {
                p++;
            }

            if (p + 2 > frame.Length || frame[p] != page)
            {
                return false;
            }

            int slots = frame[p + 1];
            p += 2;
            if (slots > 32)
            {
                return false;
            }

            for (int slot = 0; slot < slots; slot++)
            {
                if (p < frame.Length && frame[p] != slot && frame[p] > 9)
                {
                    p++;
                }

                if (p + 12 > frame.Length || frame[p] != slot)
                {
                    return false;
                }

                int grade = frame[p + 1];
                int stat = BinaryPrimitives.ReadUInt16LittleEndian(frame[(p + 2)..]);
                long value = unchecked((long)BinaryPrimitives.ReadUInt64LittleEndian(frame[(p + 4)..]));
                p += 12;
                if (stat != 0)
                {
                    lines.Add(new Aion2GenusLine(page, slot, stat, value, grade));
                }
            }
        }

        board = new Aion2GenusBoard(id, (int)level, unchecked((long)progress), lines);
        return true;
    }
}
