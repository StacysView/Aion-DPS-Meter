using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AionDPS.Aion2;
using AionDPS.Aion2.Protocol;

namespace AionDPS.Ui;

/// <summary>One skill a boss is winding up, as the bar shows it: the skill's name (its client text in the game language,
/// or what it paints on the floor when it has none), who casts it, whom it is aimed at, and how far the cast has come.
/// <see cref="Generic"/>: the skill has no name of its own ("Attack"), so the caster leads and the skill sits below.</summary>
public sealed record CastRowData(string Skill, string Caster, string Target, bool AtYou, double ElapsedMs, int CastMs, bool Generic, bool Sample = false, bool Mechanic = false, string? Speech = null, string? Cell = null);

/// <summary>
/// The boss cast bar's rows from what the windup frames said (<see cref="Aion2BossCasts"/>): no window, so the self-test
/// runs it. SkeeveTV's cast bar (Aion-DPS-Meter, MIT): only bosses and elite monsters (a boss of the catalog, or a monster
/// of 500,000 hit points or more), a player's windup never; the skill in the game language (0.45.2), the target behind it
/// (0.46.1), a plain "Attack" named by its floor shape (1.1.0). Upstream's learning of areas, landing times and lethal hits
/// is not ported.
/// </summary>
public static class BossCastBarData
{
    /// <summary>A cast stays on the bar this long after it ended (its damage is about to land).</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMilliseconds(700);

    /// <summary>A monster this tough counts as a boss even when the catalog does not list it (SkeeveTV's threshold).</summary>
    public const long EliteHitPoints = 500_000;

    public const int MaxRows = 3;

    /// <summary>Developer mode with its Bingo option: the Bingo's row names the safe cell and the grid is drawn under the bar.</summary>
    public static bool ShowBingoCell { get; set; }

    public static IReadOnlyList<CastRowData> Build(Aion2EntityDirectory dir, DateTime now, string language)
    {
        var loc = LocalizationManager.Instance;
        int local = dir.LocalPlayerId >= 0 ? dir.LocalPlayerId : dir.InferLocalPlayer() ?? -1;
        var scored = new List<(int Score, DateTime End, CastRowData Row)>();
        foreach (CastNotice cast in dir.Casts.Running(now, Landing))
        {
            // Ludra's Bingo is wound up by another entity than Ludra (2026-11-20: 37413 while Ludra was 33714), not a boss of its own
            bool bingo = cast.SkillId is LudraBingo or LudraBingo2 or 1803010;
            if (cast.Actor == local || dir.IsKnownPlayer(cast.Actor) || (!bingo && !IsBoss(dir, cast.Actor)))
            {
                continue; // a player's windup is no boss attack, an ordinary monster's is not shown
            }

            if (cast.SkillId == BakarmaLine)
            {
                continue; // neither said nor written, not even as a plain "Attack in a line" (Stacy, 2026-12-25)
            }

            if (!bingo && cast.SkillId / 1000 == 1803)
            {
                _ludraBoss = cast.Actor;
            }

            // shown when it lands, not when it is wound up (Stacy, 2026-12-13): from its window's start to its end
            DateTime shownFrom = cast.Start, shownTo = cast.SkillId is LudraBingo or LudraBingo2 ? cast.End + BingoTail : cast.End + Grace;
            if (LandsLater.TryGetValue(cast.SkillId, out var window))
            {
                shownFrom = cast.Start + window.From;
                shownTo = cast.Start + window.To;
            }

            if (now < shownFrom.AddMilliseconds(-500) || now > shownTo)
            {
                continue;
            }

            bool atYou = local >= 0 && cast.Target == local;
            string target = atYou ? loc["Combat.You"]
                : cast.Target <= 0 || cast.Target == cast.Actor ? loc["Combat.AllAround"]
                : NameOf(dir, cast.Target, language) ?? LocalizationManager.Instance["Combat.SomePlayer"];
            string skill = SkillText(cast.SkillId, out bool generic);
            string? speech = null;
            if (atYou && cast.SkillId is BalkanBlue or BalkanRed)
            {
                // the charge aims at one player: say it when it is you (Stacy, 2026-12-19)
                skill = loc[cast.SkillId == BalkanBlue ? "Combat.Mechanic.BalBlueYou" : "Combat.Mechanic.BalRedYou"];
            }

            if (cast.SkillId == DurvatiRain && now - cast.Start >= TimeSpan.FromSeconds(8.5))
            {
                // the 4 waves are over: straight to the boss, the ring (1604335) comes 1.7 s later (Stacy, 2026-12-23: « va au cac, c'est juste après la pluie »)
                if (dir.Casts.Running(now, Landing).Any(c => c.SkillId == DurvatiRing && c.Actor == cast.Actor && c.Start > cast.Start))
                {
                    continue; // the ring's own row says it from now on
                }

                skill = loc["Combat.Mechanic.DraMelee"];
            }

            if (PoisonOver(cast.SkillId) is { } over && now - cast.Start >= over)
            {
                skill = loc["Combat.Mechanic.DraSafe"]; // the row turns into it, said aloud
            }

            if (atYou && cast.SkillId == DramataLink)
            {
                skill = loc["Combat.Mechanic.DraLinkYou"];
            }

            if (cast.SkillId is SpinClockwise or SpinCounter && now - cast.Start >= TimeSpan.FromSeconds(6.8))
            {
                // the first beams are over, the ones going the other way come 1.1 s later: the row turns into the other side, said aloud
                skill = loc[cast.SkillId == SpinClockwise ? "Combat.Mechanic.S2BackRight" : "Combat.Mechanic.S2BackLeft"];
            }

            if (cast.SkillId == BalkanJump && now - cast.Start >= TimeSpan.FromSeconds(3))
            {
                // after the jump (lands at +2.5 s) comes the inner circle (1804050 at +5.2 s, no windup of its own): the row turns into it, said aloud
                skill = loc["Combat.Mechanic.BalInner"];
            }
            else if (atYou && cast.SkillId == BalkanJump)
            {
                skill = loc["Combat.Mechanic.BalJumpYou"]; // only « sur toi », never the others' names (Stacy, 2026-12-19)
            }

            if (cast.SkillId == BakarmaSpread)
            {
                // the boss aims at one player who must be left alone (capture 2026-12-19 23:17, note « éloigner du mec ciblé » 3.7 s after it)
                string? aimed = atYou || cast.Target <= 0 || cast.Target == cast.Actor ? null : NameOf(dir, cast.Target, language);
                skill = atYou ? loc["Combat.Mechanic.BakSpreadYou"] : aimed is not null ? string.Format(loc["Combat.SpreadFrom"], aimed) : skill;
                if (aimed is not null)
                {
                    speech = loc["Combat.Mechanic.BakSpread"]; // the name changes every time: the recording says « Éloigne-toi »
                }
            }

            string? cell = null;
            if (cast.SkillId is LudraBingo or LudraBingo2)
            {
                // Bingo (16 s): "safe to get out" 3 s before its hits end, about 3 s after the cast (hits to +19 s in the captures of 2026-11-19):
                // 1 s before the cast's end (Stacy, 2026-12-21: « il arrive à 5 secondes au lieu de 3 »; it was 3 s before the cast's end), shown until
                // the hits are over; after it, the boss goes north for phase 2
                if (cast.DurationMs - (now - cast.Start).TotalMilliseconds <= 1000)
                {
                    skill = loc["Combat.Mechanic.LudraSafe"];
                }

                if (ShowBingoCell && Aion2BingoCells.SafeCellFor(cast.Start) is { } safeCell)
                {
                    cell = safeCell; // the safe cell, from the spawns (Aion2BingoCells)
                    target = string.Format(loc["Combat.Mechanic.LudraBingoCell"], safeCell); // the skill's text stays, its recording is found by it
                }

                if (cast.SkillId == LudraBingo)
                {
                    _ludraBingoEnd = cast.End; // the second Bingo of a fight opens no walk north
                }
            }
            else if (cast.Actor == _ludraBoss && cast.SkillId / 10 is >= 180328 and <= 180339)
            {
                _ludraBingoEnd = DateTime.MinValue; // phase 2 has begun: no more "boss goes north"
            }

            int caster = bingo && _ludraBoss != 0 ? _ludraBoss : cast.Actor;
            bool late = shownFrom != cast.Start;
            var row = new CastRowData(skill, NameOf(dir, caster, language) ?? LocalizationManager.Instance["Combat.Sample.Boss"], target, atYou,
                Math.Max(0, (now - shownFrom).TotalMilliseconds), late ? (int)(shownTo - shownFrom).TotalMilliseconds : cast.DurationMs, generic,
                Mechanic: MechanicKey(cast.SkillId) is not null || cast.SkillId is LudraBingo or LudraBingo2, Speech: speech, Cell: cell);
            // the Bingo always shows: the short casts repeated inside it (1803012, 21 in 16 s) end sooner and used to push it off the 3 rows
            // (Stacy, 2026-12-13: « OK pour sortir », je l'ai pas vu)
            int score = cast.SkillId is LudraBingo or LudraBingo2 ? 300 : (atYou ? 200 : 0) + (dir.BossNpcIdOf(cast.Actor) is not null ? 40 : 0);
            scored.Add((score, late ? shownTo : cast.End, row));
        }

        // Between the Bingo and the first skill of phase 2 (about 30 s of pause), Ludra goes north: said on a row of its own (Stacy, 2026-12-13)
        // only the second half of the pause: before, it is far too early (Stacy, 2026-12-13)
        DateTime northFrom = _ludraBingoEnd + NorthFor / 2;
        if (_ludraBingoEnd > DateTime.MinValue && now > northFrom && now < _ludraBingoEnd + NorthFor)
        {
            var north = new CastRowData(loc["Combat.Mechanic.LudraNorth"], NameOf(dir, _ludraBoss, language) ?? loc["Combat.Sample.Boss"], loc["Combat.AllAround"], false,
                (now - northFrom).TotalMilliseconds, (int)(NorthFor / 2).TotalMilliseconds, false, Mechanic: true);
            scored.Add((300, _ludraBingoEnd + NorthFor, north));
        }

        return scored.OrderByDescending(s => s.Score).ThenBy(s => s.End).Take(MaxRows).OrderBy(s => s.End).Select(s => s.Row).ToList();
    }

    // Ludra de perpétuité's phase change at 55-59 %: Fulguration violette (1803010, 1.7 s) then the Bingo itself (1803011, 16 s), then about
    // 35 s of pause in which the boss goes north, then phase 2, opened by Zikel (skills 180328x to 180339x; captures of 2026-11-17 and 2026-11-20).
    private const int LudraBingo = 1803011;
    /// <summary>The second Bingo of a fight (about 23 %): its own skill, no 1803010 before it.</summary>
    private const int LudraBingo2 = 1803041;

    /// <summary>Mechanics of Dying Dramata's Nest without a windup, ids of our own (Aion2FrameDecoder.NoteDramataEffect).</summary>
    public const int BakarmaLine = 1804280;
    public const int DramataLink = 99160501, DramataHatch = 99160401;
    private static readonly TimeSpan BingoTail = TimeSpan.FromSeconds(2.5); // the Bingo's hits go on up to 3 s after its cast
    /// <summary>From when Durvati's poison is gone and the pillar can be left (Stacy, 2026-12-25: « il y a un moment où c'est safe »). The floor is an entity of the game:
    /// over 33 casts of 23 to 25 December it appears at +7.0 to +7.1 s and is gone at +10.5 to +10.7 s (1805110); 1805120 puts a second one down at +8.9 s, gone at
    /// +13.0 s at the latest, its last hit at +12.98 s. The boss begins nothing else before +12.5 s and +15.4 s. 0.3 s are added.</summary>
    private static TimeSpan? PoisonOver(int skillId) => skillId switch { 1805110 => TimeSpan.FromSeconds(11), 1805120 => TimeSpan.FromSeconds(13.3), _ => null };

    private const int DurvatiRain = 1604230, DurvatiRing = 1604335;
    private const int BalkanBlue = 1804070, BalkanRed = 1804080, BalkanJump = 1804010;
    /// <summary>The spin of the Transcendence second boss: its beams go clockwise first (seen from above: to your left when you face the boss), or the other way.</summary>
    private const int SpinClockwise = 1804870, SpinCounter = 1804860;
    private const int BakarmaSpread = 1804300; // Bakarma tourmenté: move away from the player it aims at (not 1804274, a cleave)
    private static readonly TimeSpan NorthFor = TimeSpan.FromSeconds(35); // 34 s from the Bingo's end to Zikel on 2026-11-20
    private static DateTime _ludraBingoEnd = DateTime.MinValue;
    private static int _ludraBoss;

    /// <summary>A cast is looked at this long after it ended, for the skills of <see cref="LandsLater"/>.</summary>
    private static readonly TimeSpan Landing = TimeSpan.FromSeconds(12);

    /// <summary>
    /// Skills whose effect comes well after the windup, shown for that moment instead (Stacy, 2026-12-13: « les météores, c'est annoncé quand il saute
    /// alors qu'ils apparaissent quand il atterrit », the waves too early as well). From the hits of the captures of 2026-11-20: the meteors (1803225, 1.5 s
    /// windup) hit 5.6 s after it began; the wave (1803140) hits as 1803155 6.3 to 7.1 s after.
    /// </summary>
    private static readonly Dictionary<int, (TimeSpan From, TimeSpan To)> LandsLater = new()
    {
        [1803225] = (TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(6.5)),
        [1803220] = (TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(6.5)), // the first of the two meteor showers, same landing
        // the orbs (1803201, cast by the orbs themselves) appear 3.3 s after Ludra's windup 1803200, which came 5.4 s after the meteors and was
        // said on top of them: said when they appear (Stacy, 2026-12-21: « les tornades, elles sont pas call »: they are orbs)
        [1803200] = (TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(5.5)),
        [1803140] = (TimeSpan.FromSeconds(4.5), TimeSpan.FromSeconds(7.5)),
        [1803310] = (TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(4.5)), // phase 2's wave hits as 1803315, 3 to 4.3 s after
        [1803610] = (TimeSpan.Zero, TimeSpan.FromSeconds(10)), // purple zones: 3 s windup, then hits from +6 s to +15 s (capture 2026-12-16 20:33)
        // the 18048xx boss (capture 2026-12-17 11:32, Stacy: « le diamant c'est pas du tout bon »): shown until it really lands
        [1804890] = (TimeSpan.Zero, TimeSpan.FromSeconds(4)), // diamond: 2.5 s windup, hits 3.5 s after it began
        [1804893] = (TimeSpan.Zero, TimeSpan.FromSeconds(4)), // the same diamond under another id (11:42:10)
        // the spin, then the other way: six beams 60 degrees apart from +1.9 s, 27 degrees a second, hits to +6.85 s; the reverse ones from +7.9 to +10.8 s
        [SpinClockwise] = (TimeSpan.Zero, TimeSpan.FromSeconds(10.8)),
        [SpinCounter] = (TimeSpan.Zero, TimeSpan.FromSeconds(10.8)),
        [1804850] = (TimeSpan.Zero, TimeSpan.FromSeconds(8)), // 5 Draupnir: 1 s windup, the waves land from +1.8 s to +7.7 s
        // Balkan solennel and Bakarma tourmenté (capture 2026-12-18 21:45, mechanic notes of 2026-12-19 01:51-01:57): shown until the last hit
        [1804210] = (TimeSpan.Zero, TimeSpan.FromSeconds(4)), // soak: 1.8 s windup, hits at +2.6 s then 1804212 at +3.5 s
        [1804240] = (TimeSpan.Zero, TimeSpan.FromSeconds(9)), // pizza: 4 s windup, hits from +5.2 to +8.5 s
        [1804241] = (TimeSpan.Zero, TimeSpan.FromSeconds(9)),
        [1804010] = (TimeSpan.Zero, TimeSpan.FromSeconds(5.5)), // Balkan's jump: 1.3 s windup on one player, lands at +2.5 s; the inner circle (1804050) at +5.2 s
        [1804030] = (TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(6)), // Balkan's cleave on the tank: only its inner circle (1804050 at +5.7 s) is shown
        [1804060] = (TimeSpan.Zero, TimeSpan.FromSeconds(7.5)), // Balkan's two circles: hits at +2.5 and +4.2 s, waves (1804066) until +7.4 s
        [1804270] = (TimeSpan.Zero, TimeSpan.FromSeconds(4.2)), // Bakarma's cleave: the boss winds up 1 s on the tank, a copy's 1804272 lands at +3.3 to +4 s
        [1804271] = (TimeSpan.Zero, TimeSpan.FromSeconds(4.2)),
        [1804273] = (TimeSpan.Zero, TimeSpan.FromSeconds(4.2)),
        [1804274] = (TimeSpan.Zero, TimeSpan.FromSeconds(4.2)),
        [1804300] = (TimeSpan.Zero, TimeSpan.FromSeconds(3.5)), // move away from the aimed player: 1.3 s windup, lands at +2.9 s
        [1804260] = (TimeSpan.Zero, TimeSpan.FromSeconds(3.5)), // front spin: hits from +2 to +3.4 s
        [1804290] = (TimeSpan.Zero, TimeSpan.FromSeconds(5)), // gather zone: goes off at +3.6 to +4.9 s (1804293, 1804294, 1804291)
        // Durvati décomposée (Dying Dramata's Nest, hard, 2026-12-23 14:18-14:21)
        [1604230] = (TimeSpan.Zero, TimeSpan.FromSeconds(10.6)), // poison rain: 3.3 s windup, 4 waves of 5 zones, hits from +5.8 to +8.5 s, then « go to melee » until 1604335 (+10.2 s)
        [1604190] = (TimeSpan.Zero, TimeSpan.FromSeconds(7)), // breath to the front, three times: 2.2 s windup, hits at +2.7, +4.7 and +6.7 s
        // the turning breath: 1.5 s windup, then it leaves the front and sweeps one side (1805126) or the other (1805125): hits from +3 to +6 s, further round each time
        [1805125] = (TimeSpan.Zero, TimeSpan.FromSeconds(7)),
        [1805126] = (TimeSpan.Zero, TimeSpan.FromSeconds(7)),
        [1604090] = (TimeSpan.Zero, TimeSpan.FromSeconds(2)), // tail: 0.9 s windup, hits at +1.2 s
        [1604150] = (TimeSpan.Zero, TimeSpan.FromSeconds(6.5)), // double charge: hits at +2 s, the second (1604180, 4.6 s later) at +6.5 s
        [1805110] = (TimeSpan.Zero, TimeSpan.FromSeconds(13)), // poison land: 4 s windup, the floor hits from +7.1 s, then « safe » (PoisonOver)
        [1805120] = (TimeSpan.Zero, TimeSpan.FromSeconds(15.3)), // the same with a second floor behind the first
        [1604330] = (TimeSpan.Zero, TimeSpan.FromSeconds(7.5)), // the adds: out of the eggs at +7.6 s
        [1604140] = (TimeSpan.Zero, TimeSpan.FromSeconds(4.5)), // Draupnir: the waves hit from +2.9 to +4.4 s
        [1604335] = (TimeSpan.Zero, TimeSpan.FromSeconds(4.5)), // the ring that always follows the rain by 10.3 s (4 of 4): stay in melee
        [1606200] = (TimeSpan.Zero, TimeSpan.FromSeconds(6)), // Nasium's blades: hits from +1.7 s on, for 13 s; shorter, as it can come again after 10 s

    };


    /// <summary>A boss of the catalog (under the NPC id the entity has now: ids are handed out again), or a monster of
    /// <see cref="EliteHitPoints"/> or more.</summary>
    public static bool IsBoss(Aion2EntityDirectory dir, int entity) =>
        (dir.BossNpcIdOf(entity) is int boss && (dir.NpcIdOf(entity) ?? boss) == boss)
        || (dir.NpcIdOf(entity) is int cloneOf && Aion2BossCatalog.IsBossNamed(cloneOf)) || (dir.HitPoints.HighestSeen(entity) ?? 0) >= EliteHitPoints;

    /// <summary>The skill's client text in the UI language; a skill without one ("Attack") says what it paints on the floor
    /// ("Attack to the front"), else "Attack" - never a bare number.</summary>
    public static string SkillText(int skillId, out bool generic)
    {
        if (MechanicKey(skillId) is string mechanic)
        {
            generic = false;
            return LocalizationManager.Instance[mechanic];
        }

        generic = Aion2SkillNames.IsGeneric(skillId);
        if (generic && Aion2SkillShapes.KindOf(skillId) is { } shape)
        {
            return LocalizationManager.Instance["Combat.Shape." + shape];
        }

        string text = Aion2SkillNames.DisplayOf(skillId);
        return text.Length == 0 || text.All(char.IsDigit) ? Aion2SkillNames.Display("Attack") : text;
    }

    /// <summary>
    /// The game calls almost every attack of Ketu "Attack"; the mechanics players have to react to get a name of their own (Stacy, 2026-11-10, after the Ludra
    /// recording: windup 1801830, 2.1 s, then one or two "Ketu's Scythe" appear 3.6 s later). Ludra capture of 2026-11-10 13:48: windup 1801940 (2 s) puts down
    /// exactly two entities 4 s later (NPC 2920668, each aimed at a 2920669 put down with it) - the two orbs, as there are only two (Stacy); the adds phase comes
    /// once: Ketu cannot be hit from 13:48:57 to 13:49:35, the Evil Spirits (2920674/2920675) come at 13:49:00 and Ketu winds up Abyssal Gaze for 20 s (1801969,
    /// 13:49:06). Windup 1801950 (1.2 s, every 40 to 60 s, 14 small entities 2920676 that blow up a second later) is not named until it is known what it is.
    /// Normal difficulty; Abyssal Gaze by its ids (its family holds plain attacks too), the others by family (the last digit is the variant).
    /// </summary>
    public static string? MechanicKey(int skillId) => skillId switch
    {
        1801962 or 1801966 or 1801969 => "Combat.Mechanic.KetuAdds",
        // the new raid's boss (the skill ids come from the captures where Stacy named each mechanic aloud, 2026-11-27/28)
        1803770 => "Combat.Mechanic.RaidFirst",
        1803820 => "Combat.Mechanic.RaidPuddle",
        1803725 => "Combat.Mechanic.RaidGrab",
        1803860 => "Combat.Mechanic.RaidBombRoll",
        1805730 => "Combat.Mechanic.RaidNoLook",
        1805700 => "Combat.Mechanic.RaidChains",
        1803776 => "Combat.Mechanic.RaidBomb",
        // Ludra de perpétuité, named aloud by Stacy (mechanic notes of 2026-12-13): the marked area, the attack to the front, the phase change, phase 2's line
        // (by exact id: 1803012, 2.75 s, comes again and again inside the Bingo, 1803396 sixteen times after Zikel - captures of 2026-11-20)
        1803250 => "Combat.Mechanic.LudraDodge",
        1803120 => "Combat.Mechanic.LudraSpit",
        1803230 => "Combat.Mechanic.LudraGetOut", // the attack 5.4 s after the second fire spit of a pair: that is when to get out (Stacy, 2026-12-13)
        1803010 or LudraBingo or LudraBingo2 => "Combat.Mechanic.LudraBingo",
        1803390 => "Combat.Mechanic.LudraZikel",
        1803225 => "Combat.Mechanic.LudraMeteors", // said three times (2026-12-13, 00:41-00:43)
        // the first meteor shower: 1803220 always comes 5.5 s before 1803225 (6 captures of 2026-11-17 to 11-20), hits +5.9 s after its windup
        // (Stacy, 2026-12-21: « les météores ne sont call qu'une fois alors qu'il le fait quasiment toujours 2 fois »)
        1803220 => "Combat.Mechanic.LudraMeteors",
        1803140 or 1803310 => "Combat.Mechanic.LudraWave", // 1803310: the wave of phase 2 (« la vague 3 secondes », 2026-12-13)
        1803160 => "Combat.Mechanic.LudraCross", // "croix", three times
        // phase 2 (2026-12-13, 00:49-00:51): the laser twice right to left under 1803290; 1803280 comes in its place in other tries, taken for the other way
        1803290 => "Combat.Mechanic.LudraLaserRightLeft",
        1803280 => "Combat.Mechanic.LudraLaserLeftRight",
        1803370 => "Combat.Mechanic.LudraPizza",
        1803360 => "Combat.Mechanic.LudraOrbs",
        1803200 => "Combat.Mechanic.LudraOrbs", // orbs, not tornadoes (Stacy, 2026-12-27)
        1803400 => "Combat.Mechanic.LudraColor", // « couleur », a new attack of phase 2 (Stacy, 2026-12-13); twice a fight, 2.5 s
        // the three bosses of the season 2 Transcendence, named aloud by Stacy (mechanic notes of 2026-12-16, sorted by him; no capture of these fights yet,
        // so shown during the windup). The last boss: the blue Draupnir comes twice in a row ("double vague" on 1803550), the purple one once (1803560).
        1803550 => "Combat.Mechanic.S2DraupnirBlue",
        1803560 => "Combat.Mechanic.S2DraupnirPurple",
        // Stacy, 2026-12-16 evening (capture 20:33): 1803650 comes every rotation and ticks every 2 s - the spin, not the crystal; the crystal
        // (1803510, once at the start) is not shown (Stacy: « ça sert à rien »). 1803511 is only the windup shared by two different mechanics, so it stays unnamed: what follows it names
        // them (1803570/1803571, 4 s: up in the air and jump; 1803610, 3 s then hits for ~9 s: the purple zones, turn with the boss).
        1803650 => "Combat.Mechanic.S2Spin",
        1803540 => "Combat.Mechanic.RaidPuddle",
        1803655 => "Combat.Mechanic.S2Bubble",
        1803570 or 1803571 => "Combat.Mechanic.S2Jump", // « Bumper », plus simple (Stacy, 2026-12-17)
        1803610 => "Combat.Mechanic.S2PurpleTurn", // the spin with souls to pick up, same way all along (Stacy, 2026-12-17)
        1803600 => "Combat.Mechanic.S2Souls", // « âme », said 3.7 s after this 1 s windup (capture 2026-12-17 11:32, 11:47:50)
        // the 18048xx boss, named again by Stacy (capture and mechanic notes of 2026-12-17 11:39-11:43): the same mechanic was called « esquive » and « dodge »
        1804830 => "Combat.Mechanic.S2Dodge",
        1804890 or 1804893 => "Combat.Mechanic.S2Diamond",
        // the spin that turns the other way at the end and spins again: the id says which way first, so the side to run to, facing the boss
        SpinClockwise => "Combat.Mechanic.S2SpinLeft",
        SpinCounter => "Combat.Mechanic.S2SpinRight",
        1804850 => "Combat.Mechanic.S2FiveDraupnir",
        1804810 => "Combat.Mechanic.S2DoubleLine",
        // the 18046xx boss: inside then outside (1804620 hits at +1.9 s, then 1804621 at +3.7 s), the wall, the donuts
        1804620 => "Combat.Mechanic.S2InOut",
        1804680 => "Combat.Mechanic.S2Wall",
        1804660 => "Combat.Mechanic.S2Donut",
        // Balkan solennel (actor of 2321303): the poles phase (1804100), then 4 charges, each blue (1804070, hits as 1804090) or red (1804080, hits
        // as 1804095), in any order (capture 2026-12-18 21:45: blue, red, red, blue; Stacy: « il alterne pas forcément »)
        1804100 => "Combat.Mechanic.BalPoles",
        1804010 => "Combat.Mechanic.BalJump",
        // the inner circle (« cac pas safe et extérieur pas safe », once called the purple zone) is 1804050, which has no windup: it always follows the
        // jump (+5.2 s) and the cleave on the tank (+5.7 s) — 7 of 7 in the captures of 2026-12-18 and 19 (Stacy's notes, 2026-12-20 00:01)
        1804030 => "Combat.Mechanic.BalInner", // capture 2026-12-19 23:17: « attaque sautée » noted twice on it
        1804060 => "Combat.Mechanic.BalCircles", // « 2 attaques en cercle, une petite au cac et la même en plus grande », noted 4 times on it
        1804070 => "Combat.Mechanic.BalBlue",
        1804080 => "Combat.Mechanic.BalRed",
        // 1804030 is Balkan's cleave on the tank (3 hits): the cleave itself is not said (Stacy, 2026-12-19: « pas super utile », not to mix it up
        // with Bakarma's), only the inner circle that follows it. Bakarma tourmenté (2321301): the green zone (1804350) stays out (« trop de trucs
        // bizarres », 2026-12-19); the cleave and the unsoak were set again from the 23:17 capture.
        1804240 => "Combat.Mechanic.BakPizzaRight", // kept: « c'était super » (Stacy, 2026-12-19 evening)
        1804241 => "Combat.Mechanic.BakPizzaLeft",
        1804210 => "Combat.Mechanic.BakSoak",
        // the cleave: Stacy's 7 « CLEAVE » notes (2026-12-19 23:21-23:25) all fall on a copy's 1804272, which always follows one of these 4 boss windups
        // by 2.3 s: said from the boss's windup, every time
        1804270 or 1804271 or 1804273 or 1804274 => "Combat.Mechanic.BakCleave",
        1804300 => "Combat.Mechanic.BakSpread",
        1804260 => "Combat.Mechanic.BakSpin",
        1804290 => "Combat.Mechanic.BakGather",
        // Dying Dramata's Nest (23 December 2026), Stacy's own words and voice notes of that day: Durvati's attacks, then the three
        // mechanics without a windup (Aion2FrameDecoder.NoteDramataEffect / NoteDramataSpawn)
        1604230 => "Combat.Mechanic.DraRain",
        // Stacy, 2026-12-25: 1604190 is « le souffle devant, 3 fois », the turning one is another attack. From 5 recordings of 23 to 25 December: where the players who
        // were hit stood, seen from the boss: 1604190 ahead; 1805125 / 1805126 ahead first, then 54 and 107 degrees round; 1604090 never ahead (32 hits, all 90 degrees or more round)
        1604190 => "Combat.Mechanic.DraFront",
        1805125 or 1805126 => "Combat.Mechanic.DraBreath",
        1604090 => "Combat.Mechanic.DraTail",
        1604150 => "Combat.Mechanic.DraCharge", // asked again by Stacy on 2026-12-25; not 1604180, its second half
        1805110 or 1805120 => "Combat.Mechanic.DraPillar",
        1604330 => "Combat.Mechanic.DraEggs",
        1604140 => "Combat.Mechanic.LudraWave",
        1604335 => "Combat.Mechanic.DraMelee",
        // no call for the combo of three (1607160): a plain attack (Stacy, 2026-12-23)
        1606200 => "Combat.Mechanic.DraBlade", // « Blade, go to pillar », 5 notes
        DramataHatch => "Combat.Mechanic.DraHatch",
        DramataLink => "Combat.Mechanic.DraLink",
        _ => (skillId / 10) switch
        {
            180183 => "Combat.Mechanic.KetuScythes",
            180194 => "Combat.Mechanic.KetuOrbs",
            _ => null,
        },
    };

    /// <summary>A player's name, a monster's in the game language (its NPC id), a boss's from the catalog; null when none is
    /// known yet (the bar then says "Boss" or "un joueur" rather than "#46870" or "Player #15274": a field boss already up when
    /// the meter started, a player not named yet - Stacy, 2026-10-19).</summary>
    public static string? NameOf(Aion2EntityDirectory dir, int id, string language)
    {
        if (!dir.IsKnownPlayer(id) && dir.NpcIdOf(id) is int npc && Aion2Npcs.NameOf(npc, language) is { Length: > 0 } monster)
        {
            return monster;
        }

        string? name = dir.NameFor(id);
        return name is null || name.StartsWith("Player #", StringComparison.Ordinal) ? null : name;
    }
}

/// <summary>The boss cast bar's rows: up to three, each a skill being cast with its name in bold, its target in yellow
/// behind it, the caster below and a bar that fills up to the hit. A cast aimed at the local player has a red frame and
/// a red bar (SkeeveTV's 0.46.1/0.47.0 look, MIT; drawn in the compact overlay's dark style).</summary>
public sealed class BossCastView : StackPanel
{
    internal static readonly Brush Text = PetLook.Frozen(Color.FromRgb(0xEE, 0xF2, 0xF6));
    internal static readonly Brush Muted = PetLook.Frozen(Color.FromRgb(0x8F, 0xA3, 0xB3));
    internal static readonly Brush Yellow = PetLook.Frozen(Color.FromRgb(0xF5, 0xC8, 0x4C));
    internal static readonly Brush Red = PetLook.Frozen(Color.FromRgb(0xFF, 0x4D, 0x5E));
    internal static readonly Brush Track = PetLook.Frozen(Color.FromRgb(0x24, 0x30, 0x3C));
    internal static readonly Brush RowBack = PetLook.Frozen(Color.FromArgb(0x55, 0x0B, 0x10, 0x16));
    internal static readonly Brush RowFrame = PetLook.Frozen(Color.FromRgb(0x2A, 0x38, 0x46));
    internal static readonly Brush RedBack = PetLook.Frozen(Color.FromArgb(0x38, 0xFF, 0x4D, 0x5E));

    private readonly List<CastRow> _views = new();

    /// <summary>The rows shown (read by the self-test and the preview).</summary>
    public IReadOnlyList<CastRowData> Shown { get; private set; } = [];

    public void Show(IReadOnlyList<CastRowData> rows)
    {
        while (_views.Count < rows.Count)
        {
            var view = new CastRow();
            _views.Add(view);
            Children.Add(view);
        }

        for (int i = 0; i < _views.Count; i++)
        {
            if (i < rows.Count)
            {
                _views[i].Update(rows[i], double.IsFinite(Width) ? Math.Max(110, (Width - 70) * 0.62) : 190);
                _views[i].Visibility = Visibility.Visible;
                _views[i].Margin = new Thickness(0, i == 0 ? 0 : 4, 0, 0);
            }
            else
            {
                _views[i].Visibility = Visibility.Collapsed;
            }
        }

        Shown = rows;
    }

    private sealed class CastRow : Border
    {
        private readonly TextBlock _lead = new() { FontSize = 13.5, FontWeight = FontWeights.Bold, Foreground = Text, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _target = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Yellow, Margin = new Thickness(7, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _below = new() { FontSize = 11, Foreground = Muted, Margin = new Thickness(0, 1, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _time = new() { FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Text, MinWidth = 36, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        private readonly Border _fill = new() { CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Stretch, RenderTransformOrigin = new Point(0, 0.5), RenderTransform = new ScaleTransform(0, 1) };

        private readonly Grid _bar = new() { Height = 5, Margin = new Thickness(0, 5, 0, 0) };

        public CastRow()
        {
            Padding = new Thickness(8, 5, 8, 6);
            CornerRadius = new CornerRadius(6);
            BorderThickness = new Thickness(1);

            // skill (bold) and target (yellow) on one line, the trimmed skill first; the caster below
            var names = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(_lead, Dock.Left);
            names.Children.Add(_lead);
            names.Children.Add(_target);
            var text = new StackPanel();
            text.Children.Add(names);
            text.Children.Add(_below);

            var top = new DockPanel();
            DockPanel.SetDock(_time, Dock.Right);
            top.Children.Add(_time);
            top.Children.Add(text);

            _bar.Children.Add(new Border { Background = Track, CornerRadius = new CornerRadius(2) });
            _bar.Children.Add(_fill);

            var stack = new StackPanel();
            stack.Children.Add(top);
            stack.Children.Add(_bar);
            Child = stack;
        }

        public void Update(CastRowData row, double leadWidth)
        {
            // a skill with a name of its own leads with the caster below; a plain "Attack" (or its floor shape) gives the lead to the caster
            _lead.Text = row.Generic ? row.Caster : row.Skill;
            _below.Text = row.Generic ? row.Skill : row.Caster;
            _target.Text = "→ " + row.Target;
            _lead.MaxWidth = leadWidth; // the target keeps room behind a long skill name
            BorderBrush = row.AtYou ? Red : RowFrame;
            Background = row.AtYou ? RedBack : RowBack;
            _fill.Background = row.AtYou ? Red : Yellow;

            double cast = Math.Max(1, row.CastMs);
            ((ScaleTransform)_fill.RenderTransform).ScaleX = Math.Clamp(row.ElapsedMs / cast, 0, 1);
            double left = Math.Round(Math.Max(0, cast - row.ElapsedMs) / 1000.0, 1);
            _time.Text = left.ToString("0.0", CultureInfo.CurrentCulture);
            _time.Foreground = left < 0.5 ? Red : Text; // the last moments in red, as the number reads
            // the sample row (unlocked, to place the bar) has no time nor bar: they only mean something on a real cast
            _time.Visibility = row.Sample ? Visibility.Collapsed : Visibility.Visible;
            _bar.Visibility = row.Sample ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}

/// <summary>Which mechanics are to be said aloud (Stacy, 2026-12-17): each named one once, when its row appears, and again when it comes back
/// after having left the bar. Fed with the rows of every tick, empty ones included; no window, so the self-test runs it.</summary>
public sealed class MechanicCalls
{
    private HashSet<string> _shown = new();

    public IReadOnlyList<string> New(IReadOnlyList<CastRowData> rows)
    {
        List<CastRowData> named = rows.Where(r => r.Mechanic && !r.Sample).ToList();
        List<string> calls = named.Where(r => !_shown.Contains(r.Skill)).Select(r => r.Speech ?? r.Skill).ToList();
        _shown = named.Select(r => r.Skill).ToHashSet();
        return calls;
    }
}

/// <summary>
/// The boss cast bar over the game (Settings → Overlay, off by default): a small panel like the pet panels - topmost, never
/// takes the keyboard, click-through when locked, dragged and resized (its width) when unlocked, place and width saved.
/// Locked, it is on the screen only while a boss winds a skill up; unlocked, a sample row stands in so it can be placed.
/// Reads the casts every 100 ms on the UI thread. Like the pet panels nothing here may end the meter: an unforeseen error
/// closes the bar for the session (<see cref="Failed"/>). Only a local window: nothing goes to the game.
/// </summary>
public sealed class BossCastBarPanel : PetPanelWindow
{
    public const double MinBarWidth = 220, MaxBarWidth = 600, DefaultBarWidth = 320;

    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan TopGap = TimeSpan.FromSeconds(2);

    private readonly Aion2EntityDirectory _entities;
    private readonly BossCastView _view = new();
    private readonly BingoGridView _grid = new();
    private readonly DispatcherTimer _timer;
    private DateTime _lastTop = DateTime.MinValue;
    private readonly MechanicCalls _calls = new();
    private bool _placed, _hidden, _closed, _speak, _showBar = true;

    public BossCastBarPanel(Aion2EntityDirectory entities) : base("Aion DPS - boss cast bar")
    {
        _entities = entities;
        FramePadding = new Thickness(6);
        var body = new StackPanel();
        body.Children.Add(_view);
        body.Children.Add(_grid);
        Body = body;
        SetWidth(DefaultBarWidth);
        Aion2Npcs.Warm();
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Tick };
        _timer.Tick += (_, _) => Refresh();
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
        };
    }

    /// <summary>The directory this bar follows (the meter makes a new bar for a new source).</summary>
    public Aion2EntityDirectory Entities => _entities;

    public bool IsClosed => _closed;

    /// <summary>True when the bar closed itself on an unforeseen error; the meter then shows none until it restarts.</summary>
    public bool Failed { get; private set; }

    public double BarWidth { get; private set; } = DefaultBarWidth;

    /// <summary>The rows shown now (read by the preview).</summary>
    public BossCastView View => _view;

    /// <summary>Takes the settings (lock, opacity, width, the saved place the first time) and starts following the casts.</summary>
    public void Apply(MeterSettings settings)
    {
        if (_closed)
        {
            return;
        }

        _speak = settings.SpeakMechanics;
        _showBar = settings.BossCastBar;
        BossCastBarData.ShowBingoCell = settings.DevMode && settings.BingoCell;
        MechanicSpeech.Accent = settings.MechanicAccent ?? "";

        try
        {
            SetLocked(settings.BossCastBarLocked);
            SetBackgroundOpacity(settings.BossCastBarOpacity);
            SetWidth(settings.BossCastBarWidth);
            if (!_placed)
            {
                _placed = true;
                Point place = settings.BossCastBarLeft is double l && settings.BossCastBarTop is double t ? new Point(l, t) : DefaultPlace(SystemParameters.WorkArea);
                Left = place.X;
                Top = place.Y;
            }

            _timer.Start();
            Refresh();
        }
        catch (Exception e)
        {
            Fail("apply", e);
        }
    }

    /// <summary>Closes the bar for good (a closed window must not be closed again: Alt+F4 may have done it).</summary>
    public void CloseBar()
    {
        if (_closed)
        {
            return;
        }

        _timer.Stop();
        Close();
    }

    /// <summary>The meter is minimized: the bar goes with it, and comes back with it.</summary>
    public void SetHidden(bool hidden)
    {
        _hidden = hidden;
        if (_placed && !_closed)
        {
            Refresh();
        }
    }

    public void SetWidth(double width)
    {
        BarWidth = Math.Clamp(double.IsFinite(width) ? width : DefaultBarWidth, MinBarWidth, MaxBarWidth);
        _view.Width = BarWidth;
        _grid.Width = BarWidth;
    }

    /// <summary>The rows for a moment, a sample one while unlocked and nothing is cast (to place the bar).</summary>
    public IReadOnlyList<CastRowData> RowsAt(DateTime now)
    {
        IReadOnlyList<CastRowData> rows = BossCastBarData.Build(_entities, now, LocalizationManager.Instance.Language);
        if (rows.Count == 0 && !IsLocked)
        {
            var loc = LocalizationManager.Instance;
            rows = [new CastRowData(Aion2SkillNames.Display("Attack"), loc["Combat.Sample.Boss"], loc["Combat.You"], true, 900, 1500, Generic: false, Sample: true)];
        }

        return rows;
    }

    private void Refresh()
    {
        if (_closed)
        {
            return;
        }

        try
        {
            // the voice does not need the bar: said with the bar switched off or the meter minimized too (players had ticked the voice and
            // heard nothing, 2026-12-22), and asked at every tick, an empty bar included, so that the same mechanic coming back is said again
            IReadOnlyList<CastRowData> rows = RowsAt(DateTime.Now);
            foreach (string call in _calls.New(rows))
            {
                if (_speak)
                {
                    MechanicSpeech.Say(call);
                }
            }

            if (rows.Count == 0 || _hidden || !_showBar)
            {
                if (IsVisible)
                {
                    Hide();
                }

                return;
            }

            _view.Show(rows);
            _grid.Show(rows.FirstOrDefault(r => r.Cell is not null)?.Cell);
            if (!IsVisible)
            {
                Show();
            }

            if (DateTime.UtcNow - _lastTop >= TopGap)
            {
                _lastTop = DateTime.UtcNow;
                KeepOnTop(); // a borderless game can take the front back
            }
        }
        catch (Exception e)
        {
            Fail("refresh", e);
        }
    }

    private void Fail(string during, Exception e)
    {
        Failed = true;
        System.Diagnostics.Trace.WriteLine($"[boss cast bar] closed after an error in {during}: {e.GetType().Name}: {e.Message}");
        try
        {
            CloseBar();
        }
        catch (Exception)
        {
            _closed = true;
            _timer.Stop();
        }
    }

    protected override void SavePlace(double left, double top) => SaveSettings(s =>
    {
        s.BossCastBarLeft = left;
        s.BossCastBarTop = top;
    });

    protected override void ResizeBy(double dx, double dy) => SetWidth(BarWidth + dx);

    protected override void SaveSize() => SaveSettings(s => s.BossCastBarWidth = BarWidth);

    /// <summary>Above the middle of the screen, where the eye is during a fight.</summary>
    protected override Point DefaultPlace(Rect workArea) => new(workArea.Left + (workArea.Width - BarWidth) / 2, workArea.Top + workArea.Height * 0.22);
}
