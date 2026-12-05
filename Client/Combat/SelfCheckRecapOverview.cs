using AionDPS.Aion2;

namespace AionDPS.Combat;

/// <summary>The day recap's global view: the order of the characters (who to play first) and what counts as left to do.</summary>
public static class SelfCheckRecapOverview
{
    public static bool Run()
    {
        Console.WriteLine("[selftest] Recap du jour, vue globale (qui jouer d'abord):");
        static OverviewRow Row(string name, int energy, int shugo, int nightmare, int? invasion, int missions) =>
            new(name, 0, 50, energy, 840, 0, shugo, nightmare, invasion, null, null, missions, false, true);

        var a = Row("A", 810, 3, 2, 1, 2);     // todo 3+2+1+3 = 9
        var b = Row("B", 600, 4, 3, 2, 2);     // todo 4+3+2+3 = 12
        var c = Row("C", 840, 0, 0, 0, 5);     // todo 0
        var locked = Row("D", 0, 1, 0, null, 5) with { EnergyKnown = false }; // invasion locked: not counted
        var rows = new[] { a, b, c, locked };

        string Order(OverviewSort sort) => string.Concat(RecapOverview.Sort(rows, sort).Select(r => r.Name));
        bool todo = a.Todo == 9 && b.Todo == 12 && c.Todo == 0 && locked.Todo == 1;
        bool priority = Order(OverviewSort.Priority) == "CABD";
        bool byTodo = Order(OverviewSort.Todo) == "BADC";
        bool byEnergy = Order(OverviewSort.Energy) == "CABD";
        Console.WriteLine($"  -> left to do = contents left + mandatory tasks not handed in, a locked content not counted: {todo}");
        Console.WriteLine($"  -> Priority: fullest energy first, then most to do; unknown energy last: {priority} ({Order(OverviewSort.Priority)})");
        Console.WriteLine($"  -> To do: most left first: {byTodo} ({Order(OverviewSort.Todo)})");
        Console.WriteLine($"  -> Energy: most energy first: {byEnergy} ({Order(OverviewSort.Energy)})");
        bool byShugo = Order(OverviewSort.Shugo) == "BADC"; // Shugo left: B 4, A 3, D 1, C 0
        bool byTasks = Order(OverviewSort.Tasks) == "ABCD"; // tasks left: A 3, B 3, C 0, D 0 -> ties in priority order: A (810) before B, C (840) before D (unknown)
        Console.WriteLine($"  -> a column (Shugo, Tasks): the most first, ties in priority order: {byShugo} ({Order(OverviewSort.Shugo)}) {byTasks} ({Order(OverviewSort.Tasks)})");
        return todo && priority && byTodo && byEnergy && byShugo && byTasks;
    }
}
