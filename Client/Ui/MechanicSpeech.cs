using System.IO;

namespace AionDPS.Ui;

/// <summary>
/// Says a boss mechanic aloud (Stacy, 2026-12-17: the cast bar's mechanics, also spoken). Each mechanic was recorded once with a neural
/// voice (assets/sounds/mechanics/LANG/KEY.mp3, Rémy multilingue in French so the English words sound English; no internet needed in the
/// fight). A text without a recording stays silent: the Windows voice it used to fall back to was removed (Stacy, 2026-12-19: « horrible »).
/// A newer mechanic cuts the one still being said.
/// </summary>
public static class MechanicSpeech
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "assets", "sounds", "mechanics");
    private static Dictionary<string, string>? _files;
    private static string? _filesLanguage;
    private static System.Windows.Media.MediaPlayer? _player;

    public static void Say(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            if (FileFor(text, LocalizationManager.Instance.Language) is string file)
            {
                _player ??= new System.Windows.Media.MediaPlayer();
                _player.Stop();
                _player.Open(new Uri(file));
                _player.Volume = 1.0;
                _player.Play();
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // the recording could not play: the bar keeps working, silent
        }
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
}
