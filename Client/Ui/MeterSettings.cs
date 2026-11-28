using System.IO;
using System.Text.Json;

namespace AionDPS.Ui;

/// <summary>
/// Settings for the meter UI. Scoped deliberately to what the tool actually has a data source for.
/// </summary>
public sealed class MeterSettings
{

    // User interface
    public string Theme { get; set; } = ThemeManager.DefaultTheme;

    /// <summary>Set once the "Dark" every settings file had before the "Auto" theme existed was turned into "Auto" (Stacy, 2026-10-29): a theme picked since stays.</summary>
    public bool ThemeAutoMigrated { get; set; }

    public string FontSize { get; set; } = "Medium";

    /// <summary>Share-of-group bar under each row's Damage/DPS line (see PlayerRow.SharePercent).</summary>
    public bool ShowShareBars { get; set; } = true;

    /// <summary>Hide UI shows one compact panel - the fought target with its hit points, then a
    /// line per player with DPS, share and total - instead of a chip per player, follows the newest
    /// boss fight by itself, and opens a player's skill breakdown on a click. On by default; off
    /// brings back the click-through chips.</summary>
    public bool CompactOverlay { get; set; } = true;

    /// <summary>Start from zero when a fight begins after <see cref="AutoResetSeconds"/>
    /// without any damage: the meter shows the current fight, the previous one stays readable
    /// until then and is kept in the fight history.</summary>
    public bool AutoReset { get; set; } = true;

    /// <summary>Seconds without damage after which the next fight starts from zero (1 to 600).</summary>
    public int AutoResetSeconds { get; set; } = 10;

    /// <summary>Whose rows the meter shows: "All" (everybody around), "Group" (you and your party) or
    /// "Raid" (your party and the one it is joined with). Switched in the overlay.</summary>
    public string ViewScope { get; set; } = "Group";

    /// <summary>The boss's health bar in the compact overlay (current / full, %, HP check mark).</summary>
    public bool ShowBossHp { get; set; }

    /// <summary>The Rift's countdown in the overlay's footer (Schedule/GameEventTimers).</summary>
    public bool ShowRiftTimer { get; set; } = true;

    /// <summary>The Shugo Festival's countdown in the overlay's footer.</summary>
    public bool ShowShugoTimer { get; set; } = true;

    /// <summary>Reminders in the middle of the screen 5 minutes before the Shugo Festival opens and on
    /// the hour (Schedule/GameEventTimers.ShugoReminder) - on by default since 2026-10-17 (Stacy).</summary>
    public bool ShugoReminder { get; set; } = true;

    /// <summary>A beep like a parking sensor while the game announces a Hidden Cube nearby (Ui/CubeSound) - on by default
    /// (Stacy, 2026-10-17: "très important").</summary>
    public bool CubeSound { get; set; } = true;

    /// <summary>The cube detector (chime, beeps, distance, map) runs even with no Hidden Cube key in the bag; off, it runs only while the bag holds
    /// one (Stacy, 2026-10-27). Without a count of the bag (a recording started after the login) it runs either way.</summary>
    public bool CubeAlwaysOn { get; set; }

    /// <summary>A small window of its own for the healing meter (Ui/ModeWindow), off by default (Stacy, 2026-10-29); its place as "left,top,width,height".</summary>
    public bool HealWindow { get; set; }

    public string? HealWindowBounds { get; set; }

    /// <summary>The same for the damage taken.</summary>
    public bool TakenWindow { get; set; }

    public string? TakenWindowBounds { get; set; }

    /// <summary>The cube beep: one of <c>CubeSound.Kinds</c>.</summary>
    public string CubeSoundKind { get; set; } = "ping";

    public double CubeSoundVolume { get; set; } = 0.7;

    /// <summary>The master volume of all the meter's sounds (Ui/SoundMix), 0 to 1; 70 % by default, 30 % quieter than before.</summary>
    public double MasterVolume { get; set; } = 0.7;

    /// <summary>"Cube caché à 23 m" in the overlay's footer while one is near.</summary>
    public bool CubeDistance { get; set; } = true;

    /// <summary>A Hidden Cube appearing brings the map back when it is hidden (F10) or switched off, for the rest of the
    /// session (Stacy, 2026-10-17).</summary>
    public bool ShowMapOnCube { get; set; } = true;

    /// <summary>The shortcut bar under the meter's list (Stacy, 2026-11-14): pets, field bosses, the day's recap, the dungeon's deaths, the dummy test. Off by default.</summary>
    public bool ShortcutBar { get; set; }

    /// <summary>The overlays step aside while a game menu is open (SkeeveTV's idea; Stacy, 2026-11-14: on by default). Only in the control mode that hides the cursor while playing.</summary>
    public bool HideDuringMenus { get; set; } = true;

    /// <summary>The panels over the game are hidden while the game is not running (Stacy, 2026-11-14).</summary>
    public bool HideWithoutGame { get; set; } = true;

    /// <summary>The panels are hidden too while another program is in front of the game (alt-tab); off unless chosen.</summary>
    public bool HideWhenGameNotInFront { get; set; }

    /// <summary>In the Abyss the meter goes to the PvP view by itself and the PvP alerts are on; out of it all is back (Stacy, 2026-11-14).</summary>
    public bool PvpAuto { get; set; } = true;

    /// <summary>A sound when an enemy (a player of another server) comes into view in the Abyss.</summary>
    public bool PvpAlertNear { get; set; } = true;

    /// <summary>A sound when an enemy marks the local player as target in the Abyss.</summary>
    public bool PvpAlertTargeted { get; set; } = true;

    /// <summary>The control mode the meter learnt from the fights: "Unknown", "Hidden" (cursor hidden while playing) or "Classic" (cursor always shown).</summary>
    public string MenuControlMode { get; set; } = "Unknown";

    /// <summary>The version whose patch notes were last shown (Ui/PatchNotesWindow): each version's notes come once.</summary>
    public string? LastPatchNotes { get; set; }

    /// <summary>The watched field bosses' countdowns in the overlay's footer (Schedule/FieldBossTimers).</summary>
    public bool ShowFieldBossTimer { get; set; } = true;

    /// <summary>A reminder in the middle of the screen 5 minutes before a watched field boss comes back, and when it does.</summary>
    public bool FieldBossReminder { get; set; }

    private List<int> _watchedFieldBosses = [2101074];

    /// <summary>The NPC ids of the field bosses followed in the footer (default: Eternal Gartua). A saved list
    /// replaces the default as a whole (the setter assigns, the deserializer never appends to a pre-filled list).</summary>
    public List<int> WatchedFieldBosses
    {
        get => _watchedFieldBosses;
        set => _watchedFieldBosses = value ?? [];
    }

    /// <summary>The banner at a boss's death - MVP, deaths, low DPS (Combat/LowDpsTease, Ui/TeaseBanner).
    /// Its rules are fixed (Stacy, 2026-10-11): just this switch and <see cref="TeaseSound"/>.</summary>
    public bool TeaseLowDps { get; set; } = true;

    /// <summary>The banner's sad trombone (Ui/TeaseSound).</summary>
    public bool TeaseSound { get; set; } = true;

    /// <summary>The "Morts du donjon" table that opens at the death of Eternal Ludra (Stacy, 2026-11-09; Combat/RunDeaths, Ui/RunDeathsWindow).</summary>
    public bool RunDeathsRecap { get; set; } = true;

    /// <summary>Stacy's own sound at the start of each boss fight (Ui/MomentSound, assets/sounds/moments/boss_start).</summary>
    public bool BossStartSound { get; set; } = true;

    /// <summary>Stacy's own music in a loop during Eternal Ludra's fight only (ludra_theme); it stops at the kill or a wipe.</summary>
    public bool LudraThemeSound { get; set; } = true;

    /// <summary>Stacy's own sound when the dungeon's end chest is opened (cube_open).</summary>
    public bool CubeOpenSound { get; set; } = true;

    /// <summary>The trainer's experience bar at the foot of the Monsters theme's screen (the experience itself counts anyway).</summary>
    public bool MonstersXpBar { get; set; } = true;

    /// <summary>The colours of the Monsters screen: "dark" (night blue, the default), "slate" or "light".</summary>
    public string MonstersLook { get; set; } = "dark";

    /// <summary>The font of the Monsters theme: "pixel" (the retro font, the default) or the name of a font of the PC.</summary>
    public string MonstersFont { get; set; } = "pixel";

    /// <summary>The day (yyyy-MM-dd) of the last shiny moment of the Monsters theme: at most one a day.</summary>
    public string? ShinyLastDay { get; set; }

    /// <summary>The battle music of the last boss of a dungeon (Monsters theme, Ui/BattleMusic, assets/sounds/battle).</summary>
    public bool BattleMusicSound { get; set; } = true;

    /// <summary>The victory jingle when a boss falls (Monsters theme, Ui/MomentSound "victory").</summary>
    public bool VictorySound { get; set; } = true;

    /// <summary>The volume of those three sounds, 0 to 1 (times the master volume).</summary>
    public double MomentSoundVolume { get; set; } = 0.6;

    /// <summary>The Monsters theme's background music (Ui/BackgroundMusic): its volume, 0 to 1, and whether the player paused it with the overlay's button.</summary>
    public double MusicVolume { get; set; } = 0.35;

    public bool MusicPaused { get; set; }

    /// <summary>The diagnostic capture recorded by itself in Ludra, from its first boss to the next zone change (Combat/LudraRecording).</summary>
    public bool LudraAutoRecord { get; set; }

    /// <summary>While a capture is recorded, a few words said into the microphone become markers in the file (Ui/VoiceMarkers).</summary>
    public bool VoiceMarkers { get; set; } = true;

    /// <summary>The settings window wrote VoiceMarkers = false at every Save from 1.1.39 to 1.1.88 (the option was hidden): that false is not a choice, the first load after the fix turns it back on (Stacy, 2026-11-27).</summary>
    public bool VoiceMarkersMigrated { get; set; }

    /// <summary>A pet's line in the pet list panel and its card in the Pets window light up in purple for a moment when
    /// it gains souls or a level (Aion2PetCollection.Changed). Replaced the banner and fanfare of 0.9.7x (Stacy,
    /// 2026-10-17): nothing is announced or played for pets any more.</summary>
    public bool PetFlash { get; set; } = true;

    /// <summary>Pet ids pinned in the Pets window (what the player is hunting right now).</summary>
    public List<int> PetPins { get; set; } = new();

    /// <summary>Key of the farm zone chosen in the Pets window (Aion2PetZones); null = none.</summary>
    public string? PetFarmZone { get; set; }

    /// <summary>Until 2026-10-17 the one switch of both panels over the game (Ui/PetPanels); now only what a file without
    /// the three switches below falls back to (see <see cref="EffectivePanels"/>), and still written (any panel on) so an
    /// older meter reading the file shows its panels. On for a fresh install (Stacy, 2026-10-17).</summary>
    public bool PetPanels { get; set; } = true;

    /// <summary>The map over the game (tiles, the player's arrow, the Hidden Cubes); null = as <see cref="PetPanels"/>.</summary>
    public bool? MapPanel { get; set; }

    /// <summary>The needed pets' dots on that map; null = on.</summary>
    public bool? MapPetDots { get; set; }

    /// <summary>The pet list panel over the game; null = as <see cref="PetPanels"/>.</summary>
    public bool? PetListPanel { get; set; }

    public OverlayPanels EffectivePanels() => OverlayPanels.From(PetPanels, MapPanel, MapPetDots, PetListPanel);

    /// <summary>Writes the three switches (and the old one, for an older meter).</summary>
    public void SetPanels(OverlayPanels panels)
    {
        MapPanel = panels.Map;
        MapPetDots = panels.PetDots;
        PetListPanel = panels.List;
        PetPanels = panels.Any;
    }

    /// <summary>Locked pet panels let every click through to the game; unlocked they can be dragged, the map zoomed with
    /// the wheel and its dots hovered for the pet's name.</summary>
    public bool PetPanelsLocked { get; set; }

    /// <summary>How opaque the pet panels' dark background is, 0.2 to 1.</summary>
    public double PetPanelsOpacity { get; set; } = 0.85;

    /// <summary>Where the pet panels were dragged to (screen DIPs); null = the default place, right of the screen.</summary>
    public double? PetMapLeft { get; set; }
    public double? PetMapTop { get; set; }
    public double? PetListLeft { get; set; }
    public double? PetListTop { get; set; }

    /// <summary>The pet list's size as dragged by its corner grip (DIPs of its content): width 200 to 700; height null =
    /// as tall as its rows (10 at most), else 100 to 1200 with a scroll for the rest.</summary>
    public double PetListWidth { get; set; } = 210;
    public double? PetListHeight { get; set; }

    /// <summary>How big the whole pet list is drawn, 0.7 to 2 (its corner grip, as the meter's; Stacy, 2026-11-17: "comme le meter"). 1 = the size it always had.</summary>
    public double PetListScale { get; set; } = 1.0;

    /// <summary>Side of the square pet map in px (1 px = 1 m at 100 % zoom), 160 to 600: the Settings slider, or the
    /// map panel's corner grip.</summary>
    public double PetMapSize { get; set; } = 260;

    /// <summary>The pet map's zoom, 0.5 to 2 (the wheel on the unlocked map); 1 = 1 px per metre.</summary>
    public double PetMapZoom { get; set; } = 1.0;

    /// <summary>The boss cast bar over the game (Ui/BossCastBar.cs, SkeeveTV's cast bar): the skill a boss is winding up,
    /// its target and the time left. On by default since Stacy tried it (2026-10-17).</summary>
    public bool BossCastBar { get; set; } = true;

    /// <summary>The new raid's alerts (Ui/RaidAlerts.cs; Stacy, 2026-11-27): the mechanic named in the middle of the screen when the boss winds it up.</summary>
    public bool RaidAlerts { get; set; } = true;

    /// <summary>The calls of the new raid's boss (Stacy, 2026-11-27: one tick per boss; Ludra has no calls yet).
    /// Off by default since 2026-11-28 (Stacy): on screen and aloud only for whoever ticks it.</summary>
    public bool RaidAlertsNewBoss { get; set; }

    /// <summary>1.1.89 shipped the new boss's calls on for everyone: the first load after 1.1.91 turns them off once, a later tick stays.</summary>
    public bool RaidAlertsNewBossMigrated { get; set; }

    /// <summary>The local player's boss fights sent to Aion 2 Forge, Stacy's site (Upload/ForgeUpload.cs; Stacy, 2026-11-28: automatic, can be switched off).</summary>
    public bool ForgeUpload { get; set; } = true;

    /// <summary>The secret of this install that the site ties the character to on the first fight sent (made once, kept).</summary>
    public string? ForgeInstallKey { get; set; }

    /// <summary>... and said aloud.</summary>
    public bool RaidAlertsVoice { get; set; } = true;

    /// <summary>The target's combat power over the game (Ui/TargetPowerPanel.cs; Stacy, 2026-11-13): the player marked with tab or a click.</summary>
    public bool TargetPower { get; set; } = true;

    public bool TargetPowerLocked { get; set; } = true;

    public double? TargetPowerLeft { get; set; }

    public double? TargetPowerTop { get; set; }

    /// <summary>The local player's own combat power, for the colour of the target's: typed in Settings, and taken from the party roster whenever it tells it. 0 = unknown.</summary>
    public int OwnCombatPower { get; set; }

    /// <summary>A locked cast bar lets every click through and shows only real casts; unlocked it can be dragged and
    /// resized, with a sample row. Unlocked by default (Stacy's choice, 2026-10-17).</summary>
    public bool BossCastBarLocked { get; set; }

    /// <summary>How opaque the cast bar's dark background is, 0.3 to 1.</summary>
    public double BossCastBarOpacity { get; set; } = 0.85;

    /// <summary>Where the cast bar was dragged to (screen DIPs); null = above the middle of the screen.</summary>
    public double? BossCastBarLeft { get; set; }
    public double? BossCastBarTop { get; set; }

    /// <summary>The cast bar's width as dragged by its corner grip, 220 to 600 DIPs.</summary>
    public double BossCastBarWidth { get; set; } = 320;

    /// <summary>The dummy test's clock over the game (Ui/DummyTestOverlay.cs): shown with a test (armed, running, finished) and in move mode. On by default.</summary>
    public bool DummyTestOverlay { get; set; } = true;

    /// <summary>Where the dummy test overlay was dragged to (screen DIPs); null = high up on the right of the screen.</summary>
    public double? DummyTestOverlayLeft { get; set; }
    public double? DummyTestOverlayTop { get; set; }

    /// <summary>The dummy test overlay's width as dragged by its corner grip, 200 to 480 DIPs.</summary>
    public double DummyTestOverlayWidth { get; set; } = 250;

    /// <summary>The volume of every sound of the banner, 0 to 1 (a slider, Stacy, 2026-10-15). Half by
    /// default: what the sound files always played at.</summary>
    public double SoundVolume { get; set; } = 0.5;

    /// <summary>Size of the compact overlay, as a factor of its 320 px design (its corner grip).</summary>
    public double OverlayScale { get; set; } = 1.0;

    /// <summary>How opaque the overlay's dark background is, 0.2 (see-through) to 1 (solid).</summary>
    public double OverlayOpacity { get; set; } = 0.6;

    /// <summary>The global shortcuts, as "Ctrl+Alt+H" (see Hotkey.Parse); missing or unusable
    /// entries fall back to the defaults.</summary>
    public Dictionary<MeterHotkey, string> Hotkeys { get; set; } = new();

    public IReadOnlyDictionary<MeterHotkey, Hotkey> EffectiveHotkeys() =>
        Enum.GetValues<MeterHotkey>().ToDictionary(
            action => action,
            action => Hotkey.Parse(Hotkeys.GetValueOrDefault(action)) ?? Hotkey.Defaults[action]);

    /// <summary>"↓ N" damage-received figure on each row's second line (see PlayerRow.DamageTaken).
    /// Off by default, per the user: most players never want this second line at all, so the row
    /// stays at its narrower single-line height until someone opts in.</summary>
    public bool ShowDamageTaken { get; set; }



    /// <summary>Whether finished fights are filed into the local history (History/FightRecorder,
    /// %AppData%\Aion DPS Meter\fights.db). Local only - nothing about it is ever uploaded.</summary>
    public bool RecordFightHistory { get; set; } = true;

    /// <summary>History retention: fights older than this, or beyond the newest
    /// <see cref="HistoryMaxFights"/>, are pruned at startup.</summary>
    public int HistoryRetentionDays { get; set; } = 90;

    public int HistoryMaxFights { get; set; } = 2000;

    /// <summary>GUI display language, an ISO 639-1 code from LocalizationManager.SupportedLanguages
    /// (e.g. "de"), or "" on a fresh install to mean "use whatever LocalizationManager already
    /// auto-detected from the OS at startup, and don't overwrite it here." Independent of Chat.log's
    /// own language (see ChatLogParser's multi-language remarks and Localization.cs) -- this is
    /// purely which language the meter's OWN menus/buttons/labels render in.</summary>
    public string Language { get; set; } = "";

    /// <summary>Whether the meter window starts pinned above every other window, including the game
    /// itself. Defaults to off -- per the user, existing behaviour (an ordinary window, until turned
    /// on from the View menu's "Always on top" toggle) should not change for anyone who never asked
    /// for this. That toggle and this setting are the same value now, not two independent switches:
    /// checking one updates the other and saves immediately, the same save-on-change treatment
    /// CheckForUpdates already gets, so "how I last left it" is what a fresh launch restores.</summary>
    public bool AlwaysOnTopOnStartup { get; set; }

    /// <summary>MainWindow's size/position, saved on close and restored on next launch -- found
    /// necessary by the user, who resized the window and had it reset every restart. All four
    /// null (fresh install / older settings file) means "use the XAML default", not "0x0 at the
    /// origin".</summary>
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }

    /// <summary>Settings window's own size, saved on close - per the user, who resized it (the
    /// Characters tab needs real room) and had it reset every time. Position isn't remembered on
    /// purpose: it always opens CenterOwner'd on MainWindow instead, which stays correct
    /// regardless of where MainWindow itself currently is; only WindowWidth/Height above (the
    /// MAIN window) also remember position, since that one has nothing to center against.</summary>
    public double? SettingsWindowWidth { get; set; }
    public double? SettingsWindowHeight { get; set; }


    /// <summary>Whether the meter asks GitHub for a newer release -- at startup and every five
    /// minutes while it runs (see MainWindow's update timer). Default on, but a real switch and
    /// not a decorative one: this is the program's only outbound network call, and the README
    /// promises that nothing leaves the machine, so anyone who wants that promise kept literally
    /// can turn it off. The "Check for updates" menu item still works when it is off -- that one
    /// is the user asking, not the program deciding.</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>Once: whether the own character profile went to aiondps.com after a login. Uploads are gone (Stacy,
    /// 2026-10-21); kept so older settings files still read, never used.</summary>
    public bool AutoUploadProfile { get; set; }


    /// <summary>Network adapter the Aion 2 packet capture listens on (Aion2/Capture/CaptureAdapters):
    /// null/empty = automatic (the adapter Windows routes internet traffic through), "all" = every
    /// adapter, else a NetworkInterface.Id. Matters when a gaming VPN carries the game's traffic.</summary>
    public string? CaptureAdapterId { get; set; }

    /// <summary>The user's own Aion 2 character name. Aion 2 frames name every player but give no
    /// hint which one is you, so the meter matches this name; it fills it in by itself as soon as
    /// the stream reveals it (a party roster), and Settings lets it be typed for solo play.</summary>
    public string? Aion2CharacterName { get; set; }

    /// <summary>What the packet capture is started with (MainWindow.StartCapture): Save restarts the
    /// capture only when this changed. A restart for nothing ended the running recording (a 5v5 arena
    /// capture of half a second, 2026-10-13) and forgot the group and the names. Empty = none.</summary>
    public (string? Adapter, string? Name) CaptureKey() =>
        (string.IsNullOrWhiteSpace(CaptureAdapterId) ? null : CaptureAdapterId,
         string.IsNullOrWhiteSpace(Aion2CharacterName) ? null : Aion2CharacterName.Trim());








    /// <summary>
    /// Per-user settings location, NOT next to the exe. Beside the exe is where a self-updating
    /// install is least safe to keep anything: Velopack swaps the whole application directory when
    /// an update applies, so settings written there would be replaced along with it. (The same
    /// path was already wrong for the older per-machine MSI, which put the exe under Program Files
    /// where an unprivileged process cannot write at all.)
    /// </summary>
    private static string SettingsPath => Path.Combine(AppDataFolder.Path, "meter-settings.json");

    /// <summary>Where older, elevated builds kept the file. Read once, on first launch after the
    /// upgrade, so an existing Aion folder and character list survive the move instead of the
    /// user finding an empty settings dialog.</summary>
    private static string LegacySettingsPath => Path.Combine(AppContext.BaseDirectory, "meter-settings.json");

    public static MeterSettings Load()
    {
        try
        {
            string path = File.Exists(SettingsPath) ? SettingsPath
                : File.Exists(LegacySettingsPath) ? LegacySettingsPath
                : SettingsPath;

            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<MeterSettings>(File.ReadAllText(path));
                if (loaded is not null)
                {
                    if (!loaded.VoiceMarkersMigrated)
                    {
                        loaded.VoiceMarkers = true;
                        loaded.VoiceMarkersMigrated = true;
                        try
                        {
                            loaded.Save();
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            // saved at the next Save
                        }
                    }

                    if (!loaded.RaidAlertsNewBossMigrated)
                    {
                        loaded.RaidAlertsNewBoss = false;
                        loaded.RaidAlertsNewBossMigrated = true;
                        try
                        {
                            loaded.Save();
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            // saved at the next Save
                        }
                    }

                    if (!loaded.ThemeAutoMigrated)
                    {
                        // before "Auto" existed "Dark" was what nobody had picked: the dates (Halloween, Christmas) should work for them
                        loaded.Theme = string.Equals(loaded.Theme, "Dark", StringComparison.OrdinalIgnoreCase) ? ThemeManager.DefaultTheme : loaded.Theme;
                        loaded.ThemeAutoMigrated = true;
                    }

                    return loaded;
                }
            }
        }
        catch (JsonException)
        {
            // Fall through to defaults -- a corrupt settings file should not block the app from starting.
        }

        return new MeterSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
