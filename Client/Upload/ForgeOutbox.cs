using System.IO;

namespace AionDPS.Upload;

/// <summary>
/// The boss fights Aion 2 Forge did not take because the site or the connection was down (Stacy, 2027-01-01): kept as files and sent again later, also
/// after a restart. The site knows a fight by its id, so one that had arrived after all is not counted twice. What the site refuses for good (a 4xx
/// answer other than "too many") is dropped, and so is what waited longer than <see cref="MaxAge"/>.
/// </summary>
public sealed class ForgeOutbox
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(3);
    public const int MaxFights = 30;

    private readonly string _folder;
    private readonly Func<string, Task<(bool Ok, string Message)>> _send;
    private int _busy;

    public ForgeOutbox(string folder, Func<string, Task<(bool Ok, string Message)>> send)
    {
        _folder = folder;
        _send = send;
    }

    /// <summary>Worth another try: no answer at all, a server error, "too many" or a timeout.</summary>
    public static bool IsPassing(string message) =>
        !(message.Length >= 4 && message[0] == '4' && char.IsDigit(message[1]) && char.IsDigit(message[2]) && message[3] == ' ')
        || message.StartsWith("429 ", StringComparison.Ordinal) || message.StartsWith("408 ", StringComparison.Ordinal);

    public void Keep(string id, string json)
    {
        try
        {
            Directory.CreateDirectory(_folder);
            SafeFile.Write(Path.Combine(_folder, id + ".json"), json);
            foreach (FileInfo old in Waiting().Reverse().Skip(MaxFights).ToList())
            {
                old.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // not writable: this fight stays unsent, as before
        }
    }

    /// <summary>The waiting fights, oldest first.</summary>
    private IEnumerable<FileInfo> Waiting() =>
        Directory.Exists(_folder) ? new DirectoryInfo(_folder).GetFiles("*.json").OrderBy(f => f.LastWriteTimeUtc) : Enumerable.Empty<FileInfo>();

    /// <summary>Sends what waits, one after the other, and stops at the first failure that may pass. Returns how many left. Never throws.</summary>
    public async Task<int> RetryAsync(DateTime utcNow)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1)
        {
            return 0;
        }

        int sent = 0;
        try
        {
            foreach (FileInfo file in Waiting().ToList())
            {
                if (utcNow - file.LastWriteTimeUtc > MaxAge)
                {
                    file.Delete();
                    continue;
                }

                var (ok, message) = await _send(await File.ReadAllTextAsync(file.FullName).ConfigureAwait(false)).ConfigureAwait(false);
                if (!ok && IsPassing(message))
                {
                    break;
                }

                file.Delete();
                sent += ok ? 1 : 0;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the next round tries again
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }

        return sent;
    }
}
