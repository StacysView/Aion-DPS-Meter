using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AionDPS.Aion2;
using AionDPS.Aion2.Protocol;
using AionDPS.Combat;
using AionDPS.Combat.Sources;
using AionDPS.Data;
using AionDPS.History;
using AionDPS.Update;
using AionDPS.Upload;
using VelopackUpdateInfo = Velopack.UpdateInfo;

namespace AionDPS.Ui;

/// <summary>
/// The main meter window. Holds its own LiveAggregator, fed from the Aion 2 packet capture.
/// </summary>
public partial class MainWindow : Window
{
    private readonly ObservableCollection<PlayerRow> _rows = new();

    private readonly Dictionary<int, PlayerRow> _rowsByObjectId = new();
    private readonly Dictionary<int, string> _targetNames = new();

    /// <summary>
    /// Identity (name/class/level) per source object id, independent of PlayerRow. RefreshRows
    /// removes and later re-creates a row for any source that drops out of the current Mob/Boss
    /// filter, but a fresh PlayerRow only ever gets "0x########" -- the real identity, set once
    /// directly on the row object, would otherwise be lost for good the moment that row got
    /// filtered out once. Mirrors _targetNames, which already solved the identical problem for
    /// target display names. Reserved for the network (Aion 2 packet-capture) path, which does not
    /// populate it yet -- see ResolveDisplayName's own remarks.
    /// </summary>
    private readonly Dictionary<int, (string Name, string ClassName, int Level)> _playerIdentities = new();

    private readonly LiveAggregator _aggregator = new();
    private NativeOverlay? _overlay;
    private bool _paused;
    private bool _hideUiActive;
    private int _keepOnTopTicks;
    private bool _topmostBeforeHideUi;

    /// <summary>Null = "All" (the Mob/Boss filter's first, always-present entry).</summary>
    private int? _selectedTargetId;

    /// <summary>
    /// Both null = the whole history of whichever target _selectedTargetId names (every kill of it
    /// combined), matching this app's original behavior. Both set = one specific numbered run
    /// picked from the dropdown (see ApplyMobBossSearchFilter's own remarks on why a boss farmed
    /// repeatedly - per the user, "e.g. Raksang Boilheart 5x in a row" - gets split into "#1".."#N"
    /// entries there instead of one entry silently averaging all of them together). Consulted by
    /// RefreshRows (to scope the live table) and the 3-arg BuildEncounterUpload overload (to scope
    /// an upload) - every OTHER place that sets _selectedTargetId directly (not via the dropdown)
    /// must also set these back to null, since they all want that target's full history, not
    /// whatever run happened to be selected in the UI before that code ran.
    /// </summary>
    private DateTime? _selectedRunWindowStart;
    private DateTime? _selectedRunWindowEnd;

    /// <summary>Null = "All" (ClassFilter's first entry, no Tag). Per the user: was purely
    /// decorative until now (see the XAML comment on ClassFilter's own history) -- expected to
    /// actually filter once other players' classes started being detected at all, and an empty
    /// result when nobody of that class is present is the correct, intended behavior, not a bug.</summary>
    private string? _selectedClassFilter;

    /// <summary>Per the user: an option to switch the whole grid to "PVP DMG" - damage against
    /// other PLAYERS only, mobs/bosses excluded. Overrides the Mob/Boss filter (a specific NPC
    /// target means nothing here) rather than combining with it - see RefreshRows/OnPvpOnlyClicked.</summary>
    private bool _pvpOnly;

    /// <summary>Master list backing the Mob/Boss dropdown -- kept separate from MobBossFilter's own
    /// Items, which now show a SEARCH-FILTERED subset (see ApplyMobBossSearchFilter/the
    /// SearchableComboBox template in the XAML). RefreshMobBossFilterItems's dedup and "upload
    /// every boss since Clear" (OnUploadLastRunClicked) both need the full, unfiltered set
    /// regardless of whatever the user currently has typed into the search box.</summary>
    private readonly List<(int TargetId, string Name)> _mobBossEntries = new();

    /// <summary>The XAML-declared "All" entry, captured once in the constructor so
    /// ApplyMobBossSearchFilter can keep re-inserting this SAME instance (preserving its
    /// {local:Loc Main.FilterAllTargets} binding) instead of fabricating a plain-text replacement every
    /// time the list rebuilds.</summary>
    // Replaced with a fresh item on every rebuild of the dropdown (see ApplyMobBossSearchFilter):
    // re-adding the same ComboBoxItem right after Items.Clear() can still have the old logical
    // parent and throws "Das Element besitzt bereits ein logisches übergeordnetes Element".
    private bool _mobBossFilterNeedsRebuild;

    /// <summary>How many runs the dropdown's targets had at its last rebuild: a retry after a wipe,
    /// or a second pull after a pause, adds a "#2" entry to a target the list already holds.</summary>
    private int _mobBossRunCount;
    private ComboBoxItem _mobBossAllItem;
    private readonly object? _mobBossAllContent;
    private readonly BindingBase? _mobBossAllContentBinding;
    private readonly object? _mobBossAllTag;

    /// <summary>Found once, in OnWindowLoaded, via the SearchableComboBox template's
    /// PART_SearchBox -- null until then, and also whenever the template hasn't produced one for
    /// some reason (defensive; every code path already tolerates a no-op filter in that case).</summary>
    private TextBox? _mobBossSearchBox;

    /// <summary>Mirror MeterSettings.ShowShareBars/ShowDamageTaken - cached here because
    /// RefreshRows runs every second and must not re-read the settings file each time.</summary>
    private bool _showShareBars = true;
    private bool _compactOverlay;

    /// <summary>What the rows show: damage dealt, healing done, or damage taken (with deaths) -
    /// Mode menu, the compact overlay's header, or Ctrl+Alt+M, which go round the three.</summary>
    private enum MeterMode { Damage, Heal, Taken }

    private MeterMode _mode;

    private bool _healMode => _mode == MeterMode.Heal;

    private bool _takenMode => _mode == MeterMode.Taken;

    // The deaths of the rows shown in taken mode and the span they cover, for the player details.
    private readonly Dictionary<int, List<Death>> _deathsById = new();
    private (DateTime Start, DateTime End)? _takenSpan;
    private bool _autoReset = true;
    /// <summary>Whose rows are shown: everybody, the own group, or the raid (two groups together).
    /// Taken from SkeeveAN/Aion-DPS-Meter 0.10.17-0.10.18 (his "Corps").</summary>
    /// <summary>The overlay's tabs. Pvp is the PvP mode (damage against other players) with the Group scope: only the group's own players are shown, not their opponents
    /// (Stacy, 2026-10-29: "que les gens de mon groupe"); it is not remembered, the meter starts on the last of the other three.</summary>
    private enum MeterScope { All, Group, Raid, Pvp }

    private MeterScope _scope = MeterScope.Group;

    // The players who fought the same monsters as the group (see ComputeAlongside): the raid's other
    // group, and the group itself until its roster is read.
    private HashSet<int> _alongsideIds = new();

    // The PvP tab's opponents (see ComputeOpponents): the players outside the group who hit one of its members.
    private HashSet<int> _opponentIds = new();
    private const int MaxRaidPlayers = 10;

    // Everyone the party roster named since the data was last cleared. Leaving the group (after the
    // boss is dead, out of the instance) empties the roster, but the fight on screen is still that
    // group's: the group scope keeps showing them.
    private readonly HashSet<string> _groupNames = new(StringComparer.Ordinal);

    // Whether the rows on screen were drawn with a roster known (see OnPollTimerTick).
    private bool _rosterKnownShown;

    private bool _showBossHp;

    /// <summary>Silence after which the next damage starts a new fight (MeterSettings.AutoReset and
    /// AutoResetSeconds).</summary>
    private TimeSpan _autoResetIdle = TimeSpan.FromSeconds(10);
    private HpCheckResult? _lastHpCheck;
    private bool _showDamageTaken;
    /// <summary>Avoided attacks and kill announcements from the source, kept beside the
    /// aggregator's damage events (they are not DamageEvents - see Combat/Sources). Cleared with
    /// the damage data; scoped to the shown window at refresh time like everything else.</summary>
    private readonly List<AvoidEvent> _avoids = new();
    private readonly List<KillEvent> _kills = new();


    // The last overlay fights (History/RecentFights). The store is opened once and shared between
    // RecordFinishedFights (files the fight on screen at each reset) and the history window.
    // _historyMode is never set any more - a past fight opens in its own window, the overlay stays
    // live - and only keeps the old banner's way back harmless.
    private FightStore? _fightStore;
    private FightHistoryWindow? _fightHistoryWindow;
    // The timed dummy test (Ui/DummyTestController): fed from the poll below, its own dummy-runs.db. Opened once with the fight history.
    private DummyTestController? _dummyTest;
    private DummyTestWindow? _dummyTestWindow;
    private DummyTestOverlay? _dummyTestOverlay;
    // The pet map and pet list over the game (a setting), following the Aion 2 source's collection and place.
    private PetPanelSet? _petPanels;
    private bool _petPanelsFailed; // the panels closed themselves on an error: not again before the next start
    private bool _petPanelsHiddenByKey; // hidden with the map shortcut (F10) until it is pressed again; not kept after a restart
    private BossCastBarPanel? _castBar;
    private TargetPowerPanel? _targetPower;
    private MenuWatcher? _menuWatcher;
    private readonly Aion2Duels _duels = new(Path.Combine(AppDataFolder.Path, "duels.json"));
    private readonly PvpWatch _pvpWatch = new();
    private DateTime _lastPvpSound = DateTime.MinValue;
    private bool _pvpAuto = true, _pvpNear = true, _pvpTargeted = true;
    private bool _targetPowerFailed;
    private bool _castBarFailed; // the cast bar closed itself on an error: not again before the next start
    private bool _recordFightHistory = true;
    private bool _historyMode;

    /// <summary>"Minimize to system tray" (OnMinimizeToTrayClicked) - null until the first time
    /// it's actually used, so a user who never touches this never costs a single Shell_NotifyIcon
    /// call.</summary>
    private TrayIcon? _trayIcon;
    private int _historyTickCounter;
    /// <summary>Set by the console test modes before they construct the window: nothing may open a dialog.</summary>
    internal static bool Headless { get; set; }

    private string? _currentServerDisplayName;

    // Where combat data comes from (see Combat/Sources/ICombatSource) - the Aion 2 packet source; its Entities directory is what RefreshRows/RefreshMobBossFilterItems resolve names
    // through for ids this window didn't assign itself. Null until Settings name an install folder.
    private ICombatSource? _source;
    private CharacterWindow? _characterWindow;
    /// <summary>Display refreshes per second: the capture itself is continuous, this is how often the
    /// rows and the overlay take in what arrived.</summary>
    private const int PollsPerSecond = 4;

    private readonly DispatcherTimer _pollTimer = new() { Interval = TimeSpan.FromMilliseconds(1000 / PollsPerSecond) };

    /// <summary>Five minutes, per the user. GitHub's anonymous API allows 60 requests an hour per
    /// IP, so 12 is comfortably inside it even with a second client running alongside.</summary>
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromMinutes(5) };

    // The overlay's Rift / Shugo countdowns tick on their own: the rows only refresh on new hits.
    private readonly DispatcherTimer _eventsTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _showRiftTimer;
    private bool _showShugoTimer;
    // The mid-screen Shugo reminders (a setting), and the last one shown: one of each per opening.
    private bool _shugoReminder;
    private Schedule.ShugoAlert? _shugoReminded;
    // The watched field bosses (footer, and a mid-screen reminder - settings), and the last reminder shown.
    private bool _showFieldBossTimer;
    private bool _fieldBossReminder;
    private List<int> _watchedFieldBosses = [];
    private readonly HashSet<Schedule.BossAlert> _bossReminded = [];
    private static readonly System.Windows.Media.Brush EventOpenBrush = FrozenBrush(0x5B, 0xD7, 0x5B);

    // The banner at a boss's death (Combat/LowDpsTease, Ui/TeaseBanner): the two settings, the deaths
    // already shown (boss id, time of its 0 reading) and the phrases' decks - Tease.Phrase.1-30 take
    // the DPS, Tease.Named.1-40 the name and the DPS, Tease.Deaths.1-20 the name and the deaths,
    // Tease.Mvp.1-6 the name and the DPS; and a deck per player with jokes of their own
    // (PersonalTeases). Around Halloween (LowDpsTease.IsHalloween), Tease.Halloween.1-11 (the name and
    // the DPS) and Tease.HalloweenDeaths.1-6 (the name and the deaths) come one time in two.
    private const int TeasePlainPhrases = 30, TeaseNamedPhrases = 40, TeaseDeathPhrases = 20, TeaseMvpPhrases = 6;
    private const int TeaseHalloweenPhrases = 11, TeaseHalloweenDeathPhrases = 6;
    private const int TeaseChristmasPhrases = 10, TeaseChristmasDeathPhrases = 6, TeaseChristmasMvpPhrases = 6;
    private readonly PhraseDeck _teaseChristmasPhrases = new(TeaseChristmasPhrases);
    private readonly PhraseDeck _teaseChristmasDeathPhrases = new(TeaseChristmasDeathPhrases);
    private readonly PhraseDeck _teaseChristmasMvpPhrases = new(TeaseChristmasMvpPhrases);
    private readonly Dictionary<string, PhraseDeck> _personalChristmasDecks = new(StringComparer.OrdinalIgnoreCase);
    private readonly PhraseDeck _teaseHalloweenPhrases = new(TeaseHalloweenPhrases);
    private readonly PhraseDeck _teaseHalloweenDeathPhrases = new(TeaseHalloweenDeathPhrases);
    private readonly Dictionary<string, PhraseDeck> _personalTeaseDecks = new(StringComparer.OrdinalIgnoreCase);
    private bool _teaseLowDps = true;
    private bool _teaseSound = true;
    private bool _runDeathsRecap = true;
    private bool _ludraAutoRecord;
    private bool _voiceMarkersEnabled;
    private double _soundVolume = 0.5;
    private int _teaseTicks;
    private readonly HashSet<(int Boss, DateTime DiedAt)> _teasedDeaths = new();
    private readonly PhraseDeck _teasePhrases = new(TeasePlainPhrases + TeaseNamedPhrases);
    private readonly PhraseDeck _teaseDeathPhrases = new(TeaseDeathPhrases);
    private readonly PhraseDeck _teaseMvpPhrases = new(TeaseMvpPhrases);

    private static System.Windows.Media.Brush FrozenBrush(byte r, byte g, byte b)
    {
        var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>The update already downloaded and staged, so a repeating check does not fetch the
    /// same one twelve times an hour -- and so clicking the notice knows what to restart into.
    /// Aliased because Velopack's UpdateInfo would otherwise collide with nothing in particular,
    /// but reads ambiguously next to this project's own update code.</summary>
    private VelopackUpdateInfo? _downloadedUpdate;

    /// <summary>The update the in-app restart card (UpdateRestartOverlay) is currently offering,
    /// so its two buttons know what to act on without re-threading it through the event args.</summary>
    private VelopackUpdateInfo? _pendingRestartUpdate;

    public MainWindow()
    {
        InitializeComponent();

        // Captured now, before anything ever rebuilds MobBossFilter.Items, so
        // ApplyMobBossSearchFilter can keep re-inserting this exact instance rather than a plain
        // "All" it would have to build itself -- this one keeps the XAML {local:Loc Main.FilterAllTargets}
        // binding, which is only set up once, at parse time, on this specific object.
        _mobBossAllItem = (ComboBoxItem)MobBossFilter.Items[0]!;
        _mobBossAllContent = _mobBossAllItem.Content;
        // The XAML item's text is a localisation binding; a fresh item gets the same binding.
        _mobBossAllContentBinding = BindingOperations.GetBindingBase(_mobBossAllItem, ContentControl.ContentProperty);
        _mobBossAllTag = _mobBossAllItem.Tag;
        Loaded += OnWindowLoaded;

        // Version in the title, read back from the assembly rather than typed here a second time:
        // AionDPS.csproj's <Version> is the only place it is written. Needed because builds are
        // handed around the group by hand -- a screenshot or a Chat.log recorded by someone else is
        // otherwise impossible to pin to a build, which already cost a round of guesswork once.
        Title = AppVersion.Text.Length > 0 ? $"Aion DPS {AppVersion.Text}" : "Aion DPS";

        PlayersGrid.ItemsSource = _rows;
        OverlayContent.ItemsSource = _rows;
        CompactOverlayRows.ItemsSource = _rows;

        // Per the user: the list must sort itself by damage, highest first, not just show rows in
        // whatever order they were first discovered in. IsLiveSorting (not just SortDescriptions
        // alone) is what keeps it re-sorted as damage keeps changing live -- plain
        // SortDescriptions only sorts once, at binding time; without live sorting the row order
        // would freeze after the initial snapshot and never reflect who's actually ahead now.
        var playersView = (ListCollectionView)CollectionViewSource.GetDefaultView(_rows);
        // The PvP tab lists the group first and its opponents under it (PlayerRow.IsOpponent; false everywhere else).
        playersView.SortDescriptions.Add(new SortDescription(nameof(PlayerRow.IsOpponent), ListSortDirection.Ascending));
        playersView.SortDescriptions.Add(new SortDescription(nameof(PlayerRow.Damage), ListSortDirection.Descending));
        playersView.IsLiveSorting = true;
        playersView.LiveSortingProperties.Add(nameof(PlayerRow.IsOpponent));
        playersView.LiveSortingProperties.Add(nameof(PlayerRow.Damage));

        _pollTimer.Tick += OnPollTimerTick;

        // Both automatic checks are silent: a downloaded version shows the overlay's update button
        // (OverlayUpdateButton). The startup check used to be announced, but its restart card lives
        // in the full window, which the overlay-only meter never shows - only the "latest version"
        // and "could not reach GitHub" boxes came through. Fire-and-forget on purpose -- an update
        // check must never delay the window appearing.
        // Not in the headless test modes (aion2-ui-test, aion2-ui-live, aion2-upload-dryrun): they build
        // this window without showing it, and the announced check would put a message box on the
        // user's screen - from a build folder, where there is never an Update.exe.
        if (!Headless)
        {
            _updateTimer.Tick += (_, _) => _ = RunUpdateCheck(announceResult: false);
            _updateTimer.Start();
            _ = RunUpdateCheck(announceResult: false);
        }

        var settings = MeterSettings.Load();

        // Empty means "a fresh install, or a settings file older than this feature" -- leave
        // LocalizationManager on whatever it already auto-detected from the OS at construction
        // time (see its DetectSystemLanguage remarks) rather than forcing English.
        if (settings.Language.Length > 0)
        {
            LocalizationManager.Instance.Language = settings.Language;
        }

        // Same value as the View menu's "Always on top" toggle (see OnAlwaysOnTopClicked) --
        // applied here so a saved preference survives a restart, not just a runtime toggle.
        Topmost = settings.AlwaysOnTopOnStartup;
        AlwaysOnTopMenuItem.IsChecked = settings.AlwaysOnTopOnStartup;

        RestoreWindowGeometry(settings);
        if (!Headless)
        {
            // Before the capture, so a boss list or a pickup seen at once is not overwritten by the file loaded after it.
            try
            {
                Aion2.Aion2FieldBosses.EnablePersistence();
                Aion2.Aion2Loot.EnablePersistence();
                Aion2.Aion2Tickets.EnablePersistence();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // an unreadable save file must not stop the meter
            }
        }

        StartCapture(settings);
        InitializeFightHistory(settings);
        _dummyTest ??= DummyTestController.Open(() => _source?.Entities as Aion2.Aion2EntityDirectory);
        RefreshCharacterSettings(settings);
    }

    /// <summary>Applies a previously saved size/position, if any -- see SaveWindowGeometry, its
    /// counterpart on close. Left null-checked separately from Width/Height since a user who's
    /// only ever resized (not moved) the window would have one pair set and the other still
    /// null. No longer also restores Name/Damage-DPS column widths -- those two independently-
    /// resizable columns were merged into one Width="*" PlayerColumn (see its own remarks in
    /// MainWindow.xaml) that always fills whatever this window's own persisted width leaves it.</summary>
    private void RestoreWindowGeometry(MeterSettings settings)
    {
        if (settings.WindowWidth is double width && settings.WindowHeight is double height)
        {
            Width = width;
            Height = height;
        }

        if (settings.WindowLeft is double left && settings.WindowTop is double top)
        {
            Left = left;
            Top = top;
        }
    }

    /// <summary>Persists the current size/position so it survives a restart -- found necessary by
    /// the user, who resized the window and had it reset every time. Reads WindowState-independent
    /// values (RestoreBounds instead of Width/Height/Left/Top directly) so a maximized or minimized
    /// window on close doesn't save that transient state as if it were the normal size. See
    /// RestoreWindowGeometry's own remarks for why column widths are no longer part of this.</summary>
    private void SaveWindowGeometry(MeterSettings settings)
    {
        Rect bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        // Closed while the compact overlay is up: the window has the panel's size, not its own.
        settings.WindowWidth = _sizeBeforeCompactOverlay?.Width ?? bounds.Width;
        settings.WindowHeight = _sizeBeforeCompactOverlay?.Height ?? bounds.Height;
        settings.WindowLeft = bounds.X;
        settings.WindowTop = bounds.Y;
    }

    /// <summary>Re-reads the display settings - called once at startup and again after Settings is saved.</summary>
    private void RefreshCharacterSettings(MeterSettings settings)
    {
        _showShareBars = settings.ShowShareBars;
        // This build is the compact overlay only (no full window to switch to).
        _compactOverlay = true;
        _autoReset = settings.AutoReset;
        _autoResetIdle = TimeSpan.FromSeconds(Math.Clamp(settings.AutoResetSeconds, 1, 600));
        _scope = Enum.TryParse(settings.ViewScope, true, out MeterScope scope) && scope != MeterScope.Pvp ? scope : MeterScope.Group;
        UpdateScopeControls();
        _showBossHp = settings.ShowBossHp;
        _showRiftTimer = settings.ShowRiftTimer;
        _showShugoTimer = settings.ShowShugoTimer;
        _shugoReminder = settings.ShugoReminder;
        ApplyFieldBossSettings(settings);
        _teaseLowDps = false; // removed, whatever an old settings file says
        _teaseSound = settings.TeaseSound;
        _runDeathsRecap = settings.RunDeathsRecap;
        _bossStartSound = settings.BossStartSound;
        _victorySound = settings.VictorySound;
        _battleMusicSound = settings.BattleMusicSound;
        _xpBarOn = settings.MonstersXpBar;
        ApplyXpBarSetting();
        string fontName = string.IsNullOrWhiteSpace(settings.MonstersFont) ? "pixel" : settings.MonstersFont;
        if (fontName != _monstersFontName)
        {
            _monstersFontName = fontName;
            ApplyMonstersFont();
        }
        else if (fontName != "pixel")
        {
            ScreenAnnounce.Family = ThemeFont();
        }

        string lookName = settings.MonstersLook is "light" or "slate" ? settings.MonstersLook : "dark";
        if (lookName != _monstersLookName)
        {
            _monstersLookName = lookName;
            if (_monstersSkinned)
            {
                ApplyMonstersColours();
            }
        }

        if (!_battleMusicSound)
        {
            BattleMusic.Stop();
        }
        _ludraThemeSound = settings.LudraThemeSound;
        _cubeOpenSound = settings.CubeOpenSound;
        HookChestSound();
        _momentVolume = settings.MomentSoundVolume;
        BackgroundMusic.Configure(settings.MusicVolume, settings.MusicPaused);
        if (!_ludraThemeSound)
        {
            MomentSound.Stop(MomentSound.LudraTheme);
        }

        if (!_bossStartSound)
        {
            MomentSound.Stop(MomentSound.BossStart);
        }
        _ludraAutoRecord = settings.LudraAutoRecord;
        _voiceMarkersEnabled = settings.VoiceMarkers;
        UpdateVoiceMarkers();
        _cubeSound = settings.CubeSound;
        _cubeSoundKind = settings.CubeSoundKind;
        SoundMix.Master = Math.Clamp(double.IsFinite(settings.MasterVolume) ? settings.MasterVolume : SoundMix.DefaultMaster, 0, 1);
        _pvpAuto = settings.PvpAuto;
        _pvpNear = settings.PvpAlertNear;
        _pvpTargeted = settings.PvpAlertTargeted;
        _cubeVolume = Math.Clamp(double.IsFinite(settings.CubeSoundVolume) ? settings.CubeSoundVolume : 0.7, 0, 1);
        _cubeDistance = settings.CubeDistance;
        _showMapOnCube = settings.ShowMapOnCube;
        ShortcutBar.Visibility = settings.ShortcutBar ? Visibility.Visible : Visibility.Collapsed;
        _themeName = settings.Theme;
        _cubeAlwaysOn = settings.CubeAlwaysOn;
        SyncSideWindows(settings);
        ApplyPetPanels(settings);
        ApplyCastBar(settings);
        _soundVolume = Math.Clamp(double.IsFinite(settings.SoundVolume) ? settings.SoundVolume : 0.5, 0, 1);
        UpdateEventTimers();
        SetCompactOverlayScale(settings.OverlayScale);
        // Both overlay looks paint their background with this brush (DynamicResource): the theme's two
        // surface colours, lighter at the top (the "modern classic" look, 2026-10-15; per theme since
        // 2026-10-17), at the set opacity. Settings' Saved applies the theme before coming here.
        double opacity = Math.Clamp(double.IsFinite(settings.OverlayOpacity) ? settings.OverlayOpacity : 0.6, 0.2, 1.0);
        Resources["Brush.OverlayBg"] = ThemeManager.OverlayBackground(Application.Current.Resources, opacity);
        _overlayOpacity = opacity;
        ApplySeasonLooks();
        if (_hideUiActive)
        {
            ShowOverlayPanels();
        }
        _showDamageTaken = settings.ShowDamageTaken;
    }

    /// <summary>
    /// (Re)starts the Aion 2 packet capture with the given settings (adapter, own character name) -
    /// called once at startup and again after Settings is saved.
    /// </summary>
    private void StartCapture(MeterSettings settings)
    {
        // A running diagnostic recording goes on in the same file with the new source: it only stops
        // with its own button (a restart once ended it after half a second, 2026-10-13).
        string? recording = _diagnosticFile;
        _diagnosticFile = null;
        _pollTimer.Stop();
        ReplaceSource(null);

        var source = new Aion2PacketCombatSource(Aion2Protocol.Load(), settings.CaptureAdapterId, settings.Aion2CharacterName, Aion2CharacterStore.DefaultPath, AppDataFolder.Path);
        // Remember the name the stream reveals, so the next (solo) session knows it without a party.
        // The own character record names the local player for certain: remember it, and replace a
        // name saved earlier when it differs (a roster guess could once save a team mate's name).
        source.LocalNameLearned += learned =>
        {
            var current = MeterSettings.Load();
            if (current.Aion2CharacterName != learned)
            {
                current.Aion2CharacterName = learned;
                current.Save();
                (source.Entities as Aion2EntityDirectory)?.SetConfiguredLocalName(learned);
            }
        };
        ReplaceSource(source);
        if (recording is not null)
        {
            source.StartRecording(recording, append: true);
            _diagnosticFile = recording;
        }

        // The upload entries appear once the own character is known (see RefreshUploadAvailability).
        if (source.Entities is Aion2EntityDirectory entities)
        {
            entities.CharacterChanged += _ => Dispatcher.BeginInvoke(new Action(() =>
            {
                RefreshUploadAvailability();
            }));
        }

        _pollTimer.Start();
        _eventsTimer.Tick += (_, _) =>
        {
            UpdateEventTimers();
            CheckShugoReminder();
            CheckBossReminder();
            Aion2.Aion2Tickets.Flush(); // the Recap du jour counters: written at most every 5 s, only when something changed
            // Halloween and Christmas come (or go) at midnight, the meter left running.
            if (HalloweenWanted() != _halloweenLook || ChristmasWanted() != _christmasLook || WinterWanted() != _winterLook || MonstersWanted() != _monstersLook)
            {
                ApplySeasonLooks();
            }
        };
        _eventsTimer.Start();
        _cubeTimer.Tick += (_, _) => TickHiddenCubes();
        _cubeTimer.Start();
    }

    private readonly DispatcherTimer _cubeTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private bool _cubeSound = true;
    private string _cubeSoundKind = "ping";
    private double _cubeVolume = 0.7;
    private bool _cubeDistance = true;
    private double? _cubeMeters;
    private string? _cubeArrow;
    private DateTime _lastCubeBeep = DateTime.MinValue;
    private int _cubeArrivals = -1;
    private int _giantCubeArrivals;
    private bool _cubeAlwaysOn;
    private string? _petMapKey;

    /// <summary>
    /// The Hidden Cube nearby (Aion2HiddenCubes): its distance for the footer and, sound on, a beep like a parking sensor -
    /// every 2 s from 60 m down to 0.15 s within 3 m. Silent while the player's own position is unknown or older than 5 s.
    /// </summary>
    /// <summary>The deaths between the local player and another player go to the score of the duels (<see cref="Aion2Duels"/>).</summary>
    private void NoteDuels(IReadOnlyList<KillEvent> kills, Aion2.Aion2EntityDirectory directory)
    {
        foreach (KillEvent kill in kills)
        {
            if (directory.IsLocalPlayer(kill.VictimObjectId))
            {
                directory.NoteLocalDeath(); // dead: nobody is targeted any more, and the killer the game points him at is ignored (the power panel goes)
            }

            if (kill.KillerObjectId is not int killer || !kill.VictimIsPlayer)
            {
                continue;
            }

            if (directory.IsLocalPlayer(kill.VictimObjectId) && !directory.IsLocalPlayer(killer) && directory.IsKnownPlayer(killer) && directory.NameFor(killer) is { } killerName)
            {
                _duels.Note(killerName, killedMe: true, kill.Timestamp.ToUniversalTime());
            }
            else if (directory.IsLocalPlayer(killer) && directory.IsKnownPlayer(kill.VictimObjectId) && directory.NameFor(kill.VictimObjectId) is { } victimName)
            {
                _duels.Note(victimName, killedMe: false, kill.Timestamp.ToUniversalTime());
            }
        }
    }

    /// <summary>The PvP alerts (an enemy in view, an enemy marking the player): on in the Abyss, off outside.</summary>
    private int _targetZone, _targetLocalId = -1;

    /// <summary>The target of the local player is let go with a change of zone or of his own id (he died and came back): the game does not always say "no target" then.</summary>
    private void ForgetTargetOnRespawn(Aion2PacketCombatSource live, Aion2EntityDirectory entities)
    {
        int zone = live.Position.ZoneId, local = entities.LocalPlayerId;
        if ((_targetZone != 0 && zone != _targetZone) || (_targetLocalId >= 0 && local >= 0 && local != _targetLocalId))
        {
            entities.SetLocalTarget(0);
            // The players in view are forgotten by the decoder itself, in the order of the frames (a clear from here came late and wiped the players just announced).
        }

        _targetZone = zone;
        _targetLocalId = local;
    }

    private void TickPvp()
    {
        if (_source is Aion2PacketCombatSource { Entities: Aion2EntityDirectory targetEntities } targetLive)
        {
            ForgetTargetOnRespawn(targetLive, targetEntities);
        }

        if (!_pvpAuto || _source is not Aion2PacketCombatSource { Entities: Aion2EntityDirectory entities } live)
        {
            return;
        }

        // The PvP view itself already comes and goes with the Abyss (CheckAutoScope); this is the alerts, on in the Abyss and off outside.
        IReadOnlyList<PvpAlert> alerts = _pvpWatch.Poll(entities, live.Position.ZoneId, DateTime.UtcNow, _pvpNear, _pvpTargeted);

        // One sound at a time, not a burst when many players mark the player at once.
        if (alerts.Count > 0 && DateTime.UtcNow - _lastPvpSound >= TimeSpan.FromSeconds(3))
        {
            _lastPvpSound = DateTime.UtcNow;
            if (alerts.Any(a => a.Kind == PvpAlertKind.TargetedByEnemy))
            {
                CubeSound.PlayPvpTargeted(_cubeVolume);
            }
            else
            {
                CubeSound.PlayPvpNear(_cubeVolume);
            }
        }
    }

    private void TickHiddenCubes()
    {
        TickPvp();
        double? meters = null;
        string? arrow = null;
        // No Hidden Cube key in the bag: nothing to open a cube with, so the detector stays quiet (unless it is forced on).
        // The gate is per cube: a Giant Cube takes 5 keys, a normal one 1 (a bag of 2 keys: the normal cubes sound, the giant ones do not).
        long? keys = Aion2Stock.HiddenCubeKeys();
        bool normalOn = Aion2HiddenCubes.DetectorActive(keys, _cubeAlwaysOn, false);
        bool giantOn = Aion2HiddenCubes.DetectorActive(keys, _cubeAlwaysOn, true);
        bool detector = normalOn || giantOn;
        // A cube just appeared (the game announces one only within some 100-120 m): one chime at once, before the radar beeps
        // that wait for the player's own place. The first tick only takes the count (no chime for cubes seen at start).
        if (_source is Aion2PacketCombatSource mapWatch)
        {
            // Changing map lets go of a zone followed by hand in the pet panels (Stacy, 2026-11-13): the map then follows where the player is.
            string? mapKey = mapWatch.Position.Map?.Key;
            if (mapKey is not null && _petMapKey is not null && mapKey != _petMapKey)
            {
                MeterSettings pets = MeterSettings.Load();
                if (pets.PetFarmZone is not null)
                {
                    Ui.PetChoices.Save(pets.PetPins, null);
                }
            }

            _petMapKey = mapKey ?? _petMapKey;
        }

        if (_source is Aion2PacketCombatSource source)
        {
            int arrivals = source.Cubes.Arrivals - source.Cubes.GiantArrivals;
            int giantArrivals = source.Cubes.GiantArrivals;
            bool arrived = _cubeArrivals >= 0 && ((arrivals > _cubeArrivals && normalOn) || (giantArrivals > _giantCubeArrivals && giantOn));
            if (arrived && _cubeSound)
            {
                CubeSound.PlayArrival(_cubeVolume); // the season's sound comes with the theme
                _lastCubeBeep = DateTime.UtcNow; // the next radar beep waits its turn after the chime
            }

            if (arrived && _showMapOnCube)
            {
                ShowMapForCube();
            }

            _cubeArrivals = arrivals;
            _giantCubeArrivals = giantArrivals;
        }

        if (detector && _source is Aion2PacketCombatSource aion2 && aion2.Position.Last is { } me && DateTime.UtcNow - me.At.ToUniversalTime() < TimeSpan.FromSeconds(5))
        {
            aion2.Cubes.DropFar(me.X, me.Y);
            meters = aion2.Cubes.NearestMeters(me.X, me.Y, me.At, normalOn, giantOn);
            // The way to it, as the pet map draws the world (map north up).
            if (aion2.Cubes.Nearest(me.X, me.Y, me.At, normalOn, giantOn) is { } cube)
            {
                arrow = Aion2HiddenCubes.Direction(me.X, me.Y, cube.X, cube.Y);
            }
        }

        bool shownChanged = (_cubeMeters is null) != (meters is null) || (meters is double m && _cubeMeters is double old && Math.Round(m) != Math.Round(old))
            || arrow != _cubeArrow;
        _cubeMeters = meters;
        _cubeArrow = arrow;
        if (shownChanged && _cubeDistance)
        {
            UpdateEventTimers();
        }

        if (meters is double near && _cubeSound && (DateTime.UtcNow - _lastCubeBeep).TotalSeconds >= Aion2HiddenCubes.BeepInterval(near))
        {
            _lastCubeBeep = DateTime.UtcNow;
            CubeSound.Play(_cubeSoundKind, _cubeVolume);
        }
    }

    /// <summary>Swaps the combat source. Handlers are subscribed once per source - the source
    /// itself forwards from whatever parser/capture it currently holds, so a "Reload from Chat.log"
    /// swapping the parser underneath never needs this window to re-subscribe.</summary>
    private void ReplaceSource(ICombatSource? source)
    {
        _petPanels?.Close(); // So do the panels.
        _petPanels = null;
        _castBar?.CloseBar(); // and the cast bar, which follows the source's directory
        _castBar = null;
        _targetPower?.ClosePanel();
        _targetPower = null;
        _source?.Dispose();
        _source = source;
        if (source is null)
        {
            return;
        }

        source.CommandReceived += OnChatCommand;
        source.StatusChanged += OnSourceStatusChanged;
        source.Start();
        MeterSettings loaded = MeterSettings.Load();
        ApplyPetPanels(loaded);
        ApplyCastBar(loaded);
    }

    /// <summary>Shows the target's combat power (<see cref="TargetPowerPanel"/>) when it is on and the source is the packet capture; closes it otherwise.
    /// Called wherever the cast bar is applied.</summary>
    private void ApplyTargetPower(MeterSettings settings)
    {
        if (Headless || !settings.TargetPower || _source is not Aion2PacketCombatSource { Entities: Aion2EntityDirectory entities })
        {
            _targetPower?.ClosePanel();
            _targetPower = null;
            return;
        }

        if (_targetPowerFailed || _targetPower?.Failed == true)
        {
            _targetPowerFailed = true;
            return;
        }

        try
        {
            if (_targetPower is null || _targetPower.IsClosed || !ReferenceEquals(_targetPower.Entities, entities))
            {
                _targetPower?.ClosePanel();
                _targetPower = new TargetPowerPanel(entities, _duels, () => (_source as Aion2PacketCombatSource)?.Position.ZoneId ?? 0);
                _targetPower.SetHidden(WindowState == WindowState.Minimized);
            }

            _targetPower.Apply(settings);
            _targetPowerFailed = _targetPower.Failed;
        }
        catch (Exception e)
        {
            System.Diagnostics.Trace.WriteLine("[target power] not shown after an error: " + e.GetType().Name + ": " + e.Message);
            _targetPowerFailed = true;
            _targetPower = null;
        }
    }

    private Aion2BossCasts? _alertCasts;
    private bool _raidAlertsScreen, _raidAlertsVoice, _raidAlertsNewBoss;

    /// <summary>The new raid's alerts: listens to the boss windups of the capture while one of the two settings is on (the window listens once, the settings are read at each windup).</summary>
    private void ApplyRaidAlerts(MeterSettings settings)
    {
        _raidAlertsScreen = settings.RaidAlerts;
        _raidAlertsVoice = settings.RaidAlertsVoice;
        _raidAlertsNewBoss = settings.RaidAlertsNewBoss;
        _momentVolume = settings.MomentSoundVolume;
        Aion2BossCasts? casts = _source is Aion2PacketCombatSource { Entities: Aion2EntityDirectory dir } && !Headless ? dir.Casts : null;
        if (ReferenceEquals(casts, _alertCasts))
        {
            return;
        }

        if (_alertCasts is not null)
        {
            _alertCasts.Windup -= OnRaidWindup;
        }

        _alertCasts = casts;
        if (casts is not null)
        {
            casts.Windup += OnRaidWindup;
        }
    }

    private void OnRaidWindup(CastNotice cast)
    {
        if (!_raidAlertsNewBoss || !_raidAlertsScreen && !_raidAlertsVoice || RaidAlerts.KeyOf(cast.SkillId) is not string key)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (_source is Aion2PacketCombatSource { Entities: Aion2EntityDirectory dir } && BossCastBarData.IsBoss(dir, cast.Actor) && !dir.IsKnownPlayer(cast.Actor))
            {
                RaidAlerts.Fire(key, LocalizationManager.Instance.Language, _raidAlertsScreen, _raidAlertsVoice, _momentVolume);
            }
        });
    }

    /// <summary>Shows the boss cast bar (<see cref="BossCastBarPanel"/>) when it is on and the source is the packet capture
    /// (it reads the windup frames through the source's directory), and closes it otherwise. Called with each new source and
    /// after Settings is saved.</summary>
    internal void ApplyCastBar(MeterSettings settings)
    {
        ApplyTargetPower(settings);
        ApplyRaidAlerts(settings);
        if (Headless || !settings.BossCastBar || _source is not Aion2PacketCombatSource { Entities: Aion2EntityDirectory entities })
        {
            _castBar?.CloseBar();
            _castBar = null;
            return;
        }

        // A bar that closed itself on an error stays closed until the meter restarts (the setting is kept).
        if (_castBarFailed || _castBar?.Failed == true)
        {
            _castBarFailed = true;
            return;
        }

        try
        {
            if (_castBar is null || _castBar.IsClosed || !ReferenceEquals(_castBar.Entities, entities))
            {
                _castBar?.CloseBar();
                _castBar = new BossCastBarPanel(entities);
                _castBar.SetHidden(WindowState == WindowState.Minimized);
            }

            _castBar.Apply(settings);
            _castBarFailed = _castBar.Failed;
        }
        catch (Exception e)
        {
            System.Diagnostics.Trace.WriteLine("[boss cast bar] not shown after an error: " + e.GetType().Name + ": " + e.Message);
            _castBarFailed = true;
            _castBar = null;
        }
    }

    /// <summary>Shows the panels over the game when one is on (<see cref="MeterSettings.EffectivePanels"/>) and the source is the
    /// packet capture (they follow its pet collection and the player's place), and closes them otherwise. Called with
    /// each new source and after Settings is saved; the smoke harness calls it with settings kept in memory.</summary>
    internal void ApplyPetPanels(MeterSettings settings)
    {
        if (Headless || !settings.EffectivePanels().Any || _source is not Aion2PacketCombatSource aion2)
        {
            _petPanels?.Close();
            _petPanels = null;
            return;
        }

        // A set that closed itself on an error stays closed until the meter restarts (the setting is kept).
        if (_petPanelsFailed || _petPanels?.Failed == true)
        {
            _petPanelsFailed = true;
            return;
        }

        try
        {
            if (_petPanels is null || _petPanels.IsClosed || !ReferenceEquals(_petPanels.Pets, aion2.Pets))
            {
                _petPanels?.Close();
                _petPanels = new PetPanelSet(aion2.Pets, aion2.Position, aion2.Cubes, aion2.Guards, aion2.Shop)
                {
                    CubesWanted = giant => Aion2HiddenCubes.DetectorActive(Aion2Stock.HiddenCubeKeys(), _cubeAlwaysOn, giant),
                };
                _petPanels.SetHidden(WindowState == WindowState.Minimized || _petPanelsHiddenByKey);
            }
        }
        catch (Exception e)
        {
            // Not even the windows could be made: no panels this session, the meter runs on.
            System.Diagnostics.Trace.WriteLine("[pet panels] not shown after an error: " + e.GetType().Name + ": " + e.Message);
            _petPanelsFailed = true;
            _petPanels = null;
            return;
        }

        _petPanels.Apply(settings);
        _petPanelsFailed = _petPanels.Failed;
    }

    // A pet gaining souls or a level no longer shows a banner nor plays a sound (Stacy, 2026-10-17): its line in the
    // pet list and its card in the Pets window flash instead (PetFlashes, MeterSettings.PetFlash).

    /// <summary>Only states the user can act on reach the status line; "connected" is the normal
    /// case and needs no announcement. Marshalled because a capture-based source reports from its
    /// own thread.</summary>
    private void OnSourceStatusChanged(SourceStatus status)
    {
        // "Connected" is normally silent; the Aion 2 source's live counters (frames/events) are the
        // one exception, since they are how a stalled capture is told apart from a stalled decoder.
        bool aion2Counters = status.State == SourceState.Connected && _source is Aion2PacketCombatSource;
        if (status.State is not (SourceState.Waiting or SourceState.Error) && !aion2Counters)
        {
            return;
        }

        Dispatcher.BeginInvoke(new Action(() => ShowUploadStatus(status.Message)));
    }

    // Per fight: which real buffs (not damage/heal skills) each RECIPIENT received, for the web
    // frontend's "Buffs" column (see BuildEncounterUpload) - a parallel side-channel list, same
    // shape/reasoning as _lootRows above, since a buff cast is neither a DamageEvent nor something
    // LiveAggregator's damage/heal model has any use for. Keyed by recipient rather than caster so
    // a Cleric/Chanter's group-wide buff shows up on every party member it actually landed on, not
    // only on whoever cast it (see BuffCastEvent's own remarks).
    private readonly List<(DateTime Timestamp, int RecipientId, string Skill)> _buffCasts = new();

    /// <summary>Individually named items the user wants tracked regardless of grade, beyond the
    /// Godstone/Design/Recipe prefix rule -- exact names, not a broader pattern: e.g. "Bundle" on
    /// its own would also match 1.379 unrelated crafting-material items in ItemDatabase (Log
    /// Bundle, Fiber Bundle, ...), which is exactly the "every single piece of trash loot" the
    /// user asked to stop tracking in the first place.</summary>
    private static readonly HashSet<string> AlwaysTrackedItemNames = new()
    {
        "Veteran's Composite Manastone Bundle",
        // Stahlmauerbastion's own reward box - Legend grade (confirmed in
        // assets/items/items_origincdx_4x.json, id 188052600), so it would otherwise fall below
        // the Unique+ threshold below just like the Manastone Bundle above.
        "Beritran Supply Box",
    };

    /// <summary>Slot categories the user calls "Schmuck" for the 65er/60er jewelry rule above -
    /// English substrings since ItemDatabase's names are all English (see its own remarks).</summary>
    private static readonly string[] JewelrySlotKeywords = { "Belt", "Ring", "Earring", "Necklace", "Helm", "Helmet" };

    /// <summary>
    /// In-game chat commands (".ui", ".pause", ".resume", ".dmg", ".cleardmg"), per the user: typing
    /// one into the game's chat reaches here through <see cref="ICombatSource.CommandReceived"/>.
    /// Aion 2's chat frames are not decoded yet, so nothing raises it today - the handler is the
    /// part that is ready. Commands are only honoured from the player's own character (the speaker
    /// name must equal the name the game sent for it); anything else, including an unknown speaker,
    /// is ignored - fail closed, because a stranger typing ".cleardmg" in a public channel must
    /// never be able to wipe someone's session.
    /// </summary>
    private void OnChatCommand(string? speakerName, string command, string args)
    {
        string? authorizedName = (_source?.Entities as Aion2EntityDirectory)?.LocalCharacter?.Name;
        if (speakerName is null || authorizedName is null || !string.Equals(speakerName, authorizedName, StringComparison.Ordinal))
        {
            return;
        }

        switch (command)
        {
            case "ui":
                ToggleShown();
                break;
            case "pause":
                SetPaused(true);
                break;
            case "resume":
                SetPaused(false);
                break;
            case "dmg":
                CopyChatLineChunk(BuildDmgRankingText(), "No damage has been recorded yet.");
                break;
            case "cleardmg":
                ClearDamageData();
                break;
        }
    }

    private void OnPollTimerTick(object? sender, EventArgs e)
    {
        if (_waitingForNpcap && ++_npcapCheckTicks >= 5 * PollsPerSecond)
        {
            _npcapCheckTicks = 0;
            if (Aion2.Capture.NpcapAvailability.Detect().IsInstalled)
            {
                _waitingForNpcap = false;
                StartCapture(MeterSettings.Load());
                return;
            }
        }

        CombatBatch batch = _source?.Poll(_paused) ?? CombatBatch.Empty;
        _avoids.AddRange(batch.Avoids);
        _kills.AddRange(batch.Kills);
        if (batch.Kills.Count > 0 && _source?.Entities is Aion2.Aion2EntityDirectory killDirectory)
        {
            NoteDuels(batch.Kills, killDirectory);
        }
        IReadOnlyList<DamageEvent> events = batch.Damage;
        _dummyTest?.Poll(events);
        if (_menuWatcher is not null && _source?.Entities is { } menuEntities && events.Any(ev => !ev.IsHeal && menuEntities.IsLocalPlayer(ev.SourceObjectId)))
        {
            _menuWatcher.NoteOwnHit(); // the control mode is learnt while the player fights
        }

        // Hits a summon dealt before its owner was known (the meter started mid-fight) go to the
        // owner once found, instead of staying on a "Player #id" row.
        bool remapped = false;
        if (_source?.Entities is Aion2.Aion2EntityDirectory resolvedIn)
        {
            foreach ((int summon, int owner) in resolvedIn.DrainResolvedOwners())
            {
                remapped |= _aggregator.Reattribute(summon, owner) > 0;
            }

            // A zone change gave the local player a new id: their events under the old one are theirs,
            // one row (see Aion2EntityDirectory.SetLocalCharacter).
            foreach ((int from, int to) in resolvedIn.DrainMovedIds())
            {
                remapped |= _aggregator.MergeIds(from, to) > 0;
            }
        }

        NoteBossMoments(events);
        TrackMonstersHits(events);
        if (_autoReset && (StartsNewFight(events) || StartsNewBossPull(events)))
        {
            // Files the finished fight in the history, then starts from zero.
            ClearDamageData();
        }

        // Group shows the local player alone until a roster is read, which can come between two
        // fights (4:41 after the start on 2026-10-05 00:22): the list then fills at once, not at the
        // next hit.
        // Events moved to another id (just above) are rebuilt at once too: a zone change comes out of
        // combat, and the rows kept the old id until the next hit - a click on one's own row showed an
        // empty detail meanwhile (2026-10-12).
        bool rosterKnown = _source?.Entities is Aion2.Aion2EntityDirectory rosterIn && RosterKnown(rosterIn);
        if (events.Count > 0 || remapped || batch.Avoids.Count > 0 || batch.Kills.Count > 0 || rosterKnown != _rosterKnownShown)
        {
            _rosterKnownShown = rosterKnown;
            if (events.Count > 0)
            {
                _aggregator.IngestEvents(events);
            }

            RefreshRows();
            if (_hideUiActive && _compactOverlay)
            {
                FollowNewestRun();
            }
        }

        // Once a second, an always-on-top meter goes back to the front: a borderless full-screen
        // game can take the front of the topmost band when it gets the focus back.
        if (Topmost && IsVisible && ++_keepOnTopTicks >= PollsPerSecond)
        {
            _keepOnTopTicks = 0;
            NativeOverlay.KeepOnTop(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        }

        // Once a second: the 0 reading of a dying boss can come in a packet without any hit.
        if (++_teaseTicks >= PollsPerSecond)
        {
            _teaseTicks = 0;
            CheckLudraRun();
            CheckMomentSounds();
            CheckLudraRecording();
            CheckAutoScope();
            // The banner at a boss's death (MVP, deaths, low DPS) and its sounds are gone (Stacy, 2026-11-23: "ça fait 2 mois, on s'en lasse"): CheckLowDpsTease is no longer called.
        }

        // Every five seconds is plenty: a fight only counts as finished 120 s after its last hit.
        if (++_historyTickCounter >= 5 * PollsPerSecond)
        {
            _historyTickCounter = 0;
            RecordFinishedFights(flushAll: false);
            FileIdleFight();
        }
    }

    /// <summary>How long after the last hit a finished fight is filed in the history (and sent to the Forge) on its own,
    /// without waiting for a reset or the next fight (Stacy, 2026-11-30: "apres 1 minute max, le combat s'envoie").</summary>
    private static readonly TimeSpan IdleFileAfter = TimeSpan.FromSeconds(60);
    /// <summary>Past this, the fight is filed and the screen cleared even if a boss still looks unfinished.</summary>
    private static readonly TimeSpan IdleForceAfter = TimeSpan.FromMinutes(3);
    private DateTime? _idleLastHit;
    private DateTime _idleLastHitSeenAt;
    private DateTime? _idleFiledHit;

    /// <summary>Files the fight on screen once nobody has hit anything for <see cref="IdleFileAfter"/> (wall clock, so the
    /// packets' own clock does not matter). Never while a boss is hurt but alive (a phase without hits is not the end), never
    /// twice for the same last hit, never in history mode. The screen is then cleared (1.1.98).</summary>
    private void FileIdleFight()
    {
        if (_historyMode)
        {
            return;
        }

        IReadOnlyList<DamageEvent> all = _aggregator.Events;
        DateTime? lastHit = null;
        for (int i = all.Count - 1; i >= 0; i--)
        {
            if (!all[i].IsHeal)
            {
                lastHit = all[i].Timestamp;
                break;
            }
        }

        DateTime now = DateTime.UtcNow;
        if (lastHit != _idleLastHit)
        {
            _idleLastHit = lastHit;
            _idleLastHitSeenAt = now;
            return;
        }

        // a boss seen hurt but alive (a phase without hits) holds the reset - but never past IdleForceAfter: a boss met earlier
        // and left alive, or a death the meter missed, kept the last fight on screen forever (Stacy, 2026-11-30)
        if (lastHit is null || lastHit == _idleFiledHit || now - _idleLastHitSeenAt < IdleFileAfter
            || (now - _idleLastHitSeenAt < IdleForceAfter && BossFightUnfinished()))
        {
            return;
        }

        _idleFiledHit = lastHit;
        // files the fight (and sends it to the Forge), then clears the screen: no more last fight's damage left on display
        // (Stacy, 2026-11-30: "qu'il se mette vraiment tout seul a reset apres 1 minute")
        ClearDamageData();
    }

    /// <summary>
    /// Whether this batch's first damage comes <see cref="_autoResetIdle"/> or more after the last
    /// damage on record - by the events' own times, so a replay behaves like the live game. Only the
    /// fight on screen counts (<see cref="InShownFight"/>): a stranger fighting nearby in Group does
    /// not keep it open. Never
    /// while a boss fight is unfinished (a boss seen hurt but alive): a phase where nobody can hit
    /// it must not cut it in two. A wipe resets the boss to full health, which ends that fight.
    /// </summary>
    private bool StartsNewFight(IReadOnlyList<DamageEvent> batch)
    {
        Func<DamageEvent, bool> inShownFight = InShownFight();
        DateTime? first = null;
        foreach (DamageEvent ev in batch)
        {
            if (!ev.IsHeal && (first is null || ev.Timestamp < first) && inShownFight(ev))
            {
                first = ev.Timestamp;
            }
        }

        if (first is not DateTime start)
        {
            return false;
        }

        IReadOnlyList<DamageEvent> recorded = _aggregator.Events;
        DateTime? last = null;
        for (int i = recorded.Count - 1; i >= 0; i--)
        {
            if (!recorded[i].IsHeal && inShownFight(recorded[i]))
            {
                last = recorded[i].Timestamp;
                break;
            }
        }

        return last is DateTime end && start - end >= _autoResetIdle && !BossFightUnfinished();
    }

    /// <summary>
    /// The first hit on a boss (or on a boss reset to full health by a wipe) starts the meter from
    /// zero: the trash before it is filed in the history and the fight on screen is the pull. See
    /// <see cref="BossFight.StartsNewPull"/>.
    /// </summary>
    private bool StartsNewBossPull(IReadOnlyList<DamageEvent> batch) =>
        _source?.Entities is Aion2.Aion2EntityDirectory directory
        && BossFight.StartsNewPull(batch, _aggregator.Events,
            id => directory.BossNpcIdOf(id) is not null,
            id => directory.HitPoints.ResetsOf(id) is { Count: > 0 } resets ? resets[^1] : null,
            id => BossFightUnfinished(except: id));

    private bool BossFightUnfinished(int? except = null)
    {
        if (_source?.Entities is not Aion2.Aion2EntityDirectory directory)
        {
            return false;
        }

        foreach ((int entityId, _) in directory.KnownBosses())
        {
            if (entityId != except && directory.HitPoints.Latest(entityId) is { } hp && hp.Hp > 0
                && hp.Hp < (directory.HitPoints.HighestSeen(entityId) ?? 0) * 0.99
                && _aggregator.Events.Any(ev => !ev.IsHeal && ev.TargetObjectId == entityId))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The dummy test engine for its window and overlay (null before the meter has started).</summary>
    internal DummyTestController? DummyTestEngine => _dummyTest;

    private void InitializeFightHistory(MeterSettings settings)
    {
        _recordFightHistory = settings.RecordFightHistory;
        if (_fightStore is not null)
        {
            return;
        }

        try
        {
            _fightStore = new FightStore(RecentFights.DefaultPath);
            _fightStore.Prune(retentionDays: 36_500, maxFights: RecentFights.Keep);
        }
        catch (Exception ex)
        {
            // A locked or corrupt history file must never keep the meter itself from running.
            ShowUploadStatus($"Fight history unavailable: {ex.Message}");
        }
    }

    /// <summary>Files the fight on screen in the recent fights when the meter resets or closes
    /// (flushAll); the 5-second timer's call does nothing - a fight is only over at a reset.</summary>
    private int _filedEvents;

    private void RecordFinishedFights(bool flushAll)
    {
        if (!flushAll || _historyMode || !_recordFightHistory || _fightStore is null || _aggregator.Events.Count == 0)
        {
            return;
        }

        // What an earlier filing (the kill of a Ludra boss) already took is not filed again at the reset.
        IReadOnlyList<DamageEvent> all = _aggregator.Events;
        int from = _filedEvents > 0 && _filedEvents <= all.Count ? _filedEvents : 0;
        if (from >= all.Count)
        {
            return;
        }

        List<DamageEvent> toFile = from == 0 ? all.ToList() : all.Skip(from).ToList();

        try
        {
            string title = OverlayTargetText.Text is { Length: > 0 } shown ? shown : LocalizationManager.Instance["Main.FilterAllTargets"];
            var directory = _source?.Entities as Aion2.Aion2EntityDirectory;
            if (RecentFights.Describe(toFile, title, BuildFightContext(), IsInScope, IsTeammate,
                    id => directory?.SummonOwnerOf(id) is not null) is FightDetail fight)
            {
                // The skill levels as the game last listed them, for the dummy lab. The list comes at
                // login (and whenever the game resends it), so a level changed in game since then shows
                // only once the game sends it again.
                if (directory?.LocalSkills is { Count: > 0 } skills)
                {
                    fight = fight with { SkillLevels = skills.Select(k => new SkillLevel(k.SkillId, k.Level, k.BaseLevel)).ToList() };
                }

                if (directory is not null)
                {
                    fight = fight with { Extras = BuildFightExtras(fight, directory) };
                }

                RecentFights.Save(_fightStore, fight);
                _filedEvents = all.Count;
                _fightHistoryWindow?.Refresh();
                SendToForge(fight, directory);
            }
        }
        catch (Exception ex)
        {
            ShowUploadStatus($"Fight history: {ex.Message}");
        }
    }

    /// <summary>"Send to Aion 2 Forge now" (Settings menu, 1.1.100): sends the stat sheet and the Genus at once, without a fight, so a Genus refreshed
    /// in game reaches the site without waiting for a boss. Asked by the player, so it ignores the automatic-upload setting, and says what happened
    /// on the status line (including when there is nothing to send yet).</summary>
    private void OnSendForgeNowClicked(object sender, RoutedEventArgs e)
    {
        if (Headless || (_source?.Entities as Aion2.Aion2EntityDirectory)?.LocalCharacter is not { } me)
        {
            ShowUploadStatus("Aion 2 Forge : personnage non détecté (connecte-toi en jeu)");
            return;
        }

        var directory = (Aion2.Aion2EntityDirectory)_source!.Entities;
        var settings = MeterSettings.Load();
        if (string.IsNullOrEmpty(settings.ForgeInstallKey))
        {
            settings.ForgeInstallKey = Upload.ForgeUpload.NewInstallKey();
            settings.Save();
        }

        var payload = Upload.ForgeUpload.BuildSync(me.Name, me.ServerId, settings.ForgeInstallKey!, AppVersion.Text,
            directory.LocalStats, directory.StatSheet, directory.LocalGenus);
        if (payload is null)
        {
            ShowUploadStatus("Aion 2 Forge : rien à envoyer pour l'instant (ouvre ta fiche de stats et ton Genus en jeu)");
            return;
        }

        ShowUploadStatus("Aion 2 Forge : envoi…");
        _ = Task.Run(async () =>
        {
            var (ok, message) = await Upload.ForgeUpload.SendAsync(payload).ConfigureAwait(false);
            Dispatcher.BeginInvoke(() => ShowUploadStatus(ok ? "Aion 2 Forge : stats et Genus envoyés" : $"Aion 2 Forge : {message}"));
        });
    }

    /// <summary>The local player's boss fight sent to Aion 2 Forge (Upload/ForgeUpload.cs), when the setting is on: in the background, the status
    /// line says only a failure. Asked now, while the fight's ids still point at the same monsters (is the main target a boss); the player's own
    /// stat sheet goes with it (the game's whole table, without the fight's buffs; the live table when the meter has not seen one yet), a short list of ids (ForgeUpload.StatIds).</summary>
    private void SendToForge(FightDetail fight, Aion2.Aion2EntityDirectory? directory)
    {
        if (Headless || directory?.LocalCharacter is not { } me)
        {
            return;
        }

        var settings = MeterSettings.Load();
        if (!settings.ForgeUpload)
        {
            return;
        }

        if (string.IsNullOrEmpty(settings.ForgeInstallKey))
        {
            settings.ForgeInstallKey = Upload.ForgeUpload.NewInstallKey();
            settings.Save();
        }

        var payload = Upload.ForgeUpload.Build(fight, me.Name, me.ServerId, settings.ForgeInstallKey!, AppVersion.Text,
            id => BossCastBarData.IsBoss(directory, id) && !directory.IsKnownPlayer(id), directory.LocalStats, directory.StatSheet, directory.NpcIdOf, directory.LocalGenus);
        if (payload is null)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            var (ok, message) = await Upload.ForgeUpload.SendAsync(payload).ConfigureAwait(false);
            if (!ok)
            {
                Dispatcher.BeginInvoke(() => ShowUploadStatus($"Aion 2 Forge : {message}"));
            }
        });
    }

    /// <summary>The deaths and the stagger of every player of the fight, worked out now while the hit points and the monsters' bars are still there (FightExtras).</summary>
    private FightExtras BuildFightExtras(FightDetail fight, Aion2.Aion2EntityDirectory directory)
    {
        (DateTime Start, DateTime End) span = (fight.Summary.StartedAt, fight.Summary.EndedAt);
        var deaths = new Dictionary<string, List<StoredDeath>>();
        var stagger = new Dictionary<string, StaggerSummary>();
        var readings = directory.Stagger.Readings();
        var credit = readings.Count > 0 ? StaggerAttribution.Attribute(readings, fight.Events, span) : null;
        var friends = fight.Participants.Where(p => !p.IsEnemy).Select(p => p.Name).ToHashSet();
        foreach (FightParticipant p in fight.Participants.Where(p => !p.IsEnemy))
        {
            var ids = fight.Names.Where(kv => kv.Value == p.Name).Select(kv => kv.Key).ToList();
            if (ids.Count == 0)
            {
                continue;
            }

            var list = new List<StoredDeath>();
            bool known = false;
            foreach (int id in ids)
            {
                if (directory.HitPoints.SamplesAround(id, span.Start, span.End + Deaths.BlowWindow).Count == 0)
                {
                    continue;
                }

                known = true;
                var hits = fight.Events.Where(ev => ev.TargetObjectId == id && TakenHits.IsHostile(ev, IsPlayerName, IsTeammate)).ToList();
                foreach (Death d in DeathsOf(id, span, hits))
                {
                    StoredBlow? blow = d.KillingBlow is DamageEvent b
                        ? new StoredBlow(b.Timestamp.Ticks, (int)b.Timestamp.Kind, b.SourceObjectId, b.TargetObjectId, b.Amount, b.Skill, b.SkillId)
                        : null;
                    list.Add(new StoredDeath(d.At.Ticks, (int)d.At.Kind, blow));
                }
            }

            if (known)
            {
                deaths[p.Name] = list;
            }

            if (credit is not null)
            {
                foreach (int id in ids)
                {
                    if (StaggerAttribution.SummaryOf(credit, id, other => fight.Names.TryGetValue(other, out string? n) && friends.Contains(n)) is { } summary && summary.Player > 0)
                    {
                        stagger[p.Name] = summary;
                        break;
                    }
                }
            }
        }

        return new FightExtras(deaths, stagger);
    }

    /// <summary>The recorder describes participants exactly the way the grid does - same name,
    /// class and side resolution, handed over as callbacks.</summary>
    private FightContext BuildFightContext() => new(
        NameOf: ResolveDisplayName,
        ClassOf: ResolveClassName,
        FactionOf: id => _rowsByObjectId.GetValueOrDefault(id)?.Faction ?? "",
        IsPlayer: IsPlayerName,
        IsSelf: id => _source?.Entities.IsLocalPlayer(id) == true,
        IsEnemy: id => _rowsByObjectId.GetValueOrDefault(id)?.IsEnemy ?? false,
        // No target is filtered by name: short pulls are kept out by the recorder's minimum
        // duration and the history's retention cap.
        IsIgnoredTarget: _ => false,
        Game: "aion2",
        ServerName: Aion2ServerName(),
        ResetsOf: TargetResetsOf);

    /// <summary>When a monster came back to full health (Aion 2's hit-point frames) - each one starts
    /// a new run of that target, see <see cref="FightSegmenter"/>. Players are left out: they heal
    /// back to full all the time, and that is no new fight.</summary>
    private IReadOnlyList<DateTime> TargetResetsOf(int targetId) =>
        _source?.Entities is Aion2.Aion2EntityDirectory directory && !directory.IsKnownPlayer(targetId)
            ? directory.HitPoints.ResetsOf(targetId)
            : Array.Empty<DateTime>();

    private void OnAppMenuClicked(object sender, RoutedEventArgs e)
    {
        // AppMenu has no child MenuItems anymore (AppMenuFlyoutStyle hand-authors the Popup
        // content instead), so WPF assigns it MenuItemRole.TopLevelItem instead of
        // TopLevelHeader and never opens IsSubmenuOpen on click by itself - toggle it here.
        AppMenu.IsSubmenuOpen = !AppMenu.IsSubmenuOpen;
        e.Handled = true;
    }

    private void OnFightHistoryClicked(object sender, RoutedEventArgs e)
    {
        // Closes the App-menu flyout (AppMenuFlyoutStyle) when reached from there - a no-op
        // when this fires from anywhere else, since IsSubmenuOpen is already false then.
        AppMenu.IsSubmenuOpen = false;
        if (_fightStore is null)
        {
            ShowUploadStatus("Fight history is unavailable - see the earlier notice.");
            return;
        }

        if (_fightHistoryWindow is not null)
        {
            _fightHistoryWindow.Refresh();
            _fightHistoryWindow.Activate();
            return;
        }

        _fightHistoryWindow = new FightHistoryWindow(_fightStore) { Owner = this, Topmost = Topmost };
        _fightHistoryWindow.Closed += (_, _) => _fightHistoryWindow = null;
        _fightHistoryWindow.Show();
    }

    /// <summary>Opens the dummy test window (or brings it up), with the clock overlay it drives. The overlay stays when the window is closed during a test.</summary>
    private void OnDummyTestClicked(object sender, RoutedEventArgs e)
    {
        AppMenu.IsSubmenuOpen = false;
        if (_dummyTest is null)
        {
            ShowUploadStatus(LocalizationManager.Instance["DummyTest.Unavailable"]);
            return;
        }

        if (_dummyTestWindow is not null)
        {
            _dummyTestWindow.Activate();
            return;
        }

        if (!Headless && (_dummyTestOverlay is null || _dummyTestOverlay.IsClosed))
        {
            _dummyTestOverlay = new DummyTestOverlay(_dummyTest);
            _dummyTestOverlay.Apply(MeterSettings.Load());
        }

        _dummyTestWindow = new DummyTestWindow(_dummyTest, _dummyTestOverlay) { Owner = this, Topmost = Topmost };
        _dummyTestWindow.Closed += (_, _) => _dummyTestWindow = null;
        _dummyTestWindow.Show();
    }

    /// <summary>A small icon of the shortcut bar under the list: opens its window, and keeps the press from starting a drag of the overlay.</summary>
    private void OnShortcutIconDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        switch ((sender as FrameworkElement)?.Tag as string)
        {
            case "Pets": OnPetsClicked(sender, e); break;
            case "FieldBosses": OnFieldBossesClicked(sender, e); break;
            case "Recap": OnRecapClicked(sender, e); break;
            case "RunDeaths": OnRunDeathsClicked(sender, e); break;
            case "DummyTest": OnDummyTestClicked(sender, e); break;
        }
    }

    private void OnPetsClicked(object sender, RoutedEventArgs e)
    {
        AppMenu.IsSubmenuOpen = false;
        if (_source is not Aion2PacketCombatSource aion2)
        {
            ShowUploadStatus(LocalizationManager.Instance["Pets.NotConnected"]);
            return;
        }

        // The Familiers page of Settings is the one place for the pets (the separate Pets window went, Stacy 2026-10-17).
        OnSettingsClicked(sender, e);
        _settingsWindow?.ShowPetsPage();
    }

    private LootWindow? _lootWindow;

    private void OnLootClicked(object sender, RoutedEventArgs e)
    {
        AppMenu.IsSubmenuOpen = false;
        if (_lootWindow is not null)
        {
            if (_lootWindow.WindowState == WindowState.Minimized)
            {
                _lootWindow.WindowState = WindowState.Normal;
            }

            _lootWindow.Activate();
            return;
        }

        _lootWindow = new LootWindow { Owner = this, Topmost = Topmost };
        _lootWindow.Closed += (_, _) => _lootWindow = null;
        _lootWindow.Show();
    }

    // ---- Stacy's own sounds (Ui/MomentSound): the start of a boss fight, Eternal Ludra's music, the end chest ----

    private readonly BossMoments _bossMoments = new();
    private bool _bossStartSound = true, _ludraThemeSound = true, _cubeOpenSound = true;
    private double _momentVolume = 0.6;
    private int? _bossStartNpc;

    /// <summary>The music of Eternal Ludra goes on through its pause of the second phase (about 30 s without a hit, 2026-11-17 captures).</summary>
    private static readonly TimeSpan LudraThemeQuiet = TimeSpan.FromSeconds(45);

    /// <summary>A boss start's sound stops this long after the last hit on that boss.</summary>
    private static readonly TimeSpan BossStartQuiet = TimeSpan.FromSeconds(20);

    private bool _victorySound = true, _battleMusicSound = true;

    // The battle music of the last boss of a dungeon (Stacy, 2026-11-23: "il y a d'office 3 boss, le dernier est le vrai boss"): the boss table says which one it is (Aion2DungeonFinals); the music
    // starts a few seconds into its fight (after the boss start sound) and stops when it falls, when nobody hits it any more, or in another zone.
    private readonly Dictionary<int, DateTime> _battlePending = new();
    private DateTime _battleRunKey = DateTime.MinValue;
    private int _battleNpc;
    private static readonly TimeSpan BattleQuiet = TimeSpan.FromSeconds(25), BattleStart = TimeSpan.FromSeconds(4);

    // The shiny moment: at most once a day, on about two days out of five, a few minutes (5 to 45) after the meter shows the Monsters theme that day, on one of the four creatures.
    private string? _shinyDay;
    private DateTime _shinyAt = DateTime.MaxValue;
    private bool _shinyDone;

    private void CheckShinyMoment()
    {
        if (!_monstersSkinned || Headless || _historyMode)
        {
            return;
        }

        string today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (_shinyDay != today)
        {
            _shinyDay = today;
            _shinyDone = MeterSettings.Load().ShinyLastDay == today;
            _shinyAt = !_shinyDone && Random.Shared.NextDouble() < 0.4 ? DateTime.UtcNow.AddMinutes(5 + Random.Shared.NextDouble() * 40) : DateTime.MaxValue;
        }

        if (!_shinyDone && DateTime.UtcNow >= _shinyAt)
        {
            _shinyDone = true;
            _shinyAt = DateTime.MaxValue;
            try
            {
                MeterSettings settings = MeterSettings.Load();
                settings.ShinyLastDay = today;
                settings.Save();
            }
            catch (Exception)
            {
                // the day is remembered for this session only
            }

            PlayShinyMoment();
        }
    }

    /// <summary>One creature shines for five and a half seconds, with a chime (the "Test" button of the settings does the same).</summary>
    internal void PlayShinyMoment()
    {
        if (!_monstersSkinned || Skin.SkinFrame.Creatures.Count == 0)
        {
            return;
        }

        Skin.SkinFrame.ShineMoment(PickShinySlot());
        MomentSound.Effect("shiny", _momentVolume);
    }

    private void CheckBattleMusic()
    {
        if (BattleMusic.Playing && (!MomentSound.ThemeOn || !_battleMusicSound))
        {
            BattleMusic.Stop();
        }

        if (!MomentSound.ThemeOn || _source?.Entities is not Aion2.Aion2EntityDirectory directory)
        {
            return;
        }

        DateTime now = DateTime.UtcNow;
        DateTime key = directory.LocalCharacter?.ReceivedAt ?? DateTime.MinValue;
        if (key != _battleRunKey)
        {
            // another zone or instance: the music of the last one stops
            _battleRunKey = key;
            _battlePending.Clear();
            BattleMusic.Stop();
        }

        foreach ((int npc, DateTime began) in _battlePending.ToList())
        {
            if (!_bossMoments.HitWithin(npc, now, BattleQuiet) || BossDead(directory, npc))
            {
                _battlePending.Remove(npc);
                if (BattleMusic.Playing && _battleNpc == npc)
                {
                    BattleMusic.Stop();
                }

                continue;
            }

            if (_battleMusicSound && now - began >= BattleStart && !BattleMusic.Playing && MomentSound.Playing != MomentSound.LudraTheme)
            {
                _battleNpc = npc;
                BattleMusic.Start(_momentVolume);
            }
        }
    }

    private bool _chestHooked;
    private DateTime _lastBossAnnounce = DateTime.MinValue, _lastBossStartSound = DateTime.MinValue;

    /// <summary>The end chest of a dungeon was opened (Aion2Chest, capture thread): its sound, over the music.</summary>
    private void HookChestSound()
    {
        if (_chestHooked || Headless)
        {
            return;
        }

        _chestHooked = true;
        Aion2.Aion2Chest.Opened += () => Dispatcher.BeginInvoke(() =>
        {
            if (_cubeOpenSound && !_historyMode)
            {
                MomentSound.Effect(MomentSound.CubeOpen, _momentVolume);
            }

            if (_monstersSkinned && !_historyMode)
            {
                ShowMonstersEvent(LocalizationManager.Instance["Monsters.Event.Chest"], gold: true);
            }
        });
    }

    /// <summary>The bosses a player hit in this batch: a boss fight that starts plays the boss start (Eternal Ludra: its music instead).</summary>
    private void NoteBossMoments(IReadOnlyList<DamageEvent> batch)
    {
        if (_historyMode || Headless || !MomentSound.ThemeOn || _source?.Entities is not Aion2.Aion2EntityDirectory directory)
        {
            return;
        }

        var bosses = new List<int>();
        foreach (DamageEvent ev in batch)
        {
            if (!ev.IsHeal && ev.SourceObjectId != ev.TargetObjectId && directory.BossNpcIdOf(ev.TargetObjectId) is int npc && directory.IsLocalPlayer(ev.SourceObjectId)
                && !MomentSound.IsFieldBoss(Aion2.Protocol.Aion2BossCatalog.Find(npc)?.Instance))
            {
                bosses.Add(npc);
            }
        }

        foreach (int last in bosses.Distinct())
        {
            // the last boss of a dungeon (Ludra apart): its fight gets the battle music a few seconds in, again after a wipe and a new pull
            if (!RunDeaths.IsFinalBoss(last) && Aion2.Protocol.Aion2DungeonFinals.IsFinal(last))
            {
                _battlePending.TryAdd(last, DateTime.UtcNow);
            }
        }

        if (bosses.Count == 0)
        {
            return;
        }

        foreach (int npc in _bossMoments.Note(bosses, DateTime.UtcNow))
        {
            _dexBosses.TryAdd(npc, DateTime.UtcNow);
            bool ludra = RunDeaths.IsFinalBoss(npc);
            DateTime stamp = DateTime.UtcNow;
            // a dungeon has many monsters of the boss table: the message and the sound do not start again for each of them (the start sound went round and round, Stacy 2026-11-23)
            bool announce = ludra || stamp - _lastBossAnnounce >= TimeSpan.FromSeconds(30);
            bool startSound = ludra || stamp - _lastBossStartSound >= TimeSpan.FromMinutes(2);
            if (announce)
            {
                _lastBossAnnounce = stamp;
                string name = (Aion2.Protocol.Aion2BossCatalog.Find(npc)?.Name ?? "BOSS").ToUpperInvariant();
                string line = ludra ? LocalizationManager.Instance["Monsters.Event.Ludra"] : string.Format(CultureInfo.CurrentCulture, LocalizationManager.Instance["Monsters.WildAppears"], name);
                ShowDexMessage(line);
                ScreenAnnounce.Show(line, Color.FromRgb(0xFF, 0xF1, 0xA8), 74, 0, 3.0);
            }

            if (RunDeaths.IsFinalBoss(npc) && _ludraThemeSound)
            {
                MomentSound.Start(MomentSound.LudraTheme, _momentVolume, loop: true);
                continue;
            }


            if (_bossStartSound && startSound)
            {
                _lastBossStartSound = stamp;
                _bossStartNpc = npc;
                MomentSound.Start(MomentSound.BossStart, _momentVolume, loop: false, cutAfter: TimeSpan.FromSeconds(4)); // its first 4 seconds only (Stacy, 2026-11-21)
            }
        }
    }

    private readonly TrainerXp _xp = TrainerXp.Load(System.IO.Path.Combine(AppDataFolder.Path, "trainer-xp.json"));
    private DateTime _lastEffective = DateTime.MinValue;

    /// <summary>The hits of the local player: the damage to bosses becomes experience (kept for good, whatever the theme), and a hit well above the player's own average on bosses (<see cref="HitBaseline"/>) says "super effective"
    /// in the Monsters theme (Stacy, 2026-11-23; relative rather than a fixed number from 2026-11-24).</summary>
    private void TrackMonstersHits(IReadOnlyList<DamageEvent> batch)
    {
        if (_historyMode || Headless || _source?.Entities is not Aion2.Aion2EntityDirectory directory)
        {
            return;
        }

        long onBosses = 0;
        bool big = false;
        foreach (DamageEvent ev in batch)
        {
            if (ev.IsHeal || ev.SourceObjectId == ev.TargetObjectId || !directory.IsLocalPlayer(ev.SourceObjectId))
            {
                continue;
            }

            if (directory.BossNpcIdOf(ev.TargetObjectId) is not null)
            {
                onBosses += ev.Amount;
                if (!ev.IsTick && _hitBaseline.Add(ev.Amount))
                {
                    big = true;
                }
            }
        }

        if (onBosses > 0)
        {
            bool levelUp = _xp.Add(onBosses);
            _xp.Save(TimeSpan.FromSeconds(30), levelUp);
            if (_monstersSkinned)
            {
                UpdateXpBar();
                if (levelUp)
                {
                    OnTrainerLevelUp();
                }
            }
        }

        if (big && _monstersSkinned && MomentSound.ThemeOn && DateTime.UtcNow - _lastEffective >= TimeSpan.FromSeconds(8))
        {
            _lastEffective = DateTime.UtcNow;
            string line = LocalizationManager.Instance["Monsters.Effective"];
            ShowDexMessage(line);
            ScreenAnnounce.Show(line, Color.FromRgb(0xFF, 0x9A, 0x6B), 48, 1, 1.8);
        }
    }

    private readonly HitBaseline _hitBaseline = new();

    // ---- the trainer's experience bar (badge, level, bar), at the foot of the screen of the Monsters console

    private bool _xpBarOn = true;
    private Skin.SkinPack? _monstersSkin;

    /// <summary>The bar was turned on or off in the settings: it comes or goes at once.</summary>
    private void ApplyXpBarSetting()
    {
        if (!_monstersSkinned || _monstersSkin is null)
        {
            return;
        }

        if (_xpBarOn)
        {
            if (_xpRow is null)
            {
                BuildXpBar(_monstersSkin);
            }
        }
        else
        {
            RemoveXpBar();
        }
    }

    private Grid? _xpRow;
    private Image? _xpBadge;
    private Grid? _xpBadgeHolder;
    private ProgressBar? _xpBar;
    private TextBlock? _xpLevel, _xpAmount;
    private int _xpShownBadge = -1;
    private Skin.SkinPack? _xpSkin;

    private void BuildXpBar(Skin.SkinPack skin)
    {
        RemoveXpBar();
        _xpSkin = skin;
        if (WinterSkinHost.Parent is not Grid root || root.Children.OfType<StackPanel>().FirstOrDefault() is not StackPanel content)
        {
            return;
        }

        FontFamily font = ThemeFont();
        _xpBadgeHolder = new Grid { Width = 26, Height = 26, Margin = new Thickness(1, -2, 3, -2), VerticalAlignment = VerticalAlignment.Center };
        _xpBadge = new Image { Stretch = Stretch.Uniform, IsHitTestVisible = false };
        RenderOptions.SetBitmapScalingMode(_xpBadge, BitmapScalingMode.NearestNeighbor);
        _xpBadgeHolder.Children.Add(_xpBadge);
        _xpLevel = new TextBlock { FontFamily = font, FontSize = 16 * FontFit, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        _xpAmount = new TextBlock { FontFamily = font, FontSize = 12 * FontFit, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0) };
        _xpLevel.SetResourceReference(TextBlock.ForegroundProperty, "Brush.OverlayText"); // the screen's own colours, light or dark
        _xpAmount.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextSubtle");
        var fill = new System.Windows.Media.LinearGradientBrush(Color.FromRgb(0x3F, 0xE0, 0xFF), Color.FromRgb(0x2F, 0x7B, 0xFF), 0);
        fill.Freeze();
        _xpBar = new ProgressBar
        {
            Minimum = 0, Maximum = 1, Height = 10, Foreground = fill, Background = FrozenBrush(0x1B, 0x2A, 0x46), BorderBrush = FrozenBrush(0x0B, 0x14, 0x28), BorderThickness = new Thickness(1.5),
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
        };
        if (TryFindResource("FlatBar") is ControlTemplate flat)
        {
            _xpBar.Template = flat;
        }

        _xpRow = new Grid { Margin = new Thickness(0, 4, 0, 0), IsHitTestVisible = false };
        _xpRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _xpRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _xpRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _xpRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_xpLevel, 1);
        Grid.SetColumn(_xpBar, 2);
        Grid.SetColumn(_xpAmount, 3);
        _xpRow.Children.Add(_xpBadgeHolder);
        _xpRow.Children.Add(_xpLevel);
        _xpRow.Children.Add(_xpBar);
        _xpRow.Children.Add(_xpAmount);
        content.Children.Add(_xpRow);
        _xpShownBadge = -1;
        UpdateXpBar();
    }

    private void UpdateXpBar()
    {
        if (_xpRow is null || _xpBadge is null || _xpBadgeHolder is null || _xpBar is null || _xpLevel is null || _xpAmount is null || _xpSkin is null)
        {
            return;
        }

        int badge = _xp.Badge;
        if (badge != _xpShownBadge)
        {
            _xpShownBadge = badge;
            _xpBadge.Source = _xpSkin.Bitmap($"rang_{badge}.png");
            // the last badge (the thirtieth) shines: a golden halo and a star that flashes (Stacy: "le dernier il est super stylé, il brille")
            while (_xpBadgeHolder.Children.Count > 1)
            {
                _xpBadgeHolder.Children.RemoveAt(1);
            }

            _xpBadge.Effect = null;
            if (badge == TrainerXp.Badges)
            {
                _xpBadge.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Color.FromRgb(0xFF, 0xD2, 0x4A), BlurRadius = 9, ShadowDepth = 0, Opacity = 1 };
                if (_xpSkin.Get("etincelle") is (Skin.SkinImage, System.Windows.Media.Imaging.BitmapSource sparkle))
                {
                    var grow = new ScaleTransform(0.3, 0.3);
                    var star = new Image { Source = sparkle, Width = 12, Height = 12, Opacity = 0, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -4, -5, 0), RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = grow, IsHitTestVisible = false };
                    _xpBadgeHolder.Children.Add(star);
                    Skin.SkinFrame.ShineAnimations(star, grow, 2.2, 0.2, false);
                }
            }
        }

        _xpLevel.Text = string.Format(CultureInfo.CurrentCulture, LocalizationManager.Instance["Monsters.XpLevel"], _xp.Level);
        _xpBar.Value = _xp.Progress;
        _xpAmount.Text = $"{ShortXp(_xp.InLevel)}/{ShortXp(_xp.CostOfLevel)}";
        _xpBar.ToolTip = $"{PlayerRow.Compact(_xp.Total)}";
    }

    /// <summary>The experience in few characters ("42,7M", "50M", "1,2Md"): the whole line is small, so the bar keeps its room (Stacy, 2026-11-24: "les chiffres d'xp sont énormes").</summary>
    internal static string ShortXp(long value) => value >= 1_000_000_000
        ? (value / 1e9).ToString("0.#", CultureInfo.CurrentCulture) + "Md"
        : value >= 1_000_000 ? (value / 1e6).ToString("0.#", CultureInfo.CurrentCulture) + "M"
        : value >= 1_000 ? (value / 1e3).ToString("0.#", CultureInfo.CurrentCulture) + "K" : value.ToString(CultureInfo.CurrentCulture);

    private void RemoveXpBar()
    {
        if (_xpRow is not null && _xpRow.Parent is Panel parent)
        {
            parent.Children.Remove(_xpRow);
        }

        _xpRow = null;
        _xpBadge = null;
        _xpBadgeHolder = null;
        _xpBar = null;
        _xpLevel = _xpAmount = null;
        _xpShownBadge = -1;
    }

    private void OnTrainerLevelUp()
    {
        string line = string.Format(CultureInfo.CurrentCulture, LocalizationManager.Instance["Monsters.Event.LevelUp"], _xp.Level);
        ShowMonstersEvent(line, gold: true);
        ScreenAnnounce.Show(line, Color.FromRgb(0xFF, 0xE0, 0x5A), 88, 0, 3.4);
        if (_victorySound)
        {
            MomentSound.Effect("level_up", _momentVolume);
        }

        RefreshPokemonSlots(false);
    }

    // ---- the boss's life bar warns at half and at a fifth of its life: it blinks, with a beep (Stacy, 2026-11-23)

    private int _hpAlertLevel;
    private int? _hpAlertTarget;

    private void UpdateHpAlert(double percent, int? target)
    {
        if (!_monstersSkinned || !MomentSound.ThemeOn)
        {
            ResetHpAlert();
            return;
        }

        int level = percent < 20 ? 2 : percent < 50 ? 1 : 0;
        if (target != _hpAlertTarget)
        {
            _hpAlertTarget = target; // another boss: its state is taken without a beep
            _hpAlertLevel = level;
            BlinkHpBar(level);
            return;
        }

        if (level > _hpAlertLevel)
        {
            _hpAlertLevel = level;
            MomentSound.Effect(level == 2 ? "hp_crit" : "hp_warn", _momentVolume);
            BlinkHpBar(level);
        }
        else if (_hpAlertLevel > 0 && percent >= (_hpAlertLevel == 2 ? 25 : 55))
        {
            _hpAlertLevel = level;   // its life went back up (a reset, a heal): the warnings can come again
            BlinkHpBar(level);
        }
    }

    private void ResetHpAlert()
    {
        if (_hpAlertLevel != 0 || _hpAlertTarget is not null)
        {
            _hpAlertLevel = 0;
            _hpAlertTarget = null;
            BlinkHpBar(0);
        }
    }

    private void BlinkHpBar(int level)
    {
        OverlayHpBar.BeginAnimation(OpacityProperty, null);
        if (level == 0)
        {
            return;
        }

        var blink = new System.Windows.Media.Animation.DoubleAnimation(1, 0.3, TimeSpan.FromSeconds(level == 2 ? 0.22 : 0.4))
        {
            AutoReverse = true,
            RepeatBehavior = level == 2 ? System.Windows.Media.Animation.RepeatBehavior.Forever : new System.Windows.Media.Animation.RepeatBehavior(TimeSpan.FromSeconds(3)),
            FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop,
        };
        OverlayHpBar.BeginAnimation(OpacityProperty, blink);
    }

    /// <summary>A real death of the boss: 0 hit points after it still had some of its own in the two minutes before (an id handed out again is no death), and not long ago. The hit
    /// points' times are the capture's: the local clock.</summary>
    private static bool BossDead(Aion2.Aion2EntityDirectory directory, int npc) => directory.KnownBosses().Any(b => b.NpcId == npc && directory.HitPoints.Latest(b.EntityId) is { Hp: 0 } zero
        && directory.HitPoints.HighestSeen(b.EntityId) is long most && most > 0
        && directory.HitPoints.SamplesAround(b.EntityId, zero.At.AddMinutes(-2), zero.At).Any(s => s.At >= zero.At.AddMinutes(-2) && s.Hp >= most * 0.02)
        && DateTime.Now - zero.At < TimeSpan.FromMinutes(1));

    // ---- the Monsters console's little screen (the LCD in the red band), the K.O. marks, the pixel font

    // the bosses whose fight the little screen follows, with the moment it began: a monster of the boss table that dies within seconds is no fight worth a banner
    private readonly Dictionary<int, DateTime> _dexBosses = new();
    private Border? _dexLcd;
    private TextBlock? _dexText;
    private TranslateTransform? _dexShift;
    private int _dexToken;
    private FontFamily? _pixelFont;
    private const double DexLcdWidth = 100;

    /// <summary>VT323 (assets/fonts, OFL), the retro font of the Monsters theme; null when the file is not there.</summary>
    private FontFamily? PixelFont()
    {
        if (_pixelFont is null)
        {
            try
            {
                string dir = System.IO.Path.Combine(AppContext.BaseDirectory, "assets", "fonts");
                if (System.IO.File.Exists(System.IO.Path.Combine(dir, "VT323-Regular.ttf")))
                {
                    _pixelFont = new FontFamily(new Uri("file:///" + dir.Replace('\\', '/') + "/"), "./#VT323");
                }
            }
            catch (Exception ex) when (ex is UriFormatException or ArgumentException or System.IO.IOException)
            {
                _pixelFont = null;
            }
        }

        return _pixelFont;
    }

    private string _monstersFontName = "pixel";

    /// <summary>The font of the Monsters theme (Stacy, 2026-11-24, a setting): the retro pixel font, or an ordinary font of the PC.</summary>
    private FontFamily ThemeFont() => _monstersFontName != "pixel" ? new FontFamily(_monstersFontName) : PixelFont() ?? new FontFamily("Consolas");

    /// <summary>The pixel font looks small for its size: the texts drawn by hand in other fonts are made a little smaller.</summary>
    private double FontFit => _monstersFontName == "pixel" ? 1.0 : 0.8;

    /// <summary>The setting changed while the theme is on: the fonts of the panel, the little screen, the banner and the bar follow.</summary>
    private void ApplyMonstersFont()
    {
        ScreenAnnounce.Family = _monstersFontName == "pixel" ? null : ThemeFont();
        if (!_monstersSkinned)
        {
            return;
        }

        ApplyPixelFont(true);
        FontFamily font = ThemeFont();
        if (_dexText is not null)
        {
            _dexText.FontFamily = font;
            _dexText.FontSize = 15 * FontFit;
        }

        if (_xpLevel is not null)
        {
            _xpLevel.FontFamily = font;
            _xpLevel.FontSize = 16 * FontFit;
        }

        if (_xpAmount is not null)
        {
            _xpAmount.FontFamily = font;
            _xpAmount.FontSize = 12 * FontFit;
        }

        if (_eventBanner?.Child is Viewbox { Child: TextBlock banner })
        {
            banner.FontFamily = font;
            banner.FontSize = 21 * FontFit;
        }
    }

    /// <summary>The overlay's names and numbers in the pixel font, larger (the font is small for its size), the header's icons as before.</summary>
    private void ApplyPixelFont(bool on)
    {
        var panel = CompactOverlayPanel;
        double basePoints = Application.Current.Resources["FontSize.Base"] is double b ? b : 12;
        if (on && PixelFont() is not null)
        {
            FontFamily font = ThemeFont();
            double fit = _monstersFontName == "pixel" ? 1.3 : 1.0;
            panel.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty, font);
            OverlayTargetText.FontFamily = font;
            foreach (double pt in ThemeManager.FontScaleSizes)
            {
                panel.Resources[ThemeManager.FontKey(pt)] = Math.Round(pt * basePoints / 12.0 * fit);
            }

            OverlayIconStrip.Resources[ThemeManager.FontKey(10)] = 10 * basePoints / 12.0;
            return;
        }

        panel.ClearValue(System.Windows.Documents.TextElement.FontFamilyProperty);
        panel.ClearValue(System.Windows.Media.TextOptions.TextFormattingModeProperty);
        panel.ClearValue(System.Windows.Media.TextOptions.TextRenderingModeProperty);
        foreach (double pt in ThemeManager.FontScaleSizes)
        {
            panel.Resources.Remove(ThemeManager.FontKey(pt));
        }

        OverlayIconStrip.Resources.Remove(ThemeManager.FontKey(10));
        if (_titleFont is not null)
        {
            OverlayTargetText.FontFamily = _titleFont;
        }
    }

    /// <summary>The console's little green screen in the top band, between the lights and the buttons: shows "DEX", and the news of the fights that scroll by.</summary>
    private void BuildDexLcd()
    {
        _dexShift = new TranslateTransform();
        _dexText = new TextBlock { FontSize = 15 * FontFit, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = _dexShift, FontFamily = ThemeFont() };
        var inner = new Grid { ClipToBounds = true };
        inner.Children.Add(_dexText);
        var screen = new LinearGradientBrush(Color.FromRgb(0x23, 0x38, 0x2A), Color.FromRgb(0x16, 0x25, 0x1C), 90);
        screen.Freeze();
        _dexLcd = new Border
        {
            Width = DexLcdWidth, Height = 15, Margin = new Thickness(56, 4.5, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(2), BorderThickness = new Thickness(1), BorderBrush = FrozenBrush(0x08, 0x10, 0x0B), Background = screen, Child = inner, IsHitTestVisible = false,
        };
        WinterSkinHost.Children.Add(_dexLcd);
        DexIdle();
    }

    private void DexIdle()
    {
        if (_dexText is null || _dexShift is null)
        {
            return;
        }

        _dexShift.BeginAnimation(TranslateTransform.XProperty, null);
        _dexShift.X = 4;
        _dexText.Text = "DEX";
        _dexText.Width = double.NaN;
        _dexText.Foreground = FrozenBrush(0x4A, 0x7A, 0x58);
    }

    /// <summary>A message scrolls across the little screen, then it goes back to "DEX" (Stacy, 2026-11-21: "un boss sauvage apparaît !").</summary>
    private void ShowDexMessage(string message)
    {
        if (_dexText is null || _dexShift is null)
        {
            return;
        }

        int token = ++_dexToken;
        _dexText.Text = message;
        _dexText.Foreground = FrozenBrush(0xB4, 0xF8, 0xC0);
        _dexText.Width = double.NaN;
        _dexText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = Math.Ceiling(_dexText.DesiredSize.Width) + 2, box = DexLcdWidth - 4;
        _dexText.Width = width; // without it the text is cut at the screen's width (it showed "UN BOSS SAUVAGE API")
        var scroll = new System.Windows.Media.Animation.DoubleAnimation(box, -width, TimeSpan.FromSeconds(Math.Max(3.2, (width + box) / 36)));
        scroll.Completed += (_, _) =>
        {
            if (token == _dexToken)
            {
                DexIdle();
            }
        };
        _dexShift.BeginAnimation(TranslateTransform.XProperty, scroll);
    }

    private Border? _eventBanner;
    private int _eventToken;

    /// <summary>An event of the Monsters theme: the message on the little screen, and a banner over the rows that grows, blinks its border and fades (Stacy, 2026-11-23: "qu'ils
    /// s'affichent plus distinctement, on les voit pas"). <paramref name="gold"/>: a good event (a kill, the chest) in gold, the others in red.</summary>
    private void ShowMonstersEvent(string text, bool gold)
    {
        ShowDexMessage(text);
        if (_eventBanner is null || _eventBanner.Child is not Viewbox box || box.Child is not TextBlock label)
        {
            return;
        }

        int token = ++_eventToken;
        label.Text = text;
        label.Foreground = gold ? FrozenBrush(0xFF, 0xE0, 0x5A) : FrozenBrush(0xFF, 0xF2, 0xF2);
        _eventBanner.Background = gold ? FrozenBrush(0x2A, 0x23, 0x0C) : FrozenBrush(0x4A, 0x10, 0x18);
        _eventBanner.Visibility = Visibility.Visible;
        var grow = (ScaleTransform)_eventBanner.RenderTransform;
        grow.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(0.1, 1, TimeSpan.FromSeconds(0.22)) { EasingFunction = new System.Windows.Media.Animation.BackEase { Amplitude = 0.6 } });
        // the border blinks between white and the colour of the event while it stays
        var blink = new System.Windows.Media.Animation.ColorAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(0.5), RepeatBehavior = new System.Windows.Media.Animation.RepeatBehavior(6) };
        blink.KeyFrames.Add(new System.Windows.Media.Animation.DiscreteColorKeyFrame(Colors.White, TimeSpan.Zero));
        blink.KeyFrames.Add(new System.Windows.Media.Animation.DiscreteColorKeyFrame(gold ? Color.FromRgb(0xFF, 0xC8, 0x2A) : Color.FromRgb(0xFF, 0x5A, 0x5A), TimeSpan.FromSeconds(0.25)));
        var edge = new SolidColorBrush(Colors.White);
        _eventBanner.BorderBrush = edge;
        edge.BeginAnimation(SolidColorBrush.ColorProperty, blink);
        var fade = new System.Windows.Media.Animation.DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new System.Windows.Media.Animation.DiscreteDoubleKeyFrame(1, TimeSpan.Zero));
        fade.KeyFrames.Add(new System.Windows.Media.Animation.DiscreteDoubleKeyFrame(1, TimeSpan.FromSeconds(3.0)));
        fade.KeyFrames.Add(new System.Windows.Media.Animation.LinearDoubleKeyFrame(0, TimeSpan.FromSeconds(3.5)));
        fade.Completed += (_, _) =>
        {
            if (token == _eventToken && _eventBanner is not null)
            {
                _eventBanner.Visibility = Visibility.Collapsed;
            }
        };
        _eventBanner.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>The banner, on top of the overlay's content (added after it): hidden until an event.</summary>
    private void BuildEventBanner()
    {
        var text = new TextBlock { FontSize = 21 * FontFit, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center, FontFamily = ThemeFont() };
        _eventBanner = new Border
        {
            Child = new Viewbox { Child = text, StretchDirection = StretchDirection.DownOnly, Stretch = Stretch.Uniform, MaxWidth = 250 },
            BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(3), Padding = new Thickness(10, 3, 10, 4), Margin = new Thickness(0, 60, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1),
        };
        ((Panel)WinterSkinHost.Parent).Children.Add(_eventBanner);
    }

    private void RemoveEventBanner()
    {
        if (_eventBanner is not null)
        {
            ((Panel)WinterSkinHost.Parent).Children.Remove(_eventBanner);
            _eventBanner = null;
        }

        _eventToken++;
    }

    // ---- the music's buttons in the red band (only when there is some music to play)

    private Border? _musicPlayButton, _musicNextButton;
    private TextBlock? _musicPlayGlyph;

    private void BuildMusicButtons()
    {
        RemoveMusicButtons();
        if (!BackgroundMusic.HasTracks)
        {
            return;
        }

        Style style = (Style)OverlayIconStrip.FindResource("OverlayIconButton");
        Style glyphStyle = (Style)OverlayIconStrip.FindResource("OverlayIconGlyph");
        _musicPlayGlyph = new TextBlock { Style = glyphStyle };
        _musicPlayButton = new Border { Style = style, Child = _musicPlayGlyph };
        _musicPlayButton.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            BackgroundMusic.Toggle();
            SaveMusicPaused();
        };
        _musicNextButton = new Border { Style = style, Child = new TextBlock { Text = "\uE893", Style = glyphStyle } };
        _musicNextButton.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            BackgroundMusic.Next();
            SaveMusicPaused();
        };
        OverlayIconStrip.Children.Insert(0, _musicNextButton);
        OverlayIconStrip.Children.Insert(0, _musicPlayButton);
        BackgroundMusic.Changed -= RefreshMusicButtons;
        BackgroundMusic.Changed += RefreshMusicButtons;
        RefreshMusicButtons();
    }

    private void RefreshMusicButtons()
    {
        if (_musicPlayGlyph is null || _musicPlayButton is null || _musicNextButton is null)
        {
            return;
        }

        bool playing = !BackgroundMusic.Paused;
        _musicPlayGlyph.Text = playing ? "\uE769" : "\uE768";
        string track = BackgroundMusic.Current;
        _musicPlayButton.ToolTip = LocalizationManager.Instance[playing ? "Monsters.Music.Pause" : "Monsters.Music.Play"] + (track.Length > 0 ? " - " + track : "");
        _musicNextButton.ToolTip = LocalizationManager.Instance["Monsters.Music.Next"];
    }

    private void SaveMusicPaused()
    {
        try
        {
            MeterSettings settings = MeterSettings.Load();
            settings.MusicPaused = BackgroundMusic.Paused;
            settings.Save();
        }
        catch (Exception)
        {
            // the choice is kept for this session only
        }
    }

    private void RemoveMusicButtons()
    {
        BackgroundMusic.Changed -= RefreshMusicButtons;
        if (_musicPlayButton is not null)
        {
            OverlayIconStrip.Children.Remove(_musicPlayButton);
        }

        if (_musicNextButton is not null)
        {
            OverlayIconStrip.Children.Remove(_musicNextButton);
        }

        _musicPlayButton = _musicNextButton = null;
        _musicPlayGlyph = null;
    }

    /// <summary>The bosses of the little screen that fell: "... is defeated!"</summary>
    private void CheckDexDefeats()
    {
        if (_dexBosses.Count == 0 || !MomentSound.ThemeOn || _source?.Entities is not Aion2.Aion2EntityDirectory directory)
        {
            return;
        }

        foreach ((int npc, DateTime began) in _dexBosses.ToList())
        {
            if (BossDead(directory, npc))
            {
                _dexBosses.Remove(npc);
                if (DateTime.UtcNow - began < TimeSpan.FromSeconds(20) && !RunDeaths.IsFinalBoss(npc))
                {
                    continue; // a dungeon's ordinary monster of the table: killed in a few seconds, no banner
                }

                string name = Aion2.Protocol.Aion2BossCatalog.Find(npc)?.Name ?? "";
                string won = string.Format(CultureInfo.CurrentCulture, LocalizationManager.Instance["Monsters.BossDefeated"], name.ToUpperInvariant());
                ShowMonstersEvent(won, gold: true);
                if (_victorySound)
                {
                    MomentSound.Effect("victory", _momentVolume);
                }
            }
        }
    }

    /// <summary>The players who are down (their hit points read 0) get the "K.O." mark and a grey line, in the Monsters theme.</summary>
    private void UpdateKoMarks()
    {
        bool on = _monstersSkinned && _source?.Entities is Aion2.Aion2EntityDirectory;
        var directory = _source?.Entities as Aion2.Aion2EntityDirectory;
        foreach (PlayerRow row in _rows)
        {
            bool was = row.IsKo;
            row.IsKo = on && directory!.HitPoints.Latest(row.ObjectId) is { Hp: 0 };
            if (on && row.IsKo && !was && row.IsSelf)
            {
                ShowMonstersEvent(LocalizationManager.Instance["Monsters.Event.Ko"], gold: false);
            }
        }
    }

    /// <summary>Once a second: Eternal Ludra's music stops at its death or once nobody hit it for a while (a wipe); a boss start's sound the same way.</summary>
    private void CheckMomentSounds()
    {
        CheckBattleMusic();
        CheckShinyMoment();
        BackgroundMusic.GiveWay(!MomentSound.ThemeOn || MomentSound.Playing is not null || BattleMusic.Playing);
        UpdateKoMarks();
        CheckDexDefeats();
        if (MomentSound.Playing is not null && !MomentSound.ThemeOn)
        {
            MomentSound.Stop();
        }

        if (MomentSound.Playing is null || _source?.Entities is not Aion2.Aion2EntityDirectory directory)
        {
            return;
        }

        DateTime now = DateTime.UtcNow;
        bool Dead(int npc) => BossDead(directory, npc);
        if (MomentSound.Playing == MomentSound.LudraTheme)
        {
            int[] finals = directory.KnownBosses().Select(b => b.NpcId).Where(RunDeaths.IsFinalBoss).Distinct().ToArray();
            if (finals.All(n => !_bossMoments.HitWithin(n, now, LudraThemeQuiet)) || finals.Any(Dead))
            {
                MomentSound.Stop(MomentSound.LudraTheme);
                foreach (int n in finals)
                {
                    _bossMoments.End(n);
                }
            }
        }
        else if (MomentSound.Playing == MomentSound.BossStart && _bossStartNpc is int npc && (!_bossMoments.HitWithin(npc, now, BossStartQuiet) || Dead(npc)))
        {
            MomentSound.Stop(MomentSound.BossStart);
        }
    }

    // ---- the Ludra run: its bosses as they fall, and the "Morts du donjon" table (Combat/RunDeaths, Ui/RunDeathsWindow) ----

    private readonly List<RunBoss> _runBosses = new();
    private readonly HashSet<(int Entity, DateTime DiedAt)> _runBossDeaths = new();
    private RunDeathsWindow? _runDeathsWindow;
    private DateTime _runZone = DateTime.MinValue;

    /// <summary>Once a second: a boss of Ludra whose hit points read 0 joins the run, and the table opens (setting RunDeathsRecap) - only once Eternal Ludra falls,
    /// with the whole dungeon's deaths (Stacy, 2026-11-17; it opened after each boss before). The boss counts from the first hit anyone struck it, so the failed tries, the resets and the pauses
    /// are in; the deaths come from the players' hit points, which the game keeps sending the whole time. A boss met again, or any boss after Eternal Ludra, starts a new run.</summary>
    private void CheckLudraRun()
    {
        if (_historyMode || _source?.Entities is not Aion2.Aion2EntityDirectory directory)
        {
            return;
        }

        foreach ((int entityId, int npcId) in directory.KnownBosses())
        {
            if (!RunDeaths.IsLudraBoss(npcId) || directory.HitPoints.Latest(entityId) is not { Hp: 0 } death || !_runBossDeaths.Add((entityId, death.At)))
            {
                continue;
            }

            // A boss entity that reads 0 hit points in the middle of the fight is no kill (Stacy, 2026-11-11: the table opened by itself in the first boss
            // of Ludra): the small entities that carry the boss's NPC id (parts, cores) are told from the boss by their hit points, a fraction of the
            // boss's own - only the biggest entity of that NPC counts.
            long own = directory.HitPoints.HighestSeen(entityId) ?? 0;
            long biggest = directory.KnownBosses().Where(b => b.NpcId == npcId).Select(b => directory.HitPoints.HighestSeen(b.EntityId) ?? 0).DefaultIfEmpty(0).Max();
            if (own < biggest * 0.5)
            {
                continue;
            }

            // A real kill comes after the boss's own hit points falling: in the two minutes before, it still had a share of them (Stacy's seven kills of
            // 2026-11-18/19 had 6 to 56 % of their hit points one minute before; a player has well under 1 % of a boss's). The game hands an entity id out again (an add, a player), and a boss stays known
            // under its old id: a 0 there, long after, is somebody else dying (Stacy, 2026-11-19: the table opened in the middle of a two-hour try).
            // The id now given to another monster is no kill of that boss either.
            long lastMinutes = directory.HitPoints.SamplesAround(entityId, death.At.AddMinutes(-2), death.At).Where(s => s.At >= death.At.AddMinutes(-2)).Select(s => s.Hp).DefaultIfEmpty(0).Max();
            if (lastMinutes < own * 0.02 || (directory.NpcIdOf(entityId) is int nowNpc && nowNpc != npcId))
            {
                continue;
            }

            // The first hit on any monster of that boss (a boss that reset comes back as a new entity), in this zone only: the game sends the
            // character record at every zone change, so a hit before it belongs to another instance (the one the group left to start over).
            DateTime zone = directory.LocalCharacter?.ReceivedAt ?? DateTime.MinValue;
            DateTime? first = null;
            foreach (DamageEvent ev in _aggregator.Events)
            {
                if (!ev.IsHeal && ev.Timestamp >= zone && (first is null || ev.Timestamp < first) && directory.BossNpcIdOf(ev.TargetObjectId) == npcId)
                {
                    first = ev.Timestamp;
                }
            }

            if (first is null)
            {
                continue; // nobody ever hit it in this zone: not a fight that was won
            }

            if (_runBosses.Count > 0 && (zone != _runZone || _runBosses.Any(b => b.NpcId == npcId || RunDeaths.IsFinalBoss(b.NpcId))))
            {
                _runBosses.Clear(); // another instance, a boss met again, or any boss after Eternal Ludra: a new run
            }

            _runZone = zone;

            string name = Aion2.Protocol.Aion2BossCatalog.Find(npcId)?.Name ?? npcId.ToString(CultureInfo.InvariantCulture);
            _runBosses.Add(new RunBoss(npcId, name, first is DateTime f && f < death.At ? f : death.At.AddMinutes(-1), death.At));
            RecordFinishedFights(flushAll: true); // the kill files the fight by itself: a night of tries no longer depends on a reset in between (Stacy, 2026-11-11)
            // Only at the very end, once Eternal Ludra falls, with the whole dungeon in it (Stacy, 2026-11-17); the menu still opens it at any time.
            if (_runDeathsRecap && !Headless && RunDeaths.IsFinalBoss(npcId))
            {
                ShowRunDeaths();
            }
        }
    }

    /// <summary>The table of the run so far: the players who hit a boss of the run, their deaths at each boss they fought and in all.</summary>
    private RunDeathsData BuildRunDeaths()
    {
        var directory = _source?.Entities as Aion2.Aion2EntityDirectory;
        var bosses = _runBosses.ToList();
        if (directory is null || bosses.Count == 0)
        {
            return new RunDeathsData(bosses, Array.Empty<RunDeathRow>(), ResolveDisplayName, ResolveClassName);
        }

        DateTime start = bosses.Min(b => b.Start), end = bosses.Max(b => b.End);
        // Who struck which boss of the run, and when: the players of the table, and the bosses each of them fought.
        var fought = new HashSet<(int Player, int Npc)>();
        foreach (DamageEvent ev in _aggregator.Events)
        {
            if (ev.IsHeal || ev.SourceObjectId == ev.TargetObjectId || ev.Timestamp < start || ev.Timestamp > end || !IsPlayerName(ev.SourceObjectId))
            {
                continue;
            }

            if (directory.BossNpcIdOf(ev.TargetObjectId) is int npc && bosses.Any(b => b.NpcId == npc && ev.Timestamp >= b.Start && ev.Timestamp <= b.End))
            {
                fought.Add((ev.SourceObjectId, npc));
            }
        }

        int? DeathsIn(int player, DateTime from, DateTime to)
        {
            var readings = directory.HitPoints.SamplesAround(player, from, to).Select(s => (s.At, s.Hp)).ToList();
            return readings.Count == 0 ? null : Deaths.Find(player, readings, Array.Empty<DamageEvent>()).Count(d => d.At >= from && d.At <= to);
        }

        return new RunDeathsData(bosses,
            RunDeaths.Build(bosses, fought.Select(p => p.Player).Distinct().ToList(), DeathsIn, (player, boss) => fought.Contains((player, boss.NpcId)), ResolveDisplayName, _runZone),
            ResolveDisplayName, ResolveClassName);
    }

    /// <summary>Opens the "Morts du donjon" table (a new snapshot each time; an open one is replaced). No song: the Big Noob song was removed for good (Stacy, 2026-11-17).</summary>
    private void ShowRunDeaths()
    {
        _runDeathsWindow?.Close();
        RunDeathsData data = BuildRunDeaths();
        // Not activated: the meter sits over the game, and the table must not take the keyboard from it.
        _runDeathsWindow = new RunDeathsWindow(data) { Owner = this, Topmost = Topmost, ShowActivated = false };
        _runDeathsWindow.Closed += (_, _) => _runDeathsWindow = null;
        _runDeathsWindow.Show();
    }

    private void OnRunDeathsClicked(object sender, RoutedEventArgs e)
    {
        AppMenu.IsSubmenuOpen = false;
        ShowRunDeaths();
    }

    private void OnOverlayMenuRunDeaths(object sender, RoutedEventArgs e) => FromOverlayMenu(() => OnRunDeathsClicked(sender, e));

    private RecapWindow? _recapWindow;

    /// <summary>App menu: the Recap du jour (daily checklist per character, after SkeeveTV's checklist).</summary>
    private void OnRecapClicked(object sender, RoutedEventArgs e)
    {
        AppMenu.IsSubmenuOpen = false;
        if (_recapWindow is not null)
        {
            if (_recapWindow.WindowState == WindowState.Minimized)
            {
                _recapWindow.WindowState = WindowState.Normal;
            }

            _recapWindow.Activate();
            return;
        }

        _recapWindow = new RecapWindow { Owner = this, Topmost = Topmost };
        _recapWindow.Closed += (_, _) => _recapWindow = null;
        _recapWindow.Show();
    }

    private FieldBossWindow? _fieldBossWindow;

    private void OnFieldBossesClicked(object sender, RoutedEventArgs e)
    {
        AppMenu.IsSubmenuOpen = false;
        if (_fieldBossWindow is not null)
        {
            if (_fieldBossWindow.WindowState == WindowState.Minimized)
            {
                _fieldBossWindow.WindowState = WindowState.Normal;
            }

            _fieldBossWindow.Activate();
            return;
        }

        _fieldBossWindow = new FieldBossWindow { Owner = this, Topmost = Topmost };
        _fieldBossWindow.WatchedChanged += () =>
        {
            ApplyFieldBossSettings(MeterSettings.Load()); // the stars changed the watched list
            UpdateEventTimers();
        };
        _fieldBossWindow.Closed += (_, _) => _fieldBossWindow = null;
        _fieldBossWindow.Show();
    }

    private void OnHistoryBannerClicked(object sender, MouseButtonEventArgs e) => ExitHistoryMode();

    private void ExitHistoryMode()
    {
        if (!_historyMode)
        {
            return;
        }

        _historyMode = false;
        HistoryBanner.Visibility = Visibility.Collapsed;
        ClearDamageData();
        StartCapture(MeterSettings.Load());
        RefreshRows();
    }

    /// <summary>The name the packet stream gave the object (player name, boss name from its NPC id,
    /// or "Class #id" until a player's name arrives); its hex id when nothing is known.</summary>
    private string ResolveDisplayName(int objectId) =>
        _source?.Entities.NameFor(objectId) ?? $"0x{objectId:X8}";

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _overlay = new NativeOverlay(this);
        if (!Headless)
        {
            _menuWatcher ??= new MenuWatcher();
            MenuWatcher.HiddenChanged += hidden =>
            {
                if (!hidden)
                {
                    _petPanels?.ForceShowDuringMenu(false); // the menu is closed: the panels follow the menus again
                }

                // The meter's own overlay (the compact panel) steps aside too; the full window is left alone.
                // Not when the game is merely away (closed or behind another program): the meter must stay reachable then.
                bool aside = hidden && !MenuWatcher.Away;
                if (_hideUiActive && _compactOverlay)
                {
                    Opacity = aside ? 0 : 1;
                    IsHitTestVisible = !aside;
                }
            };
        }

        _overlay.HotkeyPressed += action => Dispatcher.Invoke(() => OnHotkey(action), System.Windows.Threading.DispatcherPriority.Input);
        ApplyHotkeys(MeterSettings.Load());

        if (!Headless)
        {
            Dispatcher.BeginInvoke(new Action(OfferNpcapIfMissing), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        // The meter is the compact overlay only: it opens straight into it, and nothing leads back
        // to the full window (Ctrl+Alt+H hides and shows the overlay instead, see ToggleShown).
        if (!Headless && !_hideUiActive)
        {
            Dispatcher.BeginInvoke(new Action(SetHideUi), System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    /// <summary>
    /// Saves window geometry here, not OnClosed -- by the time OnClosed fires the window is
    /// already torn down and its bounds/RestoreBounds are no longer reliable, whereas OnClosing
    /// still runs with a fully intact window. Loads settings fresh from disk rather than reusing
    /// whatever was read at startup, so this can't clobber unrelated fields (Characters, Settings-
    /// dialog choices, etc.) with a stale in-memory snapshot if the Settings dialog saved its own
    /// changes sometime after this window was constructed.
    /// </summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        Aion2.Aion2FieldBosses.Flush();
        Aion2.Aion2Loot.Flush();
        Aion2.Aion2Tickets.Flush(force: true);
        SaveWindowStateToSettings();
        base.OnClosing(e);
    }

    /// <summary>Extracted from OnClosing so the update restart can reuse it: Velopack's
    /// ApplyUpdatesAndRestart ends the process itself and never reaches OnClosing, which would
    /// silently lose the window position every time someone updated.</summary>
    private void SaveWindowStateToSettings()
    {
        var settings = MeterSettings.Load();
        SaveWindowGeometry(settings);
        settings.Save();
    }

    protected override void OnClosed(EventArgs e)
    {
        _xp.Save(TimeSpan.Zero, true);
        _voice?.Dispose();
        _voice = null;
        _pollTimer.Stop();
        _updateTimer.Stop();
        _eventsTimer.Stop();
        RecordFinishedFights(flushAll: true);
        _fightStore?.Dispose();
        _dummyTestOverlay?.CloseOverlay();
        _dummyTest?.Dispose();
        _petPanels?.Close();
        _castBar?.CloseBar();
        _source?.Dispose();
        _overlay?.Dispose();
        _trayIcon?.Dispose();
        base.OnClosed(e);
    }

    /// <summary>
    /// Rebuilds the grid from scratch against the current Mob/Boss filter rather than patching
    /// existing rows in place: with a target filter active, a source's presence in the grid
    /// itself depends on the filter (no damage to the selected target -> no row at all), so an
    /// incremental update would need to track and prune rows on every filter change anyway. Small
    /// event counts (a live meter's player list, not a bulk dataset) make the O(n) rescan cheap
    /// enough not to bother.
    /// </summary>
    private void RefreshRows()
    {
        RefreshMobBossFilterItems();

        // !IsHeal here is the fix for a real bug found by terminal_windows against an actual
        // Chat.log session: without it, a pure healer ("Potion" -- a heal-effect name, not a
        // player) showed up as a damage source with a nonsensical "dmg (n/a DPS)" row, because
        // TargetIDps/AllDpsWallClock already filter heals out for the rate but nothing filtered
        // this event set for the totals or the row list itself. Same underlying issue as
        // LiveAggregator.Summarize -- see its remarks. A hit on oneself is no damage dealt either:
        // summoning the Wind Spirit costs ~140 hit points each time, and an effect took 16,959 at the
        // end of a double boss (2026-10-04 10:37) - 1.5 % of that fight credited as damage.
        var damageOnly = _aggregator.Events.Where(ev => !ev.IsHeal && ev.SourceObjectId != ev.TargetObjectId);

        // PVP DMG, per the user: damage against other PLAYERS only - mobs/bosses excluded
        // regardless of the Mob/Boss filter, which only ever lists NPC targets anyway (a specific
        // mob selection means nothing once mobs are out of the picture entirely).
        // A specific numbered run (both _selectedRunWindow* set - see MobBossTag's own remarks)
        // narrows further to that one run's own time span, not the target's whole history.
        var filtered = _pvpOnly
            ? damageOnly.Where(ev => IsPlayerName(ev.TargetObjectId)).ToList()
            : _selectedTargetId is int targetId
                ? ShownFightHits(damageOnly, targetId)
                : RestrictToEngagedTargets(damageOnly.ToList());

        if (_source?.Entities is Aion2.Aion2EntityDirectory rosterDirectory)
        {
            foreach (string member in rosterDirectory.PartyNames)
            {
                _groupNames.Add(member);
            }
        }

        _alongsideIds = _scope != MeterScope.All ? ComputeAlongside(filtered) : new HashSet<int>();
        _opponentIds = _scope == MeterScope.Pvp ? ComputeOpponents(filtered) : new HashSet<int>();

        // A pure healer never hit the selected target, so `filtered` holds none of their events, yet
        // they belong in the list (and in an upload's roster). Heals inside the shown window by
        // players the meter has identified add them; bounded to that window so someone who healed
        // an hour ago elsewhere does not come back at a permanent 0.
        // The span is the shown players' fight: a stranger hitting the same monster before or after
        // them must not stretch it (see InShownFight).
        var shownFight = filtered.Where(InShownFight()).ToList();
        (DateTime, DateTime)? filteredSpan = shownFight.Count > 0
            ? (shownFight.Min(ev => ev.Timestamp), shownFight.Max(ev => ev.Timestamp))
            : null;
        _lastFightSpan = filteredSpan;
        UpdateSideWindows(filteredSpan);

        if (_healMode && !_pvpOnly)
        {
            RefreshHealRows(filteredSpan);
            RankRows();
            UpdateHpCheck(OnSelectedTarget(filtered));
            UpdateCompactOverlay(filtered);
            return;
        }

        if (_takenMode && !_pvpOnly)
        {
            RefreshTakenRows(filteredSpan);
            RankRows();
            UpdateHpCheck(OnSelectedTarget(filtered));
            UpdateCompactOverlay(filtered);
            return;
        }

        var healSourceIds = filteredSpan is (DateTime spanStart, DateTime spanEnd)
            ? _aggregator.Events
                .Where(ev => ev.IsHeal && ev.Timestamp >= spanStart && ev.Timestamp <= spanEnd && IsPlayerName(ev.SourceObjectId))
                .Select(ev => ev.SourceObjectId)
            : Enumerable.Empty<int>();

        var sourceIds = filtered.Select(ev => ev.SourceObjectId).Distinct()
            .Union(healSourceIds)
            .Where(IsPlayerName)
            .ToList();

        // Damage RECEIVED per row (PlayerRow.DamageTaken): everything that hit them inside the
        // shown window - from the selected target only when one is picked, so the figure answers
        // "how much did this boss put on whom", the same scope BuildEncounterUpload's damageTaken
        // uses for the website's distribution chart.
        var damageTakenById = (filteredSpan is (DateTime takenStart, DateTime takenEnd)
                ? damageOnly.Where(ev => ev.Timestamp >= takenStart && ev.Timestamp <= takenEnd)
                : Enumerable.Empty<DamageEvent>())
            .Where(ev => _pvpOnly || _selectedTargetId is not int selectedAttacker || ev.SourceObjectId == selectedAttacker)
            .GroupBy(ev => ev.TargetObjectId)
            .ToDictionary(g => g.Key, g => g.Sum(ev => ev.Amount));

        // ClassFilter, per the user: was purely decorative until other players' classes started
        // being detected at all (see ResolveClassName) -- now that a class can actually be known
        // for someone besides "You", picking one filters the grid down to it for real. An empty
        // result when nobody of that class is currently present is correct, not a bug.
        if (_selectedClassFilter is string classFilter)
        {
            sourceIds = sourceIds.Where(id => ResolveClassName(id) == classFilter).ToList();
        }

        sourceIds = sourceIds.Where(IsInScope).ToList();

        // The unnamed bit players ("Player #27893", 0.1 % of the damage) are not worth a line (Stacy, 2026-11-10); never the local player.
        var damageBySource = filtered.GroupBy(ev => ev.SourceObjectId).ToDictionary(g => g.Key, g => g.Sum(ev => ev.Amount));
        bool Unnamed(int id) => ResolveDisplayName(id).StartsWith("Player #", StringComparison.Ordinal)
            && !(_source?.Entities is Aion2.Aion2EntityDirectory named && (named.IsLocalPlayer(id) || named.InferLocalPlayer() == id));
        sourceIds = TinyUnnamed.Keep(sourceIds, id => damageBySource.GetValueOrDefault(id), Unnamed);

        foreach (int staleId in _rowsByObjectId.Keys.Except(sourceIds).ToList())
        {
            _rows.Remove(_rowsByObjectId[staleId]);
            _rowsByObjectId.Remove(staleId);
        }

        foreach (int sourceId in sourceIds)
        {
            if (!_rowsByObjectId.TryGetValue(sourceId, out var row))
            {
                row = new PlayerRow(sourceId);
                _rowsByObjectId[sourceId] = row;
                _rows.Add(row);
            }

            // Applied every refresh, not just at creation: an active-character switch detected by
            // UpdateActiveCharacterFromSkill (or a newly detected class from UpdateOtherPlayerClass)
            // must update an already-existing row immediately, not just rows created after the fact.
            ApplyIdentity(row, sourceId);

            row.Damage = filtered.Where(ev => ev.SourceObjectId == sourceId).Sum(ev => ev.Amount);
            // PVP mode's rate must come from the SAME PVP-only event set row.Damage above was
            // just summed from, not the unfiltered full history - same reasoning as the
            // Mob/Boss-filtered iDPS case below (see BuildEncounterUpload's own remarks on the
            // totalDamage/idps-must-share-one-source-of-truth bug this pattern once caused).
            // `filtered`, not `_aggregator.Events`, in the targeted branch too: a specific
            // numbered run's iDPS must come from that same run's own window, the same
            // one-source-of-truth reasoning the PVP branch above already follows (see
            // BuildEncounterUpload's own remarks on the totalDamage/idps bug this once caused).
            row.Dps = _pvpOnly
                ? DpsCalculator.AllDpsWallClock(filtered, sourceId)
                : _selectedTargetId is int t
                    ? BossFight.Dps(filtered, t, sourceId)
                    : DpsCalculator.AllDpsWallClock(_aggregator.Events, sourceId);
            row.DamageTaken = damageTakenById.GetValueOrDefault(sourceId);
            row.Deaths = 0;
            row.ShowShareBar = _showShareBars;
            row.ShowDamageTaken = _showDamageTaken;

            row.Faction = (_source?.Entities as Aion2.Aion2EntityDirectory)?.FactionOf(sourceId) ?? "";
            row.IsOpponent = _scope == MeterScope.Pvp && _opponentIds.Contains(sourceId);
        }

        // Rank and share are relative to what is on screen, so they are settled once every row's
        // damage for this refresh is known - and by damage, not by the grid's current sort order.
        RankRows();
        MarkOpponentsBlock();
        UpdateHpCheck(OnSelectedTarget(filtered));
        UpdateCompactOverlay(filtered);
    }

    /// <summary>
    /// The PvP tab, two blocks: the group's rows, then under a small separator the opponents'. Each block is ranked and shares its percentages on its own (the group's
    /// share is of the group's damage); the bars keep one scale, so the two sides can be compared by eye. The strongest opponent gets the separator.
    /// </summary>
    private void MarkOpponentsBlock()
    {
        foreach (PlayerRow row in _rows)
        {
            row.StartsOpponents = false;
        }

        List<PlayerRow> opponents = _rows.Where(r => r.IsOpponent).ToList();
        if (opponents.Count == 0)
        {
            return;
        }

        long topDamage = _rows.Max(r => r.Damage);
        RankRows(opponents);
        RankRows(_rows.Where(r => !r.IsOpponent).ToList());
        foreach (PlayerRow row in _rows)
        {
            row.ShareOfTop = topDamage > 0 ? 100.0 * row.Damage / topDamage : 0;
        }

        opponents.OrderByDescending(r => r.Damage).First().StartsOpponents = true;
    }

    /// <summary>
    /// The hits shown for the selected target and run: for a boss, the boss and its adds over the
    /// boss fight (see <see cref="BossFight.ShownHits"/>); for anything else, that target alone.
    /// </summary>
    private List<DamageEvent> ShownFightHits(IEnumerable<DamageEvent> damage, int targetId)
    {
        var directory = _source?.Entities as Aion2.Aion2EntityDirectory;
        return BossFight.ShownHits(damage, targetId, _selectedRunWindowStart, _selectedRunWindowEnd,
            id => directory?.BossNpcIdOf(id) is not null,
            id => directory?.IsKnownMonster(id) == true);
    }

    /// <summary>The shown hits that landed on the selected target itself (the boss without its
    /// adds) - what its hit points are held against.</summary>
    private IReadOnlyList<DamageEvent> OnSelectedTarget(IReadOnlyList<DamageEvent> shown) =>
        _selectedTargetId is int id ? shown.Where(ev => ev.TargetObjectId == id).ToList() : shown;

    /// <summary>
    /// Whose rows the scope shows (the overlay's All / Group / Raid switch). Group: the local player
    /// and the players the party roster names - no stranger around in the open world; until a roster
    /// is read (never, without a group) that is the local player alone. Raid: the group and the
    /// players who fought the same monsters as it (two groups joined share their fight; the roster
    /// only names one's own). All: everybody. The grid's PvP toggle shows everyone (the opponents are the point there); the overlay's PvP tab shows the group only.
    /// </summary>
    private bool IsInScope(int sourceId)
    {
        // the grid's PVE/PVP toggle shows everyone; the overlay's PvP tab keeps the Group scope
        if (_scope == MeterScope.All || (_pvpOnly && _scope != MeterScope.Pvp) || _source?.Entities is not Aion2.Aion2EntityDirectory directory
            || directory.IsLocalPlayer(sourceId) || directory.InferLocalPlayer() == sourceId)
        {
            return true;
        }

        // No roster read yet means no group known: the local player alone. A player without a group
        // never gets one, and "whoever fights the same monsters" listed strangers on a town dummy
        // (2026-10-04 22:33). A meter started inside a dungeon waits for the roster - up to 4:41
        // measured (2026-10-05 00:22) - and "All" shows the same players there meanwhile.
        return IsGroupMember(sourceId, directory)
            || (_scope == MeterScope.Raid && _alongsideIds.Contains(sourceId))
            || (_scope == MeterScope.Pvp && _opponentIds.Contains(sourceId));
    }

    /// <summary>
    /// The PvP tab's opponents: the players outside the group who hit a member of it. The tab keeps to the group so that strangers fighting each other nearby stay out
    /// (Stacy, 2026-10-29), but the enemy of an arena duel is no bystander - he was missing there (2026-11-10, "le mode pvp n'affiche pas l'ennemi en arène").
    /// Whoever hits the group is in the fight; whoever only fights someone else is not. No more than the five who hit it last (Stacy, 2026-11-14).
    /// </summary>
    private HashSet<int> ComputeOpponents(IReadOnlyList<DamageEvent> shown)
    {
        if (_source?.Entities is not Aion2.Aion2EntityDirectory directory)
        {
            return new HashSet<int>();
        }

        var hits = new List<(int, DateTime)>();
        foreach (DamageEvent ev in shown)
        {
            if (!IsGroupMember(ev.SourceObjectId, directory) && IsGroupMember(ev.TargetObjectId, directory))
            {
                hits.Add((ev.SourceObjectId, ev.Timestamp));
            }
        }

        // Only the last few attackers (PvpOpponents); an arena's team is shown whole.
        return PvpOpponents.Latest(hits, _source.InArena ? int.MaxValue : PvpOpponents.Max);
    }

    /// <summary>Whether an event belongs to the fight on screen: someone the scope shows dealt or
    /// took it. In "All" and PvP that is every event, as before; in Group a stranger hitting a
    /// monster nearby is not part of it - he kept the timer running and the automatic reset from
    /// coming while the list was empty (2026-10-04 22:33). The scope is looked up once per id.</summary>
    private Func<DamageEvent, bool> InShownFight()
    {
        var shown = new Dictionary<int, bool>();
        bool Shown(int id) => shown.TryGetValue(id, out bool known) ? known : shown[id] = IsInScope(id);
        return ev => Shown(ev.SourceObjectId) || Shown(ev.TargetObjectId);
    }

    /// <summary>Whether a party roster naming anyone besides the local player has been read.</summary>
    private bool RosterKnown(Aion2.Aion2EntityDirectory directory)
    {
        string? own = directory.LocalCharacter?.Name;
        return _groupNames.Any(n => n != own) || directory.PartyNames.Any(n => n != own);
    }

    private bool IsGroupMember(int id, Aion2.Aion2EntityDirectory directory)
    {
        if (directory.IsLocalPlayer(id) || directory.InferLocalPlayer() == id)
        {
            return true;
        }

        string name = ResolveDisplayName(id);
        return _groupNames.Contains(name) || directory.PartyNames.Contains(name) || name == directory.LocalCharacter?.Name;
    }

    /// <summary>The players who hit a monster the group also hit - an approximation of the raid,
    /// whose other group no frame names.</summary>
    private HashSet<int> ComputeAlongside(IReadOnlyList<DamageEvent> shown)
    {
        var alongside = new HashSet<int>();
        if (_source?.Entities is not Aion2.Aion2EntityDirectory directory)
        {
            return alongside;
        }

        var groupTargets = shown.Where(ev => IsGroupMember(ev.SourceObjectId, directory)).Select(ev => ev.TargetObjectId).ToHashSet();
        var damage = new Dictionary<int, long>();
        foreach (DamageEvent ev in shown)
        {
            if (groupTargets.Contains(ev.TargetObjectId) && IsPlayerName(ev.SourceObjectId) && !IsGroupMember(ev.SourceObjectId, directory))
            {
                damage[ev.SourceObjectId] = damage.GetValueOrDefault(ev.SourceObjectId) + ev.Amount;
            }
        }

        // A raid is 10 players at most: the group, then the strongest of the others fill the rest.
        int groupCount = shown.Select(ev => ev.SourceObjectId).Distinct().Count(id => IsGroupMember(id, directory));
        foreach (int id in damage.OrderByDescending(kv => kv.Value).Take(Math.Max(0, MaxRaidPlayers - groupCount)).Select(kv => kv.Key))
        {
            alongside.Add(id);
        }

        return alongside;
    }

    private void SetScope(MeterScope scope, bool save = true)
    {
        if (scope != _scope)
        {
            _scope = scope;
            if (scope != MeterScope.Pvp && save)
            {
                var settings = MeterSettings.Load();
                settings.ViewScope = scope.ToString();
                settings.Save();
            }

            SetPvpMode(scope == MeterScope.Pvp);
            RefreshRows();
        }

        UpdateScopeControls();
    }

    /// <summary>The PvP mode on or off: damage against other players only, mobs and bosses out, so the Mob/Boss filter goes back to "All". Shared by the grid's PVE/PVP
    /// toggle and the overlay's PvP tab.</summary>
    private void SetPvpMode(bool pvp)
    {
        _pvpOnly = pvp;
        PveModeButton.IsChecked = !pvp;
        PvpModeButton.IsChecked = pvp;
        if (pvp)
        {
            _selectedTargetId = null;
            _selectedRunWindowStart = null;
            _selectedRunWindowEnd = null;
            MobBossFilter.SelectedItem = _mobBossAllItem;
        }

        ApplyMobBossSearchFilter();
        UpdateDpsColumnHeader();
    }

    private void OnOverlayScopeClicked(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse(tag, out MeterScope scope))
        {
            SetScope(scope);
        }

        e.Handled = true;
    }

    /// <summary>Marks the chosen scope on the overlay's three-way switch.</summary>
    private void UpdateScopeControls()
    {
        foreach (Border segment in OverlayScopeSwitch.Children.OfType<Border>())
        {
            segment.Padding = _monstersSkinned ? new Thickness(6, 0, 6, 2) : new Thickness(5, 0, 5, 0); // the Monsters tabs: the text a point higher, in the middle of the picture
            bool selected = segment.Tag as string == (_pvpOnly ? nameof(MeterScope.Pvp) : _scope.ToString());
            // The theme's colour for the active tab (the "modern classic" look, 2026-10-15: a discreet
            // purple in Dark); deeper purples for Halloween (ApplyHalloweenLook), whatever the theme.
            if (_halloweenLook)
            {
                segment.Background = new SolidColorBrush(selected ? Color.FromArgb(0xCC, 0x7A, 0x3F, 0xB8) : Color.FromArgb(0x88, 0x3E, 0x22, 0x5C));
            }
            else if (_christmasLook && !_christmasSkinned)
            {
                segment.Background = new SolidColorBrush(selected ? Color.FromArgb(0xCC, 0xD8, 0x23, 0x2A) : Color.FromArgb(0x88, 0x5A, 0x1D, 0x24));
            }
            else if (_winterLook || _christmasSkinned || _monstersSkinned)
            {
                // pine green tabs, the open one in brushed gold with dark text (the Monsters ones: grey, the open one yellow, both from the skin)
                segment.Background = (selected ? Skin.SkinState.Current.TabOpen : Skin.SkinState.Current.TabClosed)
                    ?? (selected
                        ? new LinearGradientBrush(Color.FromRgb(0xE9, 0xCD, 0x7C), Color.FromRgb(0xC9, 0xA2, 0x4A), 90)
                        : new SolidColorBrush(Color.FromArgb(0xCC, 0x1F, 0x3A, 0x2C)));
            }
            else
            {
                Color brand = TryFindResource("Color.Brand") is Color b ? b : Color.FromRgb(0x7B, 0x5C, 0xF0);
                segment.Background = selected ? new SolidColorBrush(Color.FromArgb(0xD9, brand.R, brand.G, brand.B)) : null;
                if (!selected)
                {
                    segment.SetResourceReference(Border.BackgroundProperty, "Brush.Button");
                }
            }
            if (segment.Child is TextBlock text)
            {
                text.SetResourceReference(TextBlock.ForegroundProperty, selected ? "Brush.OverlayText" : "Brush.TextSubtle");
                if ((_winterLook || _christmasSkinned) && selected)
                {
                    text.Foreground = _christmasSkinned ? FrozenBrush(0x1B, 0x16, 0x08) : FrozenBrush(0x0B, 0x20, 0x36); // dark text on the bright tab
                }
                else if (_monstersSkinned)
                {
                    text.Foreground = selected ? FrozenBrush(0x16, 0x23, 0x38) : FrozenBrush(0x2E, 0x3A, 0x55); // the tabs are light pictures, whatever the screen behind them
                }
            }
        }
    }

    private ModeWindow? _healWindow, _takenWindow;

    /// <summary>Opens or closes the two optional windows (Settings > Overlay) to match the settings.</summary>
    private void SyncSideWindows(MeterSettings settings)
    {
        if (Headless)
        {
            return;
        }

        SyncSideWindow(heal: true, settings.HealWindow, settings.HealWindowBounds);
        SyncSideWindow(heal: false, settings.TakenWindow, settings.TakenWindowBounds);
    }

    private void SyncSideWindow(bool heal, bool wanted, string? bounds)
    {
        ModeWindow? current = heal ? _healWindow : _takenWindow;
        if (!wanted)
        {
            if (current is not null)
            {
                SetSideWindow(heal, null);
                current.Close();
            }

            return;
        }

        if (current is not null)
        {
            return;
        }

        var loc = LocalizationManager.Instance;
        var window = new ModeWindow(loc[heal ? "Main.Overlay.ModeHeal" : "Main.Overlay.ModeTaken"], heal ? "HPS" : "DTPS")
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = heal ? 80 : 420, Top = 420,
        };
        if (ModeWindow.TryParseBounds(bounds, out Rect place))
        {
            window.Left = place.Left;
            window.Top = place.Top;
            window.Width = place.Width;
            window.Height = place.Height;
        }

        window.RowClicked += row => ShowPlayerDetails(row, heal ? DetailKind.Heal : DetailKind.Taken);
        window.BoundsSettled += () => SaveSideWindow(heal, window, keepOn: true);
        window.ClosedByUser += () =>
        {
            SetSideWindow(heal, null);
            SaveSideWindow(heal, window, keepOn: false);
        };
        SetSideWindow(heal, window);
        window.Show();
    }

    private void SetSideWindow(bool heal, ModeWindow? window)
    {
        if (heal)
        {
            _healWindow = window;
        }
        else
        {
            _takenWindow = window;
        }
    }

    private static void SaveSideWindow(bool heal, ModeWindow window, bool keepOn)
    {
        MeterSettings settings = MeterSettings.Load();
        if (heal)
        {
            settings.HealWindow = keepOn;
            settings.HealWindowBounds = window.BoundsText;
        }
        else
        {
            settings.TakenWindow = keepOn;
            settings.TakenWindowBounds = window.BoundsText;
        }

        settings.Save();
    }

    /// <summary>The rows of the two optional windows, for the same fight and the same tab as the overlay's.</summary>
    private void UpdateSideWindows((DateTime Start, DateTime End)? span)
    {
        if (_healWindow is { } heal)
        {
            RefreshHealRows(span, heal.Rows, heal.ById);
            RankRows(heal.Rows);
        }

        if (_takenWindow is { } taken)
        {
            RefreshTakenRows(span, taken.Rows, taken.ById);
            RankRows(taken.Rows);
        }
    }

    private void RankRows(IReadOnlyCollection<PlayerRow>? rows = null)
    {
        rows ??= _rows;
        long shownTotal = rows.Sum(r => r.Damage);
        long topDamage = rows.Count > 0 ? rows.Max(r => r.Damage) : 0;
        int rank = 0;
        foreach (PlayerRow row in rows.OrderByDescending(r => r.Damage))
        {
            row.Rank = ++rank;
            row.SharePercent = shownTotal > 0 ? 100.0 * row.Damage / shownTotal : 0;
            row.ShareOfTop = topDamage > 0 ? 100.0 * row.Damage / topDamage : 0;
        }
    }

    /// <summary>
    /// Heal mode: one row per healer with the healing done over the fight on screen (the shown
    /// damage's time span - the selected boss run, or the engaged fight) and HPS over that span.
    /// Heals on summoned spirits are left out: a spirit's spawn arrives as a 100,000 "heal" on
    /// itself, and topping up a spirit is not healing the group.
    /// </summary>
    private void RefreshHealRows((DateTime Start, DateTime End)? span, ObservableCollection<PlayerRow>? rows = null, Dictionary<int, PlayerRow>? byId = null)
    {
        rows ??= _rows;
        byId ??= _rowsByObjectId;
        var directory = _source?.Entities as Aion2.Aion2EntityDirectory;
        var heals = _aggregator.Events
            .Where(ev => ev.IsHeal && IsPlayerName(ev.SourceObjectId)
                && directory?.SummonOwnerOf(ev.TargetObjectId) is null
                && (span is not (DateTime from, DateTime to) || (ev.Timestamp >= from && ev.Timestamp <= to)))
            .ToList();
        double? spanSeconds = span is (DateTime a, DateTime b) && b > a ? (b - a).TotalSeconds : null;

        var sourceIds = heals.Select(ev => ev.SourceObjectId).Distinct().ToList();
        if (_selectedClassFilter is string classFilter)
        {
            sourceIds = sourceIds.Where(id => ResolveClassName(id) == classFilter).ToList();
        }

        sourceIds = sourceIds.Where(IsInScope).ToList();

        foreach (int staleId in byId.Keys.Except(sourceIds).ToList())
        {
            rows.Remove(byId[staleId]);
            byId.Remove(staleId);
        }

        foreach (int sourceId in sourceIds)
        {
            if (!byId.TryGetValue(sourceId, out var row))
            {
                row = new PlayerRow(sourceId);
                byId[sourceId] = row;
                rows.Add(row);
            }

            ApplyIdentity(row, sourceId);
            var mine = heals.Where(ev => ev.SourceObjectId == sourceId).ToList();
            row.Damage = mine.Sum(ev => ev.Amount);
            double seconds = spanSeconds ?? (mine.Max(ev => ev.Timestamp) - mine.Min(ev => ev.Timestamp)).TotalSeconds;
            row.Dps = seconds > 0 ? row.Damage / seconds : null;
            row.DamageTaken = 0;
            row.Deaths = 0;
            row.ShowShareBar = _showShareBars;
            row.ShowDamageTaken = false;
            row.Faction = directory?.FactionOf(sourceId) ?? "";
        }
    }

    /// <summary>The hostile hits a player took inside a span: a monster's, or an outside player's
    /// (see <see cref="TakenHits"/>).</summary>
    private List<DamageEvent> HostileHitsTaken((DateTime Start, DateTime End)? span, int? playerId = null) =>
        _aggregator.Events
            .Where(ev => (playerId is not int id || ev.TargetObjectId == id)
                && TakenHits.IsHostile(ev, IsPlayerName, IsTeammate)
                && (span is not (DateTime from, DateTime to) || (ev.Timestamp >= from && ev.Timestamp <= to)))
            .ToList();

    /// <summary>A member of the local player's group - or, until the roster is read, a player
    /// fighting the same monsters (the Group scope's own fallback, see <see cref="IsInScope"/>).</summary>
    private bool IsTeammate(int id) =>
        _source?.Entities is Aion2.Aion2EntityDirectory directory
        && (IsGroupMember(id, directory) || (!RosterKnown(directory) && _alongsideIds.Contains(id)));

    /// <summary>
    /// At a boss's death (its hit points read 0), the banner: the group's members who died twice or
    /// more, or finished far behind the best, and then the MVP (see Combat/LowDpsTease for the rules).
    /// Once per death. The fight is the overlay's own - the boss's last run (split at silences and
    /// resets to full, see FightSegmenter) with its adds - so the DPS is the one on screen. See
    /// Ui/TeaseBanner and Ui/TeaseSound.
    /// </summary>
    private void CheckLowDpsTease()
    {
        if (!_teaseLowDps || _historyMode || _source?.Entities is not Aion2.Aion2EntityDirectory directory)
        {
            return;
        }

        var lines = TeaseLinesForDeaths(directory, out TeaseKind? localRole);
        if (lines.Count > 0 && !Headless)
        {
            TeaseBanner.ShowLines(lines, this);
            if (_teaseSound && localRole is TeaseKind role)
            {
                TeaseSound.Play(fanfare: role == TeaseKind.Mvp, _soundVolume, true); // the season's sounds come with the theme
            }
        }
    }

    /// <summary>The banner's lines for the bosses that died since the last call (none shown twice);
    /// a gold line is the MVP's. <paramref name="localRole"/>: the local player's own part in it - only
    /// they get a sound (Stacy, 2026-10-11): teased (whatever else) the trombone, the MVP the fanfare,
    /// neither (null) none.</summary>
    private List<(string Text, bool Gold)> TeaseLinesForDeaths(Aion2.Aion2EntityDirectory directory, out TeaseKind? localRole)
    {
        localRole = null;
        var lines = new List<(string, bool)>();
        var events = _aggregator.Events;
        var damageOnly = events.Where(ev => !ev.IsHeal && ev.SourceObjectId != ev.TargetObjectId).ToList();
        var bosses = damageOnly.Where(ev => directory.BossNpcIdOf(ev.TargetObjectId) is not null)
            .Select(ev => ev.TargetObjectId).Distinct().ToList();
        foreach (int bossId in bosses)
        {
            if (directory.HitPoints.Latest(bossId) is not { Hp: 0 } death || !_teasedDeaths.Add((bossId, death.At)))
            {
                continue;
            }

            var runs = FightSegmenter.Segment(events, bossId, RunClusterGapSeconds, TargetResetsOf(bossId));
            if (runs.Count == 0)
            {
                continue;
            }

            DateTime? from = runs.Count > 1 ? runs[^1].Start : null;
            var fight = BossFight.ShownHits(damageOnly, bossId, from, from is null ? null : DateTime.MaxValue,
                id => directory.BossNpcIdOf(id) is not null, id => directory.IsKnownMonster(id));
            if (fight.Count == 0)
            {
                continue;
            }

            DateTime start = fight.Min(ev => ev.Timestamp), end = fight.Max(ev => ev.Timestamp);
            var present = fight.Select(ev => ev.SourceObjectId)
                .Concat(events.Where(ev => ev.IsHeal && ev.Timestamp >= start && ev.Timestamp <= end).Select(ev => ev.SourceObjectId))
                .Where(IsPlayerName);
            // A death is the player's hit points reaching 0 inside the fight (see Deaths).
            int DeathsOf(int id) => Deaths.Find(id, directory.HitPoints.SamplesAround(id, start, end).Select(s => (s.At, s.Hp)).ToList(),
                    Array.Empty<DamageEvent>())
                .Count(d => d.At >= start && d.At <= end);
            var picked = LowDpsTease.Pick(fight, bossId, present, IsTeammate, DeathsOf);
            bool IsLocal(int id) => directory.IsLocalPlayer(id) || directory.InferLocalPlayer() == id;
            var mine = picked.Where(l => IsLocal(l.PlayerId)).Select(l => l.Kind).ToList();
            if (mine.Any(kind => kind != TeaseKind.Mvp))
            {
                localRole = mine.First(kind => kind != TeaseKind.Mvp);
            }
            else if (mine.Contains(TeaseKind.Mvp))
            {
                localRole = TeaseKind.Mvp;
            }
            foreach (TeaseLine line in picked)
            {
                lines.Add((TeaseText(line, ResolveDisplayName(line.PlayerId)), line.Kind == TeaseKind.Mvp));
            }
        }

        return lines;
    }

    /// <summary>One line of the banner: the next phrase of its deck, with the player's name and their
    /// DPS or deaths - a DPS phrase that does not name the player gets the name before it. A player
    /// with jokes of their own (PersonalTeases) gets one of them one time in two; around Halloween,
    /// half of the other lines are Halloween's. <paramref name="today"/> stands in for the date in
    /// the tests.</summary>
    private string TeaseText(TeaseLine line, string name, DateTime? today = null)
    {
        var loc = LocalizationManager.Instance;
        string rate = line.Dps.ToString("N0", CultureInfo.CurrentCulture);
        bool halloween = ThemeManager.HalloweenOn(today ?? DateTime.Now) && Random.Shared.Next(2) == 0;
        // Christmas (1 December - 6 January, Stacy 2026-10-29): the same one time in two, with Christmas phrases of its own (the MVP's too).
        bool christmas = ThemeManager.ChristmasOn(today ?? DateTime.Now) && Random.Shared.Next(2) == 0;
        switch (line.Kind)
        {
            case TeaseKind.Mvp:
                return christmas
                    ? string.Format(loc[$"Tease.ChristmasMvp.{_teaseChristmasMvpPhrases.Draw() + 1}"], name, rate)
                    : string.Format(loc[$"Tease.Mvp.{_teaseMvpPhrases.Draw() + 1}"], name, rate);
            case TeaseKind.Deaths:
                if (christmas)
                {
                    return string.Format(loc[$"Tease.ChristmasDeaths.{_teaseChristmasDeathPhrases.Draw() + 1}"], name, line.Deaths);
                }

                return halloween
                    ? string.Format(loc[$"Tease.HalloweenDeaths.{_teaseHalloweenDeathPhrases.Draw() + 1}"], name, line.Deaths)
                    : string.Format(loc[$"Tease.Deaths.{_teaseDeathPhrases.Draw() + 1}"], name, line.Deaths);
        }

        IReadOnlyList<string> ownChristmas = christmas ? PersonalTeases.ForChristmas(name) : Array.Empty<string>();
        if (ownChristmas.Count > 0 && Random.Shared.Next(2) == 0)
        {
            if (!_personalChristmasDecks.TryGetValue(name, out PhraseDeck? christmasDeck))
            {
                _personalChristmasDecks[name] = christmasDeck = new PhraseDeck(ownChristmas.Count);
            }

            return string.Format(ownChristmas[christmasDeck.Draw()], name, rate);
        }

        IReadOnlyList<string> own = PersonalTeases.For(name);
        if (own.Count > 0 && Random.Shared.Next(2) == 0)
        {
            if (!_personalTeaseDecks.TryGetValue(name, out PhraseDeck? deck))
            {
                _personalTeaseDecks[name] = deck = new PhraseDeck(own.Count);
            }

            return string.Format(own[deck.Draw()], name, rate);
        }

        if (halloween)
        {
            return string.Format(loc[$"Tease.Halloween.{_teaseHalloweenPhrases.Draw() + 1}"], name, rate);
        }

        if (christmas)
        {
            return string.Format(loc[$"Tease.Christmas.{_teaseChristmasPhrases.Draw() + 1}"], name, rate);
        }

        int phrase = _teasePhrases.Draw();
        return phrase >= TeasePlainPhrases
            ? string.Format(loc[$"Tease.Named.{phrase - TeasePlainPhrases + 1}"], name, rate)
            : string.Format(loc["Tease.Line"], name, string.Format(loc[$"Tease.Phrase.{phrase + 1}"], rate));
    }

    /// <summary>
    /// Taken mode: one row per party member with the damage monsters dealt them over the fight on
    /// screen, per second of it, and their deaths there (see <see cref="Deaths"/>).
    /// </summary>
    private void RefreshTakenRows((DateTime Start, DateTime End)? span, ObservableCollection<PlayerRow>? rows = null, Dictionary<int, PlayerRow>? byId = null)
    {
        bool main = rows is null; // the overlay's own rows keep the deaths and the span; a window of its own does not
        rows ??= _rows;
        byId ??= _rowsByObjectId;
        var directory = _source?.Entities as Aion2.Aion2EntityDirectory;
        var hits = HostileHitsTaken(span);
        double? spanSeconds = span is (DateTime a, DateTime b) && b > a ? (b - a).TotalSeconds : null;

        var targetIds = hits.Select(ev => ev.TargetObjectId).Distinct().ToList();
        if (_selectedClassFilter is string classFilter)
        {
            targetIds = targetIds.Where(id => ResolveClassName(id) == classFilter).ToList();
        }

        targetIds = targetIds.Where(IsInScope).ToList();

        foreach (int staleId in byId.Keys.Except(targetIds).ToList())
        {
            rows.Remove(byId[staleId]);
            byId.Remove(staleId);
        }

        if (main)
        {
            _deathsById.Clear();
            _takenSpan = span;
        }
        foreach (int targetId in targetIds)
        {
            if (!byId.TryGetValue(targetId, out var row))
            {
                row = new PlayerRow(targetId);
                byId[targetId] = row;
                rows.Add(row);
            }

            ApplyIdentity(row, targetId);
            var mine = hits.Where(ev => ev.TargetObjectId == targetId).ToList();
            row.Damage = mine.Sum(ev => ev.Amount);
            double seconds = spanSeconds ?? (mine.Max(ev => ev.Timestamp) - mine.Min(ev => ev.Timestamp)).TotalSeconds;
            row.Dps = seconds > 0 ? row.Damage / seconds : null;

            var deaths = DeathsOf(targetId, span, mine);
            if (main)
            {
                _deathsById[targetId] = deaths;
            }

            row.Deaths = deaths.Count;
            row.DamageTaken = 0;
            row.ShowShareBar = _showShareBars;
            row.ShowDamageTaken = false;
            row.Faction = directory?.FactionOf(targetId) ?? "";
        }
    }

    /// <summary>Npcap was missing at start: the poll timer looks for it and starts the capture the
    /// moment it is installed, no restart needed.</summary>
    private bool _waitingForNpcap;

    /// <summary>
    /// Without the Npcap driver the meter sees nothing. Its free licence lets anyone install it but
    /// not ship it inside another installer, so the meter offers its official download page instead
    /// of a status line nobody reads.
    /// </summary>
    private void OfferNpcapIfMissing()
    {
        if (Aion2.Capture.NpcapAvailability.Detect().IsInstalled)
        {
            return;
        }

        _waitingForNpcap = true;
        var loc = LocalizationManager.Instance;
        if (MessageBox.Show(this, loc["Main.Npcap.Missing"], "Npcap", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Aion2.Capture.NpcapAvailability.DownloadUrl) { UseShellExecute = true });
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // No default browser: the status row still names the address.
            }
        }
    }

    private int _npcapCheckTicks;

    private IReadOnlyDictionary<MeterHotkey, Hotkey> _hotkeys = Hotkey.Defaults;

    private void OnHotkey(MeterHotkey action)
    {
        switch (action)
        {
            case MeterHotkey.Overlay:
                ToggleShown();
                break;
            case MeterHotkey.Reset:
                ClearDamageData();
                RefreshRows();
                break;
            case MeterHotkey.Mode:
                NextMode();
                break;
            case MeterHotkey.Pause:
                SetPaused(!_paused);
                break;
            case MeterHotkey.OpenSettings:
                OpenSettingsFromHotkey();
                break;
            case MeterHotkey.ToggleMap:
                TogglePanelsFromHotkey();
                break;
        }
    }

    /// <summary>The settings shortcut (F9): opens Settings, or brings the open one to the front. It never closes it, so
    /// a second press loses no unsaved change. The window belongs to the meter and a minimized owner hides its windows:
    /// a meter hidden with its own shortcut comes back first.</summary>
    internal void OpenSettingsFromHotkey()
    {
        if (WindowState == WindowState.Minimized)
        {
            ToggleShown();
        }

        OnSettingsClicked(this, new RoutedEventArgs());
        if (_settingsWindow is { } open)
        {
            if (open.WindowState == WindowState.Minimized)
            {
                open.WindowState = WindowState.Normal;
            }

            open.Activate();
        }
    }

    private bool _showMapOnCube = true;

    /// <summary>A cube appeared (<see cref="MeterSettings.ShowMapOnCube"/>): a map hidden with F10 comes back, and a map switched
    /// off in Settings is shown for the rest of the session without saving it (the next Save or restart puts the setting
    /// back). Shown even over a minimized meter, as F10 does.</summary>
    internal void ShowMapForCube()
    {
        MeterSettings settings = MeterSettings.Load();
        OverlayPanels panels = settings.EffectivePanels();
        if (!panels.Map)
        {
            settings.SetPanels(panels with { Map = true });
        }

        _petPanelsHiddenByKey = false;
        ApplyPetPanels(settings);
        _petPanels?.SetHidden(false);
    }

    /// <summary>The map shortcut (F10): hides the panels over the game, or shows them again where they were (also over a
    /// minimized meter). With every panel off in Settings it switches the map on and saves that (see
    /// <see cref="OverlayPanels.Toggled"/>).</summary>
    internal void TogglePanelsFromHotkey()
    {
        MeterSettings settings = MeterSettings.Load();
        OverlayPanels before = settings.EffectivePanels();
        (OverlayPanels panels, bool hidden) = OverlayPanels.Toggled(before, _petPanels?.IsShown == true);
        if (panels != before)
        {
            settings.SetPanels(panels);
            settings.Save();
            _settingsWindow?.ShowPanels(panels); // an open Settings would put the old values back at its Save
        }

        _petPanelsHiddenByKey = hidden;
        ApplyPetPanels(settings); // makes the set when there is none yet (hidden with a minimized meter)
        _petPanels?.ForceShowDuringMenu(!hidden && MenuWatcher.Hidden); // F10 over an open game menu: the panels come (the pet shop...)
        if (_petPanels is null)
        {
            return; // no capture (or the panels failed): nothing to show
        }

        _petPanels.SetHidden(hidden);
        if (!hidden)
        {
            _petPanels.Apply(settings); // a set made hidden is placed and shown by its first Apply after that
        }
    }

    /// <summary>Registers the shortcuts from Settings and writes the actual combinations into the
    /// overlay's reminders; a combination another program holds is reported in the status row.</summary>
    private void ApplyHotkeys(MeterSettings settings)
    {
        _hotkeys = settings.EffectiveHotkeys();
        var refused = _overlay?.SetHotkeys(_hotkeys) ?? Array.Empty<(MeterHotkey, Hotkey)>();

        var loc = LocalizationManager.Instance;
        UpdateOverlayHints();

        if (refused.Count > 0)
        {
            UploadStatusText.Text = string.Format(loc["Main.HotkeyTaken"], string.Join(", ", refused.Select(r => r.Keys)));
            UploadStatusText.Visibility = Visibility.Visible;
        }
    }

    /// <summary>The overlays' reminders, with the shortcuts actually set (and in the current language).</summary>
    private void UpdateOverlayHints()
    {
        var loc = LocalizationManager.Instance;
        // "Ctrl+Alt + H : window · R : reset · ..." when all four share their modifiers - one line.
        var keys = new[] { MeterHotkey.Overlay, MeterHotkey.Reset, MeterHotkey.Mode, MeterHotkey.Pause }.Select(a => _hotkeys[a]).ToList();
        string[] shown = keys.All(k => k.Modifiers == keys[0].Modifiers)
            ? keys.Select((k, i) =>
            {
                string full = k.ToString();
                string key = full[(full.LastIndexOf('+') + 1)..];
                return i == 0 ? full[..full.LastIndexOf('+')] + " + " + key : key;
            }).ToArray()
            : keys.Select(k => k.ToString()).ToArray();
        CompactOverlayHintText.Text = string.Format(loc["Main.Overlay.CompactHint"], shown);
        ChipsOverlayHintText.Text = string.Format(loc["Main.Overlay.Hint"], _hotkeys[MeterHotkey.Overlay]);
        OverlayModeSwitch.ToolTip = _hotkeys[MeterHotkey.Mode].ToString();
    }

    private void SetHealMode(bool heal) => SetMode(heal ? MeterMode.Heal : MeterMode.Damage);

    private void SetMode(MeterMode mode)
    {
        _mode = mode;
        DamageModeItem.IsChecked = mode == MeterMode.Damage;
        HealModeItem.IsChecked = mode == MeterMode.Heal;
        TakenModeItem.IsChecked = mode == MeterMode.Taken;
        UpdateDpsColumnHeader();
        RefreshRows();
    }

    /// <summary>Damage, then heal, then taken, then damage again.</summary>
    private void NextMode() => SetMode(_mode switch
    {
        MeterMode.Damage => MeterMode.Heal,
        MeterMode.Heal => MeterMode.Taken,
        _ => MeterMode.Damage,
    });

    private string? _diagnosticFile;

    /// <summary>
    /// Settings' diagnostic recording: every captured segment of the game's traffic into
    /// Documents\Aion DPS Meter\captures\, replayable by the project's tools. Returns the file while
    /// recording, null once stopped. The file holds what the game sent (chat included) and stays
    /// on this machine unless its owner sends it.
    /// </summary>
    private string? ToggleDiagnosticRecording()
    {
        if (_source is not Aion2.Aion2PacketCombatSource)
        {
            return null;
        }

        if (_diagnosticFile is not null)
        {
            StopDiagnosticFile();
            return null;
        }

        return StartDiagnosticFile("capture");
    }

    /// <summary>A new file in Documents\Aion DPS Meter\captures\ (<paramref name="prefix"/>_date.jsonl), the microphone listening
    /// when the voice markers are on.</summary>
    private string? StartDiagnosticFile(string prefix)
    {
        if (_source is not Aion2.Aion2PacketCombatSource source)
        {
            return null;
        }

        string folder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Aion DPS Meter", "captures");
        System.IO.Directory.CreateDirectory(folder);
        _diagnosticFile = System.IO.Path.Combine(folder, $"{prefix}_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.jsonl");
        source.StartRecording(_diagnosticFile);
        UpdateVoiceMarkers();
        return _diagnosticFile;
    }

    private void StopDiagnosticFile()
    {
        (_source as Aion2.Aion2PacketCombatSource)?.StopRecording();
        _diagnosticFile = null;
        UpdateVoiceMarkers();
    }

    // ---- the Ludra recording: the capture on file by itself in Ludra, the microphone's words as markers (Combat/LudraRecording, Ui/VoiceMarkers) ----

    private DateTime? _autoRecordZone;
    private DateTime? _autoRecordDeclinedZone;
    private VoiceMarkers? _voice;
    private string? _voiceError;
    private int _voiceMarkerCount;

    /// <summary>Once a second: a boss of Ludra in this zone starts the recording (setting LudraAutoRecord), the next zone change ends it.</summary>
    private void CheckLudraRecording()
    {
        if (_historyMode || _source is not Aion2.Aion2PacketCombatSource || _source.Entities is not Aion2.Aion2EntityDirectory directory)
        {
            return;
        }

        if (_autoRecordZone is not null && _diagnosticFile is null)
        {
            _autoRecordDeclinedZone = _autoRecordZone; // stopped by hand: not again in this zone
            _autoRecordZone = null;
        }

        DateTime zone = directory.LocalCharacter?.ReceivedAt ?? DateTime.MinValue;
        bool here = _ludraAutoRecord && _autoRecordZone is null && _diagnosticFile is null && LudraRecording.LudraBossHere(directory, zone);
        switch (LudraRecording.Next(_ludraAutoRecord, _diagnosticFile is not null, _autoRecordZone, zone, _autoRecordDeclinedZone, here))
        {
            case LudraRecordingStep.Start:
                if (StartDiagnosticFile("ludra") is not null)
                {
                    _autoRecordZone = zone;
                }

                break;
            case LudraRecordingStep.Stop:
                StopDiagnosticFile();
                _autoRecordZone = null;
                break;
        }
    }

    private DateTime? _autoScopeZone;

    /// <summary>Once a second: the Abyss puts the PvP tab, Ludra's first boss the Raid tab, leaving them the Group tab (Combat/AutoScope). Never saved as the tab to start with.</summary>
    private void CheckAutoScope()
    {
        if (_historyMode || _source is not Aion2.Aion2PacketCombatSource live || _source.Entities is not Aion2.Aion2EntityDirectory directory)
        {
            return;
        }

        DateTime zone = directory.LocalCharacter?.ReceivedAt ?? DateTime.MinValue;
        if (zone == DateTime.MinValue)
        {
            return;
        }

        bool bossHere = _autoScopeZone != zone && AutoScope.FirstBossHere(directory, zone);
        (AutoScopeKind? apply, DateTime? applied) = AutoScope.Next(_autoScopeZone, zone, live.Position.ZoneId, bossHere);
        _autoScopeZone = applied;
        if (apply is { } kind)
        {
            SetScope(kind switch { AutoScopeKind.Pvp => MeterScope.Pvp, AutoScopeKind.Raid => MeterScope.Raid, _ => MeterScope.Group }, save: false);
        }
    }

    /// <summary>The microphone listens while a recording runs and the setting is on, not otherwise.</summary>
    private void UpdateVoiceMarkers()
    {
        bool wanted = _voiceMarkersEnabled && _diagnosticFile is not null && !Headless;
        if (!wanted)
        {
            if (_diagnosticFile is not null && _voice is null)
            {
                (_source as Aion2.Aion2PacketCombatSource)?.WriteNote(DateTime.Now, $"voice markers off: {(_voiceMarkersEnabled ? "headless" : "setting is off")}");
            }

            _voice?.Dispose();
            _voice = null;
            return;
        }

        if (_voice is not null)
        {
            return;
        }

        var voice = new VoiceMarkers();
        voice.Heard += OnVoiceMarker;
        voice.Missed += OnVoiceMissed;
        var source = _source as Aion2.Aion2PacketCombatSource;
        if (voice.Start(out string? error))
        {
            _voice = voice;
            _voiceError = null;
            _voiceMarkerCount = 0;
            source?.WriteNote(DateTime.Now, $"voice markers on, recognizer {voice.Language}: {string.Join(", ", voice.Listened)}");
        }
        else
        {
            voice.Dispose();
            _voiceError = error;
            source?.WriteNote(DateTime.Now, $"voice markers off: {error}");
        }
    }

    /// <summary>One of the words heard but too unsure to count: noted in the file, to see afterwards why a word was missed.</summary>
    private void OnVoiceMissed(string what, DateTime at) => (_source as Aion2.Aion2PacketCombatSource)?.WriteNote(at, "voice missed: " + what);

    /// <summary>A word heard (on the recognizer's thread): the marker goes into the file, a short sound says it was taken.</summary>
    private void OnVoiceMarker(string marker, DateTime at)
    {
        if (_source is Aion2.Aion2PacketCombatSource source && source.IsRecording)
        {
            source.WriteMarker(at, marker);
            Interlocked.Increment(ref _voiceMarkerCount);
            System.Media.SystemSounds.Asterisk.Play();
        }
    }

    /// <summary>For Settings: what the microphone does, null when the voice markers are off.</summary>
    private string? VoiceMarkerStatus()
    {
        var loc = LocalizationManager.Instance;
        if (!_voiceMarkersEnabled)
        {
            return null;
        }

        if (_voice is not null)
        {
            return string.Format(loc["Settings.Voice.Listening"], _voice.Language, string.Join(", ", _voice.Listened), _voiceMarkerCount);
        }

        return _voiceError is not null ? string.Format(loc["Settings.Voice.Error"], _voiceError) : loc["Settings.Voice.Idle"];
    }

    private void OnOverlayHistoryClicked(object sender, MouseButtonEventArgs e)
    {
        OnFightHistoryClicked(sender, e);
        e.Handled = true;
    }

    /// <summary>The press only keeps the overlay from being dragged; the menu opens on the release, so one click opens it and it
    /// stays open (opened on the press, the release closed it at once: Stacy had to hold the button).</summary>
    private void OnOverlayMenuPressed(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void OnOverlayMenuClicked(object sender, MouseButtonEventArgs e)
    {
        OverlayMenuPopup.IsOpen = !OverlayMenuPopup.IsOpen;
        e.Handled = true;
    }

    private void OnOverlayMenuPets(object sender, RoutedEventArgs e) => FromOverlayMenu(() => OnPetsClicked(sender, e));

    private void OnOverlayMenuFieldBosses(object sender, RoutedEventArgs e) => FromOverlayMenu(() => OnFieldBossesClicked(sender, e));

    private void OnOverlayMenuRecap(object sender, RoutedEventArgs e) => FromOverlayMenu(() => OnRecapClicked(sender, e));

    private void OnOverlayMenuDummyTest(object sender, RoutedEventArgs e) => FromOverlayMenu(() => OnDummyTestClicked(sender, e));

    /// <summary>Closes the overlay's menu, then opens the chosen window as the App menu does.</summary>
    private void FromOverlayMenu(Action open)
    {
        OverlayMenuPopup.IsOpen = false;
        open();
    }

    private void OnOverlaySettingsClicked(object sender, MouseButtonEventArgs e)
    {
        OnSettingsClicked(sender, new RoutedEventArgs());
        e.Handled = true;
    }

    private void OnOverlayResetClicked(object sender, MouseButtonEventArgs e)
    {
        ClearDamageData();
        RefreshRows();
        e.Handled = true;
    }

    private void OnOverlayMinimizeClicked(object sender, MouseButtonEventArgs e)
    {
        WindowState = WindowState.Minimized;
        e.Handled = true;
    }

    private void OnOverlayCloseClicked(object sender, MouseButtonEventArgs e)
    {
        Close();
        e.Handled = true;
    }

    private void OnOverlayModeClicked(object sender, MouseButtonEventArgs e)
    {
        NextMode();
        e.Handled = true;
    }

    /// <summary>
    /// The compact overlay's header: the target shown (or "All targets"), how long its fight has
    /// run, and - where the source reports hit points (Aion 2) - its health bar with the HP check's
    /// verdict on it. The player lines below bind to the same rows as the grid.
    /// </summary>
    private void UpdateCompactOverlay(IReadOnlyList<DamageEvent> shownHits)
    {
        if (!_compactOverlay)
        {
            return;
        }

        bool targeted = !_pvpOnly && _selectedTargetId is int;
        OverlayTargetText.Text = targeted && MobBossFilter.SelectedItem is ComboBoxItem { Content: string name }
            ? name
            : _pvpOnly ? "PvP" : LocalizationManager.Instance["Main.FilterAllTargets"];
        var strings = LocalizationManager.Instance;
        UpdateOverlayHints();
        bool capturing = (_source as Aion2.Aion2PacketCombatSource)?.ServerFingerprint is not null && !_waitingForNpcap;
        OverlayStateDot.Fill = _paused ? System.Windows.Media.Brushes.Orange
            : capturing ? System.Windows.Media.Brushes.LimeGreen
            : System.Windows.Media.Brushes.Gray;
        Skin.SkinState skinState = Skin.SkinState.Current;
        ImageSource? star = skinState.Active ? (_paused ? skinState.StarPaused : capturing ? skinState.StarOn : skinState.StarWaiting) : null;
        OverlayStateStar.Source = star;
        OverlayStateStar.Visibility = star is null ? Visibility.Collapsed : Visibility.Visible;
        OverlayStateDot.Visibility = star is null ? Visibility.Visible : Visibility.Collapsed;
        OverlayModeText.Text = strings[_healMode ? "Main.Overlay.ModeHeal" : _takenMode ? "Main.Overlay.ModeTaken" : "Main.Overlay.ModeDamage"];
        OverlayRateHeader.Text = _healMode ? "HPS" : _takenMode ? "DTPS" : "DPS";
        var shownFight = shownHits.Where(InShownFight()).ToList();
        OverlayTimeText.Text = (shownFight.Count > 1
            ? (shownFight.Max(h => h.Timestamp) - shownFight.Min(h => h.Timestamp)).ToString(@"m\:ss")
            : "");

        Aion2.HpSample? latest = null;
        long highest = 0;
        if (targeted && _selectedTargetId is int targetId && shownHits.Count > 0
            && _source?.Entities is Aion2.Aion2EntityDirectory directory && !directory.IsKnownPlayer(targetId))
        {
            DateTime start = shownHits.Min(h => h.Timestamp);
            DateTime end = shownHits.Max(h => h.Timestamp);
            var samples = directory.HitPoints.SamplesAround(targetId, start, end);
            latest = samples.Count > 0 ? samples[^1] : null;
            highest = directory.HitPoints.HighestSeen(targetId) ?? 0;
        }

        if (!_showBossHp || latest is not Aion2.HpSample hp || highest <= 0)
        {
            OverlayHpBlock.Visibility = Visibility.Collapsed;
            ResetHpAlert();
            return;
        }

        double percent = 100.0 * hp.Hp / highest;
        OverlayHpBar.Value = percent;
        UpdateHpAlert(percent, _selectedTargetId);
        OverlayHpText.Text = $"{PlayerRow.Compact(hp.Hp)} / {PlayerRow.Compact(highest)} · {percent.ToString("0", CultureInfo.CurrentCulture)}%";
        OverlayHpCheckText.Text = _lastHpCheck is null ? ""
            : _lastHpCheck.OverFullHealth || _lastHpCheck.Verdict != HpCheckVerdict.Match ? "⚠ " + _lastHpCheck.Ratio.ToString("P0", CultureInfo.CurrentCulture)
            : "✓";
        OverlayHpCheckText.ToolTip = HpCheckText.Text;
        OverlayHpBlock.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// While the compact overlay is up, keeps it on the newest fight in the Mob/Boss list - the
    /// overlay is click-through, so nobody can pick a target on it. The run whose latest hit is the
    /// most recent wins; a boss that is still being fought therefore stays on screen while trash
    /// dies around it only if the trash never made it into the list.
    /// </summary>
    private void FollowNewestRun()
    {
        if (_pvpOnly)
        {
            return;
        }

        ComboBoxItem? newest = null, newestBoss = null;
        DateTime newestHit = DateTime.MinValue, newestBossHit = DateTime.MinValue;
        var directory = _source?.Entities as Aion2.Aion2EntityDirectory;
        foreach (ComboBoxItem item in MobBossFilter.Items.OfType<ComboBoxItem>())
        {
            if (item.Tag is not MobBossTag tag)
            {
                continue;
            }

            DateTime last = DateTime.MinValue;
            foreach (DamageEvent ev in _aggregator.Events)
            {
                if (!ev.IsHeal && ev.TargetObjectId == tag.TargetId && ev.Timestamp > last
                    && (tag.WindowStart is not DateTime from || (ev.Timestamp >= from && ev.Timestamp <= tag.WindowEnd)))
                {
                    last = ev.Timestamp;
                }
            }

            if (last > newestHit)
            {
                newestHit = last;
                newest = item;
            }

            if (last > newestBossHit && directory?.BossNpcIdOf(tag.TargetId) is not null)
            {
                newestBossHit = last;
                newestBoss = item;
            }
        }

        // A boss's adds are part of its fight (BossFight.ShownHits): the boss stays on screen
        // unless something else was hit well after the boss's last hit.
        if (newestBoss is not null && newestBossHit >= newestHit - TimeSpan.FromSeconds(RunClusterGapSeconds))
        {
            newest = newestBoss;
        }

        if (newest is not null && !ReferenceEquals(newest, MobBossFilter.SelectedItem))
        {
            MobBossFilter.SelectedItem = newest;
        }
    }

    /// <summary>
    /// The status row's guard against wrong totals: for the selected target (one run of it), the
    /// damage counted held against the hit points the server says it lost - see
    /// <see cref="HpCheck"/>. Shown only where the source reports hit points (Aion 2) and a target
    /// is selected; a mismatch is spelled out in the warning colour rather than left for the
    /// numbers above it to be trusted.
    /// </summary>
    private void UpdateHpCheck(IReadOnlyList<DamageEvent> targetHits)
    {
        HpCheckResult? check = null;
        if (!_pvpOnly && _selectedTargetId is int targetId && targetHits.Count > 0
            && _source?.Entities is Aion2.Aion2EntityDirectory directory && !directory.IsKnownPlayer(targetId))
        {
            DateTime start = targetHits.Min(h => h.Timestamp);
            DateTime end = targetHits.Max(h => h.Timestamp);
            var readings = directory.HitPoints.SamplesAround(targetId, start, end).Select(s => (s.At, s.Hp)).ToList();
            var ownHeals = _aggregator.Events.Where(ev => ev.IsHeal && ev.SourceObjectId == targetId && ev.TargetObjectId == targetId
                && ev.Timestamp >= start && ev.Timestamp <= end);
            check = HpCheck.Evaluate(readings, targetHits.Concat(ownHeals).ToList(), directory.HitPoints.HighestSeen(targetId) ?? 0);
        }

        _lastHpCheck = check;
        if (check is null)
        {
            HpCheckText.Visibility = Visibility.Collapsed;
            return;
        }

        var loc = LocalizationManager.Instance;
        string percent = check.Ratio.ToString("P1", CultureInfo.CurrentCulture);
        bool warn = check.OverFullHealth || check.Verdict != HpCheckVerdict.Match;
        HpCheckText.Text = check.OverFullHealth
            ? string.Format(loc["Main.HpCheck.OverFull"], check.RunTotal.ToString("N0"), check.Highest.ToString("N0"))
            : check.Verdict switch
            {
                HpCheckVerdict.Missing => string.Format(loc["Main.HpCheck.Missing"], percent, check.Lost.ToString("N0")),
                HpCheckVerdict.Excess => string.Format(loc["Main.HpCheck.Excess"], percent, check.Lost.ToString("N0")),
                _ => string.Format(loc["Main.HpCheck.Match"], percent, check.Lost.ToString("N0")),
            };
        HpCheckText.SetResourceReference(TextBlock.ForegroundProperty, warn ? "Brush.Warning" : "Brush.TextMuted");
        HpCheckText.FontWeight = warn ? FontWeights.Bold : FontWeights.Normal;
        HpCheckText.Visibility = Visibility.Visible;
    }

    /// <summary>A player is an object the meter has seen casting a class skill or whose "appeared"
    /// frame it read; everything else is an NPC (shown by its hex id or boss name).</summary>
    private bool IsPlayerName(int id) =>
        _source?.Entities is Aion2.Aion2EntityDirectory entities && entities.IsKnownPlayer(id);

    /// <summary>Sets Name/ClassName/Level for one row: from the stored identity when a past fight is
    /// shown, else from the packet stream - the name and class the directory has learned for the id.</summary>
    private void ApplyIdentity(PlayerRow row, int sourceId)
    {
        row.IsSelf = _source?.Entities.IsLocalPlayer(sourceId) == true;
        if (_playerIdentities.TryGetValue(sourceId, out var identity))
        {
            row.Name = identity.Name;
            row.ClassName = identity.ClassName;
            row.Level = identity.Level;
            return;
        }

        row.Name = ResolveDisplayName(sourceId);
        row.ClassName = ResolveClassName(sourceId);
    }

    /// <summary>The class an object has been seen casting a skill of (skill id prefix), keyed by the
    /// object id - not by name, which changes once the real name is learned ("Gladiator #331" ->
    /// "Aahz") and used to drop the class icon along with it. "?" while unknown.</summary>
    private string ResolveClassName(int sourceId) =>
        (_source?.Entities as Aion2EntityDirectory)?.ClassOf(sourceId) ?? "?";

    /// <summary>Adds any newly-seen DAMAGE targets to the dropdown (never removes - only Clear does
    /// that); "All" is the one entry with no Tag, everything else carries its target object id. Heal
    /// targets are excluded on purpose (a healed party member is no "Mob/Boss"). A non-player target
    /// only gets an entry when it is a boss - one whose NPC id the game announced and the boss catalog
    /// knows (see <see cref="IsKnownBoss"/>); a player target (PVP) always does.</summary>
    private void RefreshMobBossFilterItems()
    {
        var knownIds = _mobBossEntries.Select(entry => entry.TargetId).ToHashSet();
        bool added = false;

        foreach (int targetId in _aggregator.Events.Where(ev => !ev.IsHeal).Select(ev => ev.TargetObjectId).Distinct())
        {
            bool isPlayerTarget = IsPlayerName(targetId);
            if (knownIds.Contains(targetId))
            {
                continue;
            }

            string name = _targetNames.TryGetValue(targetId, out string? n) ? n : ResolveDisplayName(targetId);
            if (!isPlayerTarget && !IsKnownBoss(name, targetId))
            {
                continue;
            }

            _mobBossEntries.Add((targetId, name));
            added = true;
        }

        int runs = _mobBossEntries.Sum(entry =>
            Math.Max(1, FightSegmenter.Segment(_aggregator.Events, entry.TargetId, RunClusterGapSeconds, TargetResetsOf(entry.TargetId)).Count));
        bool runsChanged = runs != _mobBossRunCount;
        _mobBossRunCount = runs;

        if (added || runsChanged || _mobBossFilterNeedsRebuild)
        {
            ApplyMobBossSearchFilter();
            RefreshUploadAvailability();
        }
    }

    /// <summary>The upload entry points (the Session menu's two items, the Damage view's button) never show: uploads to
    /// aiondps.com are gone (Stacy, 2026-10-21).</summary>
    private void RefreshUploadAvailability()
    {
        // No upload to aiondps.com any more (Stacy, 2026-10-21): the entries stay hidden.
        UploadBossMenuItem.Visibility = Visibility.Collapsed;
        UploadRunMenuItem.Visibility = Visibility.Collapsed;
        UploadBossButton.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// Rebuilds MobBossFilter's VISIBLE Items from <see cref="_mobBossEntries"/>, keeping only
    /// names that CONTAIN the search box's current text - substring, case-insensitive ("like
    /// '%word%'", per the user, not WPF's own built-in type-ahead, which only matches from the
    /// start). "All" is always shown regardless of the search text - it isn't a target name to
    /// search for at all. Re-selects whichever target was selected before the rebuild, if it
    /// survived the filter: every rebuild creates new ComboBoxItem instances, so without this the
    /// selection (and _selectedTargetId with it) would reset on every keystroke.
    /// </summary>
    /// <summary>One dropdown entry's Tag - null WindowStart/End means "this target's whole
    /// history", a real pair means one specific numbered run (see MobBossTagsFor).</summary>
    private readonly record struct MobBossTag(int TargetId, DateTime? WindowStart, DateTime? WindowEnd);

    /// <summary>Gap between hits, in seconds, past which two hits on the same target count as
    /// separate runs rather than one continuous fight - same default the CLI's headless clustered
    /// upload already uses (see Program.cs), reused here so the dropdown's own split agrees with
    /// what "AionDPS upload" would produce for the same Chat.log.</summary>
    private const double RunClusterGapSeconds = 120;

    /// <summary>
    /// One or more (Tag, DisplayName, Damage) rows for a single Mob/Boss entry - per the user, a
    /// boss farmed repeatedly in one Chat.log (their example: Raksang Boilheart, five kills in a
    /// row) must appear as "Name #1".."Name #N" so each run stays individually selectable
    /// afterward, not just as one entry that silently combines every kill's numbers together. A
    /// target hit only once (the common case) still gets exactly one row, unnumbered and with a
    /// null window - identical to this method's pre-existing behavior for that case.
    /// </summary>
    private IEnumerable<(MobBossTag Tag, string Name, long Damage)> MobBossRowsFor(int targetId, string name)
    {
        // Split by silence, and at every reset to full health (a wipe and retry under the same
        // Aion 2 entity id) - the same rule the fight history uses, see FightSegmenter.
        var clusters = FightSegmenter.Segment(_aggregator.Events, targetId, RunClusterGapSeconds, TargetResetsOf(targetId));
        if (clusters.Count == 0)
        {
            yield return (new MobBossTag(targetId, null, null), name, 0);
            yield break;
        }

        if (clusters.Count == 1)
        {
            yield return (new MobBossTag(targetId, null, null), name, clusters[0].Hits.Sum(e => e.Amount));
            yield break;
        }

        for (int i = 0; i < clusters.Count; i++)
        {
            FightSegment cluster = clusters[i];
            // The newest run stays open-ended: it may still be going on, and a window cut at the
            // last hit seen when the list was built would leave every later hit of it out (the
            // list is only rebuilt when a run is added, not on every hit).
            DateTime end = i == clusters.Count - 1 ? DateTime.MaxValue : cluster.End;
            var tag = new MobBossTag(targetId, cluster.Start, end);
            yield return (tag, $"{name} #{i + 1}", cluster.Hits.Sum(e => e.Amount));
        }
    }

    private void ApplyMobBossSearchFilter()
    {
        // Clearing Items changes the selection, whose handler refreshes the rows, which can land
        // back here: a nested rebuild in the middle of this one listed every entry twice.
        if (_rebuildingMobBossFilter)
        {
            return;
        }

        _rebuildingMobBossFilter = true;
        try
        {
            RebuildMobBossFilterItems();
        }
        finally
        {
            _rebuildingMobBossFilter = false;
        }
    }

    private bool _rebuildingMobBossFilter;

    private void RebuildMobBossFilterItems()
    {
        MobBossTag? previouslySelected = _selectedTargetId is int previousTargetId
            ? new MobBossTag(previousTargetId, _selectedRunWindowStart, _selectedRunWindowEnd)
            : null;
        string search = _mobBossSearchBox?.Text ?? "";
        // TextChanged rebuilds Items below, which regenerates the ComboBox's item containers and,
        // as a side effect, steals keyboard focus away from PART_SearchBox back to the ComboBox
        // itself - found from a real report: typing more than one letter required clicking back
        // into the search box after every single character. Caret position is saved too. Restored
        // via BeginInvoke at Input priority, same timing reasoning as DropDownOpened's own focus
        // hand-off a few lines below - the rebuilt containers aren't necessarily focusable yet on
        // this exact call frame.
        bool searchBoxHadFocus = _mobBossSearchBox?.IsFocused ?? false;
        int caretIndex = _mobBossSearchBox?.CaretIndex ?? 0;

        // Per the user: a real boss should always sort above trash mobs, by however much combined
        // damage the group actually did to it - not alphabetically, and not by discovery order.
        // Descending by damage puts a boss (tens of thousands of hits) far above a random trash
        // mob (a few hits in passing) without needing any curated "this is a real boss" list.
        //
        // _mobBossEntries is append-only for the whole session and mixes mob/boss targets with
        // player targets (a PVP fight's TargetObjectId points at another player, not a mob) - per
        // the user, PVE mode's list should only ever offer mobs/bosses, PVP mode's only players.
        // Filtering here (rather than in RefreshMobBossFilterItems) keeps both sets around so
        // switching modes mid-session doesn't lose entries seen while the other mode was active.
        var rows = _mobBossEntries
            .Where(entry => IsPlayerName(entry.TargetId) == _pvpOnly)
            .SelectMany(entry => MobBossRowsFor(entry.TargetId, entry.Name))
            .Where(row => search.Length == 0 || row.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(row => row.Damage)
            .ToList();

        try
        {
            MobBossFilter.Items.Clear();
            _mobBossAllItem = new ComboBoxItem { Tag = _mobBossAllTag };
            if (_mobBossAllContentBinding is not null)
            {
                BindingOperations.SetBinding(_mobBossAllItem, ContentControl.ContentProperty, _mobBossAllContentBinding);
            }
            else
            {
                _mobBossAllItem.Content = _mobBossAllContent;
            }

            MobBossFilter.Items.Add(_mobBossAllItem);
            foreach (var row in rows)
            {
                MobBossFilter.Items.Add(new ComboBoxItem { Content = row.Name, Tag = row.Tag });
            }
        }
        catch (InvalidOperationException)
        {
            // A WPF container hiccup while the dropdown is busy: not worth ending the meter over;
            // the next refresh tick rebuilds the list again.
            _mobBossFilterNeedsRebuild = true;
            return;
        }

        _mobBossFilterNeedsRebuild = false;

        // Only reassign SelectedItem when the previous selection actually survived the filter -
        // per the user, forcing it back to "All" (the first item, whenever nothing survives)
        // on every keystroke was what visibly stole focus from the search box mid-word, jumping
        // the dropdown to its first entry after each letter typed. Leaving SelectedItem alone
        // when nothing matches (WPF already cleared it via Items.Clear() above) means the box
        // simply shows no selection while a search is narrowing the list, instead of fighting the
        // user's typing for keyboard focus.
        // Matched by target and start: a run's end moves when the next run of the same target
        // begins (the newest run's window is open-ended, see MobBossRowsFor).
        var stillPresent = MobBossFilter.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => item.Tag is MobBossTag tag && previouslySelected is MobBossTag previous
                && tag.TargetId == previous.TargetId && tag.WindowStart == previous.WindowStart);
        if (stillPresent is not null)
        {
            MobBossFilter.SelectedItem = stillPresent;
        }

        if (searchBoxHadFocus && _mobBossSearchBox is not null)
        {
            TextBox searchBox = _mobBossSearchBox;
            Dispatcher.BeginInvoke(() =>
            {
                searchBox.Focus();
                searchBox.CaretIndex = Math.Min(caretIndex, searchBox.Text.Length);
            }, System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    /// <summary>
    /// Wires up the SearchableComboBox template's PART_SearchBox - has to wait for the real
    /// visual tree (Loaded), since a ComboBox's template isn't materialized yet at construction
    /// time and Template.FindName needs it to be. Clearing the search text on every DropDownOpened
    /// (not just once here) is what keeps a stale search from an earlier session hiding the target
    /// the user wants next time they open the list.
    /// </summary>
    /// <summary>The first start of a new version shows its patch notes once, a few seconds after the meter is up.</summary>
    private void ShowPatchNotesSoon()
    {
        if (Headless)
        {
            return;
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            try
            {
                MeterSettings settings = MeterSettings.Load();
                if (PatchNotesWindow.Pending(settings) is not { } notes)
                {
                    return;
                }

                settings.LastPatchNotes = notes.Version;
                settings.Save();
                new PatchNotesWindow(notes.Version, notes.Markdown).Show();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // no notes this time; the meter runs on
            }
        };
        timer.Start();
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        ApplyClassFilterAvailability();
        ShowPatchNotesSoon();

        // See AppIconImage's own XAML remarks: a plain pack://siteoforigin Source silently
        // rendered nothing for this specific .ico, so it's decoded via GDI instead - the same
        // path Explorer itself uses for any .ico, rather than WPF's own (apparently less
        // reliable, for this file) BitmapImage/pack-URI decoding.
        try
        {
            using var appIcon = new System.Drawing.Icon(Path.Combine(AppContext.BaseDirectory, "assets", "app", "aiondps.ico"));
            AppIconImage.Source = Imaging.CreateBitmapSourceFromHIcon(
                appIcon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            // Missing/corrupt icon file must not stop the window from opening - the titlebar
            // just shows no icon at all, same as before this existed.
        }

        MobBossFilter.ApplyTemplate();
        _mobBossSearchBox = MobBossFilter.Template.FindName("PART_SearchBox", MobBossFilter) as TextBox;
        if (_mobBossSearchBox is null)
        {
            return;
        }

        _mobBossSearchBox.TextChanged += (_, _) => ApplyMobBossSearchFilter();
        MobBossFilter.DropDownOpened += (_, _) =>
        {
            _mobBossSearchBox.Text = "";
            // BeginInvoke, not a direct call: the popup's own content isn't reliably focusable
            // yet at the instant DropDownOpened fires (same class of timing issue as focusing
            // anything else inside a just-opened Popup) -- Input priority runs it right after the
            // popup finishes opening, not on some arbitrary later frame.
            Dispatcher.BeginInvoke(() => _mobBossSearchBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        };
    }

    private void OnMobBossFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        // MobBossFilter's XAML sets SelectedIndex="0", which makes WPF fire this handler from
        // inside InitializeComponent itself -- while the rest of the tree (including
        // DpsHeaderText, declared further down in the XAML) hasn't been built yet. Found the hard
        // way: every single GUI launch crashed with a NullReferenceException before a window ever
        // appeared (back when this read DpsColumn, the merged column's predecessor). IsInitialized
        // only becomes true once the whole tree exists.
        if (!IsInitialized)
        {
            return;
        }

        if ((MobBossFilter.SelectedItem as ComboBoxItem)?.Tag is MobBossTag tag)
        {
            _selectedTargetId = tag.TargetId;
            _selectedRunWindowStart = tag.WindowStart;
            _selectedRunWindowEnd = tag.WindowEnd;
        }
        else
        {
            _selectedTargetId = null;
            _selectedRunWindowStart = null;
            _selectedRunWindowEnd = null;
        }

        UpdateDpsColumnHeader();
        RefreshRows();
    }

    /// <summary>Per the user: a two-way segmented toggle (PVE/PVP), not an independent checkbox -
    /// exactly one side is active, enforced here rather than via RadioButton's own chrome (see the
    /// style comment in the XAML). PVP restricts the whole grid to damage against other PLAYERS
    /// only (Arena/Abyss/GvG), mobs and bosses excluded entirely, and is mutually exclusive with
    /// the Mob/Boss filter (see RefreshRows) - reset to "All" here so the dropdown doesn't keep
    /// showing a now-irrelevant mob selection while PVP mode is active.</summary>
    private void OnPvpModeToggleClicked(object sender, RoutedEventArgs e)
    {
        SetPvpMode(ReferenceEquals(sender, PvpModeButton));
        UpdateScopeControls(); // the overlay's PvP tab follows
        RefreshRows();
    }

    private void UpdateDpsColumnHeader()
    {
        DpsHeaderText.Text = _healMode && !_pvpOnly ? "Healing / HPS"
            : _takenMode && !_pvpOnly ? "Taken / DTPS"
            : _pvpOnly ? "Damage / DPS (PvP)" : _selectedTargetId is int ? "Damage / iDPS" : "Damage / DPS";
    }

    /// <summary>
    /// Builds the upload payload for whichever target <paramref name="targetId"/> refers to, from
    /// <see cref="_rows"/> as it stands right now -- so the caller must have already pointed
    /// <see cref="_selectedTargetId"/> at this target and called <see cref="RefreshRows"/>, the same
    /// way the grid itself gets Name/ClassName/Faction resolved (see ApplyIdentity/ApplySide). This
    /// deliberately reuses that already-correct state rather than re-deriving faction/class logic a
    /// second time here. Returns null when there is nothing to upload (target never hit, or no
    /// player rows survived the "players only" filter).
    ///
    /// Scoped to one specific numbered run when <see cref="_selectedRunWindowStart"/>/
    /// <see cref="_selectedRunWindowEnd"/> are set (the dropdown's "#N" entries - see MobBossTag's
    /// own remarks), otherwise spans the target's whole history exactly as before.
    /// </summary>
    private EncounterUploadRequest? BuildEncounterUpload(int targetId, string serverFingerprint, string? serverName)
    {
        var allTargetHits = _aggregator.Events.Where(e => e.TargetObjectId == targetId && !e.IsHeal);
        var targetHits = _selectedRunWindowStart is DateTime runStart
            ? allTargetHits.Where(e => e.Timestamp >= runStart && e.Timestamp <= _selectedRunWindowEnd).ToList()
            : allTargetHits.ToList();
        if (targetHits.Count == 0)
        {
            return null;
        }

        // Kept separate from the UTC startedAt/endedAt below (those are for the outgoing payload's
        // own fields): heals never target the boss, so they can only be scoped to this encounter by
        // time window, and that window has to be compared against DamageEvent.Timestamp's own
        // (local) DateTimeKind, not a UTC-converted copy.
        DateTime windowStart = targetHits.Min(e => e.Timestamp);
        DateTime windowEnd = targetHits.Max(e => e.Timestamp);
        return BuildEncounterUpload(targetId, serverFingerprint, serverName, targetHits, windowStart, windowEnd);
    }

    /// <summary>
    /// Same payload construction, but with the target's hits and the time window supplied by the
    /// caller instead of always spanning that target id's ENTIRE history. Needed because
    /// ChatLogParser assigns object ids by name (see PlayerNameRegistry), so a boss farmed multiple
    /// times in one Chat.log keeps the same target id across every kill - a headless clustered
    /// upload (see RunHeadlessClusteredUploadAsync) has to pass in one kill-cluster's hits/window at
    /// a time so each real fight gets its own upload instead of one merged across the whole file.
    /// The 3-argument overload above is just this one, called with that target's full history.
    /// </summary>
    private static readonly TimeSpan BuffPrePullGrace = TimeSpan.FromSeconds(30);

    private EncounterUploadRequest? BuildEncounterUpload(
        int targetId, string serverFingerprint, string? serverName,
        IReadOnlyList<DamageEvent> targetHits, DateTime windowStart, DateTime windowEnd)
    {
        if (targetHits.Count == 0 || _rows.Count == 0)
        {
            return null;
        }

        double durationSeconds = Math.Max((windowEnd - windowStart).TotalSeconds, 0.001);

        DateTime startedAt = windowStart.ToUniversalTime();
        DateTime endedAt = windowEnd.ToUniversalTime();
        string bossName = _targetNames.TryGetValue(targetId, out string? n) ? n : ResolveDisplayName(targetId);

        // Only a boss the game announced and the catalog knows may be uploaded.
        if (!IsKnownBoss(bossName, targetId))
        {
            return null;
        }

        var participants = new List<ParticipantUpload>();
        // Aion 2: the name only exists for players whose "appeared" frame the client saw, and the
        // class for those seen casting - an unnamed "Player #id" or a row without a class the backend
        // knows would make the backend reject the whole upload (class check) or store a nameless
        // player, so only complete rows go in. The own character is told by its name too: the game
        // gives a new object id on a map change, and the old one stops being "local".
        var aion2Directory = _source?.Entities as Aion2.Aion2EntityDirectory;
        string? ownName = aion2Directory?.LocalCharacter?.Name;
        foreach (PlayerRow row in _rows)
        {
            if (aion2Directory is not null
                && (row.Name.StartsWith("Player #", StringComparison.Ordinal)
                    || row.Name.StartsWith("0x", StringComparison.Ordinal)
                    || !ClassCatalog.IsKnownClass(row.ClassName)))
            {
                continue;
            }

            var hitsOnBoss = targetHits.Where(e => e.SourceObjectId == row.ObjectId).ToList();
            // Per the user: heals must be uploaded alongside damage - a pure healer who never hit
            // the boss would otherwise be silently dropped from the roster entirely, so a row
            // survives on EITHER contribution, not damage alone.
            var healsBySelf = _aggregator.Events
                .Where(e => e.IsHeal && e.SourceObjectId == row.ObjectId
                    && e.Timestamp >= windowStart && e.Timestamp <= windowEnd)
                .ToList();
            // Per the user: a group member (row.IsEnemy false - see ApplySide/FactionResolver)
            // must always appear in the roster, even at 0, not just when they happen to land a
            // hit or heal inside this exact fight's tight damage-derived time window - found from
            // a real healer who buffed/healed the group only before this window started and
            // landed no heal inside it, so she was silently missing from the whole roster. An
            // actual enemy (or anyone whose side is still unresolved either way) with no
            // contribution to this target is still skipped - only a known ally survives on
            // presence alone.
            if (hitsOnBoss.Count == 0 && healsBySelf.Count == 0 && row.IsEnemy)
            {
                continue;
            }

            // Aion 2 has no side to tell allies from bystanders, so "an ally survives on presence
            // alone" would put every player standing nearby into the roster - and the backend takes
            // at most 24. A player counts when they hit or healed in this fight or took hits from the
            // boss; the own character always does.
            if (aion2Directory is not null && hitsOnBoss.Count == 0 && healsBySelf.Count == 0
                && !(ownName is not null && row.Name == ownName)
                && !_aggregator.Events.Any(e => !e.IsHeal && e.SourceObjectId == targetId && e.TargetObjectId == row.ObjectId
                    && e.Timestamp >= windowStart && e.Timestamp <= windowEnd))
            {
                continue;
            }

            bool isSelf = _source?.Entities.IsLocalPlayer(row.ObjectId) == true || (ownName is not null && row.Name == ownName);
            // targetHits, not _aggregator.Events: TargetIDps derives its own duration from
            // whichever events it's given, so passing the full history back in here would silently
            // widen a clustered upload's iDPS window back out to the target id's entire history -
            // targetHits is already scoped to exactly this fight (see the two BuildEncounterUpload
            // overloads above).
            double idps = DpsCalculator.TargetIDps(targetHits, targetId, row.ObjectId) ?? 0;
            var skills = SkillBreakdown.For(hitsOnBoss)
                .Select(s => new SkillUsageUpload(s.Skill, s.Hits, s.CritHits, s.Total, s.Min, s.Max))
                .ToList();
            var healSkills = SkillBreakdown.For(healsBySelf, heals: true)
                .Select(s => new SkillUsageUpload(s.Skill, s.Hits, s.CritHits, s.Total, s.Min, s.Max))
                .ToList();

            long totalHealing = healsBySelf.Sum(e => e.Amount);
            double hps = totalHealing / durationSeconds;
            // NOT row.Damage: that field tracks whatever the Mob/Boss filter currently has
            // selected (see RefreshRows), so it silently went stale/wrong whenever an upload ran
            // while a different filter was active than when the fight itself happened. hitsOnBoss
            // is already independently scoped to exactly this targetId, the same data idps/skills
            // above are already computed from - a real upload bug (two uploads for the same fight
            // reporting wildly different totalDamage but identical, correct idps) traced back to
            // this exact line.
            long totalDamage = hitsOnBoss.Sum(e => e.Amount);

            // The opposite direction from hitsOnBoss above: what the BOSS did to this row, over the
            // same window - answers "who ate the boss's damage" (aggro/tank checks), which
            // totalDamage (dealt TO the boss) cannot. Windowed the same way healsBySelf is, not
            // targetHits-derived, since the boss is the SOURCE here, not the target.
            long damageTaken = _aggregator.Events
                .Where(e => !e.IsHeal && e.SourceObjectId == targetId && e.TargetObjectId == row.ObjectId
                    && e.Timestamp >= windowStart && e.Timestamp <= windowEnd)
                .Sum(e => e.Amount);

            // Real reinforcements this row RECEIVED during the fight (see ChatLog/BuffCastEvent) -
            // capped and ranked by count, same "top N" shape SkillBreakdown already uses for
            // damage/heal skills above, just counting applications instead of summing damage. Keyed
            // by recipient, not caster, so a Cleric/Chanter group buff shows up on every party
            // member's own row, not only on whoever cast it.
            //
            // The lower bound is windowStart minus BuffPrePullGrace, not windowStart itself - found
            // from a real run where a pre-pull buff (Daevic Fury I) landed one second before the
            // first recorded hit and was silently dropped from the upload entirely (not just
            // filtered by isLongLastingBuff server-side - it never made it into the payload at
            // all). Buffing right as you engage, a fraction of a second before your first hit
            // actually lands, is completely normal, so the strict windowStart the damage/heal
            // events above use is too tight specifically for buffs. Not unbounded, though: this
            // target id persists across every future kill of the same boss in this Chat.log (see
            // RunHeadlessClusteredUploadAsync's own remarks), so a buff from a genuinely separate,
            // much earlier kill must not bleed into this one - 30s is generous enough for any real
            // pre-pull buff sequence without reaching back that far.
            var buffs = _buffCasts
                .Where(b => b.RecipientId == row.ObjectId
                    && b.Timestamp >= windowStart - BuffPrePullGrace && b.Timestamp <= windowEnd)
                .GroupBy(b => b.Skill)
                .Select(g => new BuffUsageUpload(g.Key, g.Count()))
                .OrderByDescending(b => b.Casts)
                .Take(8)
                .ToList();

            participants.Add(new ParticipantUpload(
                row.Name, row.ClassName, row.Faction, isSelf,
                totalDamage, idps, idps, totalHealing, hps, skills, healSkills, damageTaken, buffs,
                aion2Directory?.GuildOf(ProfileIdOf(row)),
                BuildProfileUpload(ProfileIdOf(row))));
        }

        // Two rows of the own character (the object id changed during the run) would both be "self";
        // the backend wants exactly one, and merges same-named participants itself afterwards.
        if (participants.Count(p => p.IsSelf) > 1)
        {
            ParticipantUpload keep = participants.Where(p => p.IsSelf).MaxBy(p => p.TotalDamage)!;
            participants = participants.Select(p => p.IsSelf && !ReferenceEquals(p, keep) ? p with { IsSelf = false } : p).ToList();
        }

        // The backend requires exactly one isSelf participant per upload (see uploadSchema.ts) -
        // always true for a fight the local player took part in, but a target only a group member
        // hit (e.g. someone else's solo Training Dummy check) still gets tracked here since combat
        // log lines for the whole group flow through the same Chat.log. Uploading it anyway would
        // just get rejected with a 400 every time - same "nothing to upload" signal as an empty
        // participants list.
        if (participants.Count == 0 || !participants.Any(p => p.IsSelf))
        {
            return null;
        }

        return new EncounterUploadRequest(
            AppVersion.Text, bossName, startedAt, endedAt, participants, serverFingerprint, serverName,
            Game: "aion2",
            BossNpcId: BossNpcIdOf(targetId));
    }

    /// <summary>Hides the Class dropdown's entries that are no Aion 2 class (the static XAML list is
    /// wider than the game's roster); an unknown selection falls back to "All".</summary>
    private void ApplyClassFilterAvailability()
    {
        bool selectedClassHidden = false;
        foreach (ComboBoxItem item in ClassFilter.Items.OfType<ComboBoxItem>())
        {
            bool hide = item.Tag is string className && !ClassCatalog.IsKnownClass(className);
            item.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
            if (hide && ReferenceEquals(item, ClassFilter.SelectedItem))
            {
                selectedClassHidden = true;
            }
        }

        if (selectedClassHidden)
        {
            ClassFilter.SelectedIndex = 0;
        }
    }

    /// <summary>
    /// The Aion 2 server the uploader plays on, from the game itself: the own character's record
    /// carries a server id (see <see cref="Aion2Servers"/>), which is a stable identity - unlike the
    /// game server's IP, which changed between two sessions of the same character. Null until the
    /// game has sent the record (log in or change map with the meter running).
    /// </summary>
    private (string Fingerprint, string? DisplayName)? ResolveServerIdentity() =>
        Aion2ServerName() is string name ? ("aion2:" + ServerSlug(name), name) : null;

    private static string ServerSlug(string name) =>
        System.Text.RegularExpressions.Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');

    private string? Aion2ServerName() =>
        (_source?.Entities as Aion2EntityDirectory)?.LocalCharacter is { ServerId: > 0 } own ? Aion2Servers.NameOf(own.ServerId) : null;

    private const string ServerNotIdentified =
        "The game has not told the meter your Aion 2 server yet - log in (or change map) with the meter running, then try again. Upload refused rather than file your run under the wrong server.";

    /// <summary>Whether a target is a boss: its NPC id was announced by the game and is in the boss
    /// catalog (<see cref="Aion2BossCatalog"/>).</summary>
    private bool IsKnownBoss(string name, int targetId) =>
        (_source?.Entities as Aion2EntityDirectory)?.BossNpcIdOf(targetId) is not null;

    /// <summary>The NPC id of the boss behind a target, for the upload.</summary>
    private int? BossNpcIdOf(int targetId) =>
        (_source?.Entities as Aion2EntityDirectory)?.BossNpcIdOf(targetId);

    /// <summary>The Mob/Boss filter target whose last hit is the most recent, i.e. whichever boss
    /// was just fought - used as the "Upload current boss" default when the filter is still on
    /// "All" rather than forcing a manual pick first (see OnUploadCurrentBossClicked).</summary>
    private int? MostRecentlyFoughtTargetId()
    {
        var knownIds = _mobBossEntries.Select(entry => entry.TargetId).ToHashSet();
        return _aggregator.Events
            .Where(ev => !ev.IsHeal && knownIds.Contains(ev.TargetObjectId))
            .GroupBy(ev => ev.TargetObjectId)
            .OrderByDescending(g => g.Max(ev => ev.Timestamp))
            .Select(g => (int?)g.Key)
            .FirstOrDefault();
    }

    /// <summary>Uploads the boss the Mob/Boss filter is currently showing, or - per the user,
    /// "current boss" should mean the one just fought, not force a manual filter pick first -
    /// whichever boss most recently took damage, if the filter is still on "All".</summary>
    private async void OnUploadCurrentBossClicked(object sender, RoutedEventArgs e)
    {
        if ((_selectedTargetId ?? MostRecentlyFoughtTargetId()) is not int targetId)
        {
            // No boss fight, but Aion 2 still has characters worth uploading (per the user).
            if (_source?.Entities is Aion2.Aion2EntityDirectory)
            {
                await UploadPlayersOnlyAsync();
                return;
            }

            ShowUploadStatus("No boss fights recorded yet.");
            return;
        }

        if (ResolveServerIdentity() is not (string fingerprint, var displayName))
        {
            ShowUploadStatus(ServerNotIdentified);
            return;
        }

        var payload = BuildEncounterUpload(targetId, fingerprint, displayName);
        if (payload is null)
        {
            ShowUploadStatus("Nothing recorded for this boss yet.");
            return;
        }

        ShowUploadStatus("Uploading...");
        UploadResult result = await UploadClient.SendAsync(payload);
        ShowUploadStatus(result.Success ? "Uploaded." : $"Upload failed: {result.Error}");
    }

    /// <summary>Aion 2 without a boss fight: uploads the own character and every other player whose
    /// name, class and equipment were read from the network, as profiles only (no encounter).</summary>
    private async Task UploadPlayersOnlyAsync()
    {
        if (ResolveServerIdentity() is not (string fingerprint, var displayName))
        {
            ShowUploadStatus(ServerNotIdentified);
            return;
        }

        var payload = BuildProfilesUpload(fingerprint, displayName);
        if (payload is null)
        {
            ShowUploadStatus("No character data to upload yet - log in once with the meter running.");
            return;
        }

        ShowUploadStatus($"Uploading {payload.Participants.Count} character(s)...");
        UploadResult result = await UploadClient.SendProfilesAsync(payload);
        ShowUploadStatus(result.Success ? $"Uploaded {payload.Participants.Count} character(s)." : $"Upload failed: {result.Error}");
    }

    // ---- the own Aion 2 profile goes online by itself -------------------------------------------
    // Per the user: the player must be findable on the site as a profile, without any boss fight and
    // without a click. The game sends the character record (equipment, skills, Daevanion) at login and
    // at map changes, in a burst; once it has been quiet for a few seconds the own profile is uploaded -
    // only the own one (other players' profiles still go with a boss upload or the manual upload), and
    // only when it differs from what was last sent this session.

    private System.Windows.Threading.DispatcherTimer? _profileUploadTimer;
    private string? _lastProfileUploadHash;
    private bool _profileUploadHintShown;

    private void ScheduleOwnProfileUpload()
    {
        if (Headless || !MeterSettings.Load().AutoUploadProfile)
        {
            return;
        }

        if (_profileUploadTimer is null)
        {
            _profileUploadTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            _profileUploadTimer.Tick += async (_, _) =>
            {
                _profileUploadTimer.Stop();
                await UploadOwnProfileAsync();
            };
        }

        _profileUploadTimer.Stop();
        _profileUploadTimer.Start();
    }

    private async Task UploadOwnProfileAsync()
    {
        if (_source?.Entities is not Aion2.Aion2EntityDirectory { LocalCharacter: { Restored: false } own } directory
            || directory.LocalEquipment.Count == 0)
        {
            return;
        }

        if (ResolveServerIdentity() is not (string fingerprint, var displayName))
        {
            if (!_profileUploadHintShown)
            {
                _profileUploadHintShown = true;
                ShowUploadStatus(ServerNotIdentified);
            }

            return;
        }

        ProfilesUploadRequest? payload = BuildProfilesUpload(fingerprint, displayName, ownOnly: true);
        if (payload is null)
        {
            return;
        }

        string hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(
            System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(payload.Participants))));
        if (hash == _lastProfileUploadHash)
        {
            return;
        }

        UploadResult result = await UploadClient.SendProfilesAsync(payload);
        if (result.Success)
        {
            _lastProfileUploadHash = hash;
            ShowUploadStatus($"Profile of {own.Name} uploaded ({displayName}).");
        }
        else
        {
            ShowUploadStatus($"Profile upload failed: {result.Error}");
        }
    }

    private ProfilesUploadRequest? BuildProfilesUpload(string fingerprint, string? displayName, bool ownOnly = false)
    {
        if (_source?.Entities is not Aion2.Aion2EntityDirectory directory || directory.LocalCharacter is not { } local)
        {
            return null;
        }

        var participants = new List<ProfileParticipantUpload>();
        void Add(int id, string name, string className, bool isSelf)
        {
            if (BuildProfileUpload(id) is { } profile)
            {
                participants.Add(new ProfileParticipantUpload(name, className, "", isSelf, directory.GuildOf(id), profile));
            }
        }

        string localClass = directory.ClassOf(local.CombatId) ?? Aion2.Protocol.Aion2SkillNames.ClassFromCode(local.ClassCode) ?? "";
        if (localClass.Length == 0)
        {
            return null;
        }

        Add(local.CombatId, local.Name, localClass, true);
        foreach (int id in ownOnly ? Array.Empty<int>() : directory.SeenProfileIds())
        {
            string? name = directory.NameFor(id);
            string? className = directory.ClassOf(id)
                ?? (directory.SeenProfileOf(id) is { ClassId: int classId } ? Aion2.Protocol.Aion2SkillNames.ClassFromCode(classId * 4 + 1) : null);
            // Anonymous "Player #id" entries have no name to attach a profile to.
            if (id == local.CombatId || name is null || name.StartsWith("Player #") || className is null)
            {
                continue;
            }

            Add(id, name, className, false);
        }

        return participants.Count == 0
            ? null
            : new ProfilesUploadRequest(AppVersion.Text, fingerprint, displayName, participants.Take(60).ToList());
    }

    /// <summary>
    /// Uploads every boss the Mob/Boss filter has accumulated since the last Clear, one request
    /// each - the server recognizes fights uploaded by different group members as the same run
    /// itself (see Backend/src/matching/merge.ts), so this does not need to know whether anyone
    /// else in the group already uploaded. Temporarily drives the same _selectedTargetId/RefreshRows
    /// state the filter dropdown itself uses for each boss in turn, then restores whatever the user
    /// had selected - visibly flipping the grid through each boss while it runs, which is expected
    /// for a menu action the user triggered on purpose (not a background operation).
    /// </summary>
    private async void OnUploadLastRunClicked(object sender, RoutedEventArgs e)
    {
        int? previousTarget = _selectedTargetId;
        DateTime? previousRunWindowStart = _selectedRunWindowStart;
        DateTime? previousRunWindowEnd = _selectedRunWindowEnd;
        // The full, unfiltered set, not whatever the dropdown happens to be showing under an
        // active search right now (see _mobBossEntries's own remarks) - a stale search must never
        // silently shrink how many fights this uploads.
        var targetIds = _mobBossEntries.Select(entry => entry.TargetId).ToList();

        if (targetIds.Count == 0)
        {
            ShowUploadStatus("No boss fights recorded since the last Clear.");
            return;
        }

        if (ResolveServerIdentity() is not (string fingerprint, var displayName))
        {
            ShowUploadStatus(ServerNotIdentified);
            return;
        }

        ShowUploadStatus($"Uploading {targetIds.Count} boss fight(s)...");
        int uploaded = 0;
        string? lastError = null;
        bool first = true;
        foreach (int targetId in targetIds)
        {
            // A big "Reload from Chat.log" can surface dozens of distinct bosses/mobs at once -
            // found live when a real batch this size tripped the backend's own upload rate limit
            // (see Backend/src/server.ts). A small gap between requests keeps even a very large
            // batch comfortably under it instead of firing every request back-to-back.
            if (!first)
            {
                await Task.Delay(100);
            }
            first = false;

            // Full history, not whatever specific run happened to be selected in the UI before
            // this ran - "upload every boss since Clear" means every kill of each one, combined.
            _selectedTargetId = targetId;
            _selectedRunWindowStart = null;
            _selectedRunWindowEnd = null;
            RefreshRows();
            var payload = BuildEncounterUpload(targetId, fingerprint, displayName);
            if (payload is null)
            {
                continue;
            }

            UploadResult result = await UploadClient.SendAsync(payload);
            if (result.Success)
            {
                uploaded++;
            }
            else
            {
                lastError = result.Error;
            }
        }

        _selectedTargetId = previousTarget;
        _selectedRunWindowStart = previousRunWindowStart;
        _selectedRunWindowEnd = previousRunWindowEnd;
        RefreshRows();

        ShowUploadStatus(uploaded > 0
            ? $"Uploaded {uploaded} of {targetIds.Count} boss fight(s)."
            : $"Upload failed: {lastError}");
    }

    private void ShowUploadStatus(string message)
    {
        UploadStatusText.Text = message;
        UploadStatusText.Visibility = Visibility.Visible;
    }

    private void OnClassFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        // Same ordering trap as OnMobBossFilterChanged -- ClassFilter's SelectedIndex="0" fires
        // this from inside InitializeComponent, before the rest of the tree exists.
        if (!IsInitialized)
        {
            return;
        }

        _selectedClassFilter = (ClassFilter.SelectedItem as ComboBoxItem)?.Tag as string;
        RefreshRows();
    }

    private void OnLoadSessionClicked(object sender, RoutedEventArgs e)
    {
        AppMenu.IsSubmenuOpen = false;
        Directory.CreateDirectory(SessionFile.DefaultDirectory);
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            InitialDirectory = SessionFile.DefaultDirectory,
            Filter = $"Aion DPS session (*{SessionFile.Extension})|*{SessionFile.Extension}",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            SessionFile.LoadedSession session = SessionFile.Load(dialog.FileName);
            LoadSessionIntoMeter(session);
            ShowUploadStatus($"Loaded session from {session.SavedAt:g} ({session.Events.Count} event(s)).");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not load this session file.\n\n{ex.Message}", "Load Session",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Per the user: Load/Save Session are a portable, manual snapshot of the WHOLE
    /// current session (every damage/avoid/kill event, plus personal stat totals) - independent
    /// of Chat.log, and deliberately separate from Fight History (FightStore), which auto-records
    /// individual finished fights on its own. Loot isn't included yet - see SessionFile's own
    /// remarks on why.</summary>
    private void OnSaveSessionClicked(object sender, RoutedEventArgs e)
    {
        AppMenu.IsSubmenuOpen = false;
        if (_aggregator.Events.Count == 0)
        {
            ShowUploadStatus("Nothing to save yet - no damage has been recorded this session.");
            return;
        }

        Directory.CreateDirectory(SessionFile.DefaultDirectory);
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            InitialDirectory = SessionFile.DefaultDirectory,
            FileName = $"Session {DateTime.Now:yyyy-MM-dd HH-mm-ss}{SessionFile.Extension}",
            Filter = $"Aion DPS session (*{SessionFile.Extension})|*{SessionFile.Extension}",
            DefaultExt = SessionFile.Extension,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        // Every object id the saved events/avoids/kills can reference, resolved to a real name
        // now while _source's own registry (whichever combat source is live) can still answer it -
        // a session file has no other way to carry identity, and LoadSessionIntoMeter needs every
        // one of these to remap ids through a fresh FakeCombatSource on load.
        var ids = new HashSet<int>();
        foreach (DamageEvent ev in _aggregator.Events)
        {
            ids.Add(ev.SourceObjectId);
            ids.Add(ev.TargetObjectId);
        }

        foreach (AvoidEvent av in _avoids)
        {
            ids.Add(av.SourceObjectId);
            ids.Add(av.TargetObjectId);
        }

        foreach (KillEvent k in _kills)
        {
            ids.Add(k.VictimObjectId);
            if (k.KillerObjectId is int killer)
            {
                ids.Add(killer);
            }
        }

        Dictionary<int, string> names = ids.ToDictionary(id => id, ResolveDisplayName);

        try
        {
            SessionFile.Save(dialog.FileName, _aggregator.Events, _avoids, _kills, names);
            ShowUploadStatus($"Session saved to {Path.GetFileName(dialog.FileName)}.");
        }
        catch (IOException ex)
        {
            MessageBox.Show(this, $"Could not save the session.\n\n{ex.Message}", "Save Session",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Replays a loaded session - a FakeCombatSource so live Chat.log tailing doesn't
    /// interfere, object ids remapped through it by name so PlayerRow/aggregator identity works
    /// exactly like a live session's would. Restores avoids/kills too and re-runs class detection
    /// from each event's own Skill field (OnSkillUsed) since a session file has no separate
    /// per-participant class table the way FightStore's SQLite schema does.</summary>
    private void LoadSessionIntoMeter(SessionFile.LoadedSession session)
    {
        RecordFinishedFights(flushAll: true);
        _historyMode = true;

        var replay = new FakeCombatSource();
        var idMap = session.Names.ToDictionary(kv => kv.Key, kv => replay.Entities.GetOrAssignId(kv.Value));
        int Remap(int id) => idMap.GetValueOrDefault(id, id);

        ReplaceSource(replay);
        ClearDamageData();

        var events = session.Events
            .Select(ev => ev with { SourceObjectId = Remap(ev.SourceObjectId), TargetObjectId = Remap(ev.TargetObjectId) })
            .ToList();
        _avoids.AddRange(session.Avoids.Select(a => a with { SourceObjectId = Remap(a.SourceObjectId), TargetObjectId = Remap(a.TargetObjectId) }));
        _kills.AddRange(session.Kills.Select(k => k with
        {
            KillerObjectId = k.KillerObjectId is int killerId ? Remap(killerId) : null,
            VictimObjectId = Remap(k.VictimObjectId),
        }));

        _aggregator.IngestEvents(events);

        HistoryBanner.Text = string.Format(LocalizationManager.Instance["Main.SessionBanner"], session.SavedAt.ToString("g"));
        HistoryBanner.Visibility = Visibility.Visible;
        RefreshRows();
        Activate();
    }

    private void OnOpenSessionsFolderClicked(object sender, RoutedEventArgs e)
    {
        AppMenu.IsSubmenuOpen = false;
        Directory.CreateDirectory(SessionFile.DefaultDirectory);
        Process.Start(new ProcessStartInfo(SessionFile.DefaultDirectory) { UseShellExecute = true });
    }

    private void OnMinimizeToTrayClicked(object sender, RoutedEventArgs e)
    {
        AppMenu.IsSubmenuOpen = false;
        _trayIcon ??= new TrayIcon(this,
            Path.Combine(AppContext.BaseDirectory, "assets", "app", "aiondps.ico"),
            "Aion DPS Meter",
            LocalizationManager.Instance["Main.Tray.Show"],
            LocalizationManager.Instance["Main.MenuApp.Close"]);
        _trayIcon.MinimizeToTray();
    }

    /// <summary>
    /// Asks GitHub whether a newer release exists and, if so, downloads it in the background and
    /// says so in the status row. Nothing is swapped while the meter runs: Velopack stages the new
    /// version and it becomes active on the next start, so an update never interrupts a fight.
    ///
    /// <paramref name="announceResult"/> separates the two callers. The automatic checks (startup
    /// and the five-minute timer) pass false: they swallow every failure, because a machine that is
    /// offline, or a GitHub that is rate-limiting, would otherwise produce a message box on top of
    /// a boss fight every five minutes. The menu item passes true, because a check the user just
    /// asked for that silently does nothing is indistinguishable from "you are up to date", which
    /// is the one answer it must not fake.
    /// </summary>
    private async Task RunUpdateCheck(bool announceResult)
    {
        // The automatic checks respect the setting; the menu item ignores it, since clicking it IS
        // the consent that setting stands in for.
        if (!announceResult && !MeterSettings.Load().CheckForUpdates)
        {
            return;
        }

        if (!UpdateService.CanUpdate)
        {
            if (announceResult)
            {
                MessageBox.Show(this,
                    "This copy was not installed by the updater, so it cannot update itself.\n\n" +
                    "That is normal for a build run straight from source or unzipped by hand. " +
                    "Installed copies update themselves silently.\n\n" +
                    UpdateDiagnostics(),
                    "Check for updates", MessageBoxButton.OK, MessageBoxImage.Information);
            }

            return;
        }

        VelopackUpdateInfo? update;
        try
        {
            update = await UpdateService.CheckAsync();
        }
        catch (Exception ex)
        {
            if (announceResult)
            {
                MessageBox.Show(this, $"Could not reach GitHub to check for updates.\n\n{ex.Message}",
                    "Check for updates", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            return;
        }

        if (update is null)
        {
            UpdateNotice.Visibility = Visibility.Collapsed;
            OverlayUpdateButton.Visibility = Visibility.Collapsed;
            if (announceResult)
            {
                MessageBox.Show(this, $"You are running the latest version ({AppVersion.Text}).",
                    "Check for updates", MessageBoxButton.OK, MessageBoxImage.Information);
            }

            return;
        }

        string version = update.TargetFullRelease.Version.ToString();

        // Downloading the same update again on every timer tick would re-fetch it twelve times an
        // hour for as long as the meter stays open. A newer one than the version waiting replaces
        // it: kept, the older one was what got installed, and the newest then took a second round
        // (0.9.34 -> 0.9.35 -> 0.9.36 on 2026-10-03, with 0.9.36 already out).
        if (_downloadedUpdate is { } staged && staged.TargetFullRelease.Version.CompareTo(update.TargetFullRelease.Version) >= 0)
        {
            if (announceResult)
            {
                OfferRestart(staged, staged.TargetFullRelease.Version.ToString());
            }

            return;
        }

        UpdateNotice.Text = string.Format(LocalizationManager.Instance["Main.UpdateDownloading"], version);
        UpdateNotice.Visibility = Visibility.Visible;

        try
        {
            await UpdateService.DownloadAsync(update);
        }
        catch (Exception ex)
        {
            UpdateNotice.Visibility = Visibility.Collapsed;
            if (announceResult)
            {
                MessageBox.Show(this, $"The update could not be downloaded.\n\n{ex.Message}",
                    "Check for updates", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            return;
        }

        _downloadedUpdate = update;
        UpdateService.StagedVersion = version;
        UpdateNotice.Text = string.Format(LocalizationManager.Instance["Main.UpdateStaged"], version);
        OverlayUpdateButton.ToolTip = string.Format(LocalizationManager.Instance["Main.Overlay.UpdateReady"], version);
        OverlayUpdateButton.Visibility = Visibility.Visible;

        if (announceResult)
        {
            OfferRestart(update, version);
        }
    }

    /// <summary>Where this copy runs and whether the updater sits next to it, so a "not installed by
    /// the updater" message says why (an installed copy keeps Update.exe one folder above its
    /// "current" folder).</summary>
    private static string UpdateDiagnostics()
    {
        string folder = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        string? parent = Path.GetDirectoryName(folder);
        string updater = parent is null ? "" : Path.Combine(parent, "Update.exe");
        return $"Running from: {folder}\nUpdate.exe expected at: {updater}\n"
            + (File.Exists(updater) ? "Update.exe: found." : "Update.exe: MISSING.");
    }

    private void OnCheckForUpdatesClicked(object sender, RoutedEventArgs e)
    {
        AppMenu.IsSubmenuOpen = false;
        _ = RunUpdateCheck(announceResult: true);
    }

    private void OnUpdateNoticeClicked(object sender, MouseButtonEventArgs e)
    {
        if (_downloadedUpdate is { } update)
        {
            OfferRestart(update, update.TargetFullRelease.Version.ToString());
        }
    }

    /// <summary>
    /// The update is already on disk by this point; all that is left is a restart, which is quick
    /// and needs no installer and no elevation. Still asked rather than done: the meter is being
    /// watched during a fight, and deciding on its own to disappear and come back mid-boss is not
    /// its call to make. Declining costs nothing -- the staged version applies on the next normal
    /// start anyway.
    ///
    /// <para>
    /// Shown as an in-window, app-themed card (UpdateRestartOverlay) rather than MessageBox: this
    /// window draws its own chrome everywhere else (WindowStyle="None"), and a native OS dialog
    /// looked out of place glued onto it (per the user).
    /// </para>
    /// </summary>
    private void OfferRestart(VelopackUpdateInfo update, string version)
    {
        _pendingRestartUpdate = update;
        UpdateRestartText.Text = string.Format(
            LocalizationManager.Instance["Main.UpdateReady.Message"], version, AppVersion.Text);
        UpdateRestartOverlay.Visibility = Visibility.Visible;
    }

    private void OnUpdateRestartNowClicked(object sender, RoutedEventArgs e)
    {
        UpdateRestartOverlay.Visibility = Visibility.Collapsed;
        if (_pendingRestartUpdate is not { } update)
        {
            return;
        }

        _pendingRestartUpdate = null;
        InstallUpdateAndRestart(update);
    }

    /// <summary>The overlay's update button, there once a version is downloaded. The click is the
    /// consent: the confirmation card lives in the full window, which the overlay never shows.</summary>
    private void OnOverlayUpdateClicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_downloadedUpdate is { } update)
        {
            InstallUpdateAndRestart(update);
        }
    }

    private void InstallUpdateAndRestart(VelopackUpdateInfo update)
    {
        PrepareForUpdateRestart();
        try
        {
            UpdateService.ApplyAndRestart(update);
        }
        catch (Exception ex)
        {
            OverlayUpdateButton.ToolTip = ex.Message;
        }
    }

    /// <summary>
    /// What closing the window would keep, kept before an update restart: ApplyAndRestart ends the
    /// process itself and never reaches OnClosing/OnClosed. The fight on screen goes to the history
    /// (an update lost it until 0.9.51), the window position to the settings.
    /// </summary>
    private void PrepareForUpdateRestart()
    {
        Aion2.Aion2FieldBosses.Flush();
        Aion2.Aion2Loot.Flush();
        Aion2.Aion2Tickets.Flush(force: true);
        ClearDamageData();
        try
        {
            SaveWindowStateToSettings();
        }
        catch (Exception)
        {
            // A position not saved must not stop the update.
        }
    }

    private void OnUpdateRestartLaterClicked(object sender, RoutedEventArgs e)
    {
        UpdateRestartOverlay.Visibility = Visibility.Collapsed;
        _pendingRestartUpdate = null;
    }

    /// <summary>Double-click on a player's row opens the same details as the context menu. Only a
    /// click on a row counts - not the scroll bar or the empty area below the rows.</summary>
    private void OnPlayersGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        DependencyObject? source = e.OriginalSource as DependencyObject;
        while (source is not null and not DataGridRow)
        {
            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }

        if (source is DataGridRow row)
        {
            PlayersGrid.SelectedItem = row.Item;
            OnShowPlayerDetailsClicked(sender, e);
        }
    }

    private void OnShowPlayerDetailsClicked(object sender, RoutedEventArgs e)
    {
        if (PlayersGrid.SelectedItem is not PlayerRow row)
        {
            return;
        }

        ShowPlayerDetails(row);
    }

    private (DateTime Start, DateTime End)? _lastFightSpan;

    /// <summary>What a player took off the monsters' stagger bars over a span (null: all), and the group's total for the share: see <see cref="StaggerAttribution"/>.
    /// Null while no bar has been read in the fight.</summary>
    private StaggerSummary? StaggerOf(int playerId, (DateTime Start, DateTime End)? span)
    {
        if (_source?.Entities is not Aion2.Aion2EntityDirectory directory)
        {
            return null;
        }

        var readings = directory.Stagger.Readings();
        if (readings.Count == 0)
        {
            return null;
        }

        var credit = StaggerAttribution.Attribute(readings, _aggregator.Events, span);
        return StaggerAttribution.SummaryOf(credit, playerId, id => IsPlayerName(id) && IsInScope(id));
    }

    /// <summary>The kind the overlay's own mode shows (PvP is damage).</summary>
    private DetailKind MainKind => _pvpOnly ? DetailKind.Damage : _takenMode ? DetailKind.Taken : _healMode ? DetailKind.Heal : DetailKind.Damage;

    /// <summary>The deaths of a player over a span, each with the blow that did it (what the damage-taken rows and details list).</summary>
    private List<Death> DeathsOf(int playerId, (DateTime Start, DateTime End)? span, IReadOnlyList<DamageEvent> hitsTaken)
    {
        var directory = _source?.Entities as Aion2.Aion2EntityDirectory;
        var readings = directory is null || span is not (DateTime from, DateTime to)
            ? new List<(DateTime, long)>()
            : directory.HitPoints.SamplesAround(playerId, from, to + Deaths.BlowWindow).Select(s => (s.At, s.Hp)).ToList();
        return Deaths.Find(playerId, readings, hitsTaken);
    }

    /// <summary>Opens a player's skill breakdown: of the overlay's own mode, or of <paramref name="forced"/> (a click in a small window: the healing, the damage taken).
    /// The window has a switch Damage / Healing / Damage taken for the same player (Stacy, 2026-10-29).</summary>
    private void ShowPlayerDetails(PlayerRow row, DetailKind? forced = null)
    {
        DetailKind first = forced ?? MainKind;
        PlayerDetailsData Data(DetailKind kind) => forced is null && kind == MainKind ? BuildMainDetails(row) : BuildOtherDetails(row, kind);
        new PlayerDetailsWindow(Data(first), Data)
        {
            Owner = this,
            // Over the game, like the overlay it was opened from.
            Topmost = Topmost,
        }.Show();
    }

    /// <summary>One player's healing, damage dealt or damage taken over the fight on screen (the overlay's tab: Tous, Groupe, Raid, PvP), when the overlay itself is on another
    /// kind. The figures match the rows of that kind: the heals leave out the summoned spirits, the damage taken is the hostile hits.</summary>
    private PlayerDetailsData BuildOtherDetails(PlayerRow row, DetailKind kind)
    {
        var directory = _source?.Entities as Aion2.Aion2EntityDirectory;
        var span = _lastFightSpan;
        bool InSpan(DamageEvent ev) => span is not (DateTime a, DateTime b) || (ev.Timestamp >= a && ev.Timestamp <= b);
        var events = _aggregator.Events;
        List<DamageEvent> mine;
        long groupTotal;
        List<Death>? deaths = null;
        switch (kind)
        {
            case DetailKind.Heal:
                bool IsHeal(DamageEvent ev) => ev.IsHeal && IsPlayerName(ev.SourceObjectId) && directory?.SummonOwnerOf(ev.TargetObjectId) is null && InSpan(ev);
                mine = events.Where(ev => IsHeal(ev) && ev.SourceObjectId == row.ObjectId).ToList();
                groupTotal = events.Where(ev => IsHeal(ev) && IsInScope(ev.SourceObjectId)).Sum(ev => ev.Amount);
                break;
            case DetailKind.Taken:
                mine = HostileHitsTaken(span, row.ObjectId);
                groupTotal = HostileHitsTaken(span).Where(ev => IsInScope(ev.TargetObjectId)).Sum(ev => ev.Amount);
                deaths = DeathsOf(row.ObjectId, span, mine);
                break;
            default:
                bool IsDamage(DamageEvent ev) => !ev.IsHeal && ev.SourceObjectId != ev.TargetObjectId && InSpan(ev);
                mine = events.Where(ev => IsDamage(ev) && ev.SourceObjectId == row.ObjectId).ToList();
                groupTotal = events.Where(ev => IsDamage(ev) && IsPlayerName(ev.SourceObjectId) && IsInScope(ev.SourceObjectId)).Sum(ev => ev.Amount);
                break;
        }

        bool taken = kind == DetailKind.Taken;
        return new PlayerDetailsData(row.Name, row.ClassName, row.Faction, directory?.IsLocalPlayer(row.ObjectId) == true, 0, mine, groupTotal, span,
            id => _source?.Entities.NameFor(id) ?? (taken ? null : ResolveDisplayName(id)), Heals: kind == DetailKind.Heal, BossId: null, Taken: taken, Deaths: deaths,
            Stagger: kind == DetailKind.Damage ? StaggerOf(row.ObjectId, span) : null);
    }

    /// <summary>A player's skill breakdown (PlayerDetailsWindow) - for the selected target's shown run
    /// when one is selected (what the row's own numbers are about), else for everything the player
    /// did; their rank and share as the overlay shows them.</summary>
    private PlayerDetailsData BuildMainDetails(PlayerRow row)
    {
        bool isLocalPlayer = _source?.Entities.IsLocalPlayer(row.ObjectId) == true;

        // A selected target: the fight on screen (a boss with its adds), heals over its span.
        List<DamageEvent>? fight = !_pvpOnly && _selectedTargetId is int shownTarget
            ? ShownFightHits(_aggregator.Events.Where(ev => !ev.IsHeal), shownTarget)
            : null;
        var inFight = fight?.ToHashSet();
        (DateTime Start, DateTime End)? span = fight is { Count: > 0 } ? (fight.Min(ev => ev.Timestamp), fight.Max(ev => ev.Timestamp)) : null;
        var mine = _aggregator.Events
            .Where(ev => ev.SourceObjectId == row.ObjectId && ev.SourceObjectId != ev.TargetObjectId
                && (inFight is null
                    ? _selectedRunWindowStart is not DateTime from || (ev.Timestamp >= from && ev.Timestamp <= _selectedRunWindowEnd)
                    : ev.IsHeal ? span is (DateTime a, DateTime b) && ev.Timestamp >= a && ev.Timestamp <= b : inFight.Contains(ev)))
            .ToList();
        int? boss = _selectedTargetId is int selected && (_source?.Entities as Aion2.Aion2EntityDirectory)?.BossNpcIdOf(selected) is not null
            ? selected
            : null;
        bool taken = _takenMode && !_pvpOnly;
        if (taken)
        {
            // What hit this player over the fight on screen (the rows' own span).
            mine = HostileHitsTaken(_takenSpan, row.ObjectId);
            span = _takenSpan;
        }

        // An attacker with no name of its own is "Monster", not an id.
        var data = new PlayerDetailsData(row.Name, row.ClassName, row.Faction, isLocalPlayer, row.Rank, mine, _rows.Sum(r => r.Damage), span,
            id => _source?.Entities.NameFor(id) ?? (taken ? null : ResolveDisplayName(id)), Heals: _healMode && !_pvpOnly,
            BossId: taken ? null : boss, Taken: taken, Deaths: taken ? _deathsById.GetValueOrDefault(row.ObjectId) : null,
            Stagger: taken || (_healMode && !_pvpOnly) ? null
                : StaggerOf(row.ObjectId, span ?? (_selectedRunWindowStart is DateTime windowFrom && _selectedRunWindowEnd is DateTime windowTo ? (windowFrom, windowTo) : null)));
        return data;
    }

    /// <summary>The overlay's footer line: the Rift and the Shugo Festival, each when its setting is
    /// on - green while open, in the accent colour in the last ten minutes before (GameEventTimers).</summary>
    private void UpdateEventTimers()
    {
        var loc = LocalizationManager.Instance;
        DateTime now = DateTime.Now;
        OverlayEventsText.Inlines.Clear();
        void Add(Schedule.EventTimer timer, string openKey, string nextKey)
        {
            if (OverlayEventsText.Inlines.Count > 0)
            {
                OverlayEventsText.Inlines.Add(new System.Windows.Documents.Run("  ·  "));
            }

            var run = new System.Windows.Documents.Run(string.Format(loc[timer.IsOpen ? openKey : nextKey], Schedule.GameEventTimers.Countdown(timer.Remaining)));
            if (timer.IsOpen)
            {
                run.Foreground = EventOpenBrush;
            }
            else if (timer.Remaining <= TimeSpan.FromMinutes(10))
            {
                run.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.Accent");
            }

            OverlayEventsText.Inlines.Add(run);
        }

        if (_showRiftTimer)
        {
            Add(Schedule.GameEventTimers.Rift(now), "Main.Overlay.RiftOpen", "Main.Overlay.RiftNext");
        }

        if (_showShugoTimer)
        {
            Add(Schedule.GameEventTimers.Shugo(now), "Main.Overlay.ShugoOpen", "Main.Overlay.ShugoNext");
        }

        if (_showFieldBossTimer)
        {
            string language = loc.Language;
            foreach (var entry in Schedule.FieldBossTimers.Footer(_watchedFieldBosses, now, language))
            {
                if (OverlayEventsText.Inlines.Count > 0)
                {
                    OverlayEventsText.Inlines.Add(new System.Windows.Documents.Run("  ·  "));
                }

                string text = entry.Phase switch
                {
                    Aion2.BossPhase.Now => string.Format(loc[entry.Estimated ? "Main.Overlay.BossMaybe" : "Main.Overlay.BossHere"], entry.ShortName),
                    Aion2.BossPhase.Unknown => string.Format(loc["Main.Overlay.BossUnknown"], entry.ShortName),
                    _ => string.Format(loc["Main.Overlay.BossNext"], entry.ShortName, Schedule.GameEventTimers.Countdown(entry.Left ?? TimeSpan.Zero)),
                };
                var run = new System.Windows.Documents.Run(text + Schedule.FieldBossTimers.TeleportSuffix(entry.Teleport));
                if (entry.Phase == Aion2.BossPhase.Now)
                {
                    run.Foreground = EventOpenBrush;
                }
                else if (entry.Phase == Aion2.BossPhase.Unknown)
                {
                    run.ToolTip = loc["Main.Overlay.BossUnknownTip"];
                }
                else if (entry.Left is { } left && left <= TimeSpan.FromMinutes(10))
                {
                    run.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.Accent");
                }

                OverlayEventsText.Inlines.Add(run);
            }
        }

        // A Hidden Cube nearby comes first: the footer is cut at the overlay's width, and the cube is what matters now.
        if (_cubeDistance && _cubeMeters is double cubeMeters)
        {
            // "Cube caché à 23 m ↗": the arrow points the way on the map (north up).
            string cubeText = string.Format(loc["Main.Overlay.CubeNear"], Math.Round(cubeMeters)) + (_cubeArrow is { } way ? " " + way : "");
            var cubeRun = new System.Windows.Documents.Run(cubeText);
            cubeRun.Foreground = EventOpenBrush;
            if (OverlayEventsText.Inlines.FirstInline is { } first)
            {
                OverlayEventsText.Inlines.InsertBefore(first, cubeRun);
                OverlayEventsText.Inlines.InsertAfter(cubeRun, new System.Windows.Documents.Run("  ·  "));
            }
            else
            {
                OverlayEventsText.Inlines.Add(cubeRun);
            }
        }

        OverlayEventsText.Visibility = OverlayEventsText.Inlines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool _halloweenLook;

    private bool _christmasLook;
    private string _themeName = ThemeManager.DefaultTheme;

    /// <summary>The Christmas overlay look: the Christmas theme drawn, picked by hand (any time of year, even in Halloween's dates) or by the season's dates.</summary>
    /// <summary>The Winter overlay look: the Winter theme drawn, picked by hand or by the dates with the Auto theme (2 November - 1 December).</summary>
    private bool WinterWanted() => ThemeManager.Effective(_themeName, DateTime.Now) == "Winter";

    private bool ChristmasWanted() => ThemeManager.Effective(_themeName, DateTime.Now) == "Christmas";

    /// <summary>Halloween's overlay look: the Halloween theme picked by hand, or the dates (20 October - 4 November) unless the Christmas theme is the one picked (Stacy, 2026-10-29:
    /// "le thème hiver ne change pas le meter" - Halloween's dates were winning over his choice).</summary>
    private bool HalloweenWanted() => ThemeManager.Effective(_themeName, DateTime.Now) == "Halloween";

    /// <summary>The overlay's seasonal looks: the picked theme's first, else Halloween's dates.</summary>
    private void ApplySeasonLooks()
    {
        bool christmas = ChristmasWanted();
        bool winter = !christmas && WinterWanted();
        bool halloween = !christmas && !winter && HalloweenWanted();
        bool monsters = MonstersWanted();
        if (!monsters)
        {
            ApplyMonstersLook(false); // first: it takes away what it set, the look that follows sets its own
        }

        ApplyHalloweenLook(halloween);
        ApplyChristmasLook(christmas);
        ApplyWinterLook(winter);
        if (monsters)
        {
            ApplyMonstersLook(true); // last: over what the other looks reset
        }
    }

    private bool _monstersLook, _monstersSkinned;

    /// <summary>
    /// The six small buttons of the header (history, menu, settings, reset, minimize, close) lifted into the red band at the top of the console (Stacy, 2026-11-21: "intègre les boutons
    /// du meter directement dans la bande rouge"): the strip takes no room in the header any more (a margin as wide as itself), is moved up by a translation to the middle of the band,
    /// and its icons turn light on the red. <paramref name="top"/> is the panel's top padding, where the header row starts. Put back with <paramref name="up"/> false.
    /// </summary>
    private void LiftIconStrip(bool up, double top)
    {
        if (!up)
        {
            OverlayIconStrip.Resources.Remove("Brush.TextSubtle");
            OverlayIconStrip.Resources.Remove("Brush.OverlayText");
            OverlayIconStrip.Margin = new Thickness(0);
            OverlayIconStrip.RenderTransform = Transform.Identity;
            return;
        }

        var light = FrozenBrush(0xFF, 0xF1, 0xF1);
        OverlayIconStrip.Resources["Brush.TextSubtle"] = light;
        OverlayIconStrip.Resources["Brush.OverlayText"] = light;
        OverlayIconStrip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = OverlayIconStrip.DesiredSize.Width;
        double row = Math.Max(20, OverlayIconStrip.ActualHeight);
        const double BandMiddle = 11.7; // the red of the band lies between 4 and 22 points from the panel's top
        OverlayIconStrip.Margin = new Thickness(-width, 0, 0, 0);
        OverlayIconStrip.RenderTransform = new TranslateTransform(0, -(top + row / 2 - BandMiddle));
    }

    /// <summary>The Monsters overlay look: the theme picked by hand (Stacy, 2026-11-21: "le thème Pokémon").</summary>
    private bool MonstersWanted() => ThemeManager.Effective(_themeName, DateTime.Now) == "Monsters";

    private string _monstersLookName = "dark";

    /// <summary>The colours of the Monsters screen (the settings choose: "light" landscape, "dark" night blue, "slate"; Stacy, 2026-11-24: "trop clair"). Applied live when the setting changes.</summary>
    private void ApplyMonstersColours()
    {
        var panel = CompactOverlayPanel;
            byte alpha = (byte)Math.Round(Math.Max(_overlayOpacity, 0.96) * 255); // the screen of the console: nearly opaque
            // the screen is a bright landscape (Stacy, 2026-11-21: "trop grisâtre"): sky blue at the top, white in the middle where the rows are, light grass at the bottom
            var background = new System.Windows.Media.LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            foreach ((double offset, byte r, byte g, byte b) in new[] { (0.0, (byte)0xA9, (byte)0xCC, (byte)0xF0), (0.22, (byte)0xC9, (byte)0xDF, (byte)0xF2), (0.55, (byte)0xDC, (byte)0xEA, (byte)0xF6), (0.8, (byte)0xD8, (byte)0xEA, (byte)0xC6), (0.93, (byte)0xBE, (byte)0xDE, (byte)0x9A), (1.0, (byte)0xA2, (byte)0xCC, (byte)0x7C) })
            {
                background.GradientStops.Add(new System.Windows.Media.GradientStop(System.Windows.Media.Color.FromArgb(alpha, r, g, b), offset));
            }

            // the look of the screen: the light landscape, or darker ones (Stacy, 2026-11-24: "trop clair") - MONSTERS_LOOK = dark | slate | blue, for the previews
            string look = Environment.GetEnvironmentVariable("MONSTERS_LOOK") ?? _monstersLookName;
            bool dark = look != "light";
            if (dark)
            {
                (double, byte, byte, byte)[] stops = look switch
                {
                    "slate" => [(0.0, 0x3C, 0x48, 0x5C), (0.5, 0x2C, 0x36, 0x46), (1.0, 0x24, 0x2C, 0x38)],
                    "blue" => [(0.0, 0x4B, 0x74, 0xB0), (0.5, 0x37, 0x58, 0x94), (0.85, 0x2F, 0x6B, 0x55), (1.0, 0x27, 0x5A, 0x44)],
                    _ => [(0.0, 0x24, 0x3A, 0x62), (0.5, 0x17, 0x25, 0x42), (0.85, 0x16, 0x2E, 0x3A), (1.0, 0x1B, 0x3F, 0x2C)],
                };
                background = new System.Windows.Media.LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
                foreach ((double offset, byte r, byte g, byte b) in stops)
                {
                    background.GradientStops.Add(new System.Windows.Media.GradientStop(System.Windows.Media.Color.FromArgb(alpha, r, g, b), offset));
                }
            }

            background.Freeze();
            panel.Resources["Brush.OverlayBg"] = background;
            panel.Resources["Brush.Accent"] = dark ? FrozenBrush(0x8C, 0xC8, 0xFF) : FrozenBrush(0x1F, 0x5F, 0xA8);
            panel.Resources["Brush.OverlayText"] = dark ? FrozenBrush(0xF2, 0xF6, 0xFF) : FrozenBrush(0x16, 0x23, 0x38);
            panel.Resources["Brush.TextSubtle"] = dark ? FrozenBrush(0xB9, 0xC8, 0xE2) : FrozenBrush(0x28, 0x34, 0x4C);
            panel.Resources["Brush.SelfDps"] = dark ? FrozenBrush(0xFF, 0xE2, 0x7A) : FrozenBrush(0x0B, 0x3A, 0x7A);
            panel.Resources["Brush.SelfTotal"] = dark ? FrozenBrush(0xFF, 0xC2, 0x4D) : FrozenBrush(0x6E, 0x44, 0x00);
        OverlayTargetText.Foreground = dark ? FrozenBrush(0xF2, 0xF6, 0xFF) : FrozenBrush(0x16, 0x23, 0x38);
        // the opponents' bars: the theme's yellow, which the dark text of the light screen reads on; the light text of the dark screens needs a deep red instead (Stacy, 2026-11-24: "illisible")
        if (dark)
        {
            panel.Resources["Brush.OverlayEnemy"] = FrozenBrush(0x8F, 0x3B, 0x37);
        }
        else
        {
            panel.Resources.Remove("Brush.OverlayEnemy");
        }
    }

    /// <summary>
    /// The Monsters look of the compact overlay, drawn by the skin "monstres" (Gemini's retro monster-trainer style: a white panel in a blue double frame, a small creature in each
    /// corner, a yellow tab for the open one, a capsule before the fight's name, a star and a blue bar by the DPS number). Dark text on the white panel; the players' bars keep their class
    /// colours. Without the skin folder nothing changes. Its own sounds (Ui/MomentSound) play only with this theme.
    /// </summary>
    private void ApplyMonstersLook(bool on)
    {
        _monstersLook = on;
        var panel = CompactOverlayPanel;
        Skin.SkinPack? skin = on ? Skin.SkinPack.Load(Skin.SkinPack.IdFor("Monsters") ?? "") : null;
        if (on && skin is not null && ApplyWinterSkin(skin))
        {
            _monstersSkinned = true;
            Skin.SkinState.Current.Use(skin);
            SkinInfoIcon.Visibility = Visibility.Collapsed;
            ApplyMonstersColours();
            panel.Padding = skin.PanelPadding ?? new Thickness(20, 20, 20, 20); // the creatures of the corners come in a little: the content keeps clear of them
            AlignSkinHost(panel.Padding);
            panel.BorderThickness = new Thickness(0);
            _titleFont ??= OverlayTargetText.FontFamily;
            ApplyPixelFont(true);
            BuildMusicButtons();
            LiftIconStrip(true, panel.Padding.Top);
            OverlayModeText.Foreground = FrozenBrush(0x16, 0x23, 0x38); // the DÉGÂTS button is a light picture too
            if (Skin.SkinState.Current.ModeButton is Brush skinButton)
            {
                OverlayModeSwitch.Background = skinButton;
                OverlayModeSwitch.BorderThickness = new Thickness(0);
            }

            WinterDecor.Visibility = Visibility.Collapsed;
            WinterSkinHost.Visibility = Visibility.Visible;
            WinterOrnament.Visibility = Visibility.Visible;
            BuildDexLcd();
            BuildEventBanner();
            _monstersSkin = skin;
            if (_xpBarOn)
            {
                BuildXpBar(skin);
            }

            RefreshPokemonSlots(true);
            UpdateScopeControls();
            return;
        }

        if (_monstersSkinned)
        {
            // the skin is leaving (another theme, or its folder is gone): what it put on the panel goes, the look that follows sets its own
            _monstersSkinned = false;
            panel.Resources.Remove("Brush.OverlayText");
            panel.Resources.Remove("Brush.TextSubtle");
            panel.Resources.Remove("Brush.SelfDps");
            panel.Resources.Remove("Brush.SelfTotal");
            panel.Resources.Remove("Brush.OverlayEnemy");
            OverlayModeText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.OverlayText");
            RemoveMusicButtons();
            RemoveEventBanner();
            RemoveXpBar();
            ResetHpAlert();
            ScreenAnnounce.Clear();
            LiftIconStrip(false, 0);
            ApplyPixelFont(false);
            _dexLcd = null;
            _dexText = null;
            _dexShift = null;
            _dexBosses.Clear();
            foreach (PlayerRow row in _rows)
            {
                row.IsKo = false;
            }

            WinterSkinHost.Children.Clear();
            WinterSkinHost.Visibility = Visibility.Collapsed;
            WinterOrnament.Visibility = Visibility.Collapsed;
            if (_winterOrnamentVector is not null)
            {
                WinterOrnament.Child = _winterOrnamentVector;
            }

            Skin.SkinState.Current.Use(null);
            SkinInfoIcon.Visibility = Visibility.Collapsed;
            _skinRoom = null;
            UpdateScopeControls();
        }
    }

    private bool _winterLook;

    /// <summary>
    /// The compact overlay's Winter look (Stacy, 2026-10-29, the "Original Premium" mock-up): a navy night background at the opacity set in Settings, brushed gold accents, the fight's
    /// name in a serif in cream gold on a bauble, pine green tabs with the open one in gold, a burgundy mode button, and the decorations of WinterDecor - a double gold frame and a fir
    /// sprig with gold and ice-blue needles on each side of the two top corners, which overhang the panel and get room. Names, numbers and the players' class-coloured bars are untouched;
    /// nothing of it is in the way of a click.
    /// </summary>
    private void ApplyWinterLook(bool on)
    {
        _winterLook = on;
        if (!on && _christmasSkinned)
        {
            return; // the Christmas skin is on, it owns the frame, the images and the tabs
        }

        var panel = CompactOverlayPanel;
        Skin.SkinPack? winterSkin = on ? Skin.SkinPack.Load(Skin.SkinPack.IdFor("Winter") ?? "") : null;
        bool skinned = on && ApplyWinterSkin(winterSkin);
        Skin.SkinState.Current.Use(skinned ? winterSkin : null);
        SkinInfoIcon.Visibility = Visibility.Collapsed;
        if (skinned && winterSkin is not null && Skin.SkinFrame.Picture(winterSkin, "info") is Image info)
        {
            SkinInfoIcon.Source = info.Source;
            SkinInfoIcon.Width = info.Width;
            SkinInfoIcon.Height = info.Height;
            SkinInfoIcon.Visibility = Visibility.Visible;
        }

        _titleFont ??= OverlayTargetText.FontFamily;
        if (on)
        {
            byte alpha = (byte)Math.Round(_overlayOpacity * 255);
            // with the skin (Stacy, 2026-11-02: "hiver froid"), a deep glacier blue instead of the gold winter's navy
            var background = skinned
                ? new System.Windows.Media.LinearGradientBrush(
                    System.Windows.Media.Color.FromArgb(alpha, 0x0F, 0x24, 0x3C), System.Windows.Media.Color.FromArgb(alpha, 0x07, 0x12, 0x22), 90)
                : new System.Windows.Media.LinearGradientBrush(
                    System.Windows.Media.Color.FromArgb(alpha, 0x14, 0x21, 0x3A), System.Windows.Media.Color.FromArgb(alpha, 0x0A, 0x10, 0x20), 90);
            background.Freeze();
            panel.Resources["Brush.OverlayBg"] = background;
            panel.Resources["Brush.Accent"] = skinned ? FrozenBrush(0xBF, 0xE6, 0xF5) : FrozenBrush(0xF2, 0xD5, 0x8A);
            if (!skinned)
            {
                panel.Margin = new Thickness(18, 22, 0, 8);
            }
            panel.Padding = skinned ? winterSkin?.PanelPadding ?? new Thickness(18, 14, 18, 22) : new Thickness(6, 5, 6, 5); // the ice at the bottom-left rises over the footer line, the fir of the corners overhangs the panel: the content keeps clear of it
            AlignSkinHost(panel.Padding);
            if (skinned)
            {
                var shapes = winterSkin!.Flakes.Select(f => winterSkin.Bitmap(f.File)).OfType<ImageSource>().ToList();
                Skin.SkinSnow.Start(WinterSkinHost, 26, shapes);
            }
            panel.BorderThickness = new Thickness(0); // the frame of WinterDecor instead
            OverlayTargetText.FontFamily = new System.Windows.Media.FontFamily("Cambria, Georgia");
            OverlayTargetText.Foreground = skinned ? FrozenBrush(0xE6, 0xF6, 0xFF) : FrozenBrush(0xF6, 0xE7, 0xB3);
            if (Skin.SkinState.Current.ModeButton is Brush skinButton)
            {
                OverlayModeSwitch.Background = skinButton; // the skin's own button (its border is in the image)
                OverlayModeSwitch.BorderThickness = new Thickness(0);
            }
            else
            {
                OverlayModeSwitch.Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x7A, 0x1F, 0x31));
                OverlayModeSwitch.BorderBrush = FrozenBrush(0xC9, 0xA2, 0x4A);
                OverlayModeSwitch.BorderThickness = new Thickness(1);
            }
        }
        else
        {
            if (!_halloweenLook && !_christmasLook)
            {
                panel.Resources.Remove("Brush.OverlayBg");
                panel.Resources.Remove("Brush.Accent");
                panel.Margin = new Thickness(0);
                panel.Padding = new Thickness(6, 5, 6, 5);
                panel.BorderThickness = new Thickness(1);
                OverlayTargetText.FontFamily = _titleFont;
                OverlayTargetText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.OverlayText");
                OverlayModeSwitch.SetResourceReference(Border.BackgroundProperty, "Brush.ModeSwitch");
            }

            OverlayModeSwitch.BorderThickness = new Thickness(0);
        }

        var shown = on ? Visibility.Visible : Visibility.Collapsed;
        WinterDecor.Visibility = on && !skinned ? Visibility.Visible : Visibility.Collapsed;
        WinterSkinHost.Visibility = skinned ? Visibility.Visible : Visibility.Collapsed;
        if (!skinned)
        {
            Skin.SkinSnow.Stop(WinterSkinHost);
        }
        WinterOrnament.Visibility = shown;
        UpdateScopeControls();
    }

    private UIElement? _winterOrnamentVector;

    /// <summary>
    /// Puts a skin's images (the frame in 9 pieces, the bauble) in place of the Winter vectors; false when there is no usable skin, and the vector decor stays. The panel gets room
    /// for what overhangs its edges (the skin's overhang).
    /// </summary>
    private bool ApplyWinterSkin(Skin.SkinPack? skin)
    {
        WinterSkinHost.IsHitTestVisible = false; // the Monsters console turns it back on for its clickable places (RefreshPokemonSlots)
        WinterSkinHost.Children.Clear();
        _winterOrnamentVector ??= WinterOrnament.Child;
        Grid? frame = skin is null ? null : Skin.SkinFrame.Build(skin);
        if (skin is null || frame is null)
        {
            _skinRoom = null;
            WinterOrnament.Child = _winterOrnamentVector;
            WinterOrnament.Width = 12;
            WinterOrnament.Height = 15;
            return false;
        }

        WinterSkinHost.Children.Add(frame);
        IReadOnlyList<FrameworkElement> decos = Skin.SkinFrame.Decos(skin, out Thickness outward);
        foreach (FrameworkElement deco in decos)
        {
            WinterSkinHost.Children.Add(deco);
        }

        Thickness overhang = skin.Frame!.Overhang;
        // the window gives room to what overhangs the panel: the frame's ornaments and the decorations outside it
        double reach = skin.Garland?.Reach ?? 0; // the strings of lights hung outside the frame
        _skinRoom = new Thickness(Math.Max(overhang.Left, outward.Left) + 2 + reach, Math.Max(overhang.Top, outward.Top) + 2 + reach,
            Math.Max(overhang.Right, outward.Right) + 2 + reach, Math.Max(overhang.Bottom, outward.Bottom) + 2 + reach);
        ApplySkinRoom();
        if (Skin.SkinFrame.Picture(skin, "boule") is Image bauble)
        {
            WinterOrnament.Child = bauble;
            WinterOrnament.Width = bauble.Width;
            WinterOrnament.Height = bauble.Height;
        }
        else
        {
            WinterOrnament.Child = _winterOrnamentVector;
        }

        return true;
    }

    /// <summary>
    /// The compact overlay's Christmas and winter look (Stacy, 2026-10-28), on the model of Halloween's: a deep wine background at the opacity set in Settings, gold
    /// accents, the fight's name in a serif on a fir tree, a golden star before the events, cranberry tabs, and the decorations of ChristmasDecor - a candy-cane frame, a
    /// warm mist, drifts of snow and a string of twinkling lights on the top edge (built here for the panel's width), a red bow with holly, a star, a fir tree, two gifts
    /// and a candy cane, some of them overhanging the panel, which gets room for them. Names, numbers and the players' bars are untouched; nothing of
    /// it is in the way of a click.
    /// </summary>
    private void ApplyChristmasLook(bool on)
    {
        _christmasLook = on;
        var panel = CompactOverlayPanel;
        _titleFont ??= OverlayTargetText.FontFamily;
        Skin.SkinPack? noelSkin = on ? Skin.SkinPack.Load(Skin.SkinPack.IdFor("Christmas") ?? "") : null;
        if (on && noelSkin is not null && ApplyWinterSkin(noelSkin))
        {
            ApplyChristmasSkin(noelSkin);
            return;
        }

        if (_christmasSkinned)
        {
            // the skin is leaving: its frame, images and bauble go
            _christmasSkinned = false;
            WinterSkinHost.Children.Clear();
            WinterSkinHost.Visibility = Visibility.Collapsed;
            WinterOrnament.Visibility = Visibility.Collapsed;
            Skin.SkinState.Current.Use(null);
            SkinInfoIcon.Visibility = Visibility.Collapsed;
            OverlayModeSwitch.BorderThickness = new Thickness(0);
            panel.Padding = new Thickness(6, 5, 6, 5);
            panel.Resources.Remove("Brush.OverlayText");
            panel.Resources.Remove("Brush.TextSubtle");
            panel.Width = 320;
            _skinRoom = null;
        }

        if (on)
        {
            byte alpha = (byte)Math.Round(_overlayOpacity * 255);
            var background = new System.Windows.Media.LinearGradientBrush(
                System.Windows.Media.Color.FromArgb(alpha, 0x30, 0x17, 0x1D), System.Windows.Media.Color.FromArgb(alpha, 0x16, 0x09, 0x0D), 90);
            background.Freeze();
            panel.Resources["Brush.OverlayBg"] = background;
            panel.Resources["Brush.Accent"] = FrozenBrush(0xFF, 0xD5, 0x8A);
            panel.Margin = new Thickness(24, 30, 0, 32);
            panel.BorderThickness = new Thickness(0); // the frame of ChristmasDecor instead
            OverlayTargetText.FontFamily = new System.Windows.Media.FontFamily("Cambria, Georgia");
            OverlayTargetText.Foreground = FrozenBrush(0xFF, 0xF4, 0xE0);
            OverlayModeSwitch.Background = new SolidColorBrush(Color.FromArgb(0x99, 0x5A, 0x1D, 0x24));
            BuildChristmasTop();
        }
        else
        {
            if (!_halloweenLook)
            {
                panel.Resources.Remove("Brush.OverlayBg");
                panel.Resources.Remove("Brush.Accent");
                panel.Margin = new Thickness(0);
                panel.BorderThickness = new Thickness(1);
                OverlayTargetText.FontFamily = _titleFont;
                OverlayTargetText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.OverlayText");
                OverlayModeSwitch.SetResourceReference(Border.BackgroundProperty, "Brush.ModeSwitch");
            }

            ClearChristmasTop();
        }

        var shown = on ? Visibility.Visible : Visibility.Collapsed;
        ChristmasTree.Visibility = shown;
        ChristmasDecor.Visibility = shown;
        ChristmasStar.Visibility = shown;
        UpdateScopeControls();
    }

    private bool _christmasSkinned;

    /// <summary>The room a skin's ornaments need around the panel, in the panel's own points; null without a skin.</summary>
    private Thickness? _skinRoom;

    /// <summary>
    /// Gives the window the room the skin's ornaments need around the panel. The panel is scaled (the overlay's size) and its ornaments with it, the margin is not: it is scaled here
    /// (Stacy, 2026-11-01: the corners were cut at a size above 100 %).
    /// </summary>
    private void ApplySkinRoom()
    {
        if (_skinRoom is Thickness room)
        {
            double scale = CompactOverlayScale.ScaleX;
            CompactOverlayPanel.Margin = new Thickness(Math.Ceiling(room.Left * scale), Math.Ceiling(room.Top * scale), Math.Ceiling(room.Right * scale), Math.Ceiling(room.Bottom * scale));
        }
    }

    /// <summary>The skin's frame lies in the panel's content box: with a padding, it is pulled back out so that the frame's edge is the panel's edge.</summary>
    private void AlignSkinHost(Thickness padding) => WinterSkinHost.Margin = new Thickness(-padding.Left, -padding.Top, -padding.Right, -padding.Bottom);

    /// <summary>The Christmas look drawn by a skin (Stacy, 2026-10-30: Gemini's "Vraiment Noël" panel, a garland of fir, holly, poinsettias and bells with snow on its edges): the frame, the
    /// bauble, the tabs and the mode button are its images; the panel's background is the night sky of the picture. The player's bars keep their class colours.</summary>
    private void ApplyChristmasSkin(Skin.SkinPack skin)
    {
        _christmasSkinned = true;
        var panel = CompactOverlayPanel;
        Skin.SkinState.Current.Use(skin);
        SkinInfoIcon.Visibility = Visibility.Collapsed;
        byte alpha = (byte)Math.Round(_overlayOpacity * 255);
        var background = new System.Windows.Media.LinearGradientBrush(
            System.Windows.Media.Color.FromArgb(alpha, 0x3E, 0x12, 0x1D), System.Windows.Media.Color.FromArgb(alpha, 0x1B, 0x06, 0x0E), 90); // 2026-11-02: the warm wine of the Christmas look, not the night sky
        background.Freeze();
        // Gemini's cosy cabin out of focus (garlands, tree, fireplace) behind the wine, as dim as the Settings' opacity says (Stacy, 2026-11-02: "un vrai fond chaleureux de Noël")
        Brush panelBackground = background;
        if (skin.Get("fond") is (Skin.SkinImage, System.Windows.Media.Imaging.BitmapSource cabin))
        {
            // the picture at its own scale (its lights a few points wide, not stretched over the panel), mirrored below when the panel is taller than it; drawn on a tall rectangle in the panel's points
            const double Width = 340, Tall = 1800;
            var rect = new RectangleGeometry(new Rect(0, 0, Width, Tall));
            double pictureHeight = Width * cabin.PixelHeight / cabin.PixelWidth;
            var picture = new ImageBrush(cabin)
            {
                Stretch = Stretch.Fill, TileMode = TileMode.FlipY, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, Width, pictureHeight),
                Opacity = 0.55 * _overlayOpacity / 0.75,
            };
            var wine = new LinearGradientBrush(Color.FromArgb(alpha, 0x3E, 0x12, 0x1D), Color.FromArgb(alpha, 0x1B, 0x06, 0x0E), new Point(0, 0), new Point(0, 340)) { MappingMode = BrushMappingMode.Absolute };
            var shade = new LinearGradientBrush(Color.FromArgb(0x30, 0, 0, 0), Color.FromArgb(0x70, 0, 0, 0), new Point(0, 0), new Point(0, 340)) { MappingMode = BrushMappingMode.Absolute }; // the rows stay legible over the lights
            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(wine, null, rect));
            group.Children.Add(new GeometryDrawing(picture, null, rect));
            group.Children.Add(new GeometryDrawing(shade, null, rect));
            var drawn = new DrawingBrush(group) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
            drawn.Freeze();
            panelBackground = drawn;
        }

        panel.Resources["Brush.OverlayBg"] = panelBackground;
        panel.Resources["Brush.Accent"] = FrozenBrush(0xF2, 0xD5, 0x8A);
        panel.Width = skin.PanelWidth ?? 340; // a little wider than the usual 320: the garland takes room, the fight's name keeps its own
        panel.Padding = skin.PanelPadding ?? new Thickness(21, 25, 21, 29); // the garland's bells and flowers overhang the corners: the content keeps clear of them
        AlignSkinHost(panel.Padding);
        Skin.SkinSnow.Start(WinterSkinHost, 64, skin.Flakes.Select(f => skin.Bitmap(f.File)).OfType<ImageSource>().ToList());
        Skin.SkinAmbience.Start(WinterSkinHost, skin, skin.Frame?.Overhang ?? new Thickness(0));
        Skin.SkinGarland.Start(WinterSkinHost, skin);
        // the warm colours of the mock-up: cream text, warm beige for the quiet labels
        panel.Resources["Brush.OverlayText"] = FrozenBrush(0xFF, 0xF6, 0xE6);
        panel.Resources["Brush.TextSubtle"] = FrozenBrush(0xE2, 0xD3, 0xB8);
        panel.BorderThickness = new Thickness(0);
        OverlayTargetText.FontFamily = new System.Windows.Media.FontFamily("Cambria, Georgia");
        OverlayTargetText.Foreground = FrozenBrush(0xF6, 0xE7, 0xB3);
        if (Skin.SkinState.Current.ModeButton is Brush skinButton)
        {
            OverlayModeSwitch.Background = skinButton;
            OverlayModeSwitch.BorderThickness = new Thickness(0);
        }

        ClearChristmasTop();
        ChristmasTree.Visibility = Visibility.Collapsed;
        ChristmasDecor.Visibility = Visibility.Collapsed;
        ChristmasStar.Visibility = Visibility.Collapsed;
        WinterDecor.Visibility = Visibility.Collapsed;
        WinterSkinHost.Visibility = Visibility.Visible;
        WinterOrnament.Visibility = Visibility.Visible;
        UpdateScopeControls();
    }

    private const string ChristmasGenerated = "christmas-generated";

    private void ClearChristmasTop()
    {
        foreach (UIElement child in ChristmasTopCanvas.Children.OfType<UIElement>().Where(c => (c as FrameworkElement)?.Tag as string == ChristmasGenerated).ToList())
        {
            if (child is System.Windows.Shapes.Ellipse bulb)
            {
                bulb.BeginAnimation(OpacityProperty, null); // stops the twinkling
            }

            ChristmasTopCanvas.Children.Remove(child);
        }
    }

    /// <summary>The drifts of snow and the string of lights along the top edge, for the panel's width (the decor spans exactly the panel: x = 0 to the width).</summary>
    private void BuildChristmasTop()
    {
        ClearChristmasTop();
        double width = CompactOverlayPanel.Width;

        // snow: a run of rounded drifts of different heights, lying on the edge
        var snow = new StringBuilder("M0,3 ");
        double x = 0;
        int n = 0;
        while (x < width)
        {
            double step = 9 + n % 3 * 3, height = 2.2 + n * 7 % 4 * 0.9;
            snow.Append(CultureInfo.InvariantCulture, $"Q{x + step / 2:0.##},{-height * 1.6:0.##} {x + step:0.##},0 ");
            x += step;
            n++;
        }

        snow.Append(CultureInfo.InvariantCulture, $"L{x:0.##},3 Z");
        ChristmasTopCanvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(snow.ToString()), Fill = FrozenBrush(0xF4, 0xF8, 0xFF), Opacity = 0.92, Tag = ChristmasGenerated,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Color.FromRgb(0xBF, 0xE3, 0xFF), BlurRadius = 5, ShadowDepth = 0, Opacity = 0.8 },
        });

        // the lights: a wire sagging between hooks, a bulb hanging at the lowest point of each sag; the bow and the star keep their corners
        double from = 30, to = width - 28, span = (to - from) / Math.Max(1, Math.Round((to - from) / 30));
        var wire = new StringBuilder();
        wire.Append(CultureInfo.InvariantCulture, $"M{from:0.##},-4 ");
        Color[] colors = { Color.FromRgb(0xFF, 0x4A, 0x3D), Color.FromRgb(0xFF, 0xD6, 0x6B), Color.FromRgb(0x4C, 0xD9, 0x8A), Color.FromRgb(0x6E, 0xC1, 0xFF) };
        int index = 0;
        for (double start = from; start + span <= to + 0.5; start += span, index++)
        {
            wire.Append(CultureInfo.InvariantCulture, $"Q{start + span / 2:0.##},4 {start + span:0.##},-4 ");
            Color color = colors[index % colors.Length];
            var bulb = new System.Windows.Shapes.Ellipse
            {
                Width = 4.6, Height = 5.6, Fill = new SolidColorBrush(color), Tag = ChristmasGenerated,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = color, BlurRadius = 7, ShadowDepth = 0, Opacity = 0.95 },
            };
            Canvas.SetLeft(bulb, start + span / 2 - 2.3);
            Canvas.SetTop(bulb, 0.2);
            ChristmasTopCanvas.Children.Add(bulb);
            var socket = new System.Windows.Shapes.Rectangle { Width = 2.6, Height = 1.8, Fill = FrozenBrush(0x4A, 0x3A, 0x22), Tag = ChristmasGenerated };
            Canvas.SetLeft(socket, start + span / 2 - 1.3);
            Canvas.SetTop(socket, -1.2);
            ChristmasTopCanvas.Children.Add(socket);
            // twinkling: each bulb breathes at its own pace
            bulb.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.4, 1.0, TimeSpan.FromMilliseconds(700 + index % 4 * 330))
            {
                AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
                BeginTime = TimeSpan.FromMilliseconds(index * 190 % 900),
            });
        }

        ChristmasTopCanvas.Children.Insert(1, new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(wire.ToString()), Stroke = FrozenBrush(0x3F, 0x8F, 0x5B), StrokeThickness = 1.3, Tag = ChristmasGenerated, Fill = null,
        });
    }
    private double _overlayOpacity = 0.6;
    private System.Windows.Media.FontFamily? _titleFont;

    /// <summary>
    /// The compact overlay's Halloween look, from 20 October to 4 November (Stacy's brief and mock-up,
    /// 2026-10-15): a very dark charcoal background with a night-purple tint at the opacity set in
    /// Settings, pumpkin-orange accents (timer, events close at hand), the fight's name in a serif
    /// on a jack-o'-lantern, purple tabs and mode switch, a purple orb before the events, and the
    /// decorations of HalloweenDecor - the glowing frame, bats, cobweb, ghost - some of them
    /// overhanging the panel, which gets room for them. Names, numbers and the players' class-coloured
    /// bars are untouched; nothing of it is in the way of a click.
    /// </summary>
    private void ApplyHalloweenLook(bool on)
    {
        _halloweenLook = on;
        var panel = CompactOverlayPanel;
        _titleFont ??= OverlayTargetText.FontFamily;
        if (on)
        {
            byte alpha = (byte)Math.Round(_overlayOpacity * 255);
            var background = new System.Windows.Media.LinearGradientBrush(
                System.Windows.Media.Color.FromArgb(alpha, 0x22, 0x12, 0x2E), System.Windows.Media.Color.FromArgb(alpha, 0x0C, 0x08, 0x10), 90);
            background.Freeze();
            panel.Resources["Brush.OverlayBg"] = background;
            panel.Resources["Brush.Accent"] = FrozenBrush(0xFF, 0x8C, 0x1A);
            panel.Margin = new Thickness(20, 24, 0, 0);
            panel.BorderThickness = new Thickness(0); // the glowing frame of HalloweenDecor instead
            OverlayTargetText.FontFamily = new System.Windows.Media.FontFamily("Cambria, Georgia");
            OverlayTargetText.Foreground = FrozenBrush(0xF6, 0xE7, 0xCC);
            OverlayModeSwitch.Background = new SolidColorBrush(Color.FromArgb(0x99, 0x5A, 0x2E, 0x86));
        }
        else
        {
            panel.Resources.Remove("Brush.OverlayBg");
            panel.Resources.Remove("Brush.Accent");
            panel.Margin = new Thickness(0);
            panel.BorderThickness = new Thickness(1);
            OverlayTargetText.FontFamily = _titleFont;
            OverlayTargetText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.OverlayText");
            OverlayModeSwitch.SetResourceReference(Border.BackgroundProperty, "Brush.ModeSwitch");
        }

        var shown = on ? Visibility.Visible : Visibility.Collapsed;
        HalloweenPumpkin.Visibility = shown;
        HalloweenDecor.Visibility = shown;
        HalloweenOrb.Visibility = shown;
        UpdateScopeControls();
    }

    /// <summary>When the setting is on, the Shugo Festival's reminders said aloud (Ui/ShugoSound), twice
    /// per opening (Stacy, 2026-10-13): 5 minutes before ("in 5 min", or less when the meter started
    /// later than that), and on the hour ("open").</summary>
    private void CheckShugoReminder()
    {
        DateTime now = DateTime.Now;
        if (!_shugoReminder || Headless || Schedule.GameEventTimers.ShugoReminder(now) is not Schedule.ShugoAlert alert || alert == _shugoReminded)
        {
            return;
        }

        // Said aloud, no banner (Stacy, 2026-11-16).
        _shugoReminded = alert;
        ShugoSound.Play(alert.Open, _soundVolume);
    }

    private void ApplyFieldBossSettings(MeterSettings settings)
    {
        _showFieldBossTimer = settings.ShowFieldBossTimer;
        _fieldBossReminder = settings.FieldBossReminder;
        _watchedFieldBosses = [.. settings.WatchedFieldBosses];
    }

    /// <summary>When the setting is on, a watched field boss's reminders in the middle of the screen: 5
    /// minutes before it comes back, and when it does. One of each per return.</summary>
    private void CheckBossReminder()
    {
        DateTime now = DateTime.Now;
        if (!_fieldBossReminder || Headless)
        {
            return;
        }

        _bossReminded.RemoveWhere(a => now - a.Respawn > Schedule.FieldBossTimers.BackFor);
        string language = LocalizationManager.Instance.Language;
        var lines = new List<(string, bool)>();
        foreach (Schedule.BossAlert alert in Schedule.FieldBossTimers.Reminders(_watchedFieldBosses, now))
        {
            if (!_bossReminded.Add(alert))
            {
                continue;
            }

            var boss = Schedule.FieldBossTimers.Find(alert.Npc);
            string name = boss is null ? "#" + alert.Npc : Schedule.FieldBossTimers.ShortName(boss, language);
            int minutes = Math.Max(1, (int)Math.Ceiling((alert.Respawn - now).TotalMinutes));
            string teleport = boss is null ? "" : Schedule.FieldBossTimers.TeleportSuffix(Schedule.FieldBossTimers.TeleportOf(boss));
            lines.Add(((alert.Back
                ? string.Format(LocalizationManager.Instance["Main.BossBackNow"], name)
                : string.Format(LocalizationManager.Instance["Main.BossReminder"], name, minutes)) + teleport, true));
        }

        if (lines.Count > 0)
        {
            TeaseBanner.ShowLines(lines.ToArray(), this, middle: true);
        }
    }

    private void OnClearClicked(object sender, RoutedEventArgs e)
    {
        AppMenu.IsSubmenuOpen = false;
        ClearDamageData();
    }

    /// <summary>Delegates to Combat/EngagedTargets, which is where the two failure modes this
    /// filter exists for are documented and tested.</summary>
    private List<DamageEvent> RestrictToEngagedTargets(List<DamageEvent> damageEvents)
    {
        // No source yet (e.g. before Settings names an install folder) means no "You" id to anchor on.
        return _source is null
            ? damageEvents
            : EngagedTargets.Filter(damageEvents, _source.Entities.LocalPlayerId);
    }

    private void ClearDamageData()
    {
        // Whatever is still open is over now - file it before it is gone.
        RecordFinishedFights(flushAll: true);

        _aggregator.Clear();
        _filedEvents = 0;
        _groupNames.Clear();
        _avoids.Clear();
        _kills.Clear();
        _rows.Clear();
        _rowsByObjectId.Clear();
        _targetNames.Clear();
        _playerIdentities.Clear();
        _selectedTargetId = null;
        _selectedRunWindowStart = null;
        _selectedRunWindowEnd = null;
        UpdateDpsColumnHeader();

        _mobBossEntries.Clear();
        ApplyMobBossSearchFilter();
        RefreshUploadAvailability();
    }

    // Copy/CopyAll are shared between the Damage and Loot views (see OnShowDamageView/
    // OnShowLootView) rather than adding a second pair of buttons just for Loot -- whichever
    // grid is currently visible decides what gets copied. In BOTH views the two buttons follow
    // the same split, which is what their "String"/"Table" labels have always promised: Copy
    // produces the one-line string meant for pasting into a chat box (Aion chat here, the
    // ".loot" payload in the Loot view), CopyAll produces the multi-line table meant for reading
    // outside the game (tab-separated here, Discord Markdown in the Loot view). The Damage view
    // used to hand BOTH buttons the same tab-separated table -- reported by the user, who
    // expected a postable string from the first one.
    private void OnCopyClicked(object sender, RoutedEventArgs e) =>
        CopyChatLineChunk(BuildDmgChatLine(), "No damage has been recorded yet.");

    private void OnCopyAllClicked(object sender, RoutedEventArgs e) => CopyRowsToClipboard();

    /// <summary>
    /// The Damage view's "Table" payload: a fixed-width table in a code fence, ready to paste into
    /// Discord. Was tab-separated, which Discord collapses into an unreadable run of text -- per
    /// the user, this needs to arrive as an aligned ASCII table.
    /// </summary>
    private void CopyRowsToClipboard()
    {
        var ranked = _rows.OrderByDescending(r => r.Damage).ToList();
        var rows = ranked
            .Select(r => (IReadOnlyList<string>)new[]
            {
                r.Name,
                r.ClassName,
                r.Level > 0 ? r.Level.ToString() : "",
                r.Damage.ToString("N0", DotGroupedNumberFormat),
                r.DpsDisplay,
            })
            .ToList();

        string table = AsciiTable.Render(
            new[] { "Name", "Class", "Lvl", "Damage", "DPS" },
            rows,
            new[] { false, false, true, true, true });

        CopyTextToClipboardIfAny(table, "No damage has been recorded yet.");
    }

    /// <summary>Guards Clipboard.SetText against an empty result -- shared by CopyRowsToClipboard
    /// and the ".dmg" in-game command, same as the pre-existing "if (sb.Length > 0)" check.</summary>
    private void CopyTextToClipboardIfAny(string text, string whatWasEmpty)
    {
        if (text.Length == 0)
        {
            // Reported by the user as "clicking String puts nothing on the clipboard". It did
            // exactly what it was told to -- the loot summary only counts Unique and above, so a
            // run without such a drop produces an empty string -- but silently doing nothing is
            // indistinguishable from a broken button. Say which, instead.
            MessageBox.Show(this, whatWasEmpty, "Nothing to copy",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            Clipboard.SetText(text);
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            // The clipboard is a single system-wide resource and any other process can hold it
            // open for a moment; SetText then throws instead of waiting. Unhandled, that took the
            // whole meter down mid-raid for something as minor as a failed copy.
            MessageBox.Show(this, $"The clipboard was busy and the copy failed.\n\n{ex.Message}",
                "Copy", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Which chunk (see ChunkChatLineParts) CopyChatLineChunk hands out next, and for
    /// which exact chunk set - reset to 0 the moment the underlying text changes (more damage
    /// since the last copy, a different target selected, etc.) rather than silently continuing a
    /// stale cycle against numbers that no longer match what's on screen.</summary>
    private List<string> _lastChatChunks = new();
    private int _nextChatChunkIndex;

    /// <summary>Copies ONE chat-line chunk per call, cycling back to the first after the last -
    /// per the user, reported twice: even a single joined multi-line clipboard payload (each line
    /// individually well under ChatLineCharLimit) still failed to paste into Aion chat at all the
    /// moment it contained more than one line, exactly like the earlier over-length single-line
    /// case did. Aion's chat box apparently rejects (or otherwise cannot handle) a pasted string
    /// containing a newline at all, not just an over-long one - so each clipboard payload here is
    /// now genuinely a single line, the one shape already confirmed to work, and the user pastes
    /// each part in turn instead of hoping the game splits a multi-line paste into several
    /// messages on its own.</summary>
    private void CopyChatLineChunk(List<string> chunks, string whatWasEmpty)
    {
        if (chunks.Count == 0)
        {
            MessageBox.Show(this, whatWasEmpty, "Nothing to copy",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!chunks.SequenceEqual(_lastChatChunks))
        {
            _lastChatChunks = chunks;
            _nextChatChunkIndex = 0;
        }

        int index = _nextChatChunkIndex % chunks.Count;
        try
        {
            Clipboard.SetText(chunks[index]);
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            MessageBox.Show(this, $"The clipboard was busy and the copy failed.\n\n{ex.Message}",
                "Copy", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _nextChatChunkIndex = index + 1;
        ShowUploadStatus(chunks.Count > 1
            ? $"Copied part {index + 1}/{chunks.Count} - paste it, then click Copy again for the next part."
            : "Copied to clipboard.");
    }

    /// <summary>
    /// The ".dmg" in-game command's clipboard payload, exact format specified by the user: a
    /// single comma-separated run (not one row per line) of "rank, name, total [dps]" tuples,
    /// e.g. "1, Mitzuhiko, 3.123.456 [3.145], 2, Mitzuhiki, 3.123.455 [3.144]", ranked by damage
    /// descending -- independent of whatever order/filter the grid itself is currently showing.
    /// Both the damage total and the DPS figure use Aion's own "." thousands-grouping style (see
    /// ChatLogParser's number-format remarks) for visual consistency with what the game itself
    /// would show, not because DPS is naturally an integer -- it's rounded to match.
    /// </summary>
    /// <summary>Aion's own chat box rejects a paste outright once the resulting line would be too
    /// long, rather than truncating it - reported by the user as "pasting did nothing at all".
    /// Empirically confirmed by the user: a manually-typed 255-character line went through fine,
    /// a pasted ~275-character line didn't. Per the user, 255 exactly - the confirmed-working
    /// boundary itself, not a margin below it.</summary>
    private const int ChatLineCharLimit = 255;

    /// <summary>Splits already-formatted "one entry per row" strings into lines that each fit
    /// under <see cref="ChatLineCharLimit"/> (joined by ", " within a line, same as the
    /// unsplit format before this existed) - multiple lines are meant to be pasted into Aion
    /// chat and sent one at a time, not as a single paste.</summary>
    private static List<string> ChunkChatLineParts(IReadOnlyList<string> parts, int limit)
    {
        var lines = new List<string>();
        var current = new StringBuilder();
        foreach (string part in parts)
        {
            int prospectiveLength = current.Length == 0 ? part.Length : current.Length + 2 + part.Length;
            if (current.Length > 0 && prospectiveLength > limit)
            {
                lines.Add(current.ToString());
                current.Clear();
            }

            if (current.Length > 0)
            {
                current.Append(", ");
            }

            current.Append(part);
        }

        if (current.Length > 0)
        {
            lines.Add(current.ToString());
        }

        return lines;
    }

    private List<string> BuildDmgRankingText()
    {
        var ranked = _rows.OrderByDescending(r => r.Damage).ToList();
        var parts = new List<string>(ranked.Count);
        for (int i = 0; i < ranked.Count; i++)
        {
            PlayerRow row = ranked[i];
            string damageText = row.Damage.ToString("N0", DotGroupedNumberFormat);
            string dpsText = row.Dps is double dps
                ? Math.Round(dps).ToString("N0", DotGroupedNumberFormat)
                : "n/a";
            parts.Add($"{i + 1}, {row.Name}, {damageText} [{dpsText}]");
        }

        return ChunkChatLineParts(parts, ChatLineCharLimit);
    }

    /// <summary>
    /// Copy's payload in the Damage view: one line, "Name Damage (DPS)" per entry, entries joined
    /// by ", " and ranked by damage descending regardless of how the grid is currently sorted --
    /// format specified by the user for pasting straight into the Aion chat box. Deliberately
    /// leaner than BuildDmgRankingText (the ".dmg" command's payload, which prefixes each entry
    /// with its rank and brackets the DPS): both stay as their own specified formats rather than
    /// one being bent into the other. Numbers use Aion's own "." thousands grouping, and a row
    /// whose DPS is undefined (single hit, no elapsed time -- see DpsCalculator) shows "n/a"
    /// rather than a fabricated rate.
    /// </summary>
    /// <summary>
    /// Per the user: when the Mob/Boss filter has a specific target selected, the copied line must
    /// lead with that target's name -- otherwise a line pasted into Aion chat carries damage numbers
    /// with no indication of which fight they're from.
    /// </summary>
    private List<string> BuildDmgChatLine()
    {
        var ranked = _rows.OrderByDescending(r => r.Damage).ToList();
        var parts = new List<string>(ranked.Count);
        foreach (PlayerRow row in ranked)
        {
            string damageText = row.Damage.ToString("N0", DotGroupedNumberFormat);
            string dpsText = row.Dps is double dps
                ? Math.Round(dps).ToString("N0", DotGroupedNumberFormat)
                : "n/a";
            parts.Add($"{row.Name} {damageText} ({dpsText})");
        }

        if (parts.Count == 0)
        {
            return new List<string>();
        }

        List<string> lines = ChunkChatLineParts(parts, ChatLineCharLimit);
        if (_selectedTargetId is int targetId)
        {
            string bossName = _targetNames.TryGetValue(targetId, out string? n) ? n : ResolveDisplayName(targetId);
            lines[0] = $"{bossName}: {lines[0]}";
        }

        return lines;
    }

    private static readonly NumberFormatInfo DotGroupedNumberFormat = new() { NumberGroupSeparator = "." };

    // aiontools.com's U+E000-U+E06F in-game chat icons (see memopad_icons.png, sent to the user
    // for reference) -- these three positions were picked by the user directly from that image
    // ("Orange: Reihe 2 - letztes Bild", "Gold: Reihe 3 Bild 2", "Lila: Reihe 3 Bild 7"). The
    // reference image wraps a single flat sequence starting right after the visible title text
    // (5 icons trail the title on its own line before the first full 20-icon row begins) purely
    // because of the container's width, not real row breaks -- pixel-row-isolated and counted
    // directly against the decoded PNG (not eyeballed at native resolution) to convert "row/
    // position" into an absolute index, then into a codepoint: title-line icons are index 0-4,
    // "Reihe 1" 5-24, "Reihe 2" 25-44, "Reihe 3" 45-64 (all rows measured 20 icons wide). Cross-
    // checked against color: the computed position for "Orange" rendered as a rust-orange sphere,
    // "Gold" as a gold sphere, "Lila" as a purple ring -- matching the user's own color naming,
    // not just the position count alone.

    // Aion's own chat glyphs for the four item-quality tiers, taken from characters the user
    // pasted straight out of the client. Written as escapes rather than literal characters on
    // purpose: they live in the Unicode Private Use Area, so they are invisible in every editor
    // and diff outside the game, and a literal would be silently lost or mangled by anything that
    // strips PUA -- which is exactly what happened trying to send them through chat.
    //
    // Two of these were WRONG until now, and invisibly so: gold was U+E02E and epic U+E02C, which
    // are some other glyph entirely, so every loot summary posted to the group showed the wrong
    // symbols. Only mythic was right. Verified against the client's own output, tier by tier.
    private const string LegendIcon = "\ue036";   // blue
    private const string UniqueIcon = "\ue038";   // gold
    private const string EpicIcon = "\ue03e";     // orange
    private const string MythicIcon = "\ue033";   // purple

    private const int MaxIconsPerColor = 30;

    private void OnPauseClicked(object sender, RoutedEventArgs e) => SetPaused(!_paused);

    /// <summary>Shared by the toolbar Pause/Resume button and the ".pause"/".resume" in-game
    /// commands -- those set an explicit target state rather than toggling.</summary>
    private void SetPaused(bool paused)
    {
        _paused = paused;
        PauseIcon.Visibility = _paused ? Visibility.Collapsed : Visibility.Visible;
        PlayIcon.Visibility = _paused ? Visibility.Visible : Visibility.Collapsed;
        PauseButton.ToolTip = _paused ? "Resume recording." : "Pause recording.";
        RefreshRows(); // the compact overlay shows the paused state
    }

    /// <summary>Tracked so a second click on "App Settings" while one is already open focuses the
    /// existing window instead of opening a confusing second editor on the same settings file --
    /// see OnSettingsClicked. Cleared in the window's Closed handler.</summary>
    private SettingsWindow? _settingsWindow;

    /// <summary>
    /// Non-modal per the user's request ("Settings bitte als 2. Fenster öffnen") -- Show(), not
    /// ShowDialog(), so MainWindow stays interactive while Settings is open. SettingsWindow no
    /// longer uses DialogResult for this reason (see its Saved event remarks); applying the
    /// settings here happens from that event instead of a ShowDialog() return value.
    /// </summary>
    private void OnSettingsClicked(object sender, RoutedEventArgs e)
    {
        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }

        var settings = MeterSettings.Load();
        var captureBefore = settings.CaptureKey();
        _settingsWindow = new SettingsWindow(settings) { Owner = this };
        _settingsWindow.ToggleDiagnostic = ToggleDiagnosticRecording;
        _settingsWindow.OpenDummyTest = () => OnDummyTestClicked(this, new RoutedEventArgs());
        _settingsWindow.CurrentDiagnostic = () => _diagnosticFile;
        _settingsWindow.VoiceStatus = VoiceMarkerStatus;
        _settingsWindow.BeforeUpdateRestart = PrepareForUpdateRestart;
        if (_source is Aion2PacketCombatSource aion2)
        {
            _settingsWindow.AttachPets(aion2.Pets, aion2.Position); // the live map of the Familiers page
        }

        _settingsWindow.PreviewOpacity = opacity =>
            Resources["Brush.OverlayBg"] = ThemeManager.OverlayBackground(Application.Current.Resources, Math.Clamp(opacity, 0.2, 1.0));
        _settingsWindow.Saved += () =>
        {
            // The panels' places, map zoom, pins and followed zone are changed outside this window while it is open (a drag, the
            // Pets window): take the file's values so this save does not put the old ones back.
            MeterSettings onDisk = MeterSettings.Load();
            settings.PetMapLeft = onDisk.PetMapLeft;
            settings.PetMapTop = onDisk.PetMapTop;
            settings.PetListLeft = onDisk.PetListLeft;
            settings.PetListTop = onDisk.PetListTop;
            settings.PetListWidth = onDisk.PetListWidth; // the panels' corner grips
            settings.PetListHeight = onDisk.PetListHeight;
            settings.PetListScale = onDisk.PetListScale;
            if (_settingsWindow?.PetMapSizeMoved != true)
            {
                settings.PetMapSize = onDisk.PetMapSize; // the map's grip, unless the slider was moved here
            }
            settings.PetPins = onDisk.PetPins;
            settings.PetFarmZone = onDisk.PetFarmZone;
            settings.PetMapZoom = onDisk.PetMapZoom;
            settings.WatchedFieldBosses = onDisk.WatchedFieldBosses; // the stars may have changed since this window opened
            settings.HealWindowBounds = onDisk.HealWindowBounds; // the small windows were moved since this window opened
            settings.TakenWindowBounds = onDisk.TakenWindowBounds;
            settings.Save();
            ThemeManager.Apply(Application.Current, settings.Theme, settings.FontSize); // repaints every open window
            // Only another network card or character name restarts the capture: a restart for nothing
            // ended the running recording (2026-10-13) and forgot the group and the names.
            if (settings.CaptureKey() != captureBefore)
            {
                ExitHistoryMode(); // a viewed past fight must not survive a source change underneath it
                StartCapture(settings);
            }

            ApplyFieldBossSettings(settings); // possibly toggled boss footer / reminder
            UpdateEventTimers();
            InitializeFightHistory(settings); // possibly toggled recording
            RefreshCharacterSettings(settings); // possibly a new/changed character list or active one
            ApplyPetPanels(settings); // the pet panels: shown, locked, opacity, map size
            ApplyCastBar(settings); // the boss cast bar: shown, locked, opacity
            ApplyHotkeys(settings); // possibly changed shortcuts
            ApplyClassFilterAvailability(); // possibly a new/changed install folder or server display name
            RefreshRows();
        };
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
    }

    /// <summary>
    /// Briefly also duplicated onto a toolbar checkbox, which promptly overflowed the toolbar
    /// past the window's edge (see terminal_windows's measurements) -- reverted back to living
    /// only here. IsCheckable="True" already renders its own checkmark when active, which is
    /// exactly what the user asked for ("in einem Unter-Menü... mit Haken Symbol davor").
    /// </summary>
    private void OnAlwaysOnTopClicked(object sender, RoutedEventArgs e)
    {
        Topmost = AlwaysOnTopMenuItem.IsChecked;

        // The menu toggle and MeterSettings.AlwaysOnTopOnStartup are the same value now, not two
        // independent switches (see that property's remarks) -- saved immediately, same as
        // CheckForUpdates, so "how I last left it" is what the next launch restores.
        var settings = MeterSettings.Load();
        settings.AlwaysOnTopOnStartup = Topmost;
        settings.Save();
    }

    private void OnModeClicked(object sender, RoutedEventArgs e) =>
        SetMode(sender == HealModeItem ? MeterMode.Heal : sender == TakenModeItem ? MeterMode.Taken : MeterMode.Damage);

    /// <summary>The Aion 2 character profile to attach to a participant: the full own record for the
    /// local player (also when it was restored from disk), what the "player appeared" frame showed
    /// for everyone else; null when there is nothing to say (classic Aion, or no frame seen).</summary>
    /// <summary>The id to read a row's guild and profile under: the own character's row may carry an
    /// older object id than the one the game currently knows it by.</summary>
    private int ProfileIdOf(PlayerRow row) =>
        _source?.Entities is Aion2.Aion2EntityDirectory { LocalCharacter: { } own } && row.Name == own.Name
            ? own.CombatId
            : row.ObjectId;

    private ProfileUpload? BuildProfileUpload(int objectId)
    {
        if (_source?.Entities is not Aion2.Aion2EntityDirectory directory)
        {
            return null;
        }

        if (directory.IsLocalPlayer(objectId) && directory.LocalCharacter is { } character)
        {
            int code = character.ClassCode;
            bool known = code % 4 is 1 or 2 && code / 4 is >= 1 and <= 8;
            return new ProfileUpload(
                "self",
                character.Level,
                known ? code / 4 : null,
                known ? code % 4 : null,
                directory.LocalEquipment.Select(i => new ProfileGearUpload(i.SlotIndex, i.ItemId, i.Enchant)).ToList(),
                directory.LocalSkills.Select(s => new ProfileSkillUpload(s.SkillId, s.Level, s.BaseLevel)).ToList(),
                directory.LocalDaevanion.Select(b => new ProfileBoardUpload(b.BoardId, b.NodeIds.ToList())).ToList());
        }

        if (directory.SeenProfileOf(objectId) is { } seen)
        {
            return new ProfileUpload(
                "seen",
                null,
                seen.ClassId,
                seen.Faction,
                seen.Gear.Select(i => new ProfileGearUpload(i.SlotIndex, i.ItemId, i.Enchant)).ToList(),
                Array.Empty<ProfileSkillUpload>(),
                Array.Empty<ProfileBoardUpload>());
        }

        return null;
    }

    private void OnShowDamageView(object sender, RoutedEventArgs e)
    {
        PlayersGrid.Visibility = Visibility.Visible;
        SetActiveNavButton(DamageNavButton, CharacterNavButton);
        RefreshUploadAvailability();
    }

    /// <summary>Opens (or brings forward) the character window beside the meter. It lives in its own
    /// window, wider than the meter, and redraws itself when the game re-sends the record.</summary>
    private void OnShowCharacterView(object sender, RoutedEventArgs e)
    {
        if (_source?.Entities is not Aion2.Aion2EntityDirectory directory)
        {
            return;
        }

        if (_characterWindow is { IsLoaded: true })
        {
            _characterWindow.Activate();
            return;
        }

        _characterWindow = new CharacterWindow(directory) { Owner = this };
        _characterWindow.Closed += (_, _) => _characterWindow = null;
        _characterWindow.PlaceBeside(this);
        _characterWindow.Show();
    }

    /// <summary>Swaps which of the two nav-rail view buttons reads as "active" - an orange fill
    /// (Brush.Accent) with dark-on-orange text (Brush.Window, same contrast pairing as the PVE/PVP
    /// toggle) for the one just selected, back to NavButton's own plain default for the other.
    /// Replaces the old FontWeight-only swap now that both buttons show an icon, not text.</summary>
    private void SetActiveNavButton(Button active, Button inactive)
    {
        active.Background = (Brush)FindResource("Brush.Accent");
        active.Foreground = (Brush)FindResource("Brush.Window");
        inactive.Background = (Brush)FindResource("Brush.Control");
        inactive.Foreground = (Brush)FindResource("Brush.Text");
    }

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        AppMenu.IsSubmenuOpen = false;
        Close();
    }

    private void OnMinimizeClicked(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnHideUiClicked(object sender, RoutedEventArgs e) => SetHideUi();

    /// <summary>Which Hide-UI look is up: the compact panel or a chip per player (Settings).</summary>
    private void ShowOverlayPanels()
    {
        ChipsOverlay.Visibility = _hideUiActive && !_compactOverlay ? Visibility.Visible : Visibility.Collapsed;
        CompactOverlayPanel.Visibility = _hideUiActive && _compactOverlay ? Visibility.Visible : Visibility.Collapsed;

        // The chips let every click through to the game. The compact panel takes clicks (a player's
        // skill breakdown, dragging it into place) - the window is truly transparent around it, so
        // the rest of the screen still reaches the game.
        _overlay?.SetClickThrough(_hideUiActive && !_compactOverlay);
    }

    private const double MinOverlayScale = 0.7, MaxOverlayScale = 2.0;

    private void SetCompactOverlayScale(double scale)
    {
        scale = Math.Clamp(double.IsFinite(scale) ? scale : 1.0, MinOverlayScale, MaxOverlayScale);
        CompactOverlayScale.ScaleX = scale;
        CompactOverlayScale.ScaleY = scale;
        ApplySkinRoom();
    }

    /// <summary>The compact overlay's corner grip: dragging right or down grows the whole panel.</summary>
    private void OnCompactOverlayResize(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        double scale = CompactOverlayScale.ScaleX;
        double grown = (CompactOverlayPanel.Width * scale + Math.Max(e.HorizontalChange, e.VerticalChange)) / CompactOverlayPanel.Width;
        SetCompactOverlayScale(grown);
    }

    private void OnCompactOverlayResized(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        var settings = MeterSettings.Load();
        settings.OverlayScale = CompactOverlayScale.ScaleX;
        settings.Save();
    }

    private void OnCompactOverlayDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    /// <summary>A click on a player's line in the compact overlay: that player's skill breakdown for
    /// the fight the overlay shows.</summary>
    private void OnCompactOverlayRowClicked(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PlayerRow row)
        {
            ShowPlayerDetails(row);
        }
    }

    /// <summary>
    /// Found by the user, comparing against their Timetable project's overlay: click-through
    /// alone isn't enough for an overlay that's meant to sit on top of the game. A click-through
    /// window that isn't also topmost can end up BEHIND the game, at which point it may as well
    /// not exist; hiding the taskbar entry while it's active matches the same "this is an overlay
    /// right now, not a normal window" framing. Both are restored to whatever they were before the
    /// moment Hide UI is toggled back off, rather than forced permanently.
    /// </summary>
    /// <summary>The overlay's shortcut: minimizes the meter, or brings it back on top of the game
    /// (a cut-scene, a screenshot). The taskbar button brings it back too.</summary>
    /// <summary>The meter hidden (Ctrl+Alt+H, see <see cref="ToggleShown"/>, or minimized from the taskbar): the pet
    /// panels over the game go with it, and come back with it.</summary>
    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        _petPanels?.SetHidden(WindowState == WindowState.Minimized || _petPanelsHiddenByKey);
        _castBar?.SetHidden(WindowState == WindowState.Minimized);
        _targetPower?.SetHidden(WindowState == WindowState.Minimized);
    }

    private void ToggleShown()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
            Topmost = true;
            NativeOverlay.KeepOnTop(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        }
        else
        {
            WindowState = WindowState.Minimized;
        }
    }

    private void SetHideUi()
    {
        _hideUiActive = !_hideUiActive;
        NormalContent.Visibility = _hideUiActive ? Visibility.Collapsed : Visibility.Visible;
        ShowOverlayPanels();
        if (_hideUiActive && _compactOverlay)
        {
            FollowNewestRun();
            RefreshRows();
        }

        // Per the user: the corner resize-grip glyph (from the window's own
        // ResizeMode="CanResizeWithGrip", not anything drawn by NormalContent) stayed visible even
        // once the rest of the chrome vanished, floating over the game with nothing around it to
        // explain what it was. NoResize removes the glyph along with the ability to drag-resize,
        // which is fine here: the window is click-through while this mode is active, so a mouse
        // couldn't reach the grip to drag it anyway.
        ResizeMode = _hideUiActive ? ResizeMode.NoResize : ResizeMode.CanResizeWithGrip;

        if (_hideUiActive)
        {
            _topmostBeforeHideUi = Topmost;
            Topmost = true;
            // Kept in the taskbar: its right-click "Close" is the obvious way to end the meter, and
            // clicking it is a way back besides the shortcut.
        }
        else
        {
            Topmost = _topmostBeforeHideUi;
            ShowInTaskbar = true;
        }

        FitWindowToCompactOverlay(_hideUiActive && _compactOverlay);

        if (!_hideUiActive)
        {
            // Back from the overlay (usually by its shortcut, from inside the game): the window
            // lost "always on top" just now, so the focused game covered it at once and it seemed
            // to vanish. Raise it above the game and give it focus - the shortcut's key press lets
            // this process take the foreground.
            if (!Topmost)
            {
                Topmost = true;
                Topmost = false;
            }

            Activate();
        }
    }

    private (double Width, double Height, double MinWidth, double MinHeight)? _sizeBeforeCompactOverlay;

    /// <summary>While the compact overlay is up the window takes exactly the panel's size, so the
    /// panel can be scaled up past the normal window and nothing invisible sits over the game; the
    /// normal size comes back with the full window.</summary>
    private void FitWindowToCompactOverlay(bool fit)
    {
        if (fit && _sizeBeforeCompactOverlay is null)
        {
            _sizeBeforeCompactOverlay = (Width, Height, MinWidth, MinHeight);
            MinWidth = 0;
            MinHeight = 0;
            SizeToContent = SizeToContent.WidthAndHeight;
        }
        else if (!fit && _sizeBeforeCompactOverlay is { } before)
        {
            SizeToContent = SizeToContent.Manual;
            MinWidth = before.MinWidth;
            MinHeight = before.MinHeight;
            Width = before.Width;
            Height = before.Height;
            _sizeBeforeCompactOverlay = null;
        }
    }
}
