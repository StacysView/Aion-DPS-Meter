using AionDPS.Aion2.Protocol;

namespace AionDPS.Combat;

/// <summary>The "Defiance" (Dissipation de choc) heal of exactly 100,000 is a placeholder, not a heal (Stacy, 2026-11-02): it must not swell the healing bar.</summary>
public static class SelfCheckPlaceholderHeal
{
    public static bool Run()
    {
        Console.WriteLine("[selftest] Placeholder heal of the break-free skill:");
        const int Defiance = 11260240;
        bool ok = Aion2SkillNames.IsPlaceholderHeal(Defiance, 100_000) && !Aion2SkillNames.IsPlaceholderHeal(Defiance, 8_677)
            && !Aion2SkillNames.IsPlaceholderHeal(17160027, 100_000) // a real heal skill of exactly 100,000 stays
            && Aion2SkillNames.IsPlaceholderHeal(17160027, 20_000) && !Aion2SkillNames.IsPlaceholderHeal(17160046, 8_613) // Benevolence: the flat 20,000 goes, its real ticks stay
            && Aion2SkillNames.IsPlaceholderHeal(18170020, 100_000) && !Aion2SkillNames.IsPlaceholderHeal(18170020, 3_324); // Healing Touch (Chanter): the flat 100,000 goes, the real heal next to it stays
        Console.WriteLine($"  -> Defiance with 100,000 is dropped, with a real amount or another skill it is kept: {ok}");
        return ok;
    }
}
