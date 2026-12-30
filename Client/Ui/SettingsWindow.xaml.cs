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

        // One size for every page (Stacy, 2026-12-05): the width the Familiers page needs from the start, instead of the window
        // growing on that page and shrinking back on the others.
        Width = Math.Min(Math.Max(Width, PetsPageWidth), SystemParameters.WorkArea.Width);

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

        if (ForgeLogo.Anvil is { } anvil)
        {
            AppIconImage.Source = anvil;
            AppIconImage.Width = AppIconImage.Height = 22;
        }

        CheckForUpdatesBox.IsChecked = settings.CheckForUpdates;
        PermanentRecordingBox.IsChecked = settings.PermanentRecording;
        SelectComboItem(ThemeBox, ThemeManager.Normalize(settings.Theme)); // a theme of an older build: Auto
        SelectComboItem(FontSizeBox, settings.FontSize);
        AlwaysOnTopBox.IsChecked = settings.AlwaysOnTopOnStartup;
        // Reflects the REAL registry state, not the last value this dialog wrote - see
        // OnStartWithWindowsChanged's own remarks.
        StartWithWindowsBox.IsChecked = StartupRegistration.IsEnabled();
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
        SidebarVersionText.Text = "Aion 2 Forge Meter " + AionDPS.Update.AppVersion.Text;
        AutoResetSecondsBox.Text = Math.Clamp(settings.AutoResetSeconds, 1, 600).ToString();
        ShowBossHpBox.IsChecked = settings.ShowBossHp;
        ShowRiftTimerBox.IsChecked = settings.ShowRiftTimer;
        ShowShugoTimerBox.IsChecked = settings.ShowShugoTimer;
        ShowOutlandTimerBox.IsChecked = settings.ShowOutlandTimer;
        ShugoReminderBox.IsChecked = settings.ShugoReminder;
        ShowFieldBossTimerBox.IsChecked = settings.ShowFieldBossTimer;
        FieldBossReminderBox.IsChecked = settings.FieldBossReminder;
        RunDeathsBox.IsChecked = settings.RunDeathsRecap;
        PetFlashBox.IsChecked = settings.PetFlash;
        CubeSoundBox.IsChecked = settings.CubeSound;
        CubeRadarBox.IsChecked = settings.CubeRadar;
        CubeDistanceBox.IsChecked = settings.CubeDistance;
        ShowMapOnCubeBox.IsChecked = settings.ShowMapOnCube;
        CubeAlwaysOnBox.IsChecked = settings.CubeAlwaysOn;
        CubeNotifyBox.IsChecked = settings.CubeNotify;
        DetailedRowsBox.IsChecked = settings.DetailedRows;
        CleanseMarksBox.IsChecked = settings.CleanseMarks;
        SelfDebuffBox.IsChecked = settings.SelfDebuffAlert;
        RankPanelBox.IsChecked = settings.RankPanel;
        DetailHealBox.IsChecked = settings.DetailHeal;
        DetailTakenBox.IsChecked = settings.DetailTaken;
        DetailDeathsBox.IsChecked = settings.DetailDeaths;
        HealWindowBox.IsChecked = settings.HealWindow;
        TakenWindowBox.IsChecked = settings.TakenWindow;
        CubeVolumeSlider.Value = Math.Clamp(double.IsFinite(settings.CubeSoundVolume) ? settings.CubeSoundVolume : 0.7, 0, 1);
        // Read back like the others (forgotten until 1.1.107: the slider stood at 0 and every Save wrote 0 %, silencing the Abyss alerts).
        PvpVolumeSlider.Value = Math.Clamp(settings.PvpAlertVolume is double pv && double.IsFinite(pv) ? pv : CubeVolumeSlider.Value, 0, 1);
        foreach (string kind in CubeSound.Kinds)
        {
            CubeSoundKindBox.Items.Add(new ComboBoxItem { Content = LocalizationManager.Instance[$"Settings.Cube.Kind.{kind}"], Tag = kind });
        }

        SelectComboItem(CubeSoundKindBox, settings.CubeSoundKind);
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
        SpeakMechanicsBox.IsChecked = settings.SpeakMechanics;
        SelectComboItem(MechanicAccentBox, settings.MechanicAccent ?? "");
        ForgeUploadBox.IsChecked = settings.ForgeUpload;
        ForgePowerBox.IsChecked = settings.ForgePower;
        TargetPowerBox.IsChecked = settings.TargetPower;
        TimerPlaceBox.SelectedItem = TimerPlaceBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == settings.TimerPlace) ?? TimerPlaceBox.Items[0];
        ShortcutBarBox.IsChecked = settings.ShortcutBar;
        ShowDevMode(settings.DevMode);
        MechanicVoiceBox.IsChecked = settings.MechanicVoice;
        BingoCellBox.IsChecked = settings.BingoCell;
        MechanicVoiceKeyBox.ItemsSource = MechanicVoice.Keys.Select(k => k.Label).ToList();
        MechanicVoiceKeyBox.SelectedIndex = Math.Max(0, Array.FindIndex(MechanicVoice.Keys, k => k.Name == settings.MechanicVoiceKey));
        if (settings.DevMode)
        {
            SidebarVersionText.Text = "Aion 2 Forge Meter " + AionDPS.Update.AppVersion.Text + "  · dev";
        }
        foreach ((string tag, CheckBox box) in ShortcutBoxes())
        {
            box.IsChecked = !settings.HiddenShortcuts.Contains(tag);
        }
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
        BuildClassColorRows(settings);
        ThemeBox.SelectionChanged += (_, _) => PreviewLook();
        FontSizeBox.SelectionChanged += (_, _) => PreviewLook();
        OverlayOpacitySlider.ValueChanged += (_, _) => PreviewOpacity?.Invoke(OverlayOpacitySlider.Value);
    }

    /// <summary>Matches by Tag, not Content: Content is now a {local:Loc ...} binding (so it reads
    /// as "Dunkel"/"Ciemny"/... depending on the current GUI language), while Tag stays the fixed,
    /// language-independent value ("Dark") that MeterSettings actually stores -- see
    /// ThemeBox's/FontSizeBox's XAML.</summary>
    /// <summary>One mechanic in the accent picked, before saving (Stacy, 2026-12-22: eleven of them now); also a way to check that the sound works at all.</summary>
    private void OnAccentListenClicked(object sender, RoutedEventArgs e) =>
        MechanicSpeech.Sample((MechanicAccentBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "");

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

    /// <summary>Save applies at once and leaves the window open (Stacy, 2026-12-05: « enregistrer ne ferme pas l'onglet paramètres »):
    /// "Close" closes it. The button says "Saved" for a moment.</summary>
    private void OnSaveClicked(object sender, RoutedEventArgs e) => SaveNow();

    private System.Windows.Threading.DispatcherTimer? _savedFlash;

    private bool SaveNow()
    {
        if (!HotkeysAreDistinct())
        {
            return false;
        }

        _settings.CheckForUpdates = CheckForUpdatesBox.IsChecked ?? true;
        _settings.PermanentRecording = PermanentRecordingBox.IsChecked ?? false;
        _settings.Theme = (ThemeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? _settings.Theme;
        _settings.FontSize = (FontSizeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? _settings.FontSize;
        _settings.Language = LocalizationManager.Instance.Language;
        _settings.ClassColors = _classColorBoxes
            .Where(kv => ClassColors.TryParse(kv.Value.Text) is { } c && !string.Equals($"#{c.R:X2}{c.G:X2}{c.B:X2}", ClassColors.Defaults[kv.Key], StringComparison.OrdinalIgnoreCase))
            .ToDictionary(kv => kv.Key, kv => "#" + ClassColors.TryParse(kv.Value.Text)!.Value.ToString().Substring(3));
        _settings.AlwaysOnTopOnStartup = AlwaysOnTopBox.IsChecked ?? false;
        _settings.AutoReset = AutoResetBox.IsChecked ?? true;
        _settings.AutoResetSeconds = int.TryParse(AutoResetSecondsBox.Text, out int seconds) ? Math.Clamp(seconds, 1, 600) : 10;
        _settings.ShowBossHp = ShowBossHpBox.IsChecked ?? false;
        _settings.ShowRiftTimer = ShowRiftTimerBox.IsChecked ?? true;
        _settings.ShowShugoTimer = ShowShugoTimerBox.IsChecked ?? true;
        _settings.ShowOutlandTimer = ShowOutlandTimerBox.IsChecked ?? true;
        _settings.ShugoReminder = ShugoReminderBox.IsChecked ?? false;
        _settings.ShowFieldBossTimer = ShowFieldBossTimerBox.IsChecked ?? true;
        _settings.FieldBossReminder = FieldBossReminderBox.IsChecked ?? false;
        _settings.RunDeathsRecap = RunDeathsBox.IsChecked ?? true;
        _settings.PetFlash = PetFlashBox.IsChecked ?? true;
        _settings.CubeSound = CubeSoundBox.IsChecked ?? true;
        _settings.CubeRadar = CubeRadarBox.IsChecked ?? false;
        _settings.CubeDistance = CubeDistanceBox.IsChecked ?? true;
        _settings.ShowMapOnCube = ShowMapOnCubeBox.IsChecked ?? true;
        _settings.CubeAlwaysOn = CubeAlwaysOnBox.IsChecked ?? false;
        _settings.CubeNotify = CubeNotifyBox.IsChecked ?? true;
        _settings.DetailedRows = DetailedRowsBox.IsChecked ?? false;
        _settings.CleanseMarks = CleanseMarksBox.IsChecked == true;
        _settings.SelfDebuffAlert = SelfDebuffBox.IsChecked == true;
        _settings.RankPanel = RankPanelBox.IsChecked == true;
        _settings.DetailHeal = DetailHealBox.IsChecked ?? true;
        _settings.DetailTaken = DetailTakenBox.IsChecked ?? false;
        _settings.DetailDeaths = DetailDeathsBox.IsChecked ?? true;
        _settings.HealWindow = HealWindowBox.IsChecked ?? false;
        _settings.TakenWindow = TakenWindowBox.IsChecked ?? false;
        _settings.CubeSoundVolume = CubeVolumeSlider.Value;
        _settings.PvpAlertVolume = PvpVolumeSlider.Value;
        _settings.CubeSoundKind = (CubeSoundKindBox.SelectedItem as ComboBoxItem)?.Tag as string ?? CubeSound.Kinds[0];
        _settings.OverlayOpacity = OverlayOpacitySlider.Value;
        _settings.SetPanels(new OverlayPanels(MapPanelBox.IsChecked == true, MapPetDotsBox.IsChecked == true, PetListPanelBox.IsChecked == true));
        _settings.PetPanelsLocked = PetPanelsLockedBox.IsChecked ?? false;
        _settings.PetPanelsOpacity = PetPanelsOpacitySlider.Value;
        _settings.PetMapSize = PetMapSizeSlider.Value;
        _settings.BossCastBar = BossCastBarBox.IsChecked ?? false;
        _settings.SpeakMechanics = SpeakMechanicsBox.IsChecked ?? false;
        _settings.MechanicAccent = (MechanicAccentBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        _settings.ForgeUpload = ForgeUploadBox.IsChecked ?? false;
        _settings.ForgePower = ForgePowerBox.IsChecked ?? false;
        _settings.TargetPower = TargetPowerBox.IsChecked ?? false;
        _settings.TimerPlace = (TimerPlaceBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "Overlay";
        _settings.TimerPanel = _settings.TimerPlace == "Window";
        _settings.ShortcutBar = ShortcutBarBox.IsChecked ?? false;
        _settings.MechanicVoice = MechanicVoiceBox.IsChecked ?? true;
        _settings.BingoCell = BingoCellBox.IsChecked ?? true;
        if (MechanicVoiceKeyBox.SelectedIndex >= 0)
        {
            _settings.MechanicVoiceKey = MechanicVoice.Keys[MechanicVoiceKeyBox.SelectedIndex].Name;
        }
        _settings.HiddenShortcuts = ShortcutBoxes().Where(s => s.Box.IsChecked != true).Select(s => s.Tag).ToList();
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
        _settings.Aion2CharacterName = string.IsNullOrWhiteSpace(Aion2CharacterNameBox.Text) ? null : Aion2CharacterNameBox.Text.Trim();

        Saved?.Invoke();
        // What is saved now is what closing goes back to (OnClosing), and the map size is measured from here.
        _openedWith = (ThemeManager.Normalize(_settings.Theme), _settings.FontSize, OverlayOpacitySlider.Value, LocalizationManager.Instance.Language);
        _petMapSizeShown = PetMapSizeSlider.Value;
        FlashSaved();
        return true;
    }

    private void FlashSaved()
    {
        SaveButton.Content = LocalizationManager.Instance["Settings.SavedFlash"];
        _savedFlash?.Stop();
        _savedFlash = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
        _savedFlash.Tick += (_, _) =>
        {
            _savedFlash?.Stop();
            SaveButton.Content = LocalizationManager.Instance["Settings.Save"];
        };
        _savedFlash.Start();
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

    /// <summary>The windows also reached from the shortcut bar, opened from here too (Stacy, 2026-12-05: "pas besoin d'aller dans les raccourcis").</summary>
    public Action? OpenRecap { get; set; }
    public Action? OpenFieldBosses { get; set; }
    public Action? OpenRunDeaths { get; set; }
    private void OnOpenRecapClicked(object sender, RoutedEventArgs e) => OpenRecap?.Invoke();
    private void OnOpenFieldBossesClicked(object sender, RoutedEventArgs e) => OpenFieldBosses?.Invoke();
    public Action? OpenGroup { get; set; }
    public Action? OpenRankStats { get; set; }

    public Action? OpenCraft { get; set; }

    public Action? OpenMechanicNotes { get; set; }

    private void OnOpenMechanicNotesClicked(object sender, RoutedEventArgs e) => OpenMechanicNotes?.Invoke();

    private readonly List<DateTime> _versionClicks = new();

    /// <summary>Six clicks on the version within four seconds switch the hidden developer mode on or off (saved at once, the page shows or hides).</summary>
    private void OnVersionClicked(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        DateTime now = DateTime.UtcNow;
        _versionClicks.RemoveAll(t => now - t > TimeSpan.FromSeconds(4));
        _versionClicks.Add(now);
        if (_versionClicks.Count < 6)
        {
            return;
        }

        _versionClicks.Clear();
        MeterSettings onDisk = MeterSettings.Load();
        onDisk.DevMode = !onDisk.DevMode;
        onDisk.Save();
        _settings.DevMode = onDisk.DevMode;
        ShowDevMode(onDisk.DevMode);
        if (onDisk.DevMode)
        {
            NavDev.IsChecked = true;
        }
        else if (NavDev.IsChecked == true)
        {
            NavGeneral.IsChecked = true;
        }

        SidebarVersionText.Text = "Aion 2 Forge Meter " + AionDPS.Update.AppVersion.Text + (onDisk.DevMode ? "  · dev" : "");
        DevModeChanged?.Invoke();
    }

    /// <summary>Raised when the developer mode was switched (the main window applies the settings again).</summary>
    public Action? DevModeChanged { get; set; }

    private void ShowDevMode(bool on) => NavDev.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

    private void OnOpenCraftClicked(object sender, RoutedEventArgs e) => OpenCraft?.Invoke();

    /// <summary>The shortcut bar's icons and their box (the Tag the main window's icons carry).</summary>
    private (string Tag, CheckBox Box)[] ShortcutBoxes() =>
    [
        ("Pets", ShortcutPetsBox), ("FieldBosses", ShortcutFieldBossesBox), ("Recap", ShortcutRecapBox), ("Group", ShortcutGroupBox),
        ("RankStats", ShortcutRankStatsBox), ("Craft", ShortcutCraftBox), ("DummyTest", ShortcutDummyTestBox),
    ];
    private void OnOpenPetsClicked(object sender, RoutedEventArgs e) => NavPets.IsChecked = true; // the pets are a page of this window
    private void OnOpenGroupClicked(object sender, RoutedEventArgs e) => OpenGroup?.Invoke();
    private void OnOpenRankStatsClicked(object sender, RoutedEventArgs e) => OpenRankStats?.Invoke();

    /// <summary>"Arrange the screen" (set by MainWindow): the settings are saved first (a panel just switched on must be there to be placed),
    /// then every panel over the game unlocks over a grid until "Done".</summary>
    public Action? ArrangeScreen { get; set; }

    private void OnArrangeClicked(object sender, RoutedEventArgs e)
    {
        // the grid covers the screen: this window closes, like before
        if (SaveNow())
        {
            Close();
            ArrangeScreen?.Invoke();
        }
    }

    /// <summary>The file being recorded right now, if any.</summary>
    public Func<string?>? CurrentDiagnostic { get; set; }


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
    }

    /// <summary>The next MVP sound at the slider's volume, as the meter would play it.</summary>
    /// <summary>The chosen cube beep at the slider's volume.</summary>
    /// <summary>The Sounds tab's test: the cube's sound at the general volume as set on the slider, whatever was saved.</summary>
    private void OnSoundTestClicked(object sender, RoutedEventArgs e)
    {
        SoundMix.Master = MasterVolumeSlider.Value;
        CubeSound.Play((CubeSoundKindBox.SelectedItem as ComboBoxItem)?.Tag as string, 0.7);
    }

    private void OnCubeTestClicked(object sender, RoutedEventArgs e) =>
        CubeSound.Play((CubeSoundKindBox.SelectedItem as ComboBoxItem)?.Tag as string, CubeVolumeSlider.Value);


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
            UpdateNoticeWindow.ShowThen(version, () =>
            {
                try
                {
                    AionDPS.Update.UpdateService.ApplyAndRestart(update);
                }
                catch (Exception ex)
                {
                    UpdateStatusLine.Text = string.Format(loc["Settings.Update.Failed"], ex.Message);
                }
            });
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
        new[] { HotkeyOverlayBox, HotkeyResetBox, HotkeyModeBox, HotkeyPauseBox, HotkeyOpenSettingsBox, HotkeyToggleMapBox, HotkeyScopeBox, HotkeySideWindowsBox, HotkeyMuteBox, HotkeyRecapBox, HotkeyArrangeBox, HotkeyFieldBossesBox, HotkeyHistoryBox, HotkeyTimersBox, HotkeyOverlayBiggerBox, HotkeyOverlaySmallerBox, HotkeyTargetPowerBox, HotkeyCastBarBox };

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
        // the lock and the see-through now serve every panel over the game (cast bar, target, timers...), not the pet ones alone
        PetPanelsLockedBox.IsEnabled = true;
        PetPanelsOpacityRow.IsEnabled = true;
        _ = any;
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

    /// <summary>Set by the main window: repaints the overlay's background at this opacity (live preview).</summary>
    public Action<double>? PreviewOpacity { get; set; }

    /// <summary>Opens the draggable sample of the middle-of-the-screen alert (set by MainWindow).</summary>
    public Action? PlaceAlert { get; set; }

    private void OnSupportClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://ko-fi.com/stacyop") { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // no browser to open it with: nothing happens
        }
    }

    /// <summary>Stacy's Discord server (2026-12-05): feedback, bugs and ideas go there; his own name is no longer shown.</summary>
    public const string DiscordInvite = "https://discord.gg/U8YhfMZgC";

    private void OnJoinDiscordClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(DiscordInvite) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // no browser to open it with: nothing happens
        }
    }

    private void OnPlaceAlertClicked(object sender, RoutedEventArgs e) => PlaceAlert?.Invoke();

    private void PreviewLook()
    {
        string theme = (ThemeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? _openedWith.Theme;
        string size = (FontSizeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? _openedWith.FontSize;
        ThemeManager.Apply(Application.Current, theme, size);
        PreviewOpacity?.Invoke(OverlayOpacitySlider.Value); // the overlay's background is drawn from the theme's colours
    }

    private readonly Dictionary<string, TextBox> _classColorBoxes = new(StringComparer.Ordinal);
    private static readonly string[] SwatchPalette =
    {
        "#E05A5A", "#F08C3C", "#F4D03F", "#49DD32", "#2FBF8F", "#46B7E1", "#0171E8", "#8C8CF2",
        "#903DAD", "#F08CC4", "#FFFFFF", "#9AA8BC", "#5C6470", "#B5835A", "#E8C9A0", "#00D5C8",
    };

    /// <summary>One row per class: icon, name, a swatch (click: a palette) and the #RRGGBB code. Typing or picking
    /// shows at once on the bars (live preview); closing without Save puts the saved colours back.</summary>
    private void BuildClassColorRows(MeterSettings settings)
    {
        foreach (string className in ClassColors.Defaults.Keys)
        {
            string current = settings.ClassColors.TryGetValue(className, out string? saved) && ClassColors.TryParse(saved) is not null ? saved : ClassColors.Defaults[className];
            var box = new TextBox { Text = current.ToUpperInvariant(), Width = 90, MaxLength = 7, VerticalAlignment = VerticalAlignment.Center };
            var swatch = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 0, 10, 0), Cursor = System.Windows.Input.Cursors.Hand, BorderThickness = new Thickness(1), BorderBrush = System.Windows.Media.Brushes.Gray };
            var popupContent = new WrapPanel { Width = 8 * 30 };
            var popup = new System.Windows.Controls.Primitives.Popup { PlacementTarget = swatch, StaysOpen = false, AllowsTransparency = true, Child = new Border { Padding = new Thickness(6), CornerRadius = new CornerRadius(6), Background = System.Windows.Media.Brushes.Black, Child = popupContent } };
            foreach (string hex in SwatchPalette)
            {
                string pick = hex;
                var dot = new Border { Width = 24, Height = 24, Margin = new Thickness(3), CornerRadius = new CornerRadius(4), Cursor = System.Windows.Input.Cursors.Hand, Background = new System.Windows.Media.SolidColorBrush(ClassColors.TryParse(pick)!.Value) };
                dot.MouseLeftButtonUp += (_, _) => { box.Text = pick; popup.IsOpen = false; };
                popupContent.Children.Add(dot);
            }

            swatch.MouseLeftButtonUp += (_, _) => popup.IsOpen = true;
            box.TextChanged += (_, _) =>
            {
                if (ClassColors.TryParse(box.Text) is { } c)
                {
                    swatch.Background = new System.Windows.Media.SolidColorBrush(c);
                    PreviewClassColors();
                }
            };
            swatch.Background = new System.Windows.Media.SolidColorBrush(ClassColors.TryParse(current)!.Value);

            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            row.Children.Add(swatch);
            row.Children.Add(popup);
            row.Children.Add(box);
            DockPanel.SetDock(box, Dock.Right);
            row.Children.Add(new TextBlock { Text = AionDPS.Data.ClassCatalog.DisplayName(className, LocalizationManager.Instance.Language), VerticalAlignment = VerticalAlignment.Center, Foreground = (System.Windows.Media.Brush)FindResource("Brush.Body") });
            ClassColorsPanel.Children.Add(row);
            _classColorBoxes[className] = box;
        }
    }

    private void PreviewClassColors()
    {
        var map = new Dictionary<string, string>();
        foreach (var (name, box) in _classColorBoxes)
        {
            if (ClassColors.TryParse(box.Text) is { } c)
            {
                map[name] = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            }
        }

        ClassColors.Apply(map);
    }

    private void OnClassColorsResetClicked(object sender, RoutedEventArgs e)
    {
        foreach (var (name, box) in _classColorBoxes)
        {
            box.Text = ClassColors.Defaults[name];
        }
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
        {
            // What the preview changed since the last Save goes back (nothing when it was just saved).
            ThemeManager.Apply(Application.Current, _openedWith.Theme, _openedWith.FontSize);
            ClassColors.Apply(_settings.ClassColors);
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
