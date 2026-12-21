using System.IO;
using AionDPS.Update;

namespace AionDPS.Combat;

/// <summary>An update's replaced version: moved out of the updater's folder, then deleted; nothing else touched, nothing at all for a build run from source.</summary>
internal static class SelfCheckOldVersion
{
    public static bool Run()
    {
        string root = Path.Combine(Path.GetTempPath(), $"aion-old-version-{Guid.NewGuid():N}");
        string current = Path.Combine(root, "current"), temp = Path.Combine(root, "packages", "VelopackTemp");
        bool ok;
        try
        {
            void Version(string folder)
            {
                Directory.CreateDirectory(Path.Combine(folder, "assets"));
                File.WriteAllText(Path.Combine(folder, "Aion DPS.exe"), "x");
                File.WriteAllText(Path.Combine(folder, "sq.version"), "x");
                File.WriteAllText(Path.Combine(folder, "assets", "a.webp"), "x");
            }

            Version(current);
            Version(Path.Combine(temp, "tmp_old"));
            Directory.CreateDirectory(Path.Combine(temp, "tmp_other"));
            string here = current + Path.DirectorySeparatorChar;
            bool source = OldVersion.SetAside(here) == 0 && Directory.Exists(Path.Combine(temp, "tmp_old")); // no Update.exe: not an install

            File.WriteAllText(Path.Combine(root, "Update.exe"), "x");
            // a file held in the old version: left to the updater, no exception
            bool held;
            using (File.Open(Path.Combine(temp, "tmp_old", "assets", "a.webp"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                held = OldVersion.SetAside(here) == 0 && Directory.Exists(Path.Combine(temp, "tmp_old"));
            }

            bool moved = OldVersion.SetAside(here) == 1 && !Directory.Exists(Path.Combine(temp, "tmp_old")) && Directory.Exists(Path.Combine(temp, "tmp_other"))
                && Directory.GetDirectories(root, "old-version-*").Length == 1;
            OldVersion.Delete(here);
            bool deleted = Directory.GetDirectories(root, "old-version-*").Length == 0 && File.Exists(Path.Combine(current, "assets", "a.webp"))
                && File.Exists(Path.Combine(root, "Update.exe")) && Directory.Exists(Path.Combine(temp, "tmp_other"));
            ok = source && held && moved && deleted;
            Console.WriteLine($"[{(ok ? "PASS" : "FAIL")}] Update: the replaced version is set aside then deleted (source {source}, held {held}, moved {moved}, deleted {deleted})");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

        return ok;
    }
}
