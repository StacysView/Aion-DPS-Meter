using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace AionDPS.Ui;

public partial class SettingsWindow : Window
{
    private readonly MeterSettings _settings;

    public SettingsWindow(MeterSettings settings)
    {
        InitializeComponent();
        WindowSnow.Attach(this); // light animated snow while the Christmas theme is on
        _settings = settings;

        // Same saved-size pattern as MainWindow's own RestoreWindowGeometry/SaveWindowGeometry.
        // Position stays CenterOwner (see the XAML), not restored here.
        if (settings.SettingsWindowWidth is double width && settings.SettingsWindowHeight is double height)
        {
            Width = width;
            Height = height;
        }

        // Same GDI decode as MainWindow's own AppIconImage - see its remarks on why a plain
        // pack://siteoforigin Source doesn't render this specific .ico at all.
        try
        {
            using var appIcon = new System.Drawing.Icon(Path.Combine(AppContext.BaseDirectory, "assets", "app", "aiondps.ico"));
            AppIconImage.Source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                appIcon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
        }

        CheckForUpdatesBox.IsChecked = settings.CheckForUpdates;
        SelectComboItem(ThemeBox, ThemeManager.Normalize(settings.Theme)); // a theme of an older build: Auto
        PokemonTeamButton.Visibility = MomentSound.ThemeOn ? Visibility.Visible : Visibility.Collapsed;
        SelectComboItem(FontSizeBox, settings.FontSize);
        AlwaysOnTopBox.IsChecked = settings.AlwaysOnTopOnStartup;
        // Reflects the REAL registry state, not the last value this dialog wrote - see
        // OnStartWithWindowsChanged's own remarks.
        StartWithWindowsBox.IsChecked = StartupRegistration.IsEnabled();
        ShowShareBarsBox.IsChecked = settings.ShowShareBars;
        CompactOverlayBox.IsChecked = settings.CompactOverlay;
        AutoResetBox.IsChecked = settings.AutoReset;
        Loaded += (_, _) =>
        {
            ShowDiagnosticState();
            if (AionDPS.Update.UpdateService.StagedVersion is { } staged)
            {
                UpdateStagedLine.Text = string.Format(LocalizationManager.Instance["Settings.UpdateStaged"], staged);
                UpdateStagedLine.Visibility = Visibility.Visible;
            }
        };
        CurrentVersionText.Text = string.Format(LocalizationManager.Instance["Settings.Update.Current"], AionDPS.Update.AppVersion.Text);
        SidebarVersionText.Text = "Aion DPS " + AionDPS.Update.AppVersion.Text;
        AutoResetSecondsBox.Text = Math.Clamp(settings.AutoResetSeconds, 1, 600).ToString();
        ShowBossHpBox.IsChecked = settings.ShowBossHp;
        ShowRiftTimerBox.IsChecked = settings.ShowRiftTimer;
        ShowShugoTimerBox.IsChecked = settings.ShowShugoTimer;
        ShugoReminderBox.IsChecked = settings.ShugoReminder;
        ShowFieldBossTimerBox.IsChecked = settings.ShowFieldBossTimer;
        FieldBossReminderBox.IsChecked = settings.FieldBossReminder;
        TeaseLowDpsBox.IsChecked = settings.TeaseLowDps;
        TeaseSoundBox.IsChecked = settings.TeaseSound;
        RunDeathsBox.IsChecked = settings.RunDeathsRecap;
        BossStartSoundBox.IsChecked = settings.BossStartSound;
        VictorySoundBox.IsChecked = settings.VictorySound;
        BattleMusicBox.IsChecked = settings.BattleMusicSound;
        XpBarBox.IsChecked = settings.MonstersXpBar;
        SelectComboItem(MonstersFontBox, settings.MonstersFont);
        SelectComboItem(MonstersLookBox, settings.MonstersLook is "light" or "slate" ? settings.MonstersLook : "dark");
        MomentVolumeSlider.Value = Math.Clamp(double.IsFinite(settings.MomentSoundVolume) ? settings.MomentSoundVolume : 0.6, 0, 1);
        MusicVolumeSlider.Value = Math.Clamp(double.IsFinite(settings.MusicVolume) ? settings.MusicVolume : 0.35, 0, 1);
        LudraThemeSoundBox.IsChecked = settings.LudraThemeSound;
        CubeOpenSoundBox.IsChecked = settings.CubeOpenSound;
        LudraAutoRecordBox.IsChecked = settings.LudraAutoRecord;
        VoiceMarkersBox.IsChecked = settings.VoiceMarkers;
        PetFlashBox.IsChecked = settings.PetFlash;
        CubeSoundBox.IsChecked = settings.CubeSound;
        CubeDistanceBox.IsChecked = settings.CubeDistance;
        ShowMapOnCubeBox.IsChecked = settings.ShowMapOnCube;
        CubeAlwaysOnBox.IsChecked = settings.CubeAlwaysOn;
        HealWindowBox.IsChecked = settings.HealWindow;
        TakenWindowBox.IsChecked = settings.TakenWindow;
        CubeVolumeSlider.Value = Math.Clamp(double.IsFinite(settings.CubeSoundVolume) ? settings.CubeSoundVolume : 0.7, 0, 1);
        foreach (string kind in CubeSound.Kinds)
        {
            CubeSoundKindBox.Items.Add(new ComboBoxItem { Content = LocalizationManager.Instance[$"Settings.Cube.Kind.{kind}"], Tag = kind });
        }

        SelectComboItem(CubeSoundKindBox, settings.CubeSoundKind);
        SoundVolumeSlider.Value = Math.Clamp(double.IsFinite(settings.SoundVolume) ? settings.SoundVolume : 0.5, 0, 1);
        OverlayOpacitySlider.Value = settings.OverlayOpacity;
        OverlayPanels panels = settings.EffectivePanels();
        MapPanelBox.IsChecked = panels.Map;
        MapPetDotsBox.IsChecked = panels.PetDots;
        PetListPanelBox.IsChecked = panels.List;
        UpdatePanelRows();
        PetPanelsLockedBox.IsChecked = settings.PetPanelsLocked;
        PetPanelsOpacitySlider.Value = Math.Clamp(double.IsFinite(settings.PetPanelsOpacity) ? settings.PetPanelsOpacity : 0.85, 0.3, 1);
        PetMapSizeSlider.Value = Math.Clamp(double.IsFinite(settings.PetMapSize) ? settings.PetMapSize : 260, 160, 600);
        BossCastBarBox.IsChecked = settings.BossCastBar;
        RaidAlertsBox.IsChecked = settings.RaidAlerts;
        RaidAlertsNewBossBox.IsChecked = settings.RaidAlertsNewBoss;
        RaidAlertsVoiceBox.IsChecked = settings.RaidAlertsVoice;
        ForgeUploadBox.IsChecked = settings.ForgeUpload;
        TargetPowerBox.IsChecked = settings.TargetPower;
        ShortcutBarBox.IsChecked = settings.ShortcutBar;
        HideDuringMenusBox.IsChecked = settings.HideDuringMenus;
        HideWithoutGameBox.IsChecked = settings.HideWithoutGame;
        HideWhenGameNotInFrontBox.IsChecked = settings.HideWhenGameNotInFront;
        MasterVolumeSlider.Value = Math.Clamp(double.IsFinite(settings.MasterVolume) ? settings.MasterVolume : 0.7, 0, 1);
        PvpAutoBox.IsChecked = settings.PvpAuto;
        PvpAlertNearBox.IsChecked = settings.PvpAlertNear;
        PvpAlertTargetedBox.IsChecked = settings.PvpAlertTargeted;
        _petMapSizeShown = PetMapSizeSlider.Value;
        var hotkeys = settings.EffectiveHotkeys();
        foreach (TextBox box in HotkeyBoxes())
        {
            box.Text = hotkeys[(MeterHotkey)Enum.Parse(typeof(MeterHotkey), (string)box.Tag)].ToString();
        }
        ShowDamageTakenBox.IsChecked = settings.ShowDamageTaken;
        RecordFightHistoryBox.IsChecked = settings.RecordFightHistory;
        PopulateCaptureAdapters(settings.CaptureAdapterId);
        Aion2CharacterNameBox.Text = settings.Aion2CharacterName ?? "";

        // Built from LocalizationManager.SupportedLanguages rather than hardcoded in XAML. Each item's
        // Content is the language's OWN native name - a real language picker never translates its
        // own entries.
        foreach (var (code, nativeName) in LocalizationManager.SupportedLanguages)
        {
            LanguageBox.Items.Add(new ComboBoxItem { Content = nativeName, Tag = code });
        }

        SelectComboItem(LanguageBox, LocalizationManager.Instance.Language);

        // Live preview (Stacy, 2026-10-17): theme, text size and the overlay's opacity show at once on every open
        // window; Cancel (or closing without Save) puts back what was there.
        _openedWith = (ThemeManager.Normalize(settings.Theme), settings.FontSize, OverlayOpacitySlider.Value, LocalizationManager.Instance.Language);
        ThemeBox.SelectionChanged += (_, _) => PreviewLook();
        FontSizeBox.SelectionChanged += (_, _) => PreviewLook();
        OverlayOpacitySlider.ValueChanged += (_, _) => PreviewOpacity?.Invoke(OverlayOpacitySlider.Value);
    }

    /// <summary>Automatic (the adapter Windows routes internet traffic through), all adapters, then
    /// every live adapter with the recommended one starred - a gaming VPN shows up as its own entry.</summary>
    private void PopulateCaptureAdapters(string? saved)
    {
        var loc = LocalizationManager.Instance;
        var adapters = AionDPS.Aion2.Capture.CaptureAdapters.List();
        string auto = loc["Settings.CaptureAdapter.Auto"];
        if (AionDPS.Aion2.Capture.CaptureAdapters.Recommended(adapters) is { } rec)
        {
            auto += $" ({rec.Name}, {rec.Ipv4})";
        }

        CaptureAdapterBox.Items.Add(new ComboBoxItem { Content = auto, Tag = "" });
        CaptureAdapterBox.Items.Add(new ComboBoxItem { Content = loc["Settings.CaptureAdapter.All"], Tag = AionDPS.Aion2.Capture.CaptureAdapters.AllAdapters });
        foreach (var adapter in adapters)
        {
            CaptureAdapterBox.Items.Add(new ComboBoxItem { Content = adapter.Label, Tag = adapter.Id, ToolTip = adapter.Description });
        }

        CaptureAdapterBox.SelectedItem = CaptureAdapterBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (i.Tag as string) == (saved ?? "")) ?? CaptureAdapterBox.Items[0];
    }

    /// <summary>Matches by Tag, not Content: Content is now a {local:Loc ...} binding (so it reads
    /// as "Dunkel"/"Ciemny"/... depending on the current GUI language), while Tag stays the fixed,
    /// language-independent value ("Dark") that MeterSettings actually stores -- see
    /// ThemeBox's/FontSizeBox's XAML.</summary>
    private static void SelectComboItem(ComboBox box, string tag)
    {
        foreach (var item in box.Items)
        {
            if (item is ComboBoxItem cbi && string.Equals(cbi.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                box.SelectedItem = cbi;
                return;
            }
        }

        box.SelectedIndex = 0;
    }

    /// <summary>Live preview, not just a save-time value: picking a language repaints every open
    /// window's {local:Loc ...} bindings immediately (see LocalizationManager.Language's remarks),
    /// so the effect of the choice is visible before Save/Cancel is even clicked, like the theme,
    /// the text size and the overlay's opacity (PreviewLook). Persisted to MeterSettings only in
    /// OnSaveClicked; closing without Save puts the language back (OnClosing).</summary>
    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LanguageBox.SelectedItem is ComboBoxItem { Tag: string code })
        {
            LocalizationManager.Instance.Language = code;
        }
    }

    /// <summary>Not deferred to Save, unlike every checkbox around it -- writes the HKCU Run-key
    /// entry right away (StartupRegistration.cs), so the effect matches what the checkbox shows
    /// even if the user then clicks Cancel. Checked/Unchecked fires AFTER IsChecked has already
    /// flipped, so this reads the new state directly.</summary>
    private void OnStartWithWindowsChanged(object sender, RoutedEventArgs e)
    {
        bool enable = StartWithWindowsBox.IsChecked == true;
        try
        {
            StartupRegistration.SetEnabled(enable);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            StartWithWindowsBox.IsChecked = !enable;
            MessageBox.Show(this, $"Could not update the Windows startup setting.\n\n{ex.Message}",
                "Start with Windows", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnSaveClicked(object sender, RoutedEventArgs e)
    {
        if (!HotkeysAreDistinct())
        {
            return;
        }

        _settings.CheckForUpdates = CheckForUpdatesBox.IsChecked ?? true;
        _settings.Theme = (ThemeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? _settings.Theme;
        _settings.FontSize = (FontSizeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? _settings.FontSize;
        _settings.Language = LocalizationManager.Instance.Language;
        _settings.AlwaysOnTopOnStartup = AlwaysOnTopBox.IsChecked ?? false;
        _settings.ShowShareBars = ShowShareBarsBox.IsChecked ?? true;
        _settings.CompactOverlay = CompactOverlayBox.IsChecked ?? true;
        _settings.AutoReset = AutoResetBox.IsChecked ?? true;
        _settings.AutoResetSeconds = int.TryParse(AutoResetSecondsBox.Text, out int seconds) ? Math.Clamp(seconds, 1, 600) : 10;
        _settings.ShowBossHp = ShowBossHpBox.IsChecked ?? false;
        _settings.ShowRiftTimer = ShowRiftTimerBox.IsChecked ?? true;
        _settings.ShowShugoTimer = ShowShugoTimerBox.IsChecked ?? true;
        _settings.ShugoReminder = ShugoReminderBox.IsChecked ?? false;
        _settings.ShowFieldBossTimer = ShowFieldBossTimerBox.IsChecked ?? true;
        _settings.FieldBossReminder = FieldBossReminderBox.IsChecked ?? false;
        _settings.TeaseLowDps = TeaseLowDpsBox.IsChecked ?? true;
        _settings.TeaseSound = TeaseSoundBox.IsChecked ?? true;
        _settings.RunDeathsRecap = RunDeathsBox.IsChecked ?? true;
        _settings.BossStartSound = BossStartSoundBox.IsChecked ?? true;
        _settings.VictorySound = VictorySoundBox.IsChecked ?? true;
        _settings.BattleMusicSound = BattleMusicBox.IsChecked ?? true;
        _settings.MonstersXpBar = XpBarBox.IsChecked ?? true;
        _settings.MonstersFont = (MonstersFontBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "pixel";
        _settings.MonstersLook = (MonstersLookBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "dark";
        _settings.MusicVolume = MusicVolumeSlider.Value;
        _settings.MomentSoundVolume = MomentVolumeSlider.Value;
        _settings.LudraThemeSound = LudraThemeSoundBox.IsChecked ?? true;
        _settings.CubeOpenSound = CubeOpenSoundBox.IsChecked ?? true;
        _settings.LudraAutoRecord = LudraAutoRecordBox.IsChecked ?? false;
        _settings.VoiceMarkers = VoiceMarkersBox.IsChecked ?? false;
        _settings.PetFlash = PetFlashBox.IsChecked ?? true;
        _settings.SoundVolume = SoundVolumeSlider.Value;
        _settings.CubeSound = CubeSoundBox.IsChecked ?? true;
        _settings.CubeDistance = CubeDistanceBox.IsChecked ?? true;
        _settings.ShowMapOnCube = ShowMapOnCubeBox.IsChecked ?? true;
        _settings.CubeAlwaysOn = CubeAlwaysOnBox.IsChecked ?? false;
        _settings.HealWindow = HealWindowBox.IsChecked ?? false;
        _settings.TakenWindow = TakenWindowBox.IsChecked ?? false;
        _settings.CubeSoundVolume = CubeVolumeSlider.Value;
        _settings.CubeSoundKind = (CubeSoundKindBox.SelectedItem as ComboBoxItem)?.Tag as string ?? CubeSound.Kinds[0];
        _settings.OverlayOpacity = OverlayOpacitySlider.Value;
        _settings.SetPanels(new OverlayPanels(MapPanelBox.IsChecked == true, MapPetDotsBox.IsChecked == true, PetListPanelBox.IsChecked == true));
        _settings.PetPanelsLocked = PetPanelsLockedBox.IsChecked ?? false;
        _settings.PetPanelsOpacity = PetPanelsOpacitySlider.Value;
        _settings.PetMapSize = PetMapSizeSlider.Value;
        _settings.BossCastBar = BossCastBarBox.IsChecked ?? false;
        _settings.RaidAlerts = RaidAlertsBox.IsChecked ?? false;
        _settings.RaidAlertsNewBoss = RaidAlertsNewBossBox.IsChecked ?? false;
        _settings.RaidAlertsNewBossMigrated = true; // a tick made here is a choice, never turned off again
        _settings.RaidAlertsVoice = RaidAlertsVoiceBox.IsChecked ?? false;
        _settings.ForgeUpload = ForgeUploadBox.IsChecked ?? false;
        _settings.TargetPower = TargetPowerBox.IsChecked ?? false;
        _settings.ShortcutBar = ShortcutBarBox.IsChecked ?? false;
        _settings.HideDuringMenus = HideDuringMenusBox.IsChecked ?? true;
        _settings.HideWithoutGame = HideWithoutGameBox.IsChecked ?? true;
        _settings.HideWhenGameNotInFront = HideWhenGameNotInFrontBox.IsChecked ?? false;
        _settings.MasterVolume = MasterVolumeSlider.Value;
        SoundMix.Master = MasterVolumeSlider.Value; // heard at once (the test button of the end-of-boss sound)
        _settings.PvpAuto = PvpAutoBox.IsChecked ?? true;
        _settings.PvpAlertNear = PvpAlertNearBox.IsChecked ?? true;
        _settings.PvpAlertTargeted = PvpAlertTargetedBox.IsChecked ?? true;
        // One lock and one opacity for every panel over the game (Stacy, 2026-11-15): the ones of the pet panels.
        _settings.TargetPowerLocked = PetPanelsLockedBox.IsChecked ?? false;
        _settings.BossCastBarLocked = PetPanelsLockedBox.IsChecked ?? false;
        _settings.BossCastBarOpacity = PetPanelsOpacitySlider.Value;
        PetMapSizeMoved = Math.Abs(PetMapSizeSlider.Value - _petMapSizeShown) > 0.5;
        _settings.Hotkeys = HotkeyBoxes().ToDictionary(box => (MeterHotkey)Enum.Parse(typeof(MeterHotkey), (string)box.Tag), box => box.Text);
        _settings.ShowDamageTaken = ShowDamageTakenBox.IsChecked ?? false;
        _settings.RecordFightHistory = RecordFightHistoryBox.IsChecked ?? true;
        _settings.Aion2CharacterName = string.IsNullOrWhiteSpace(Aion2CharacterNameBox.Text) ? null : Aion2CharacterNameBox.Text.Trim();
        _settings.CaptureAdapterId = (CaptureAdapterBox.SelectedItem as ComboBoxItem)?.Tag as string is { Length: > 0 } adapterTag ? adapterTag : null;

        _saved = true;
        Saved?.Invoke();
        Close();
    }

    /// <summary>
    /// Fired on Save, right before Close() -- replaces the old ShowDialog()/DialogResult flow, per
    /// the user's request that Settings open as an independent second window instead of a modal
    /// blocking MainWindow (Show(), not ShowDialog(), from MainWindow.OnSettingsClicked). Setting
    /// DialogResult only works for a window actually shown via ShowDialog() -- doing it here would
    /// throw at runtime the moment Show() is used instead, hence this event instead.
    /// </summary>
    /// <summary>Starts or stops the diagnostic recording; returns the file while one is running,
    /// null when stopped. Set by the main window, which owns the capture.</summary>
    public Func<string?>? ToggleDiagnostic { get; set; }

    /// <summary>Opens the dummy test window (set by the meter window).</summary>
    public Action? OpenDummyTest { get; set; }

    private void OnOpenDummyTestClicked(object sender, RoutedEventArgs e) => OpenDummyTest?.Invoke();

    /// <summary>The file being recorded right now, if any.</summary>
    public Func<string?>? CurrentDiagnostic { get; set; }

    /// <summary>What the microphone does for the voice markers (null when they are off). Set by the main window.</summary>
    public Func<string?>? VoiceStatus { get; set; }

    /// <summary>Run just before an update restarts the meter: files the fight on screen and saves the
    /// window position (MainWindow.PrepareForUpdateRestart).</summary>
    public Action? BeforeUpdateRestart { get; set; }

    private string? _lastDiagnostic;

    private void ShowDiagnosticState()
    {
        var loc = LocalizationManager.Instance;
        string? running = CurrentDiagnostic?.Invoke();
        DiagnosticButton.Content = loc[running is null ? "Settings.Diagnostic.Start" : "Settings.Diagnostic.Stop"];
        DiagnosticStatusLine.Text = running is not null ? string.Format(loc["Settings.Diagnostic.Running"], running)
            : _lastDiagnostic is not null ? string.Format(loc["Settings.Diagnostic.Saved"], _lastDiagnostic)
            : "";
        string? voice = VoiceStatus?.Invoke();
        VoiceStatusLine.Text = voice ?? "";
        VoiceStatusLine.Visibility = voice is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The next MVP sound at the slider's volume, as the meter would play it.</summary>
    /// <summary>The chosen cube beep at the slider's volume.</summary>
    /// <summary>The Monsters console's shiny moment, on demand (it comes by itself rarely).</summary>
    /// <summary>The team of the Monsters theme: its button is there only while that theme is on.</summary>
    private void OnPokemonTeamClicked(object sender, RoutedEventArgs e)
    {
        foreach (MainWindow window in Application.Current.Windows.OfType<MainWindow>())
        {
            window.OpenPokemonTeam();
        }
    }

    private void OnShinyTestClicked(object sender, RoutedEventArgs e)
    {
        foreach (MainWindow window in Application.Current.Windows.OfType<MainWindow>())
        {
            window.PlayShinyMoment();
        }
    }

    private void OnCubeTestClicked(object sender, RoutedEventArgs e) =>
        CubeSound.Play((CubeSoundKindBox.SelectedItem as ComboBoxItem)?.Tag as string, CubeVolumeSlider.Value);

    private void OnSoundTestClicked(object sender, RoutedEventArgs e) => TeaseSound.Play(fanfare: true, SoundVolumeSlider.Value, true);

    private void OnDiagnosticClicked(object sender, RoutedEventArgs e)
    {
        string? before = CurrentDiagnostic?.Invoke();
        string? now = ToggleDiagnostic?.Invoke();
        if (before is not null && now is null)
        {
            _lastDiagnostic = before;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{before}\"") { UseShellExecute = true });
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
        }

        ShowDiagnosticState();
    }

    /// <summary>One button: checks GitHub for a newer version and, when there is one, downloads it
    /// and restarts into it straight away (the process ends there).</summary>
    private void OnShowPatchNotesClicked(object sender, RoutedEventArgs e)
    {
        if (PatchNotesWindow.Latest() is { } notes)
        {
            new PatchNotesWindow(notes.Version, notes.Markdown) { Owner = this }.Show();
        }
    }

    private async void OnCheckUpdateClicked(object sender, RoutedEventArgs e)
    {
        var loc = LocalizationManager.Instance;
        if (!AionDPS.Update.UpdateService.CanUpdate)
        {
            UpdateStatusLine.Text = loc["Settings.Update.NotInstalled"];
            return;
        }

        CheckUpdateButton.IsEnabled = false;
        try
        {
            UpdateStatusLine.Text = loc["Settings.Update.Checking"];
            var update = await AionDPS.Update.UpdateService.CheckAsync();
            if (update is null)
            {
                UpdateStatusLine.Text = loc["Settings.Update.UpToDate"];
                return;
            }

            string version = update.TargetFullRelease.Version.ToString();
            await AionDPS.Update.UpdateService.DownloadAsync(update, percent =>
                Dispatcher.BeginInvoke(() => UpdateStatusLine.Text = string.Format(loc["Settings.Update.Downloading"], version, percent)));
            AionDPS.Update.UpdateService.StagedVersion = version;
            UpdateStatusLine.Text = string.Format(loc["Settings.Update.Installing"], version);
            BeforeUpdateRestart?.Invoke();
            AionDPS.Update.UpdateService.ApplyAndRestart(update);
        }
        catch (Exception ex)
        {
            UpdateStatusLine.Text = string.Format(loc["Settings.Update.Failed"], ex.Message);
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private void OnDigitsOnly(object sender, System.Windows.Input.TextCompositionEventArgs e) =>
        e.Handled = !e.Text.All(char.IsDigit);

    private IEnumerable<TextBox> HotkeyBoxes() =>
        new[] { HotkeyOverlayBox, HotkeyResetBox, HotkeyModeBox, HotkeyPauseBox, HotkeyOpenSettingsBox, HotkeyToggleMapBox };

    /// <summary>The map or the list switched on or off: lock and opacity apply to whichever panel is on.</summary>
    private void OnPanelBoxClicked(object sender, RoutedEventArgs e) => UpdatePanelRows();

    /// <summary>The panels were switched outside this window while it is open (the map shortcut turned the map on): its
    /// toggles take the new values, so a Save here does not switch them back.</summary>
    public void ShowPanels(OverlayPanels panels)
    {
        MapPanelBox.IsChecked = panels.Map;
        MapPetDotsBox.IsChecked = panels.PetDots;
        PetListPanelBox.IsChecked = panels.List;
        UpdatePanelRows();
    }

    private void UpdatePanelRows()
    {
        bool any = MapPanelBox.IsChecked == true || PetListPanelBox.IsChecked == true;
        PetPanelsLockedBox.IsEnabled = any;
        PetPanelsOpacityRow.IsEnabled = any;
    }

    /// <summary>A shortcut box: the combination pressed replaces its text (it needs a modifier, or is
    /// an F key alone, see Hotkey.IsUsable); Backspace or Delete puts the default back. F10 comes as
    /// a system key (it opens a window's menu): SystemKey holds it.</summary>
    private void OnHotkeyBoxKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (sender is not TextBox box)
        {
            return;
        }

        e.Handled = true;
        System.Windows.Input.Key key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
        var action = (MeterHotkey)Enum.Parse(typeof(MeterHotkey), (string)box.Tag);
        if (key is System.Windows.Input.Key.Back or System.Windows.Input.Key.Delete
            && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.None)
        {
            box.Text = Hotkey.Defaults[action].ToString();
            return;
        }

        var hotkey = new Hotkey(System.Windows.Input.Keyboard.Modifiers, key);
        if (hotkey.IsUsable)
        {
            box.Text = hotkey.ToString();
        }
    }

    /// <summary>Two actions on one combination would leave one of them unreachable.</summary>
    private bool HotkeysAreDistinct()
    {
        var texts = HotkeyBoxes().Select(box => box.Text).ToList();
        if (texts.Distinct(StringComparer.OrdinalIgnoreCase).Count() == texts.Count)
        {
            return true;
        }

        MessageBox.Show(this, LocalizationManager.Instance["Settings.Hotkeys.Duplicate"], LocalizationManager.Instance["Settings.Hotkeys"],
            MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    public event Action? Saved;

    /// <summary>The map size slider was moved in this window (else the map panel's own grip keeps the size it gave).</summary>
    public bool PetMapSizeMoved { get; private set; }

    private double _petMapSizeShown;

    private (string Theme, string FontSize, double Opacity, string Language) _openedWith;
    private bool _saved;

    /// <summary>Set by the main window: repaints the overlay's background at this opacity (live preview).</summary>
    public Action<double>? PreviewOpacity { get; set; }

    private void PreviewLook()
    {
        string theme = (ThemeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? _openedWith.Theme;
        string size = (FontSizeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? _openedWith.FontSize;
        ThemeManager.Apply(Application.Current, theme, size);
        PokemonTeamButton.Visibility = MomentSound.ThemeOn ? Visibility.Visible : Visibility.Collapsed;
        PreviewOpacity?.Invoke(OverlayOpacitySlider.Value); // the overlay's background is drawn from the theme's colours
    }

    private void OnCancelClicked(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnTitleBarMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.LeftButton == System.Windows.Input.MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void OnMinimizeClicked(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    /// <summary>Another page opens at its top, not where the last one was scrolled to. Null during
    /// InitializeComponent, when the first page is checked before the scroller exists.</summary>
    private void OnNavChecked(object sender, RoutedEventArgs e)
    {
        PageScroll?.ScrollToTop();
        // After the group has unchecked the page left: the Familiers page widens the window while it is open.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            if (NavPets is not null)
            {
                OnPetsPageShown(NavPets.IsChecked == true);
            }
        });
    }

    /// <summary>Saves size regardless of Save/Cancel/titlebar-✕/Alt-F4 - all of them end up here,
    /// same reasoning as MainWindow's own OnClosing/SaveWindowGeometry. Deliberately a FRESH
    /// MeterSettings.Load() rather than writing through _settings (this dialog's own working copy,
    /// which Cancel must NOT persist to disk) - only the size field changes, exactly like
    /// MainWindow's own geometry save stays decoupled from whatever else might be in flight.
    /// RestoreBounds (not Width/Height directly) so closing while minimized/maximized doesn't
    /// persist that transient state as if it were the normal size - CanResizeWithGrip allows
    /// maximizing too, same as MainWindow's own.</summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_saved)
        {
            // Not saved: what the preview changed goes back.
            ThemeManager.Apply(Application.Current, _openedWith.Theme, _openedWith.FontSize);
            PreviewOpacity?.Invoke(_openedWith.Opacity);
            LocalizationManager.Instance.Language = _openedWith.Language;
        }

        Rect bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        MeterSettings onDisk = MeterSettings.Load();
        onDisk.SettingsWindowWidth = _widthBeforePets ?? bounds.Width; // not the width the Familiers page gave it
        onDisk.SettingsWindowHeight = bounds.Height;
        onDisk.Save();
        base.OnClosing(e);
    }
}
