using System.IO;
using AionDPS.Ui;
using AionDPS.Update;

namespace AionDPS;

/// <summary>What stopped the meter, kept in crash.log of the data folder (past 500 KB it starts over); the player
/// reads a short sentence in the meter's language instead of the technical text.</summary>
public static class CrashLog
{
    /// <summary>Writes the error; the file's path, or null when it could not be written.</summary>
    public static string? Write(Exception? error, string? folder = null)
    {
        try
        {
            string path = Path.Combine(folder ?? AppDataFolder.Path, "crash.log");
            if (File.Exists(path) && new FileInfo(path).Length > 500_000)
            {
                File.Delete(path);
            }

            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {AppVersion.Text}{Environment.NewLine}{error}{Environment.NewLine}{Environment.NewLine}");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static string Message(string? path)
    {
        string text = "Aion DPS Meter had to stop because of an error. Start it again.";
        try
        {
            if (LocalizationManager.Instance["Crash.Text"] is { Length: > 0 } own && own != "Crash.Text")
            {
                text = own;
            }
        }
        catch (Exception)
        {
            // the texts themselves may be what failed
        }

        return path is null ? text : text + Environment.NewLine + Environment.NewLine + path;
    }
}
