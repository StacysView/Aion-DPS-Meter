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

    /// <summary>How sure the recognizer was (0 to 1).</summary>
    public double? Confidence { get; set; }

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
/// The words the recognizer listens for (Stacy, 2026-12-13: the free dictation of Windows heard « tziganes » for Zikel, « contenir varie » for vague):
/// a mechanic, then maybe a direction and a delay (« vague de droite à gauche », « croix dans trois secondes »). With so few words to choose from the
/// recognizer is far surer, and anything else said (talk on voice chat) does not match. A word missing here is simply not heard: add it to <see cref="Mechanics"/>.
/// </summary>
public static class MechanicVocabulary
{
    public static readonly string[] Mechanics =
    {
        "croix", "vague", "vagues", "pizza", "attaque en pizza", "orbes", "orbe", "boule", "boules", "bingo", "shugo",
        "sortir", "sortir de la zone", "sortez", "il faut sortir", "ok pour sortir", "safe", "météores", "météore", "météo",
        "zikel", "crachat", "crachat de feu", "esquive", "esquive parfaite", "boss au nord", "au nord", "nord", "cercle",
        "embruns", "tornade", "tornades", "draupnir", "couleur", "couleurs", "flaque", "bombe", "grab", "ne pas regarder", "adds", "stack", "dispersez",
        // Transcendance saison 2 (Stacy, 2026-12-16 : « ce que j'ai déjà dit ») ; « chaînes », « laser » et « faux » retirés : ces mécaniques
        // n'existent pas, la reconnaissance les entendait à tort
        "spin", "tourbillon", "tourniquet", "tourniquet mauve", "draupnir bleu", "draupnir mauve", "double draupnir", "double vague", "vague mauve",
        "donut", "mur", "diamant", "dodge", "mauve", "zones mauves", "bulle", "bulle ciblée", "saute", "bumper",
        "esquive", "intérieur extérieur", "intérieur", "extérieur", "cinq draupnir", "5 draupnir", "double attaque linéaire", "attaque linéaire", "âme", "âmes", "tourniquet âme", "inversé", "tourniquet puis inversé",
        // Nid du Dramata Mort (Stacy, 2026-12-23) : ses mots, donnés avant le donjon ; sans eux, « blade » devenait « boule à gauche »
        "lien", "link", "lien puis bulle", "lien plus bulle", "bubble", "blade", "lame", "lames", "pilier", "poteau", "blade pilier", "va au pilier", "pilier poison",
        "crachat devant", "gros crachat devant", "souffle", "pluie de poison", "poison", "œuf", "œufs", "spawn des adds", "spawn maintenant", "petits monstres", "gros monstres",
        "coup de queue", "combo", "double charge", "charge", "triple slam", "va au cac", "puis cac",
    };

    public static readonly string[] Prefixes = { "le", "la", "les", "un", "une", "premier", "première", "deuxième", "second", "troisième", "dernier", "attention" };

    public static readonly string[] Directions = { "droite", "gauche", "de droite à gauche", "de gauche à droite", "devant", "derrière", "à droite", "à gauche" };

    public static readonly string[] Numbers = { "une", "deux", "trois", "quatre", "cinq", "six", "sept", "huit", "neuf", "dix" };

    /// <summary>The phrase as it is written down: without the article the recognizer often adds on its own (« le croix »), « secondes » in the plural.</summary>
    public static string Clean(string heard)
    {
        var words = heard.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 1 && words[0] is "le" or "la" or "les" or "un" or "une")
        {
            words.RemoveAt(0);
        }

        for (int i = 1; i < words.Count; i++)
        {
            if (words[i] == "seconde" && words[i - 1] != "une")
            {
                words[i] = "secondes";
            }
        }

        return string.Join(' ', words);
    }

    /// <summary>« [le] croix [de droite à gauche] [dans trois secondes] », or the delay first: « dans trois secondes croix ».</summary>
    public static System.Speech.Recognition.Grammar Build(System.Globalization.CultureInfo culture)
    {
        GrammarBuilder Words(IEnumerable<string> words) => new(new Choices(words.ToArray())) { Culture = culture };
        var delay = new GrammarBuilder("dans") { Culture = culture };
        delay.Append(Words(Numbers));
        delay.Append(Words(new[] { "seconde", "secondes" }));

        var mechanicFirst = new GrammarBuilder { Culture = culture };
        mechanicFirst.Append(Words(Prefixes), 0, 1);
        mechanicFirst.Append(Words(Mechanics));
        mechanicFirst.Append(Words(Directions), 0, 1);
        mechanicFirst.Append(delay, 0, 1);

        var delayFirst = new GrammarBuilder { Culture = culture };
        delayFirst.Append(delay);
        delayFirst.Append(Words(Prefixes), 0, 1);
        delayFirst.Append(Words(Mechanics));
        delayFirst.Append(Words(Directions), 0, 1);

        var phrase = new GrammarBuilder(new Choices(mechanicFirst, delayFirst)) { Culture = culture };
        return new System.Speech.Recognition.Grammar(phrase) { Name = "mechanics" };
    }
}

/// <summary>
/// The hidden developer mode's mechanic naming (Stacy, 2026-12-12: « touche + je parle »): while a key is held, the Windows speech recognizer of this PC
/// (French, offline) writes down what is said; on release the words become a note tied to the boss windup of that moment, saved with their sound so a
/// misheard word can be heard again and corrected in <see cref="MechanicNotesWindow"/>. Since 2026-12-13 it also listens on its own while a boss
/// is winding up attacks (no key: « si je pouvais ne pas appuyer »), for the words of <see cref="MechanicVocabulary"/> only; each phrase is a note of its own. The key is read, not taken: it still reaches the game. A small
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

    /// <summary>Listening on its own lasts this long after the last boss windup.</summary>
    private static readonly TimeSpan FightFor = TimeSpan.FromSeconds(60);

    /// <summary>Without the key, a phrase the recognizer is less sure of than this is dropped (voice chat, noise).</summary>
    private const float AutoConfidence = 0.5f;
    private readonly Func<Aion2EntityDirectory?> _entities;
    private readonly DispatcherTimer _poll;
    private readonly List<CastNotice> _windups = new();
    private Aion2EntityDirectory? _watched;
    private SpeechRecognitionEngine? _engine;
    private MechanicVoicePanel? _panel;
    private int _vk = 0x05;
    private bool _down, _listening, _broken;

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
            _ = MechanicWhisper.PrepareAsync(); // the precise recognizer: fetched once, then loaded
        }
        else
        {
            _poll.Stop();
            if (_listening)
            {
                _engine?.RecognizeAsyncStop();
            }
        }
    }

    private void Poll()
    {
        try
        {
            Watch(_entities());
            bool down = (GetAsyncKeyState(_vk) & 0x8000) != 0;
            if (down && !_down)
            {
                Show(LocalizationManager.Instance["Dev.Voice.Listening"], 0);
            }
            else if (!down && _down)
            {
                Show(LocalizationManager.Instance["Dev.Voice.Listening"], 1.5);
            }

            _down = down;
            bool wanted = down || InBossFight(DateTime.Now);
            if (wanted && !_listening)
            {
                Begin(down);
            }
            else if (!wanted && _listening)
            {
                _engine?.RecognizeAsyncStop();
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

    /// <summary>A boss wound up an attack in the last minute (the windups kept are the directory's in use).</summary>
    private bool InBossFight(DateTime now)
    {
        Aion2EntityDirectory? dir = _watched;
        if (dir is null)
        {
            return false;
        }

        lock (_windups)
        {
            return _windups.Any(c => c.Start >= now - FightFor && !dir.IsKnownPlayer(c.Actor) && BossCastBarData.IsBoss(dir, c.Actor));
        }
    }

    private void Begin(bool byKey)
    {
        if (_broken)
        {
            return;
        }

        if (_engine is null && !StartEngine())
        {
            if (byKey)
            {
                Show(LocalizationManager.Instance["Dev.Voice.NoMic"] + " " + Error, 5);
            }

            return;
        }

        _listening = true;
        _engine!.RecognizeAsync(RecognizeMode.Multiple);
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
            engine.LoadGrammar(MechanicVocabulary.Build(info.Culture));
            engine.SetInputToDefaultAudioDevice();
            engine.SpeechRecognized += (_, e) => Heard(e.Result, rejected: false);
            engine.SpeechRecognitionRejected += (_, e) => Heard(e.Result, rejected: true);
            engine.RecognizeCompleted += (_, _) => Application.Current?.Dispatcher.BeginInvoke(() => _listening = false);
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

    /// <summary>A phrase of the word list heard (on the recognizer's thread): a note of its own, tied to the boss windup of the moment it began.</summary>
    private void Heard(RecognitionResult? result, bool rejected)
    {
        if (result is null)
        {
            return;
        }

        bool byKey = _down;
        // a word of the list heard surely is kept as it is (Whisper hears « non » for a lone « nord »); anything else goes to Whisper
        bool known = !rejected && result.Grammar?.Name == "mechanics" && result.Confidence >= AutoConfidence;
        bool whisper = !known && MechanicWhisper.Ready && result.Audio is { Duration.TotalSeconds: >= 0.3 and <= 12 };
        if (!whisper)
        {
            // without Whisper: the word list only, and on its own only what it is sure of
            if (rejected || result.Grammar?.Name != "mechanics" || string.IsNullOrWhiteSpace(result.Text) || (!byKey && result.Confidence < AutoConfidence))
            {
                return;
            }
        }

        DateTime began = DateTime.Now - (result.Audio?.Duration ?? TimeSpan.Zero);
        byte[]? audio = null;
        if (result.Audio is { } sound)
        {
            using var stream = new MemoryStream();
            sound.WriteToWaveStream(stream);
            audio = stream.ToArray();
        }

        string text = result.Text.Trim();
        float confidence = result.Confidence;
        if (!whisper || audio is null)
        {
            Application.Current?.Dispatcher.BeginInvoke(() => Note(text, confidence, began, audio));
            return;
        }

        // Whisper writes the phrase down (any word); a long sentence is talk on voice chat, not a mechanic
        _ = Task.Run(async () =>
        {
            string? precise = await MechanicWhisper.TranscribeAsync(audio);
            if (precise is null || precise.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > MaxWords
                || Fillers.Contains(precise.Trim().Trim('.', '!', '?', ',', ' ').ToLowerInvariant()))
            {
                return;
            }

            Application.Current?.Dispatcher.BeginInvoke(() => Note(precise, confidence, began, audio, heard: text));
        });
    }

    /// <summary>A phrase longer than this (Whisper) is not a mechanic's name: talk with the group.</summary>
    private const int MaxWords = 10;

    /// <summary>Words said to the group all the time, never a mechanic.</summary>
    private static readonly HashSet<string> Fillers = ["oui", "ouais", "non", "ok", "okay", "vas-y", "attends", "allez", "go", "hein", "euh", "bon", "voilà", "d'accord", "mais", "quoi", "putain", "merde", "gg"];

    private void Note(string text, float confidence, DateTime began, byte[]? audio, string? heard = null)
    {
        try
        {
            MechanicNote note = Context(began);
            note.Heard = heard ?? text;
            note.Text = heard is null ? MechanicVocabulary.Clean(text) : text.Trim().TrimEnd('.');
            note.Confidence = Math.Round(confidence, 2);
            if (audio is { Length: > 0 })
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
                (Application.Current?.MainWindow as MainWindow)?.WriteCaptureMarker(note.At, "voice: " + note.Text + (note.Skill is int s ? $" -> {s}" : ""));
            }

            Show($"« {note.Text} »" + (note.SkillName is { } skill ? "  →  " + skill : "  →  " + LocalizationManager.Instance["Dev.Voice.NoCast"]), 3.5);
        }
        catch (Exception e)
        {
            Error = e.Message;
        }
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
