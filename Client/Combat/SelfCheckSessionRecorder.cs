using System.IO;
using AionDPS.Aion2.Capture;

namespace AionDPS.Combat;

internal static class SelfCheckSessionRecorder
{
    /// <summary>The permanent recording (Aion2/Capture/SessionRecorder): nothing while off, one compressed file per hour that reads back like a plain
    /// recording (also cut off by a crash or still open), old and surplus files deleted and nothing else in the folder touched.</summary>
    public static bool Run()
    {
        Console.WriteLine("[selftest] The permanent recording:");
        string folder = Path.Combine(Path.GetTempPath(), $"aiondps-selftest-session-{Guid.NewGuid():N}");
        var start = new DateTime(2026, 12, 22, 20, 0, 0, DateTimeKind.Local);
        TcpSegment Segment(int i, DateTime at) => new(at, "193.202.112.96:13328", "192.168.0.68:57395", (uint)i, Enumerable.Range(0, 200).Select(b => (byte)(b * 7 + i)).ToArray(), i % 3 != 0);
        bool offWritesNothing, hourly, same, openReadable, cutReadable, pruned;
        try
        {
            using (var recorder = new SessionRecorder(folder))
            {
                recorder.Add(Segment(0, start));
                recorder.CloseFile();
                offWritesNothing = !Directory.Exists(folder);

                recorder.Enabled = true;
                var sent = Enumerable.Range(0, 3000).Select(i => Segment(i, start.AddSeconds(i * 2))).ToList(); // 100 minutes
                sent.ForEach(recorder.Add);
                SpinWait.SpinUntil(() => recorder.Idle, TimeSpan.FromSeconds(30));
                recorder.CloseFile();
                var files = Directory.GetFiles(folder).Order(StringComparer.Ordinal).ToList();
                hourly = files.Count == 2 && Path.GetFileName(files[0]) == "session_2026-12-22_20-00-00.jsonl.gz" && Path.GetFileName(files[1]) == "session_2026-12-22_21-00-00.jsonl.gz";
                var read = files.SelectMany(SegmentRecording.Read).ToList();
                same = read.Count == sent.Count && read.Zip(sent).All(p => p.First.Sequence == p.Second.Sequence && p.First.FromServer == p.Second.FromServer
                    && p.First.Timestamp == p.Second.Timestamp && p.First.Payload.Span.SequenceEqual(p.Second.Payload.Span));

                // cut off in the middle, as after a crash: what came before is still there
                byte[] whole = File.ReadAllBytes(files[0]);
                string cut = Path.Combine(folder, "cut.jsonl.gz");
                File.WriteAllBytes(cut, whole[..(whole.Length / 2)]);
                int kept = SegmentRecording.Read(cut).Count();
                cutReadable = kept is > 300 and < 1800;
                File.Delete(cut);

                // still being written: opens and reads without an error
                recorder.Add(Segment(1, start.AddHours(5)));
                // the recorder writes on its own thread: a busy machine can take more than a moment (2026-12-22)
                SpinWait.SpinUntil(() => File.Exists(Path.Combine(folder, "session_2026-12-23_01-00-00.jsonl.gz")), TimeSpan.FromSeconds(20));
                Thread.Sleep(100);
                openReadable = SegmentRecording.Read(Path.Combine(folder, "session_2026-12-23_01-00-00.jsonl.gz")).Count() <= 1;
                recorder.Enabled = false;
                openReadable &= SegmentRecording.Read(Path.Combine(folder, "session_2026-12-23_01-00-00.jsonl.gz")).Count() == 1;
            }

            string old = Path.Combine(folder, "session_2026-12-10_20-00-00.jsonl.gz"), other = Path.Combine(folder, "capture_2026-12-10.jsonl");
            File.WriteAllBytes(old, new byte[10]);
            File.WriteAllBytes(other, new byte[10]);
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-8));
            File.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddDays(-8));
            SessionRecorder.Prune(folder, DateTime.UtcNow);
            pruned = !File.Exists(old) && File.Exists(other) && Directory.GetFiles(folder, "session_*").Length == 3;
            string newest = Path.Combine(folder, "session_2026-12-23_01-00-00.jsonl.gz");
            File.SetLastWriteTimeUtc(newest, DateTime.UtcNow.AddMinutes(1));
            SessionRecorder.Prune(folder, DateTime.UtcNow, new FileInfo(newest).Length + 1);
            pruned &= File.Exists(newest) && File.Exists(other) && Directory.GetFiles(folder, "session_*").Length == 1;
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        Console.WriteLine($"  -> off, nothing is written: {offWritesNothing}; one file per hour: {hourly}; every segment reads back: {same}");
        Console.WriteLine($"  -> readable while open: {openReadable}, after a crash: {cutReadable}; old and surplus files go, others stay: {pruned}");
        return offWritesNothing && hourly && same && openReadable && cutReadable && pruned;
    }
}
