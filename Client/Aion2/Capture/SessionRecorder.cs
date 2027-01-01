using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.IO.Compression;

namespace AionDPS.Aion2.Capture;

/// <summary>
/// The "permanent recording" setting (Stacy, 2026-12-22): while it is on, everything the capture reads also goes to compressed
/// files on this PC, so a moment of the evening can be looked up afterwards without having thought of starting a recording.
/// Off by default: the files hold what the game sent, chat included. Nothing is ever sent anywhere.
/// One file per hour (session_date.jsonl.gz, the format of <see cref="SegmentRecording"/>); files older than <see cref="KeepFor"/>
/// go, and the oldest beyond <see cref="KeepBytes"/> in all. In %LOCALAPPDATA%, not in Documents, which OneDrive may upload.
/// Writing runs on its own low-priority thread behind a bounded queue (the idea of SkeeveTV's DebugRecording, MIT): when the disk
/// cannot keep up the recording loses segments, and says so in a note, never the meter.
/// </summary>
public sealed class SessionRecorder : IDisposable
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(7);
    public const long KeepBytes = 2_000_000_000;
    public static readonly TimeSpan FileSpan = TimeSpan.FromHours(1);
    private const int MaxPending = 20_000;
    private const string Pattern = "session_*.jsonl.gz";
    private static readonly TimeSpan FlushEvery = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

    private readonly string _folder;
    private readonly BlockingCollection<TcpSegment> _pending = new(MaxPending);
    private readonly object _gate = new();
    private Thread? _thread;
    private volatile bool _enabled;
    private int _dropped;
    private int _inHand;

    // under _gate
    private SegmentRecording.Writer? _writer;
    private DateTime _openedAt;
    private long _flushedAt;
    private long _retryAt;

    public SessionRecorder(string? folder = null) => _folder = folder ?? DefaultFolder;

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aion DPS Meter (Stacy)", "recordings");

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value)
            {
                return;
            }

            _enabled = value;
            if (!value)
            {
                CloseFile();
            }
        }
    }

    /// <summary>Called on the capture thread: only queues.</summary>
    public void Add(TcpSegment segment)
    {
        if (!_enabled)
        {
            return;
        }

        if (_thread is null)
        {
            lock (_gate)
            {
                _thread ??= StartThread();
            }
        }

        if (!_pending.TryAdd(segment))
        {
            Interlocked.Increment(ref _dropped);
        }
    }

    /// <summary>Nothing waits and nothing is being written (the self-check waits for it: on a busy machine the two seconds of <see cref="CloseFile"/> are short).</summary>
    internal bool Idle => _pending.Count == 0 && Volatile.Read(ref _inHand) == 0;

    /// <summary>Writes what is waiting (two seconds at most) and ends the file; the next segment opens a new one.</summary>
    public void CloseFile()
    {
        for (int i = 0; i < 80 && _thread is not null && (_pending.Count > 0 || Volatile.Read(ref _inHand) != 0); i++)
        {
            Thread.Sleep(25);
        }

        lock (_gate)
        {
            Close();
        }
    }

    public void Dispose()
    {
        CloseFile();
        _enabled = false;
        _pending.CompleteAdding();
    }

    private Thread StartThread()
    {
        var thread = new Thread(() =>
        {
            while (!_pending.IsCompleted)
            {
                // The flag goes up before the segment leaves the queue, so CloseFile never misses the one being written.
                Volatile.Write(ref _inHand, 1);
                if (_pending.TryTake(out TcpSegment? segment))
                {
                    Record(segment);
                    continue;
                }

                Volatile.Write(ref _inHand, 0);
                try
                {
                    if (_pending.TryTake(out segment, Timeout.Infinite))
                    {
                        Volatile.Write(ref _inHand, 1);
                        Record(segment);
                    }
                }
                catch (InvalidOperationException)
                {
                    break; // disposed while waiting
                }
            }

            Volatile.Write(ref _inHand, 0);
        })
        {
            IsBackground = true,
            Name = "Session recorder",
            // Not below normal: on a busy PC Windows then gives the thread next to no time (2027-01-01: 1 segment in 8 s, 300 at once at normal priority) and the
            // recording loses segments; the writing itself is hardly any work.
            Priority = ThreadPriority.Normal,
        };
        thread.Start();
        return thread;
    }

    private void Record(TcpSegment segment)
    {
        lock (_gate)
        {
            try
            {
                if (_writer is not null && (segment.Timestamp - _openedAt).Duration() >= FileSpan)
                {
                    Close();
                }

                if (_writer is null)
                {
                    if (Environment.TickCount64 < _retryAt)
                    {
                        return;
                    }

                    Open(segment.Timestamp);
                }

                if (Interlocked.Exchange(ref _dropped, 0) is > 0 and int lost)
                {
                    _writer!.WriteNote(segment.Timestamp, $"{lost} segment(s) lost: the disk could not keep up");
                }

                _writer!.Write(segment);
                if (Environment.TickCount64 - _flushedAt > FlushEvery.TotalMilliseconds)
                {
                    _flushedAt = Environment.TickCount64;
                    _writer.Flush();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Disk full or folder not writable: nothing is recorded for a minute, the meter goes on.
                Close();
                _retryAt = Environment.TickCount64 + (long)RetryAfter.TotalMilliseconds;
            }
        }
    }

    private void Open(DateTime at)
    {
        Directory.CreateDirectory(_folder);
        Prune(_folder, DateTime.UtcNow);
        string path = Path.Combine(_folder, $"session_{at.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture)}.jsonl.gz");
        var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        _writer = new SegmentRecording.Writer(new GZipStream(file, CompressionLevel.Fastest));
        _openedAt = at;
        _flushedAt = Environment.TickCount64;
    }

    private void Close()
    {
        try
        {
            _writer?.Dispose();
        }
        catch (IOException)
        {
            // what was flushed before stays readable
        }

        _writer = null;
    }

    /// <summary>Deletes the recordings past their time and the oldest beyond the size limit. Only this recorder's own files, in its own folder.</summary>
    public static void Prune(string folder, DateTime nowUtc, long keepBytes = KeepBytes)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        long total = 0;
        foreach (FileInfo file in new DirectoryInfo(folder).GetFiles(Pattern).OrderByDescending(f => f.LastWriteTimeUtc))
        {
            total += file.Length;
            if (nowUtc - file.LastWriteTimeUtc <= KeepFor && total <= keepBytes)
            {
                continue;
            }

            try
            {
                file.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // open in another program: next time
            }
        }
    }
}
