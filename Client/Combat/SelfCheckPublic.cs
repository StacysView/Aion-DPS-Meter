using System.IO;
using AionDPS.Ui;
using AionDPS.Ui.Skin;

namespace AionDPS.Combat;

/// <summary>
/// The public meter (2026-12-04, docs/superpowers/specs/2026-12-04-meter-refonte-design.md): nothing of the friends' group is shipped any more
/// (teases, MVP sounds, moment sounds, music, the Monsters theme, personal tools) and an old settings file still loads.
/// </summary>
public static class SelfCheckPublic
{
    public static bool Run()
    {
        Console.WriteLine("[selftest] Public meter:");
        bool ok = true;

        bool dates = !ThemeManager.IsHalloween(new DateTime(2026, 10, 19)) && ThemeManager.IsHalloween(new DateTime(2026, 10, 20))
            && ThemeManager.IsHalloween(new DateTime(2026, 11, 1)) && !ThemeManager.IsHalloween(new DateTime(2026, 11, 2))
            && ThemeManager.Effective("Auto", new DateTime(2026, 10, 25)) == "Halloween";
        Console.WriteLine($"  -> Halloween dates live in ThemeManager and the Auto theme follows them: {dates}");
        ok &= dates;

        string install = AppContext.BaseDirectory;
        bool noTeases = !Directory.Exists(Path.Combine(install, "assets", "tease")) && !Directory.Exists(Path.Combine(install, "assets", "sounds", "taquin"))
            && !Directory.Exists(Path.Combine(install, "assets", "sounds", "mvp")) && !File.Exists(Path.Combine(install, "assets", "sounds", "fanfare.mp3"))
            && !Directory.GetFiles(Path.Combine(install, "assets", "sounds"), "*", SearchOption.AllDirectories)
                .Any(f => Path.GetFileName(f).StartsWith("mvp_", StringComparison.Ordinal) || Path.GetFileName(f).StartsWith("taquin_", StringComparison.Ordinal));
        bool cubeSounds = Directory.GetFiles(Path.Combine(install, "assets", "sounds", "christmas"), "cube_*.wav").Length > 0
            && Directory.GetFiles(Path.Combine(install, "assets", "sounds", "halloween"), "cube_*.wav").Length > 0
            && Directory.GetFiles(Path.Combine(install, "assets", "sounds", "winter"), "cube_*.wav").Length > 0;
        Console.WriteLine($"  -> no tease phrase, MVP or teasing sound is shipped, the seasons' cube sounds are: {noTeases && cubeSounds}");
        ok &= noTeases && cubeSounds;

        bool noMonsters = !ThemeManager.Themes.Contains("Monsters") && SkinPack.IdFor("Monsters") is null
            && !Directory.Exists(Path.Combine(install, "assets", "pokemon")) && !Directory.Exists(Path.Combine(install, "assets", "skins", "monstres"))
            && Directory.Exists(Path.Combine(install, "assets", "skins", "hiver")) && Directory.Exists(Path.Combine(install, "assets", "skins", "noel"))
            && !Directory.Exists(Path.Combine(install, "assets", "sounds", "moments")) && !Directory.Exists(Path.Combine(install, "assets", "sounds", "music"))
            && !Directory.Exists(Path.Combine(install, "assets", "sounds", "battle")) && !Directory.Exists(Path.Combine(install, "assets", "sounds", "raid"));
        Console.WriteLine($"  -> the Monsters theme, the Pokémon images, the moment sounds and the music are not shipped; the Winter and Christmas skins are: {noMonsters}");
        ok &= noMonsters;

        MeterSettings? old = MeterSettings.Parse("{\"Theme\":\"Monsters\",\"ThemeAutoMigrated\":true,\"VoiceMarkersMigrated\":true,\"TeaseLowDps\":true,\"MusicVolume\":0.2,\"BattleMusicSound\":false,"
            + "\"RaidAlerts\":true,\"RaidAlertsVoice\":true,\"MomentSoundVolume\":0.3,\"MonstersLook\":\"slate\",\"CubeSoundVolume\":0.4,\"CubeSound\":false}", out _);
        bool parsed = old is { Theme: "Auto", CubeSoundVolume: 0.4, CubeSound: false };
        MeterSettings? kept = MeterSettings.Parse("{\"Theme\":\"Elyos\",\"ThemeAutoMigrated\":true,\"VoiceMarkersMigrated\":true}", out _);
        parsed &= kept is { Theme: "Elyos" };
        Console.WriteLine($"  -> an old settings file with the removed keys loads, keeps the other values, and the Monsters theme becomes the default one: {parsed}");
        ok &= parsed;

        string[] gone = ["TeaseLowDps", "TeaseSound", "BossStartSound", "LudraThemeSound", "CubeOpenSound", "VictorySound", "BattleMusicSound", "MusicVolume", "MusicPaused",
            "MomentSoundVolume", "MonstersXpBar", "MonstersLook", "MonstersFont", "ShinyLastDay", "RaidAlerts", "RaidAlertsVoice", "RaidAlertsNewBoss"];
        bool settingsGone = gone.All(name => typeof(MeterSettings).GetProperty(name) is null);
        Console.WriteLine($"  -> the settings of the removed features are gone: {settingsGone}");
        ok &= settingsGone;

        bool castNames = new[] { 1803770, 1803820, 1803725, 1803860, 1805730, 1805700, 1803776 }.All(id => BossCastBarData.MechanicKey(id) is not null)
            && BossCastBarData.MechanicKey(1803771) is null;
        Console.WriteLine($"  -> the cast bar names the seven mechanics of the new raid (the middle-of-the-screen alerts are gone): {castNames}");
        ok &= castNames;

        bool ludraNames = new[] { 1803250, 1803120, 1803010, 1803011, 1803390, 1803225, 1803140, 1803160, 1803290, 1803280, 1803370, 1803360, 1803310, 1803400, 1803230, 1803200 }.All(id => BossCastBarData.MechanicKey(id) is not null)
            && BossCastBarData.MechanicKey(1803012) is null && BossCastBarData.MechanicKey(1803396) is null;
        Console.WriteLine($"  -> the cast bar names Ludra's mechanics (dodge, get out, Bingo, Zikel), not the small repeated casts: {ludraNames}");
        ok &= ludraNames;

        bool seasonNames = new[] { 1803550, 1803560, 1803650, 1803540, 1803655, 1803570, 1803571, 1803610, 1804680, 1804660, 1803600, 1804830, 1804890, 1804893, 1804870, 1804860, 1804850, 1804810, 1804620, 1804100, 1804070, 1804080, 1804030, 1804010, 1804060, 1804270, 1804271, 1804273, 1804274, 1804300, 1804240, 1804241, 1804210, 1804260, 1804290, 1604230, 1604190, 1805125, 1805126, 1604090, 1604150, 1805110, 1805120, 1604330, 1604140, 1604335, 1606200, BossCastBarData.DramataLink, BossCastBarData.DramataHatch }.All(id => BossCastBarData.MechanicKey(id) is string key && LocalizationManager.Instance[key] != key)
            && BossCastBarData.MechanicKey(1803550) != BossCastBarData.MechanicKey(1803560) && BossCastBarData.MechanicKey(1804640) is null && BossCastBarData.MechanicKey(1604180) is null && BossCastBarData.MechanicKey(1805125) != BossCastBarData.MechanicKey(1604190) && BossCastBarData.MechanicKey(1607160) is null
            && BossCastBarData.MechanicKey(1803511) is null && BossCastBarData.MechanicKey(1804820) is null && BossCastBarData.MechanicKey(1804621) is null && BossCastBarData.MechanicKey(1803510) is null;
        Console.WriteLine($"  -> the cast bar names the season 2 Transcendence mechanics (blue and purple Draupnir apart): {seasonNames}");
        ok &= seasonNames;

        var deck = new PhraseDeck(5, new Random(3));
        var seen = Enumerable.Range(0, 5).Select(_ => deck.Draw()).Distinct().Count();
        Console.WriteLine($"  -> the shuffled deck of sounds still gives every item once per round: {seen == 5}");
        ok &= seen == 5;

        ClassColors.Apply(new Dictionary<string, string> { ["Brawler"] = "#FF0000", ["Ranger"] = "pas une couleur" });
        bool changed = ClassColors.Hex("Brawler") == "#FF0000" && ClassColors.Hex("Ranger") == "#49DD32" && ClassColors.Hex("Templar") == "#0171E8";
        MeterSettings? withColors = MeterSettings.Parse("{\"ClassColors\":{\"Cleric\":\"#123456\"},\"ThemeAutoMigrated\":true,\"VoiceMarkersMigrated\":true}", out _);
        ClassColors.Apply(withColors!.ClassColors);
        bool loaded = ClassColors.Hex("Cleric") == "#123456" && ClassColors.TryParse("12345") is null && ClassColors.TryParse("#0a0B0c") is { R: 10, G: 11, B: 12 };
        ClassColors.Apply(null);
        bool back = ClassColors.Hex("Cleric") == "#F4D03F" && ClassColors.Defaults.Count == 9;
        Console.WriteLine($"  -> class colours: an override applies, a bad code is ignored, settings carry them, Original colours restores the 9 defaults: {changed && loaded && back}");
        ok &= changed && loaded && back;

        Console.WriteLine(ok ? "[selftest] Public meter OK" : "[selftest] Public meter FAILED");
        return ok;
    }
}
