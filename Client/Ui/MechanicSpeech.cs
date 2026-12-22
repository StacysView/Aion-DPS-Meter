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

    /// <summary>Accent of the French voice ("" = France, else a folder "fr-xx": MeterSettings.MechanicAccent). A missing folder falls back to France.</summary>
    public static string Accent { get; set; } = "";

    /// <summary>Set by the self-test: receives what would be said, and nothing is played.</summary>
    internal static Action<string>? Instead { get; set; }

    public static void Say(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (Instead is { } instead)
        {
            instead(text);
            return;
        }

        try
        {
            if (FileFor(text, LocalizationManager.Instance.Language) is string file)
            {
                _player ??= NewPlayer();
                _player.Stop();
                _player.Open(new Uri(file));
                _player.Volume = 1.0;
                _player.Play();
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Failed(e); // the recording could not play: the bar keeps working, silent
        }
    }

    /// <summary>A sample of an accent, without choosing it.</summary>
    public static void Sample(string accent)
    {
        string chosen = Accent;
        Accent = accent;
        try
        {
            Say(LocalizationManager.Instance["Combat.Mechanic.LudraDodge"]);
        }
        finally
        {
            Accent = chosen;
        }
    }

    /// <summary>A sound Windows refuses (no media components, a sound device gone) fails later, on the player's own event.</summary>
    private static System.Windows.Media.MediaPlayer NewPlayer()
    {
        var player = new System.Windows.Media.MediaPlayer();
        player.MediaFailed += (_, e) => Failed(e.ErrorException);
        return player;
    }

    /// <summary>Written to pvp.log like the cube's sounds, for the diagnostic; the next mechanic starts with a fresh player.</summary>
    private static void Failed(Exception? error)
    {
        _player = null;
        try
        {
            File.AppendAllText(Path.Combine(AppDataFolder.Path, "pvp.log"), $"{DateTime.Now:HH:mm:ss.f} VOIX EN ÉCHEC {error?.GetType().Name}: {error?.Message}{Environment.NewLine}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>The recording of the mechanic shown as <paramref name="text"/> in this language (the file name is the mechanic's key).</summary>
    private static string? FileFor(string text, string language)
    {
        string folder = FolderFor(language, Accent);
        if (_files is null || _filesLanguage != folder)
        {
            _filesLanguage = folder;
            _files = new Dictionary<string, string>(StringComparer.Ordinal);
            string dir = Path.Combine(Folder, folder);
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

    /// <summary>The recordings' folder: the accent's in French when it exists, else the language's, else English.</summary>
    public static string FolderFor(string language, string accent, string? root = null)
    {
        root ??= Folder;
        if (language == "fr" && accent.StartsWith("fr-", StringComparison.Ordinal) && Directory.Exists(Path.Combine(root, accent)))
        {
            return accent;
        }

        return Directory.Exists(Path.Combine(root, language)) ? language : "en";
    }
}
