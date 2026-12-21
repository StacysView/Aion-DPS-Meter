namespace AionDPS.Aion2;

/// <summary>How the global view of the day recap is sorted.</summary>
public enum OverviewSort
{
    /// <summary>The character closest to its energy cap first (nothing wasted), then the one with the most left to do.</summary>
    Priority,
    Energy,
    Todo,
    Charged,
    Shugo,
    Nightmare,
    Invasion,
    Ascension,
    Dungeon,
    Ludra,
    /// <summary>The mandatory tasks: the most left to hand in first.</summary>
    Tasks,
}

/// <summary>One character in the global view: its Odyle energy and what is left of each content. A content locked by the level, or never read, is null.</summary>
public sealed record OverviewRow(
    string Name, int ClassCode, int Level, int Energy, int EnergyCap, int Charged,
    int? Shugo, int? Nightmare, int? Invasion, int? Ascension, int? Dungeon, int? MissionsDone, bool Estimated, bool EnergyKnown,
    int? Ludra = null, bool EnergyEstimated = false)
{
    /// <summary>Everything left: the contents' entries plus the mandatory tasks not handed in.</summary>
    public int Todo => (Shugo ?? 0) + (Nightmare ?? 0) + (Invasion ?? 0) + (Ascension ?? 0) + (Dungeon ?? 0) + (Ludra ?? 0)
        + (MissionsDone is int done ? Math.Max(0, Aion2Tickets.MissionsPerDay - done) : 0);

    /// <summary>How full the basic energy is (0..1); a character whose energy was never read counts as empty.</summary>
    public double EnergyShare => EnergyKnown && EnergyCap > 0 ? Math.Clamp(Energy / (double)EnergyCap, 0, 1) : 0;
}

/// <summary>
/// The day recap's global view (Stacy, 2026-12-05, a player's request: « savoir quel perso jouer en premier pour pas gaspiller l'énergie »): every
/// character on one line, worked out with the same rules as the recap's cards (Aion2Tickets.Expected, the member's caps, the level locks).
/// </summary>
public static class RecapOverview
{
    public const int ShugoId = 1;
    public const int NightmareId = 4;
    public const int InvasionId = 8;
    public const int AscensionId = 80000001;
    public const int DungeonId = 101;

    public static OverviewRow For(TicketCharacter character, DateTime now)
    {
        bool premium = Aion2Tickets.HasPremium(character, DateTime.UtcNow) != false;
        DateTime seenAt = character.SavedAt.ToLocalTime();
        bool estimated = false;

        int? Left(int id)
        {
            if (Aion2Tickets.IsLocked(character, id) || Aion2Tickets.Find(id) is not { } def || !character.Tickets.TryGetValue(id, out TicketValue value))
            {
                return null;
            }

            int count = Aion2Tickets.Expected(def, value.Count, seenAt, now, premium);
            estimated |= count != value.Count;
            return count;
        }

        TicketDef? odyle = Aion2Tickets.Find(Aion2Tickets.OdyleId);
        bool energyKnown = !Aion2Tickets.IsLocked(character, Aion2Tickets.OdyleId) && character.Tickets.TryGetValue(Aion2Tickets.OdyleId, out _);
        character.Tickets.TryGetValue(Aion2Tickets.OdyleId, out TicketValue energy);
        int cap = odyle is null ? 840 : premium ? Math.Max(odyle.Max, odyle.SubscribeMax) : odyle.Max;

        // an alt left alone keeps filling up (15 every 3 hours): who is about to waste energy must not be told from a reading of days ago
        int base0 = energyKnown ? Aion2Tickets.ExpectedOdyle(energy.Count, seenAt, now, cap) : 0;

        int? missions = null;
        if (character.Tickets.TryGetValue(Aion2Tickets.MissionsId, out TicketValue m))
        {
            bool stale = Aion2Tickets.MissionsStale(m, now);
            missions = stale ? 0 : m.Count;
            estimated |= stale;
        }

        return new OverviewRow(character.Name, character.ClassCode, character.Level,
            base0, Math.Max(cap, base0), energyKnown ? energy.Bonus : 0,
            Left(ShugoId), Left(NightmareId), Left(InvasionId), Left(AscensionId), Left(DungeonId), missions, estimated, energyKnown,
            Left(Aion2Tickets.LudraId), energyKnown && base0 != energy.Count);
    }

    public static IReadOnlyList<OverviewRow> Sort(IEnumerable<OverviewRow> rows, OverviewSort sort)
    {
        static int Key(OverviewRow r, OverviewSort sort) => sort switch
        {
            OverviewSort.Energy => r.EnergyKnown ? r.Energy : -1,
            OverviewSort.Todo => r.Todo,
            OverviewSort.Charged => r.EnergyKnown ? r.Charged : -1,
            OverviewSort.Shugo => r.Shugo ?? -1,
            OverviewSort.Nightmare => r.Nightmare ?? -1,
            OverviewSort.Invasion => r.Invasion ?? -1,
            OverviewSort.Ascension => r.Ascension ?? -1,
            OverviewSort.Dungeon => r.Dungeon ?? -1,
            OverviewSort.Ludra => r.Ludra ?? -1,
            OverviewSort.Tasks => r.MissionsDone is int done ? Aion2Tickets.MissionsPerDay - done : -1,
            _ => 0,
        };

        if (sort == OverviewSort.Priority)
        {
            return rows.OrderByDescending(r => r.EnergyShare).ThenByDescending(r => r.Todo).ThenBy(r => r.Name, StringComparer.CurrentCulture).ToList();
        }

        // a column: the most first; ties keep the priority order (so « who first » still reads well inside a column)
        return rows.OrderByDescending(r => Key(r, sort)).ThenByDescending(r => r.EnergyShare).ThenByDescending(r => r.Todo).ThenBy(r => r.Name, StringComparer.CurrentCulture).ToList();
    }
}
