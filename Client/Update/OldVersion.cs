using System.IO;

namespace AionDPS.Update;

/// <summary>
/// The version an update has just replaced (Stacy, 2026-12-21: « le meter met quand même pas mal de temps à se mettre à jour »). Velopack's updater
/// deletes it file by file BEFORE it opens the meter again: 14 to 33 s of the 24 to 50 s without a meter, in the update log of 1.1.153 to 1.1.162
/// (some 3300 files). Just before that, it runs the new version with --veloapp-updated (<see cref="SetAside"/>): the old folder is moved out of its
/// way there, one instant rename, so there is nothing left to wait for; the meter deletes it itself once it is open (<see cref="DeleteLater"/>).
/// By then the new version is in place, so nothing here can harm the update: when the move fails, the updater deletes the folder as before.
/// </summary>
public static class OldVersion
{
    private const string Prefix = "old-version-";

    /// <summary>The updater's working folder, next to "current" (Velopack 1.2.0, get_temp_dir_rand16).</summary>
    private static string TempOf(string root) => Path.Combine(root, "packages", "VelopackTemp");

    /// <summary>The install's root when <paramref name="baseDirectory"/> is an installed "current" folder, else null (a build run from source).</summary>
    public static string? RootOf(string baseDirectory)
    {
        var current = new DirectoryInfo(baseDirectory.TrimEnd('\\', '/'));
        return current.Name.Equals("current", StringComparison.OrdinalIgnoreCase) && current.Parent is { } root && File.Exists(Path.Combine(root.FullName, "Update.exe"))
            ? root.FullName
            : null;
    }

    /// <summary>In the updater's hook: moves the replaced version out of the folder it is about to empty. Returns how many folders were moved.</summary>
    public static int SetAside(string baseDirectory)
    {
        int moved = 0;
        try
        {
            if (RootOf(baseDirectory) is not { } root || !Directory.Exists(TempOf(root)))
            {
                return 0;
            }

            foreach (string folder in Directory.GetDirectories(TempOf(root), "tmp_*"))
            {
                // only a whole version of the meter, never another thing the updater keeps there
                if (File.Exists(Path.Combine(folder, "Aion DPS.exe")) && File.Exists(Path.Combine(folder, "sq.version")))
                {
                    Directory.Move(folder, Path.Combine(root, Prefix + Guid.NewGuid().ToString("N")));
                    moved++;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            // the updater deletes it itself, as it always did
        }

        return moved;
    }

    /// <summary>Deletes the versions set aside, half a minute after the start and behind everything else on the PC.</summary>
    public static void DeleteLater(string baseDirectory)
    {
        var thread = new Thread(() =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(30));
            Delete(baseDirectory);
        })
        { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "Old version" };
        thread.Start();
    }

    /// <summary>What could not be deleted (the meter closed meanwhile, a file held) goes at the next start.</summary>
    public static void Delete(string baseDirectory)
    {
        try
        {
            if (RootOf(baseDirectory) is not { } root)
            {
                return;
            }

            foreach (string folder in Directory.GetDirectories(root, Prefix + "*"))
            {
                try
                {
                    Directory.Delete(folder, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
        }
    }
}
