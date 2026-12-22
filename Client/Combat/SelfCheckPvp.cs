using System.IO;
using AionDPS.Aion2;
using AionDPS.Ui;

namespace AionDPS.Combat;

/// <summary>The duel score and the PvP watch (Stacy, 2026-11-14).</summary>
public static class SelfCheckPvp
{
    public static bool Run()
    {
        Console.WriteLine("[selftest] PvP: duels and the Abyss watch:");
        var now = new DateTime(2026, 11, 14, 12, 0, 0, DateTimeKind.Utc);
        var duels = new Aion2Duels();
        for (int i = 0; i < 5; i++)
        {
            duels.Note("Jeane", killedMe: true, now);
        }

        duels.Note("Jeane", killedMe: false, now);
        duels.Note("Jeane", killedMe: false, now);
        DuelRecord? jeane = duels.Of("Jeane", now.AddDays(1));
        bool score = jeane is { KilledMe: 5, IKilled: 2, Side: -1 } && duels.Of("Nobody", now) is null && duels.Totals(now) == (5, 2);
        bool forgotten = duels.Of("Jeane", now.AddDays(15)) is null && duels.Totals(now.AddDays(15)) == (0, 0);
        bool lead = new DuelRecord(1, 3, now).Side == 1 && new DuelRecord(2, 2, now).Side == 0;
        string file = Path.Combine(Path.GetTempPath(), "aiondps-duels-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var kept = new Aion2Duels(file);
            kept.Note("Kept", killedMe: true, DateTime.UtcNow);
            bool persisted = new Aion2Duels(file).Of("Kept", DateTime.UtcNow) is { KilledMe: 1 };
            File.WriteAllText(file, "{ not json");
            bool damaged = new Aion2Duels(file).Of("Kept", DateTime.UtcNow) is null;
            score &= persisted && damaged;
        }
        finally
        {
            File.Delete(file);
        }

        var directory = new Aion2EntityDirectory();
        var watch = new PvpWatch();
        bool outside = watch.Poll(directory, 1010, now, true, true).Count == 0 && !watch.Active;
        bool entry = watch.Poll(directory, 20, now, true, true).Count == 0 && watch.Active; // coming in: nothing is news
        bool abyss = PvpWatch.IsAbyss(20) && PvpWatch.IsAbyss(22) && PvpWatch.IsAbyss(23) && !PvpWatch.IsAbyss(1010);
        bool left = watch.Poll(directory, 1010, now, true, true).Count == 0 && !watch.Active;

        // "Enemy near": one sound for the first enemy after an empty second, none for those who join him, again after he is gone for a second.
        // The own character fights on side 1 here (the case that rang for friends before 1.1.94): a player of his server carrying 1 tells it.
        var view = new Aion2EntityDirectory();
        view.SetLocalCharacter(new Aion2CharacterInfo(500, "Moi", 0, 45, [], now, ServerId: 1303));
        view.Register(200, "Ally");
        view.NoteServerOfId(200, 1303);
        view.NoteAppeared(200, 1, now);
        view.NoteSide(200, 1);
        var near = new PvpWatch();
        void Enemy(int id, string name)
        {
            view.Register(id, name);
            view.NoteAppeared(id, 1, now);
            view.NoteSide(id, 2);
        }

        // The arrival quiet is waited out first: every step below is past it.
        double t0 = PvpWatch.ArrivalQuiet.TotalSeconds + 1;
        int Near(double seconds) => near.Poll(view, 20, now.AddSeconds(t0 + seconds), true, false).Count(a => a.Kind == PvpAlertKind.EnemyNear);
        Near(-t0); // comes in, nobody there
        Near(-0.5);
        Near(0);
        Enemy(101, "Early");
        bool tooSoon = Near(0.5) == 0; // not yet empty for a second: not armed
        view.NotePlayerGone(101);
        Near(1);
        bool quietEmpty = Near(2.25) == 0;
        Enemy(102, "First");
        bool rings = Near(2.5) == 1;
        Enemy(103, "Second");
        bool silentJoin = Near(2.75) == 0 && Near(10) == 0;
        view.NotePlayerGone(102);
        bool oneLeft = Near(11) == 0; // 103 is still there
        view.NotePlayerGone(103);
        Near(11.25);
        Enemy(104, "Quick");
        bool shortGap = Near(11.75) == 0; // empty for half a second only
        view.NotePlayerGone(104);
        Near(12);
        Near(13.25);
        Enemy(105, "Again");
        bool again = Near(13.5) == 1;
        view.Register(106, "Friend");
        view.NoteAppeared(106, 1, now);
        view.NoteSide(106, 1); // another server of the own side: carries 1 like the own one
        view.NotePlayerGone(105);
        Near(14);
        bool friend = Near(16) == 0; // a friend in view is nobody
        bool spawn = SpawnArrival(now);
        // The PvP tab's opponents: the five who hit the group last; a new attacker pushes out the one quiet the longest.
        var hits = Enumerable.Range(1, 8).Select(i => (i, now.AddSeconds(i))).ToList();
        bool lastFive = PvpOpponents.Latest(hits).SetEquals([4, 5, 6, 7, 8]);
        hits.Add((2, now.AddSeconds(20)));
        bool comesBack = PvpOpponents.Latest(hits).SetEquals([2, 5, 6, 7, 8]);
        bool few = PvpOpponents.Latest(hits.Take(3)).Count == 3 && PvpOpponents.Latest(hits, int.MaxValue).Count == 8;
        Console.WriteLine($"  -> PvP tab opponents: the last five {lastFive}, one who hits again comes back {comesBack}, fewer are all kept and an arena is whole {few}");
        // The boss lines' teleport: the game's own numbers of the Kibelisk list (Verteron: 61, 52 = Notos, 56 = red leaf forest), the nearest one to a boss.
        var verteron = Aion2Teleports.Of("World_L_A");
        bool numbers = verteron.Count == 61 && verteron.Select(t => t.Number).SequenceEqual(Enumerable.Range(1, 61)) && verteron[51].Name.Contains("Notos") && verteron[55].Name.Contains("feuilles rouges");
        bool nearest = Aion2Teleports.Nearest("World_L_A", -57517, -85173)?.Number == 6 && Aion2Teleports.Nearest("World_L_A", 123452, -62387)?.Number == 54 && Aion2Teleports.Nearest("Nowhere", 0, 0) is null;
        bool suffix = Schedule.FieldBossTimers.TeleportSuffix(56) == " - TP 56" && Schedule.FieldBossTimers.TeleportSuffix(null) == "";
        Console.WriteLine($"  -> boss teleports: Verteron's 61 numbered {numbers}, nearest to a place {nearest}, line suffix {suffix}");
        bool nearOk = numbers && nearest && suffix && lastFive && comesBack && few && tooSoon && quietEmpty && rings && silentJoin && oneLeft && shortGap && again && friend && spawn;
        Console.WriteLine($"  -> enemy near: one sound for the first after an empty second {rings}, none for those who join {silentJoin && oneLeft}, not after a shorter gap {tooSoon && shortGap}, again once empty {again}, friends do not count {friend}");
        Console.WriteLine($"  -> score 5-2 (he leads), forgotten after 14 days, kept in a file, damaged file ignored: {score && forgotten}; the lead: {lead}; watch off outside the Abyss {outside}, quiet on entry {entry}, Abyss zones {abyss}, off again {left}");
        return score && forgotten && lead && outside && entry && abyss && left && nearOk && TargetLetGo(now);
    }

    /// <summary>Players' report of 2026-11-29: in the Abyss the "enemy near" beep rang on arrival at the spawn point with nobody around. Two causes: the side byte
    /// was read as "1 = enemy" (true only for a character on side 2) and the burst of players the game announces some seconds after the loading screen rang.</summary>
    /// <summary>The target panel after a death: the marks of the recording of 2026-12-22 12:38 (seconds after the first one), where Maff's power stayed on screen.</summary>
    private static bool TargetLetGo(DateTime now)
    {
        const int me = 6509, killer = 10802, other = 4301;
        Aion2EntityDirectory New()
        {
            var d = new Aion2EntityDirectory { LocalPlayerId = me };
            d.Register(killer, "Killer");
            d.Register(other, "Other");
            return d;
        }

        DateTime At(double s) => now.AddSeconds(s);
        bool Shows(Aion2EntityDirectory d, double s, int id) => d.LocalTargetAt(At(s)) == id;

        var dir = New();
        dir.MarkLocalTarget(killer, At(0));
        bool shown = Shows(dir, 0.1, killer);
        dir.MarkLocalTarget(killer, At(1.35));
        dir.SetLocalTarget(killer, At(1.7));
        dir.SetLocalTarget(0, At(2.0));
        dir.NoteLocalDeath(At(2.0));
        bool quiet = Shows(dir, 2.1, 0);
        foreach (double s in new[] { 3.5, 4.0, 4.8, 6.85 }) // the death screen marks the killer again and again, the last time 4.85 s after the death
        {
            dir.MarkLocalTarget(killer, At(s));
            quiet &= Shows(dir, s + 0.05, 0);
        }

        dir.NotePlayerGone(me); // back at the camp
        dir.MarkLocalTarget(other, At(14));
        bool again = Shows(dir, 14.1, other);

        // The safety: a mark the game never confirms goes 3 s after its last sign; one the game holds stays.
        bool expires = Shows(dir, 16.9, other) && Shows(dir, 17.2, 0);
        dir.MarkLocalTarget(other, At(18));
        dir.NoteOwnAim(other, At(20));
        bool renewed = Shows(dir, 22.5, other) && Shows(dir, 23.5, 0);
        dir.SetLocalTarget(other, At(24));
        bool held = Shows(dir, 90, other);
        dir.MarkLocalTarget(killer, At(91));
        dir.MarkLocalTarget(other, At(92)); // back to the one the game holds
        held &= Shows(dir, 120, other);
        dir.NotePlayerGone(killer);
        held &= Shows(dir, 121, other);
        dir.NotePlayerGone(other);
        bool gone = Shows(dir, 121, 0);

        // Raised on the spot: nobody leaves the view, but the game gives him a target again.
        var raised = New();
        raised.NoteLocalDeath(At(0));
        raised.SetLocalTarget(killer, At(1)); // the killer the game points him at
        bool spot = Shows(raised, 1.1, 0);
        raised.SetLocalTarget(other, At(10));
        spot &= Shows(raised, 60, other);
        var unseen = New();
        unseen.NoteLocalDeath(At(0));
        unseen.MarkLocalTarget(other, At(61));
        spot &= Shows(unseen, 61.1, other);

        Console.WriteLine($"  -> target panel: shown on a mark {shown}, nobody after a death {quiet}, again once back {again}, a lone mark goes after 3 s {expires}, a skill renews it {renewed}, one the game holds stays {held}, gone from view {gone}, raised on the spot {spot}");
        return shown && quiet && again && expires && renewed && held && gone && spot;
    }

    private static bool SpawnArrival(DateTime now)
    {
        // Sides: the own server 1303 on side 1 (the others' frames say so), friends of 1302 on side 1 too, enemies of 1301 on side 2.
        var dir = new Aion2EntityDirectory();
        dir.SetLocalCharacter(new Aion2CharacterInfo(700, "Moi", 0, 45, [], now, ServerId: 1303));
        var watch = new PvpWatch();
        int Poll(double s) => watch.Poll(dir, 20, now.AddSeconds(s), true, false).Count(a => a.Kind == PvpAlertKind.EnemyNear);
        void Seen(int id, int server, int side)
        {
            dir.Register(id, "P" + id);
            if (server > 0)
            {
                dir.NoteServerOfId(id, server);
            }

            dir.NoteAppeared(id, 1, now);
            dir.NoteSide(id, side);
        }

        int rang = Poll(0); // comes in
        bool unknownSide = dir.OwnSide == 0;
        Seen(1, 1303, 1);
        Seen(2, 1303, 1);
        bool learned = dir.OwnSide == 1;
        for (double s = 0.1; s < 20; s += 0.1)
        {
            rang += Poll(s);
        }

        // Respawn at the spawn point: a new own id (the game clears nothing), then 20 friends of side 1 announced at once, most of another server or none told.
        dir.SetLocalCharacter(new Aion2CharacterInfo(701, "Moi", 0, 45, [], now, ServerId: 1303));
        bool cleared = dir.HostilePlayersInView().Count == 0;
        for (int i = 10; i < 30; i++)
        {
            Seen(i, i % 3 == 0 ? 1302 : 0, 1);
        }

        bool friendsQuiet = dir.HostilePlayersInView().Count == 0;
        for (double s = 20.1; s < 40; s += 0.1)
        {
            rang += Poll(s);
        }

        bool noBeep = rang == 0;
        // An arrival with an enemy in the burst (far side of the spawn, inside the game's view): no beep while arriving, nor when the quiet ends with him there.
        dir.LocalPlayerId = 702;
        Seen(50, 1301, 2);
        int arrival = 0;
        for (double s = 40.1; s < 40 + PvpWatch.ArrivalQuiet.TotalSeconds + 3; s += 0.1)
        {
            arrival += Poll(s);
        }

        // He leaves; a second later a new enemy comes: that one rings.
        dir.NotePlayerGone(50);
        double t = 40 + PvpWatch.ArrivalQuiet.TotalSeconds + 3;
        Poll(t);
        Poll(t + 1.2);
        Seen(51, 0, 2);
        bool laterRings = Poll(t + 1.4) == 1;
        // Own side unknown (nobody of the own server, no party yet): a player of the other faction is an enemy (Skeeve's rule), one of the own faction is not guessed.
        var blind = new Aion2EntityDirectory();
        blind.SetLocalCharacter(new Aion2CharacterInfo(800, "Moi", 0, 45, [], now, ServerId: 1303));
        blind.NoteAppeared(60, 2, now);
        blind.NoteSide(60, 2);
        blind.NoteAppeared(61, 1, now);
        blind.NoteSide(61, 1);
        bool faction = blind.IsHostilePlayer(60) && !blind.IsHostilePlayer(61) && blind.OwnSide == 0;
        // Still nobody of the own server, but a crowd: the side two in three of them carry is the own one; one of the own server overrules it.
        for (int i = 100; i < 124; i++)
        {
            blind.NoteAppeared(i, 1, now);
            blind.NoteSide(i, i < 121 ? 1 : 2);
            if (i == 110)
            {
                bool few = blind.OwnSide == 0; // a dozen is not a crowd yet
                faction &= few;
            }
        }

        bool crowd = blind.OwnSide == 1 && blind.IsHostilePlayer(121) && !blind.IsHostilePlayer(100);
        blind.NoteServerOfId(121, 1303);
        blind.NoteServerOfId(122, 1303);
        crowd &= blind.OwnSide == 2 && blind.IsHostilePlayer(100);
        faction &= crowd;
        // Stacy's own case (server 1303 on side 2, enemies of 1301 carrying 1) still works.
        var stacy = new Aion2EntityDirectory();
        stacy.SetLocalCharacter(new Aion2CharacterInfo(900, "Moi", 0, 45, [], now, ServerId: 1303));
        stacy.NoteServerOfId(70, 1303);
        stacy.NoteSide(70, 2);
        stacy.NoteAppeared(71, 1, now);
        stacy.NoteSide(71, 1);
        stacy.NoteAppeared(72, 1, now);
        stacy.NoteSide(72, 2);
        bool sideTwo = stacy.OwnSide == 2 && stacy.IsHostilePlayer(71) && !stacy.IsHostilePlayer(72) && !stacy.IsHostilePlayer(70);
        Console.WriteLine($"  -> spawn arrival: own side learned from the own server {unknownSide && learned}, friends of side 1 are no enemies {friendsQuiet}, respawn forgets those in view {cleared}, no beep at the spawn {noBeep}, none for an enemy there on arrival {arrival == 0}, a later one rings {laterRings}, other faction while the side is unknown, then the crowd's side, then the own server's {faction}, side 2 as before {sideTwo}");
        return unknownSide && learned && friendsQuiet && cleared && noBeep && arrival == 0 && laterRings && faction && sideTwo;
    }
}
