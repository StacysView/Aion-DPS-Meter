using System.IO;
using System.Text;

namespace AionDPS;

/// <summary>
/// Writes a small file of the data folder so that a power cut or a crash in the middle never leaves half a file (Stacy, 2027-01-01: the settings hold
/// the key that links the character to Aion 2 Forge): a copy is written and flushed to the disk, then takes the file's place. With
/// <paramref name="keepPrevious"/> the version before stays next to it as ".bak".
/// </summary>
public static class SafeFile
{
    private static readonly object Gate = new();

    public static void Write(string path, string text, bool keepPrevious = false)
    {
        lock (Gate)
        {
            string temp = path + ".tmp";
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                file.Write(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text));
                file.Flush(flushToDisk: true);
            }

            if (keepPrevious && File.Exists(path))
            {
                File.Copy(path, path + ".bak", overwrite: true);
            }

            File.Move(temp, path, overwrite: true);
        }
    }
}
