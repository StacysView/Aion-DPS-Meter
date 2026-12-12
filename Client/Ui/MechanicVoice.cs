using System.IO;
using System.Runtime.InteropServices;
using System.Speech.Recognition;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AionDPS.Aion2;

namespace AionDPS.Ui;

/// <summary>One mechanic named aloud: what was said, when, and the boss windup it goes with (the one running, else the last one started).</summary>
public sealed class MechanicNote
{
    public DateTime At { get; set; }

    /// <summary>The name, as heard and then corrected in the list.</summary>
    public string Text { get; set; } = "";

    /// <summary>What the recognizer heard first (kept when the text is corrected).</summary>
    public string Heard { get; set; } = "";

    public int? BossNpc { get; set; }

    public string? BossName { get; set; }

    public int? Skill { get; set; }

    public string? SkillName { get; set; }

    /// <summary>Seconds between the start of that windup and the key press (negative: the windup began before).</summary>
    public double? Offset { get; set; }

    /// <summary>The boss windups of the 15 s before the press, oldest first (to tell afterwards which one it really was).</summary>
    public List<int> Recent { get; set; } = new();

    /// <summary>The words as they were said (a .wav next to the list), to listen again when the recognizer misheard.</summary>
    public string? Audio { get; set; }
}

/// <summary>The named mechanics, kept in mechanic-notes.json (and their sound in mechanic-notes\) of the meter's data folder.</summary>
public static class MechanicNotes
{
    private static readonly object Gate = new();
    private static List<MechanicNote>? _notes;

    public static string FilePath => Path.Combine(AppDataFolder.Path, "mechanic-notes.json");

    public static string AudioFolder => Path.Combine(AppDataFolder.Path, "mechanic-notes");

    public static event Action? Changed;

    public static List<MechanicNote> All()
    {
        lock (Gate)
        {
            return Load().ToList();
        }
    }

    public static void Add(MechanicNote note)
    {
        lock (Gate)
        {
            Load().Add(note);
            Save();
        }

        Changed?.Invoke();
    }

    public static void Remove(MechanicNote note)
    {
        lock (Gate)
        {
            Load().Remove(note);
            Save();
        }

        Changed?.Invoke();
    }

    public static void Touch()
    {
        lock (Gate)
        {
            Save();
        }
    }

    private static List<MechanicNote> Load()
    {
        if (_notes is not null)
        {
            return _notes;
        }

        try
        {
            if (File.Exists(FilePath))
            {
                _notes = JsonSerializer.Deserialize<List<MechanicNote>>(File.ReadAllText(FilePath));
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }

        return _notes ??= new();
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(_notes ?? new(), new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>
/// The hidden developer mode's mechanic naming (Stacy, 2026-12-12: « touche + je parle »): while a key is held, the Windows speech recognizer of this PC
/// (French, offline) writes down what is said; on release the words become a note tied to the boss windup of that moment, saved with their sound so a
/// misheard word can be heard again and corrected in <see cref="MechanicNotesWindow"/>. The key is read, not taken: it still reaches the game. A small
/// card in the middle of the top of the screen says « J'écoute… », then what was heard. Like the panels, nothing here may end the meter.
/// </summary>
public sealed class MechanicVoice : IDisposable
{
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    /// <summary>The keys offered (Settings name, label, virtual key): the mouse side buttons first, they rarely do anything in the game.</summary>
    public static readonly (string Name, string Label, int Vk)[] Keys =
    {
        ("XButton1", "Souris : bouton arrière (4)", 0x05), ("XButton2", "Souris : bouton avant (5)", 0x06),
        ("F10", "F10", 0x79), ("F11", "F11", 0x7A), ("F12", "F12", 0x7B), ("Scroll", "Arrêt défil.", 0x91), ("Pause", "Pause", 0x13),
        ("Insert", "Inser", 0x2D), ("CapsLock", "Verr. maj", 0x14),
    };

    private const int MaxRecent = 30;
    private readonly Func<Aion2EntityDirectory?> _entities;
    private readonly DispatcherTimer _poll;
    private readonly List<CastNotice> _windups = new();
    private readonly List<string> _parts = new();
    private Aion2EntityDirectory? _watched;
    private SpeechRecognitionEngine? _engine;
    private MechanicVoicePanel? _panel;
    private int _vk = 0x05;
    private bool _down, _listening, _broken;
    private MechanicNote? _pending;
    private byte[]? _audio;

    public MechanicVoice(Func<Aion2EntityDirectory?> entities)
    {
        _entities = entities;
        _poll = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
        _poll.Tick += (_, _) => Poll();
    }

    public string? Error { get; private set; }

    public void Apply(MeterSettings settings)
    {
        _vk = Keys.FirstOrDefault(k => k.Name == settings.MechanicVoiceKey).Vk is int vk and > 0 ? vk : 0x05;
        if (settings.DevMode && settings.MechanicVoice)
        {
            _poll.Start();
        }
        else
        {
            _poll.Stop();
        }
    }

    private void Poll()
    {
        try
        {
            Watch(_entities());
            bool down = (GetAsyncKeyState(_vk) & 0x8000) != 0;
            if (down == _down)
            {
                return;
            }

            _down = down;
            if (down)
            {
                Begin();
            }
            else
            {
                End();
            }
        }
        catch (Exception e)
        {
            Error = e.Message;
            System.Diagnostics.Trace.WriteLine("[mechanic voice] " + e.GetType().Name + ": " + e.Message);
        }
    }

    /// <summary>Keeps the last boss windups of the directory in use (a new source brings a new directory).</summary>
    private void Watch(Aion2EntityDirectory? dir)
    {
        if (ReferenceEquals(dir, _watched))
        {
            return;
        }

        if (_watched is not null)
        {
            _watched.Casts.Windup -= OnWindup;
        }

        _watched = dir;
        lock (_windups)
        {
            _windups.Clear();
        }

        if (dir is not null)
        {
            dir.Casts.Windup += OnWindup;
        }
    }

    private void OnWindup(CastNotice cast)
    {
        lock (_windups)
        {
            _windups.Add(cast);
            if (_windups.Count > MaxRecent)
            {
                _windups.RemoveAt(0);
            }
        }
    }

    private void Begin()
    {
        if (_listening || _broken)
        {
            return;
        }

        if (_engine is null && !StartEngine())
        {
            Show(LocalizationManager.Instance["Dev.Voice.NoMic"] + " " + Error, 5);
            return;
        }

        _pending = Context(DateTime.Now);
        _parts.Clear();
        _audio = null;
        _listening = true;
        Show(LocalizationManager.Instance["Dev.Voice.Listening"], 0);
        _engine!.RecognizeAsync(RecognizeMode.Multiple);
    }

    private void End()
    {
        if (_listening && _engine is not null)
        {
            _engine.RecognizeAsyncStop(); // finishes the words being said, then RecognizeCompleted
        }
    }

    private bool StartEngine()
    {
        try
        {
            var installed = SpeechRecognitionEngine.InstalledRecognizers();
            RecognizerInfo? info = installed.FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == "fr") ?? installed.FirstOrDefault();
            if (info is null)
            {
                Error = "no speech recognizer installed";
                return false;
            }

            var engine = new SpeechRecognitionEngine(info);
            engine.LoadGrammar(new DictationGrammar { Name = "dictation" });
            engine.SetInputToDefaultAudioDevice();
            engine.SpeechRecognized += (_, e) => Heard(e.Result, sure: true);
            engine.SpeechRecognitionRejected += (_, e) => Heard(e.Result, sure: false);
            engine.RecognizeCompleted += (_, _) => Application.Current?.Dispatcher.BeginInvoke(Finish);
            _engine = engine;
            Error = null;
            return true;
        }
        catch (Exception e)
        {
            // COM underneath: no device, microphone access off for desktop apps... never a reason for the meter to stop
            Error = e.Message;
            _broken = true;
            return false;
        }
    }

    /// <summary>A phrase heard (on the recognizer's thread): its words, and the sound of the first one.</summary>
    private void Heard(RecognitionResult? result, bool sure)
    {
        if (result is null || string.IsNullOrWhiteSpace(result.Text) || (!sure && result.Confidence < 0.1f))
        {
            return;
        }

        lock (_parts)
        {
            _parts.Add(sure ? result.Text : result.Text + " (?)");
            if (_audio is null && result.Audio is { } audio)
            {
                using var stream = new MemoryStream();
                audio.WriteToWaveStream(stream);
                _audio = stream.ToArray();
            }
        }
    }

    private void Finish()
    {
        _listening = false;
        MechanicNote? note = _pending;
        _pending = null;
        string text;
        lock (_parts)
        {
            text = string.Join(" ", _parts).Trim();
        }

        if (note is null)
        {
            return;
        }

        if (text.Length == 0)
        {
            Show(LocalizationManager.Instance["Dev.Voice.NothingHeard"], 2.5);
            return;
        }

        note.Text = note.Heard = text;
        if (_audio is { Length: > 0 } audio)
        {
            try
            {
                Directory.CreateDirectory(MechanicNotes.AudioFolder);
                string file = Path.Combine(MechanicNotes.AudioFolder, note.At.ToString("yyyy-MM-dd_HH-mm-ss-fff") + ".wav");
                File.WriteAllBytes(file, audio);
                note.Audio = file;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        MechanicNotes.Add(note);
        if (_entities() is { } dir && ReferenceEquals(dir, _watched))
        {
            // in the capture file too, when one is recorded
            (Application.Current?.MainWindow as MainWindow)?.WriteCaptureMarker(note.At, "voice: " + text + (note.Skill is int s ? $" -> {s}" : ""));
        }

        Show($"« {text} »" + (note.SkillName is { } skill ? "  →  " + skill : "  →  " + LocalizationManager.Instance["Dev.Voice.NoCast"]), 3.5);
    }

    /// <summary>The boss windup that goes with a press: the latest one started before it (or just after), and the windups of the 15 s before.</summary>
    private MechanicNote Context(DateTime now)
    {
        var note = new MechanicNote { At = now };
        Aion2EntityDirectory? dir = _watched;
        if (dir is null)
        {
            return note;
        }

        List<CastNotice> windups;
        lock (_windups)
        {
            windups = _windups.Where(c => c.Start >= now.AddSeconds(-15) && c.Start <= now.AddSeconds(1) && !dir.IsKnownPlayer(c.Actor) && BossCastBarData.IsBoss(dir, c.Actor)).ToList();
        }

        note.Recent = windups.Select(c => c.SkillId).ToList();
        CastNotice? chosen = windups.Where(c => c.Start <= now.AddSeconds(0.5)).Select(c => (CastNotice?)c).LastOrDefault();
        if (chosen is { } cast)
        {
            string language = LocalizationManager.Instance.Language;
            note.Skill = cast.SkillId;
            note.SkillName = BossCastBarData.SkillText(cast.SkillId, out _) + $" ({cast.SkillId})";
            note.BossNpc = dir.BossNpcIdOf(cast.Actor) ?? dir.NpcIdOf(cast.Actor);
            note.BossName = BossCastBarData.NameOf(dir, cast.Actor, language);
            note.Offset = Math.Round((cast.Start - now).TotalSeconds, 1);
        }

        return note;
    }

    private void Show(string text, double seconds)
    {
        _panel ??= new MechanicVoicePanel();
        _panel.Say(text, seconds);
    }

    public void Dispose()
    {
        _poll.Stop();
        Watch(null);
        try
        {
            _engine?.RecognizeAsyncCancel();
            _engine?.Dispose();
        }
        catch (Exception)
        {
        }

        _engine = null;
        _panel?.Close();
        _panel = null;
    }
}

/// <summary>The small card at the top of the screen while a mechanic is named: « J'écoute… », then what was heard.</summary>
public sealed class MechanicVoicePanel : PetPanelWindow
{
    private readonly TextBlock _text = new() { Foreground = Brushes.White, FontSize = 14, FontWeight = FontWeights.SemiBold, MaxWidth = 520, TextWrapping = TextWrapping.Wrap };
    private readonly DispatcherTimer _hide = new();

    public MechanicVoicePanel() : base("Aion DPS - mechanic")
    {
        FramePadding = new Thickness(14, 7, 14, 8);
        Body = _text;
        _hide.Tick += (_, _) =>
        {
            _hide.Stop();
            Hide();
        };
    }

    public void Say(string text, double seconds)
    {
        _text.Text = "🎙  " + text;
        SetBackgroundOpacity(0.92);
        if (!IsVisible)
        {
            Show();
        }

        UpdateLayout();
        Rect area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - ActualWidth) / 2;
        Top = area.Top + area.Height * 0.12;
        KeepOnTop();
        _hide.Stop();
        if (seconds > 0)
        {
            _hide.Interval = TimeSpan.FromSeconds(seconds);
            _hide.Start();
        }
    }

    protected override void SavePlace(double left, double top)
    {
    }

    protected override void ResizeBy(double dx, double dy)
    {
    }

    protected override void SaveSize()
    {
    }

    protected override Point DefaultPlace(Rect workArea) => new(workArea.Left + workArea.Width / 2 - 120, workArea.Top + workArea.Height * 0.12);
}
