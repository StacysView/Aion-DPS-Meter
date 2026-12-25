using System.IO;
using AionDPS.Aion2;
using AionDPS.Aion2.Protocol;
using AionDPS.Ui;

namespace AionDPS.Combat;

/// <summary>
/// Self-checks for the boss cast bar (Ui/BossCastBar.cs, SkeeveTV's cast bar, MIT): the windup frame (0x0938) on real
/// frames, and the rows the bar makes of them. Run from SelfCheck.Run().
/// </summary>
public static class SelfCheckBossCast
{
    // SkeeveTV's debug recording of 2026-10-12 (his SelfCheckCombatOverlay, MIT): monster 19144 winds up skill 1236440 at
    // entity 41205, 1,500 ms, with a place (aim flags 2).
    private const string SkeeveWindup = "0938C8950102D8DD12000102F5C10246E29042934E3F4705C6B846001D0347DC0B01904E";

    // Stacy's Canyon Urugugu run (C:\dev\aion2-captures\2026-10-02_12-02_dauphnir.jsonl; the local player is Boulenbouche,
    // entity 3279). The two bosses appear (0x4136, NPC 2310206 Guardian Captain Raur = entity 18668 at 32.5 s, NPC 2310218
    // Divine Auldor = entity 36741 at 249.3 s), then wind up:
    private const string RaurSpawn = "4136EC91010C22003E4023000002679A0346BC70834500C0614400D83D43008701C4AA22C4AA22640000006400000000000000000000000000000000000000000000000000000001000000000000000000000000000000000000000603110181969800FFFFFFFFFFFFFFFF8075D52ABB030000EC91010128679A0346BC70834500C06144110284969800FFFFFFFFFFFFFFFF8075D52ABB030000EC910101679A0346BC70834500C061441103BC060000FFFFFFFFFFFFFFFF8075D52ABB030000EC910105679A0346BC70834500C0614401001E0000000301EE020000EE020000BDA3EC4100";
    private const string AuldorSpawn = "4136859F020C20004A402300000200CAA24700103BC700FC0D4700D83D43008701E8DD0DE8DD0D640000006400000000000000000000000000000000000000000000000000000001000000000000000000000000000000000000000602110181969800FFFFFFFFFFFFFFFF8075D52ABB030000859F02010400CAA24700103BC700FC0D47110284969800FFFFFFFFFFFFFFFF8075D52ABB030000859F020100CAA24700103BC700FC0D4706001E00000081A4EC8300";

    // 100.2 s: Raur, skill 1504420 (no client text, a cone on the floor) at Boulenbouche, 1,500 ms, aim flags 0 (no place).
    private const string RaurAtYou = "0938EC910100A4F416000102CF194DDC2D4216E3FA45382B8745E3CE6144DC0B01";

    // 111.9 s: Raur is gone (0x4236).
    private const string RaurGone = "4236EC91010003";

    // 273.4 s: Auldor, 1600960 "Flying Overhead Slam" (Fracas aérien) at Boulenbouche, 830 ms, with a place.
    private const string AuldorSlamAtYou = "0938859F0202C06D18000102CF192BC72C43EF989E470B003AC700FC0D47BE0601904E";

    // 293.5 s: Auldor, 1600940 "Ambush Slam" at ScareNight (entity 10838), 1,070 ms.
    private const string AuldorAmbushAtOther = "0938859F0202AC6D18000102D6547F0B28C33B2A9E47677D3AC700ED0D47AE0801904E";

    // 332.7 s: Auldor, 1601000 - the client's text is just "Attack", its floor shape a circle - at Daidai (entity 1586), 1,170 ms.
    private const string AuldorAttackCircle = "0938859F0202E86D18000102B20CDE668AC2217AA447461938C760F70D47920901904E";

    private static byte[] Hex(string hex) => Convert.FromHexString(hex);

    /// <summary>The accent of the French voice (Stacy, 2026-12-21): its folder in French only, France when the folder is missing, never for English.</summary>
    private static bool RunAccentFolder()
    {
        string root = Path.Combine(Path.GetTempPath(), "aiondps-accent-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (string d in new[] { "fr", "en", "fr-anime" })
            {
                Directory.CreateDirectory(Path.Combine(root, d));
            }

            bool ok = Ui.MechanicSpeech.FolderFor("fr", "fr-anime", root) == "fr-anime" && Ui.MechanicSpeech.FolderFor("fr", "fr-ca", root) == "fr"
                && Ui.MechanicSpeech.FolderFor("fr", "", root) == "fr" && Ui.MechanicSpeech.FolderFor("en", "fr-ca", root) == "en"
                && Ui.MechanicSpeech.FolderFor("de", "", root) == "en";
            Console.WriteLine($"  -> the voice accent picks its folder in French only, France when it is missing: {ok}");
            return ok;
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    /// <summary>Every voice shipped says every mechanic: no accent may stay silent on one.</summary>
    private static bool RunVoicesComplete()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "assets", "sounds", "mechanics");
        static string[] Keys(string dir) => Directory.Exists(dir) ? Directory.GetFiles(dir, "*.mp3").Where(f => new FileInfo(f).Length > 2000).Select(f => Path.GetFileName(f)).Order().ToArray() : [];
        string[] all = Keys(Path.Combine(root, "fr"));
        string[] voices = ["en", "de", "fr-anime", "fr-de", "fr-it", "fr-es", "fr-gb", "fr-ru"];
        string[] holes = voices.Where(v => !Keys(Path.Combine(root, v)).SequenceEqual(all)).ToArray();
        bool ok = all.Length > 50 && holes.Length == 0;
        Console.WriteLine($"  -> every voice says the {all.Length} mechanics{(ok ? "" : ", missing in " + string.Join(", ", holes))}: {ok}");
        return ok;
    }

    /// <summary>The voice says a mechanic once while it shows, and again when it comes back after an empty bar (2026-12-22: it stayed silent).</summary>
    private static bool RunCalls()
    {
        static CastRowData Row(string skill, bool mechanic = true, bool sample = false, string? speech = null) => new(skill, "Boss", "x", false, 0, 1000, false, sample, mechanic, speech);
        var calls = new MechanicCalls();
        string Say(params CastRowData[] rows) => string.Join("|", calls.New(rows));
        bool ok = Say(Row("Bleu")) == "Bleu" && Say(Row("Bleu")) == "" && Say() == "" && Say(Row("Bleu")) == "Bleu"
            && Say(Row("Bleu"), Row("Rouge")) == "Rouge" && Say(Row("Attaque", mechanic: false)) == "" && Say(Row("Rouge")) == "Rouge"
            && Say(Row("Exemple", sample: true)) == "" && Say(Row("Éloigne-toi de Bob", speech: "Éloigne-toi")) == "Éloigne-toi";
        Console.WriteLine($"  -> the voice: once while it shows, again when it comes back after an empty bar: {ok}");
        return ok;
    }

    /// <summary>The real panel with the bar switched off, then with the meter minimized as well: the voice speaks, no window comes up (2026-12-22).</summary>
    private static bool RunVoiceWithoutBar()
    {
        var said = new List<string>();
        MechanicSpeech.Instead = said.Add;
        BossCastBarPanel? panel = null;
        try
        {
            var dir = new Aion2EntityDirectory { LocalPlayerId = 3279 };
            dir.HitPoints.Note(36741, DateTime.Now, 2_400_000);
            panel = new BossCastBarPanel(dir);
            var on = new MeterSettings { BossCastBar = false, SpeakMechanics = true };
            var off = new MeterSettings { BossCastBar = false, SpeakMechanics = false };
            panel.Apply(on);
            dir.Casts.NoteWindup(new CastNotice(36741, 1804080, 0, DateTime.Now, 5000));
            panel.Apply(on);
            string first = string.Join("|", said);
            panel.SetHidden(true);
            dir.Casts.NoteWindup(new CastNotice(36741, 1804280, 0, DateTime.Now, 5000));
            panel.Apply(on);
            string second = string.Join("|", said);
            dir.Casts.NoteWindup(new CastNotice(36741, 1804260, 0, DateTime.Now, 5000));
            panel.Apply(off);
            bool ok = first == "Rouge" && second == "Rouge|Attaque en ligne devant" && said.Count == 2 && !panel.IsVisible && !panel.Failed;
            Console.WriteLine($"  -> the voice without the bar, then minimized (\"{string.Join("|", said)}\"), silent when unticked, no window: {ok}");
            return ok;
        }
        finally
        {
            panel?.CloseBar();
            MechanicSpeech.Instead = null;
        }
    }

    public static bool Run()
    {
        Console.WriteLine("[selftest] Boss cast bar (windup frame 0x0938, real frames of SkeeveTV and of Stacy's Canyon Urugugu run):");
        string before = LocalizationManager.Instance.Language;
        bool ok = true;
        try
        {
            LocalizationManager.Instance.Language = "en";
            ok &= RunCalls();
            ok &= RunVoicesComplete();
            ok &= RunSkeeveFrame();
            ok &= RunUrugugu();
            LocalizationManager.Instance.Language = "fr";
            ok &= RunFrench();
            ok &= RunVoiceWithoutBar();
            ok &= RunKetu();
            ok &= RunAccentFolder();
            ok &= RunLudraSpit();
        }
        finally
        {
            LocalizationManager.Instance.Language = before;
            Aion2SkillNames.Language = before;
        }

        return ok;
    }

    private static bool RunSkeeveFrame()
    {
        var dir = new Aion2EntityDirectory();
        var decoder = new Aion2FrameDecoder(Aion2Protocol.Load(), dir);
        DateTime at = new(2026, 10, 12, 21, 3, 6, 187);
        decoder.Decode(Hex(SkeeveWindup), at).ToArray();
        var casts = dir.Casts.Running(at.AddMilliseconds(200), TimeSpan.FromSeconds(1));
        bool windup = casts.Count == 1 && casts[0] is { Actor: 19144, SkillId: 1236440, Target: 41205, DurationMs: 1500 };
        // an ordinary monster (no boss of the catalog, no 500,000 hit points) is not shown
        bool hidden = BossCastBarData.Build(dir, at.AddMilliseconds(200), "en").Count == 0;
        dir.HitPoints.Note(19144, at, 2_400_000);
        bool elite = BossCastBarData.Build(dir, at.AddMilliseconds(200), "en") is [{ Caster: "Boss", Target: "a player", CastMs: 1500, AtYou: false }]; // no name known yet: "Boss", "a player" (no bare numbers)
        bool over = dir.Casts.Running(at.AddMilliseconds(1500 + 4500), TimeSpan.FromSeconds(1)).Count == 0;
        return Report("SkeeveTV's frame: caster 19144, skill 1236440, aimed at 41205, 1,500 ms; gone a few seconds after its end", windup && over)
            & Report("an ordinary monster's cast is not shown, an elite's (2.4 M hit points) is", hidden && elite);
    }

    private static bool RunUrugugu()
    {
        bool ok = true;
        var dir = new Aion2EntityDirectory { LocalPlayerId = 3279 };
        dir.Register(3279, "Boulenbouche");
        var decoder = new Aion2FrameDecoder(Aion2Protocol.Load(), dir);
        DateTime t0 = new(2026, 10, 2, 12, 2, 0);
        decoder.Decode(Hex(RaurSpawn), t0.AddSeconds(32.536)).ToArray();
        decoder.Decode(Hex(AuldorSpawn), t0.AddSeconds(249.337)).ToArray();
        ok &= Report("the spawn frames name the bosses (18668 = Guardian Captain Raur, 36741 = Divine Auldor)",
            dir.BossNpcIdOf(18668) == 2310206 && dir.BossNpcIdOf(36741) == 2310218 && dir.NpcIdOf(36741) == 2310218);

        // Raur's frontal attack at Stacy: no client text, so the caster leads and the floor shape names the skill; red (at you)
        DateTime raur = t0.AddSeconds(100.234);
        decoder.Decode(Hex(RaurAtYou), raur).ToArray();
        var rows = BossCastBarData.Build(dir, raur.AddMilliseconds(600), "en");
        ok &= Report($"Raur 1504420 at Boulenbouche: \"{Describe(rows)}\"",
            rows is [{ Skill: "Attack to the front", Caster: "Guardian Captain Raur", Target: "You", AtYou: true, Generic: true, CastMs: 1500 } r] && Math.Abs(r.ElapsedMs - 600) < 1);
        ok &= Report("the cast stays 0.7 s after its end, then leaves the bar",
            BossCastBarData.Build(dir, raur.AddMilliseconds(2100), "en").Count == 1 && BossCastBarData.Build(dir, raur.AddMilliseconds(2300), "en").Count == 0);
        decoder.Decode(Hex(RaurAtYou), raur.AddSeconds(5)).ToArray();
        decoder.Decode(Hex(RaurGone), raur.AddSeconds(5.5)).ToArray();
        ok &= Report("the remove frame (0x4236) ends a cast of the boss that left", BossCastBarData.Build(dir, raur.AddSeconds(5.6), "en").Count == 0);

        // Auldor's named slam at Stacy, then his named skill at someone else, both running: the one at Stacy is first only
        // because it ends first (rows are in the order they land)
        DateTime slam = t0.AddSeconds(273.384);
        dir.Register(10838, "ScareNight");
        decoder.Decode(Hex(AuldorSlamAtYou), slam).ToArray();
        decoder.Decode(Hex(AuldorAmbushAtOther), slam.AddMilliseconds(100)).ToArray();
        rows = BossCastBarData.Build(dir, slam.AddMilliseconds(400), "en");
        ok &= Report($"Auldor's two skills: \"{Describe(rows)}\"",
            rows is [{ Skill: "Flying Overhead Slam", Caster: "Divine Auldor", Target: "You", AtYou: true, Generic: false, CastMs: 830 },
                { Skill: "Ambush Slam", Target: "ScareNight", AtYou: false, Generic: false, CastMs: 1070 }]);

        // a plain "Attack" named by its circle
        DateTime circle = t0.AddSeconds(332.735);
        decoder.Decode(Hex(AuldorAttackCircle), circle).ToArray();
        dir.Register(1586, "Daidai"); // the recording's own names (its replay: 1586 = Daidai, 10838 = ScareNight)
        rows = BossCastBarData.Build(dir, circle.AddMilliseconds(300), "en");
        ok &= Report($"Auldor's 1601000 (\"Attack\"): \"{Describe(rows)}\"",
            rows is [{ Skill: "Attack in a circle", Caster: "Divine Auldor", Target: "Daidai", Generic: true, AtYou: false }]);

        // a player's windup is no boss attack (the same frame with Boulenbouche as caster), even with the hit points of a boss
        DateTime own = circle.AddSeconds(10);
        dir.NoteClass(3279, "Spiritmaster");
        dir.Casts.NoteWindup(new CastNotice(3279, 1601000, 36741, own, 1000));
        ok &= Report("a player's windup is not shown", BossCastBarData.Build(dir, own.AddMilliseconds(100), "en").Count == 0);
        return ok;
    }

    private static bool RunFrench()
    {
        var dir = new Aion2EntityDirectory { LocalPlayerId = 3279 };
        var decoder = new Aion2FrameDecoder(Aion2Protocol.Load(), dir);
        DateTime t0 = new(2026, 10, 2, 12, 2, 0);
        decoder.Decode(Hex(RaurSpawn), t0.AddSeconds(32.536)).ToArray();
        decoder.Decode(Hex(AuldorSpawn), t0.AddSeconds(249.337)).ToArray();
        decoder.Decode(Hex(RaurAtYou), t0.AddSeconds(100.234)).ToArray();
        var raur = BossCastBarData.Build(dir, t0.AddSeconds(100.5), "fr");
        decoder.Decode(Hex(AuldorSlamAtYou), t0.AddSeconds(273.384)).ToArray();
        var slam = BossCastBarData.Build(dir, t0.AddSeconds(273.5), "fr");
        decoder.Decode(Hex(AuldorAttackCircle), t0.AddSeconds(332.735)).ToArray();
        var circle = BossCastBarData.Build(dir, t0.AddSeconds(332.8), "fr");
        bool ok = raur is [{ Skill: "Attaque vers l'avant", Target: "Toi" }] && slam is [{ Skill: "Fracas aérien" }] && circle is [{ Skill: "Attaque en cercle" }];
        string name = slam.Count == 1 ? slam[0].Caster : "-";
        return Report($"in French: \"{Describe(raur)}\", \"{Describe(slam)}\", \"{Describe(circle)}\" (caster from the NPC table: {name})", ok && name.Length > 0 && name != "#36741");
    }

    /// <summary>Ludra's fire spit (1803120): alone at the start, then pairs 14.8 s apart; only the second of a pair says "get out" (Stacy, 2026-12-13).</summary>
    private static bool RunLudraSpit()
    {
        var dir = new Aion2EntityDirectory { LocalPlayerId = 3279 };
        var decoder = new Aion2FrameDecoder(Aion2Protocol.Load(), dir);
        DateTime t0 = new(2026, 11, 20, 22, 10, 0);
        decoder.Decode(Hex(AuldorSpawn), t0).ToArray(); // any boss of the catalog casts it here (36741)
        string At(double s)
        {
            dir.Casts.NoteWindup(new CastNotice(36741, 1803120, 0, t0.AddSeconds(s), 2330));
            var rows = BossCastBarData.Build(dir, t0.AddSeconds(s + 0.5), "fr");
            return rows.Count == 1 ? rows[0].Skill : "-";
        }

        string[] seen = [At(40.5), At(84.6), At(99.5)]; // 2026-11-20 22:10:40 onwards
        string getOut = BossCastBarData.SkillText(1803230, out _);
        bool ok = seen is ["Crachat de feu", "Crachat de feu", "Crachat de feu"] && getOut == "Sortir de la zone";
        ok = Report($"Ludra's fire spits: {string.Join(", ", seen)}, then 1803230 \"{getOut}\"", ok);

        // the meteors (1803225) and the wave (1803140) show when they land, not at the windup
        string Shown(int skill, double s, double after)
        {
            dir.Casts.NoteWindup(new CastNotice(36741, skill, 0, t0.AddSeconds(s), 1500));
            var rows = BossCastBarData.Build(dir, t0.AddSeconds(s + after), "fr");
            return rows.Count == 1 ? rows[0].Skill : "-";
        }

        string[] land = [Shown(1803225, 300, 1), Shown(1803225, 320, 5), Shown(1803140, 340, 1), Shown(1803140, 360, 6.5), Shown(1803140, 380, 9)];
        ok &= Report($"meteors and wave at landing: {string.Join(", ", land)}", land is ["-", "Météores", "-", "Draupnir/Vague", "-"]);

        // the 18048xx boss (capture 2026-12-17 11:32): the diamond hits 3.5 s after its 2.5 s windup, the spin turns back at +9 s, the 5 Draupnir land until +7.7 s
        string Lands(int skill, double s, int ms, double after)
        {
            dir.Casts.NoteWindup(new CastNotice(36741, skill, 0, t0.AddSeconds(s), ms));
            var rows = BossCastBarData.Build(dir, t0.AddSeconds(s + after), "fr");
            return rows.Count == 1 ? rows[0].Skill : "-";
        }

        string diamond = BossCastBarData.SkillText(1804890, out _), five = BossCastBarData.SkillText(1804850, out _);
        string[] s2 = [Lands(1804890, 500, 2500, 3.6), Lands(1804893, 520, 2500, 3.6), Lands(1804890, 540, 2500, 4.6), Lands(1804850, 600, 1000, 7)];
        ok &= Report($"18048xx at landing: {string.Join(", ", s2)}", s2.SequenceEqual([diamond, diamond, "-", five]) && diamond != "-");

        // which way the spin turns first is known from the cast's id, 2 s before the beams (261 hits of 14 spins, 2026-12-17 to 12-25): the side to run to, then the other
        // one a second before the beams come back
        string[] turns = [Lands(1804870, 620, 1670, 0.2), Lands(1804870, 640, 1670, 6.5), Lands(1804870, 660, 1670, 7), Lands(1804870, 680, 1670, 10.3), Lands(1804870, 560, 1670, 11.2),
            Lands(1804860, 440, 1670, 0.2), Lands(1804860, 460, 1670, 6.5), Lands(1804860, 480, 1670, 7), Lands(1804860, 580, 1670, 10.3)];
        ok &= Report($"18048xx spin: {string.Join(", ", turns)}", turns.SequenceEqual(["Tourniquet : va à gauche", "Tourniquet : va à gauche", "Inversé : va à droite", "Inversé : va à droite", "-",
            "Tourniquet : va à droite", "Tourniquet : va à droite", "Inversé : va à gauche", "Inversé : va à gauche"]));

        // Balkan and Bakarma (capture 2026-12-18 21:45): the blue and red charges; Bakarma keeps only the soak, the line, the front spin and the gather zone
        // (Stacy, 2026-12-19 evening); the purple zone (1804030, also a plain attack), the pizzas, the green zone, the unsoak and the cleave are no mechanics
        string[] bb = [Lands(1804070, 700, 2000, 1), Lands(1804080, 720, 2000, 1), Lands(1804210, 740, 1800, 1), Lands(1804280, 760, 1170, 1),
            Lands(1804260, 780, 1000, 2), Lands(1804290, 800, 1000, 4.5), Lands(1804240, 820, 4000, 8.5), Lands(1804241, 840, 4000, 9.5),
            Lands(1804010, 900, 1300, 2), Lands(1804060, 920, 1830, 7), Lands(1804270, 940, 1000, 3.5), Lands(1804274, 960, 1000, 3.5), Lands(1804010, 1040, 1300, 4.5), Lands(1804030, 1060, 1000, 1), Lands(1804030, 1080, 1000, 4)];
        int[] gone = [1804350, 1804272, 1804220];
        ok &= Report($"Balkan/Bakarma: {string.Join(", ", bb)}",
            bb.SequenceEqual(["Bleu", "Rouge", "Soak devant", "Attaque en ligne devant", "Spin avant", "Éloigne-toi puis reviens au cac", "Pizza droite", "-", "Attaque sautée", "Éloigne-toi du boss", "Cleave", "Cleave", "Cercle intérieur", "-", "Cercle intérieur"]) && gone.All(id => BossCastBarData.MechanicKey(id) is null));
        // a blue charge aimed at you says so
        dir.Casts.NoteWindup(new CastNotice(36741, 1804070, 3279, t0.AddSeconds(860), 2000));
        string blueYou = BossCastBarData.Build(dir, t0.AddSeconds(861), "fr") is [var r2] ? r2.Skill : "-";
        ok &= Report($"Balkan blue at you: {blueYou}", blueYou == "Bleu : sur toi");
        // the jump aimed at you says so; the unsoak (1804300) names the aimed player, or tells you to move away when it is you
        dir.Casts.NoteWindup(new CastNotice(36741, 1804010, 3279, t0.AddSeconds(1000), 1300));
        string jumpYou = BossCastBarData.Build(dir, t0.AddSeconds(1001), "fr") is [var r3] ? r3.Skill : "-";
        dir.Casts.NoteWindup(new CastNotice(36741, 1804300, 3279, t0.AddSeconds(1020), 1300));
        string spreadYou = BossCastBarData.Build(dir, t0.AddSeconds(1021), "fr") is [var r4] ? r4.Skill : "-";
        ok &= Report($"Balkan jump at you: {jumpYou}, Bakarma unsoak at you: {spreadYou}", jumpYou == "Attaque sautée sur toi" && spreadYou == "Éloigne-toi des autres");

        // Dying Dramata's Nest (2026-12-23): Durvati's attacks stay until their last hits; the link, the bubble and the hatching eggs have no windup: one row
        // for the two linked players, red when it is you, gone when the link breaks
        string[] dra = [Lands(1604230, 1100, 3330, 8), RowsAt(1109.5), Lands(1604190, 1120, 2230, 6.5), Lands(1805110, 1140, 4000, 7.5), Lands(1805120, 1160, 4000, 11), Lands(1604330, 1180, 2000, 7), Lands(1604330, 1200, 2000, 8.5), Lands(1604140, 1260, 1600, 4),
            Lands(1604335, 1280, 2000, 4), Lands(1606200, 1340, 1000, 5)];
        void Shows(int id, int target, double s, int ms) => dir.Casts.NoteShown(new CastNotice(36741, id, target, t0.AddSeconds(s), ms), 3279, TimeSpan.FromSeconds(3));
        string RowsAt(double s) => string.Join("|", BossCastBarData.Build(dir, t0.AddSeconds(s), "fr").Select(r => r.Skill));
        Shows(BossCastBarData.DramataLink, 111, 1220, 10_000);
        string link = RowsAt(1220.1);
        Shows(BossCastBarData.DramataLink, 3279, 1220.1, 10_000);
        string linkYou = RowsAt(1220.2);
        dir.Casts.EndShown(BossCastBarData.DramataLink);
        Shows(BossCastBarData.DramataBubble, 111, 1224, 3000);
        string bubble = RowsAt(1224.5);
        Shows(BossCastBarData.DramataLink, 3279, 1228, 10_000);
        var aloud = new MechanicCalls();
        var said = aloud.New(BossCastBarData.Build(dir, t0.AddSeconds(1228.1), "fr")).ToList();
        dir.Casts.EndShown(BossCastBarData.DramataLink);
        Shows(BossCastBarData.DramataBubble, 3279, 1231, 3000);
        string bubbleYou = RowsAt(1231.5);
        said.AddRange(aloud.New(BossCastBarData.Build(dir, t0.AddSeconds(1231.5), "fr")));
        ok &= Report($"link then bubble on you: said {string.Join(", ", said)}, shown {bubbleYou}", said.SequenceEqual(["Lien : sur toi"]) && bubbleYou == "Bulle : sur toi");
        Shows(BossCastBarData.DramataHatch, 0, 1240, 8000);
        Shows(BossCastBarData.DramataHatch, 0, 1240.2, 8000);
        string hatch = RowsAt(1241);
        ok &= Report($"Dramata's Nest: {string.Join(", ", dra)}, {link}, {linkYou}, {bubble}, {hatch}",
            dra.SequenceEqual(["Pluie de poison : petits œufs !", "Va au cac, colle le boss !", "Souffle tournant", "Va au pilier !", "Va au pilier !", "Les adds arrivent", "-", "Draupnir/Vague", "Va au cac, colle le boss !", "Lames : va au pilier !"])
            && link == "Lien" && linkYou == "Lien : sur toi" && bubble == "Bulle" && hatch == "Tue les petits adds !");

        // the Bingo is wound up by an entity that is no boss (37413 on 2026-11-20): still shown, « OK pour sortir » from 1 s before its end until its hits
        // are over, 2.5 s after it (Stacy, 2026-12-21: 2 s too early before)
        dir.Casts.NoteWindup(new CastNotice(37413, 1803011, 0, t0.AddSeconds(400), 16000));
        var bingo = BossCastBarData.Build(dir, t0.AddSeconds(414), "fr");
        var safe = BossCastBarData.Build(dir, t0.AddSeconds(415.2), "fr");
        var still = BossCastBarData.Build(dir, t0.AddSeconds(418), "fr");
        ok &= Report($"Bingo: \"{Describe(bingo)}\", then \"{Describe(safe)}\", \"{Describe(still)}\"",
            bingo is [{ Skill: "Bingo" }] && safe is [{ Skill: "OK pour sortir" }] && still is [{ Skill: "OK pour sortir" }]);
        return ok;
    }

    /// <summary>Ketu's mechanics (Ludra capture, 2026-11-10 13:48): 1801940 puts down the two orbs; the adds phase is Abyssal Gaze (1801969, 20 s, once);
    /// 1801950 (14 small entities) has no name yet, nor its family's plain attacks (1801961).</summary>
    private static bool RunKetu()
    {
        string Text(int skill) => BossCastBarData.SkillText(skill, out _);
        bool ok = Text(1801940) == "Orbes" && Text(1801942) == "Orbes" && Text(1801969) == "Phase d'adds" && Text(1801966) == "Phase d'adds"
            && Text(1801830) == "Invocation de faux" && BossCastBarData.MechanicKey(1801950) is null && Text(1801961) != "Phase d'adds" && BossCastBarData.MechanicKey(1801860) is null;
        return Report($"Ketu: 1801940 \"{Text(1801940)}\", 1801969 \"{Text(1801969)}\", 1801830 \"{Text(1801830)}\", 1801950 \"{Text(1801950)}\"", ok);
    }

    private static string Describe(IReadOnlyList<CastRowData> rows) =>
        string.Join(" | ", rows.Select(r => $"{r.Skill} → {r.Target} ({r.Caster}{(r.AtYou ? ", red" : "")})"));

    private static bool Report(string label, bool ok)
    {
        Console.WriteLine($"  -> {label}: {ok}");
        return ok;
    }
}
