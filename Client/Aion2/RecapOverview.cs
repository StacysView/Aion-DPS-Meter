namespace AionDPS.Aion2;

/// <summary>How the global view of the day recap is sorted.</summary>
public enum OverviewSort
{
    /// <summary>The character closest to its energy cap first (nothing wasted), then the one with the most left to do.</summary>
    Priority,
    Energy,
    Todo,
}

/// <summary>One character in the global view: its Odyle energy and what is left of each content. A content locked by the level, or never read, is null.</summary>
public sealed record OverviewRow(
    string Name, int ClassCode, int Level, int Energy, int EnergyCap, int Charged,
    int? Shugo, int? Nightmare, int? Invasion, int? Ascension, int? Dungeon, int? MissionsDone, bool Estimated, bool EnergyKnown)
{
    /// <summary>Everything left: the contents' entries plus the mandatory tasks not handed in.</summary>
    public int Todo => (Shugo ?? 0) + (Nightmare ?? 0) + (Invasion ?? 0) + (Ascension ?? 0) + (Dungeon ?? 0)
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

        int? missions = null;
        if (character.Tickets.TryGetValue(Aion2Tickets.MissionsId, out TicketValue m))
        {
            bool stale = Aion2Tickets.MissionsStale(m, now);
            missions = stale ? 0 : m.Count;
            estimated |= stale;
        }

        return new OverviewRow(character.Name, character.ClassCode, character.Level,
            energyKnown ? energy.Count : 0, Math.Max(cap, energyKnown ? energy.Count : 0), energyKnown ? energy.Bonus : 0,
            Left(ShugoId), Left(NightmareId), Left(InvasionId), Left(AscensionId), Left(DungeonId), missions, estimated, energyKnown);
    }

    public static IReadOnlyList<OverviewRow> Sort(IEnumerable<OverviewRow> rows, OverviewSort sort) => sort switch
    {
        OverviewSort.Energy => rows.OrderByDescending(r => r.EnergyKnown).ThenByDescending(r => r.Energy).ThenByDescending(r => r.Todo).ThenBy(r => r.Name, StringComparer.CurrentCulture).ToList(),
        OverviewSort.Todo => rows.OrderByDescending(r => r.Todo).ThenByDescending(r => r.EnergyShare).ThenBy(r => r.Name, StringComparer.CurrentCulture).ToList(),
        _ => rows.OrderByDescending(r => r.EnergyShare).ThenByDescending(r => r.Todo).ThenBy(r => r.Name, StringComparer.CurrentCulture).ToList(),
    };
}
