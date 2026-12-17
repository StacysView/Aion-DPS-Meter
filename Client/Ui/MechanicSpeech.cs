using System.IO;
using System.Speech.Synthesis;

namespace AionDPS.Ui;

/// <summary>
/// Says a boss mechanic aloud (Stacy, 2026-12-17: the cast bar's mechanics, also spoken). Each mechanic was recorded once with a neural
/// voice (assets/sounds/mechanics/LANG/KEY.mp3, Rémy multilingue in French so the English words sound English; no internet needed in the
/// fight); a text without a recording falls back to the Windows voice. A newer mechanic cuts the one still being said.
/// </summary>
public static class MechanicSpeech
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "assets", "sounds", "mechanics");
    private static Dictionary<string, string>? _files;
    private static string? _filesLanguage;
    private static System.Windows.Media.MediaPlayer? _player;
    private static SpeechSynthesizer? _voice;
    private static bool _voiceBroken;

    public static void Say(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        string language = LocalizationManager.Instance.Language;
        try
        {
            if (FileFor(text, language) is string file)
            {
                _voice?.SpeakAsyncCancelAll();
                _player ??= new System.Windows.Media.MediaPlayer();
                _player.Stop();
                _player.Open(new Uri(file));
                _player.Volume = 1.0;
                _player.Play();
                return;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // the recording could not play: the Windows voice says it
        }

        SayWithWindows(text, language);
    }

    /// <summary>The recording of the mechanic shown as <paramref name="text"/> in this language (the file name is the mechanic's key).</summary>
    private static string? FileFor(string text, string language)
    {
        if (_files is null || _filesLanguage != language)
        {
            _filesLanguage = language;
            _files = new Dictionary<string, string>(StringComparer.Ordinal);
            string dir = Path.Combine(Folder, Directory.Exists(Path.Combine(Folder, language)) ? language : "en");
            if (Directory.Exists(dir))
            {
                foreach (string mp3 in Directory.GetFiles(dir, "*.mp3"))
                {
                    _files.TryAdd(LocalizationManager.Instance["Combat.Mechanic." + Path.GetFileNameWithoutExtension(mp3)], mp3);
                }
            }
        }

        return _files.GetValueOrDefault(text);
    }

    private static void SayWithWindows(string text, string language)
    {
        if (_voiceBroken)
        {
            return;
        }

        try
        {
            if (_voice is null)
            {
                _voice = new SpeechSynthesizer();
                _voice.SetOutputToDefaultAudioDevice();
                _voice.Rate = 2;
                InstalledVoice? match = _voice.GetInstalledVoices()
                    .FirstOrDefault(v => v.Enabled && v.VoiceInfo.Culture.TwoLetterISOLanguageName.Equals(language, StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                {
                    _voice.SelectVoice(match.VoiceInfo.Name);
                }
            }

            _player?.Stop();
            _voice.SpeakAsyncCancelAll();
            _voice.SpeakAsync(text.Replace("/", ", "));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _voiceBroken = true; // no speech engine on this PC: the bar keeps working, silent
        }
    }
}
