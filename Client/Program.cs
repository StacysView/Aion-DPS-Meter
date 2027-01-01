using System.IO;
using System.Runtime.InteropServices;
using AionDPS.Combat;
using AionDPS.Data;
using Velopack;

namespace AionDPS;

/// <summary>
/// Entry point: the meter window (no arguments), the self-check suite, and the Aion 2 tools
/// (recorder, replay, live and upload dry runs).
///
/// Everything the meter knows comes from Aion 2's network traffic, read passively through the Npcap
/// driver (see Aion2/). There is no access to the game process.
/// </summary>
internal static class Program
{
    private const int AttachParentProcess = -1;

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendTestMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    /// <summary>
    /// The meter window needs admin rights for the packet capture, and the manifest no longer
    /// demands them (see app.manifest): a plain start re-launches itself through the "runas" verb -
    /// the UAC prompt - and this instance ends. Only for a plain start: the command-line modes
    /// (selftest, recording, replays) run as they were started, and Velopack's hook runs never get
    /// here. Declining the prompt simply ends the meter, as the old manifest did.
    /// </summary>
    private static bool RelaunchElevatedIfNeeded(string[] args)
    {
        if (args.Length > 0)
        {
            return false;
        }

        using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent())
        {
            if (new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
            {
                return false;
            }
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true,
                Verb = "runas",
            });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // UAC prompt declined: nothing to start.
        }

        return true;
    }

    [STAThread] // required for WPF (Ui/MainWindow) -- Clipboard, drag-move etc. need the STA apartment.
    private static void Main(string[] args)
    {
        // The csproj builds this as WinExe (no automatic console), specifically so the GUI doesn't
        // pop up an empty terminal window next to the meter - found by the user. The CLI modes
        // (selftest/chatlog) still need visible Console.WriteLine output when launched from an
        // existing shell, so attach to whichever console started this process, if any; a no-op
        // when there is none.
        //
        // No arguments opens the GUI, always -- per the user: the installed exe should show the
        // meter with no parameters, and the CLI is what needs one. The rule therefore does not
        // depend on how the process was started: the installer's shortcuts (Velopack creates them
        // with no arguments), a double-click, and "Aion DPS" typed in a shell all open the
        // window.
        AttachConsole(AttachParentProcess);

        // Must run before anything else, and before any window exists: this is what handles
        // Velopack's own install/update/uninstall hook arguments, which the updater passes to a
        // freshly-swapped build. Getting a meter window on screen in those runs instead of doing
        // the hook's job is exactly how a self-updating app breaks its own update.
        //
        // No manual shortcut handling here on purpose: Velopack.Windows.Shortcuts is explicitly
        // marked obsolete ("Desktop and StartMenuRoot shortcuts are now created and removed
        // automatically when your app is installed / uninstalled"), and upstream issue #67
        // ("Shortcuts not updated when --packTitle or application icon changes", fixed by PR
        // #165) covers exactly the symptom the user reported (Start Menu still showing the old
        // app icon after an in-place update) -- already handled by Velopack itself on the 1.2.0
        // this project packs with (see AionDpsMeter's release.yml). If it recurs, suspect Windows'
        // own shell icon cache (a stale bitmap cached against the unchanged .lnk file) or a
        // locally installed build old enough to predate that upstream fix, not a gap here.
        //
        // SetAutoApplyOnStartup(true) is Velopack's default, written out so it is explicit: a
        // downloaded update installs by itself the next time the meter starts.
        //
        // The hook after an update sets the replaced version aside, so the updater opens the meter at once (Update/OldVersion.cs).
        VelopackApp.Build().SetAutoApplyOnStartup(true)
            .OnAfterUpdateFastCallback(_ => Update.OldVersion.SetAside(AppContext.BaseDirectory))
            .Run();

        if (RelaunchElevatedIfNeeded(args))
        {
            return;
        }

        if (args.Length > 0 && args[0] == "selftest")
        {
            bool ok = SelfCheck.Run();
            Console.WriteLine(ok ? "\n[selftest] ALL CHECKS PASSED" : "\n[selftest] SOME CHECKS FAILED");
            Environment.Exit(ok ? 0 : 1);
            return;
        }

        if (args.Length > 0 && args[0] == "aion2-record")
        {
            if (args.Length < 2)
            {
                Console.WriteLine("Usage: AionDPS aion2-record <out.jsonl> [port[,port...]]");
                Console.WriteLine("  Records the raw TCP payloads exchanged with the Aion 2 game server (Npcap,");
                Console.WriteLine("  passive) into a JSON-lines file for protocol calibration - see");
                Console.WriteLine("  assets/aion2/protocol/opcodes.json. Without ports, every TCP stream is");
                Console.WriteLine("  recorded; type stop + Enter to end.");
                return;
            }

            RunAion2RecordMode(args[1], args.Length > 2 ? args[2] : null);
            return;
        }

        if (args.Length > 0 && args[0] == "aion2-ui-test")
        {
            if (args.Length < 2)
            {
                Console.WriteLine("Usage: AionDPS aion2-ui-test <recording.jsonl> [server-port]");
                Console.WriteLine("  Runs the REAL meter window logic (never shown) on a recording: plays part of it, presses");
                Console.WriteLine("  Clear (the red X), plays on, and prints how many rows the list has at each stage.");
                return;
            }

            RunAion2UiTestMode(args[1], args.Length > 2 ? int.Parse(args[2]) : 13328);
            return;
        }

        if (args.Length > 0 && args[0] == "aion2-upload-dryrun")
        {
            if (args.Length < 2)
            {
                Console.WriteLine("Usage: AionDPS aion2-upload-dryrun <recording.jsonl> [server-name] [server-port]");
                Console.WriteLine("  Plays a recording through the meter's own window logic (no window is shown), then builds the");
                Console.WriteLine("  upload for every boss it recognised and prints it. Nothing is sent.");
                return;
            }

            RunAion2UploadDryRun(args[1], args.Length > 2 ? args[2] : "Europe - Kaisinel", args.Length > 3 ? int.Parse(args[3]) : 13328);
            return;
        }

        if (args.Length > 0 && args[0] == "aion2-ui-live")
        {
            RunAion2UiLiveMode(args.Length > 1 ? int.Parse(args[1]) : 70);
            return;
        }

        if (args.Length > 0 && args[0] == "aion2-live")
        {
            RunAion2LiveMode(args.Length > 1 ? int.Parse(args[1]) : 20);
            return;
        }

        if (args.Length > 1 && args[0] == "details-shot")
        {
            // One player's details drawn into a picture from made-up hits, never shown on screen: details-shot <file.png> [stagger|heal|old]
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Ui/Styles/Shared.xaml", UriKind.Relative)));
            Ui.ThemeManager.Apply(app, Environment.GetEnvironmentVariable("SHOT_THEME") ?? "Dark", null);
            string kind = args.Length > 2 ? args[2] : "";
            var random = new Random(7);
            DateTime from = DateTime.Now.AddMinutes(-5);
            var hits = new List<Combat.DamageEvent>();
            foreach ((int id, int count, int amount, bool multi) in new[] { (15040450, 210, 61_000, true), (15280122, 240, 34_000, true), (15050350, 90, 72_000, true), (15200048, 110, 30_000, false), (15390048, 105, 22_000, false), (15710008, 60, 18_000, false) })
            {
                for (int i = 0; i < count; i++)
                {
                    Combat.HitKind how = (random.Next(100) < 27 ? Combat.HitKind.Perfect : 0) | (random.Next(100) < 14 ? Combat.HitKind.Double : 0) | (random.Next(100) < 3 ? Combat.HitKind.Parry : 0);
                    bool crit = random.Next(100) < 44;
                    int extra = multi && random.Next(100) < 32 ? random.Next(1, 5) : 0;
                    double size = amount * (crit ? 1.7 : 1) * (how.HasFlag(Combat.HitKind.Double) ? 2 : 1) * (1 + 0.1 * extra) * (0.9 + 0.2 * random.NextDouble());
                    hits.Add(new Combat.DamageEvent(from.AddSeconds(280.0 * i / count), 1, 2, (long)size, kind == "heal", Aion2.Protocol.Aion2SkillNames.NameOf(id), crit, SkillId: id,
                        Kind: kind == "old" ? Combat.HitKind.None : how | (crit ? Combat.HitKind.Crit : 0), MultiHits: kind == "old" ? null : extra));
                }
            }

            var data = new Ui.PlayerDetailsData("Boulenbouche", "Elementalist", "", true, 2, hits, hits.Sum(e => e.Amount) * 4, (from, from.AddSeconds(280)), _ => null, Heals: kind == "heal",
                Stagger: kind == "stagger" ? new Combat.StaggerSummary(5200, 21000, new Dictionary<string, long> { [Aion2.Protocol.Aion2SkillNames.NameOf(15040450)] = 5200 }) : null);
            var window = new Ui.PlayerDetailsWindow(data, _ => data) { WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -20000, Top = 0 };
            window.Show();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                var content = (System.Windows.FrameworkElement)window.Content;
                content.UpdateLayout();
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(content);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var file = File.Create(args[1]))
                {
                    encoder.Save(file);
                }

                Console.WriteLine("details-shot: written");
                window.Close();
                app.Shutdown();
            };
            timer.Start();
            app.Run();
            return;
        }

        if (args.Length > 1 && args[0] == "history-shot")
        {
            // The fight history drawn into a picture from three made-up fights in a throwaway database, never shown on screen: history-shot <file.png>
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Ui/Styles/Shared.xaml", UriKind.Relative)));
            Ui.ThemeManager.Apply(app, null, null);
            string dbPath = Path.Combine(Path.GetTempPath(), $"history-shot-{Guid.NewGuid():N}.db");
            var store = new History.FightStore(dbPath);
            DateTime t0 = DateTime.Now.AddHours(-1);
            void Add(string target, int minutes, long total, bool cleared, string? puller) => store.Insert(new History.FightDetail(
                new History.FightSummary(0, "aion2", null, t0.AddMinutes(minutes), t0.AddMinutes(minutes + 9), target, "overlay", total, 2, "Boulenbouche", cleared, puller),
                new[] { new History.FightParticipant("Boulenbouche", "Spiritmaster", "", true, false, total / 2, 52_000, 0, 0), new History.FightParticipant("Azaëde", "Chanter", "", false, false, total / 2, 50_000, 0, 0) },
                Array.Empty<Combat.DamageEvent>(), new Dictionary<int, string>()));
            Add("Black Blood Blatt", 0, 512_000_000, true, "Azaëde");
            Add("Terminator Bargott", 15, 380_000_000, false, "Kayzia");
            Add("Terminator Bargott", 30, 498_000_000, true, "Kayzia");
            var window = new Ui.FightHistoryWindow(store) { WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -20000, Top = 0, Width = 1000, Height = 420 };
            window.Show();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                var content = (System.Windows.FrameworkElement)window.Content;
                content.UpdateLayout();
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(content);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var file = File.Create(args[1]))
                {
                    encoder.Save(file);
                }

                Console.WriteLine("history-shot: written");
                window.Close();
                app.Shutdown();
            };
            timer.Start();
            app.Run();
            return;
        }

        if (args.Length > 1 && args[0] == "settings-shot")
        {
            // The settings window drawn into a picture (never shown on screen): settings-shot <page: Pets|Overlay|General|Pvp|...> <file.png>
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Ui/Styles/Shared.xaml", UriKind.Relative)));
            Ui.ThemeManager.Apply(app, args.Length > 4 ? args[4] : null, null); // optional 5th argument: the theme
            var window = new Ui.SettingsWindow(new Ui.MeterSettings());
            var collection = new Aion2.Aion2PetCollection();
            var ids = Aion2.Protocol.Aion2PetCatalog.PetIds.ToList();
            collection.ApplyList(ids.Select((id, i) => (id, i % 3 == 0 ? 3 : 1)), ids.Select((id, i) => (id, i % 5)), DateTime.UtcNow);
            var position = new Aion2.Aion2PlayerPosition();
            position.NoteZone(1010, null, null, DateTime.UtcNow);
            window.AttachPets(collection, position);
            window.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
            window.Left = -20000;
            window.Top = 0;
            window.Width = 1250;
            window.Height = args.Length > 3 && double.TryParse(args[3], out double shotHeight) ? shotHeight : 900;
            window.Show();
            var radio = (System.Windows.Controls.RadioButton)window.FindName("Nav" + args[1]);
            radio.IsChecked = true;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                var content = (System.Windows.FrameworkElement)window.Content;
                if (Environment.GetEnvironmentVariable("SHOT_SCROLL_END") == "1") { ((System.Windows.Controls.ScrollViewer)window.FindName("PageScroll")).ScrollToEnd(); }
                content.UpdateLayout();
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(content);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var file = File.Create(args.Length > 2 ? args[2] : "settings.png"))
                {
                    encoder.Save(file);
                }

                Console.WriteLine("settings-shot: written");
                window.Close();
                app.Shutdown();
            };
            timer.Start();
            app.Run();
            return;
        }

        if (args.Length > 0 && args[0] == "target-preview")
        {
            // The target power panel as a real window for a moment (second screen), with a made-up target: prints what it shows.
            var app = new System.Windows.Application();
            app.Resources.MergedDictionaries.Add((System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Ui/Styles/Shared.xaml", UriKind.Relative)));
            Ui.ThemeManager.Apply(app, null, null);
            var directory = new Aion2.Aion2EntityDirectory();
            directory.SetSeenProfile(4252, new Aion2.Aion2SeenProfile(5, 1, [], 195426));
            directory.SetLocalTarget(4252);
            app.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            var settingsWindow = new Ui.SettingsWindow(new Ui.MeterSettings { ShortcutBar = true }); // built, never shown: a mistake in its page would throw here
            Console.WriteLine("target-preview: settings window built");
            settingsWindow.Close();
            var panel = new Ui.TargetPowerPanel(directory);
            panel.Apply(new Ui.MeterSettings { TargetPowerLeft = 2000, TargetPowerTop = 120, TargetPowerLocked = true, OwnCombatPower = 180338 });
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            timer.Tick += (_, _) =>
            {
                Console.WriteLine($"target-preview: visible={panel.IsVisible} failed={panel.Failed} shown={panel.Shown} size={panel.ActualWidth:0}x{panel.ActualHeight:0}");
                directory.SetLocalTarget(1);
                timer.Stop();
                var end = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(0.6) };
                end.Tick += (_, _) =>
                {
                    Console.WriteLine($"target-preview: after a monster is marked visible={panel.IsVisible} failed={panel.Failed}");
                    app.Shutdown();
                };
                end.Start();
            };
            timer.Start();
            app.Run();
            return;
        }

        if (args.Length > 1 && args[0] == "timer-shot")
        {
            // The timer panel drawn into a picture (off screen): timer-shot <file.png>
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Ui/Styles/Shared.xaml", UriKind.Relative)));
            Ui.ThemeManager.Apply(app, null, null);
            var panel = new Ui.TimerPanel();
            panel.Apply(new Ui.MeterSettings { TimerPanelLeft = -20000, TimerPanelTop = 0, PetPanelsLocked = true });
            panel.ShowLines([
                new Ui.TimerLine("", Ui.TimerTone.Plain, Label: "Faille", When: "1 h 12"),
                new Ui.TimerLine("", Ui.TimerTone.Open, Label: "Festival Shugo", When: "ouvert · 2:41"),
                new Ui.TimerLine("", Ui.TimerTone.Soon, Label: "Outland (Abysse)", When: "8:20"),
                new Ui.TimerLine("", Ui.TimerTone.Soon, Label: "Gartua (TP 33)", When: "7 min"),
                new Ui.TimerLine("", Ui.TimerTone.Plain, Label: "Ragnar", When: "48 min"),
                new Ui.TimerLine("", Ui.TimerTone.Plain, Label: "Hydre de feu", When: "?"),
            ]);
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                var content = (System.Windows.FrameworkElement)panel.Content;
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(panel.ActualWidth), (int)Math.Ceiling(panel.ActualHeight), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(content);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var file = File.Create(args[1]))
                {
                    encoder.Save(file);
                }

                Console.WriteLine($"timer-shot: written {panel.ActualWidth:0}x{panel.ActualHeight:0}");
                panel.ClosePanel();
                app.Shutdown();
            };
            timer.Start();
            app.Run();
            return;
        }

        if (args.Length > 1 && args[0] == "rank-shot")
        {
            // The ranking panel and the ranking stats window drawn into pictures (off screen, invented history): rank-shot <panel.png> <window.png>
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Ui/Styles/Shared.xaml", UriKind.Relative)));
            Ui.ThemeManager.Apply(app, null, null);
            DateTime now = DateTime.Now;
            var rng = new Random(7);
            string[] names = ["Moewen", "Nekomaru", "Kaelis", "Thorvald", "Lyssa", "Brakk", "Ilwen", "Sorath"];
            string[] classes = ["Chanter", "Gladiator", "Sorcerer", "Ranger", "Cleric", "Templar", "Assassin", "Spiritmaster"];
            var gains = new List<Aion2.Aion2RankPoints.Gain>();
            long total = 2_100_000;
            for (DateTime at = now.AddDays(-6).Date.AddHours(20); at < now; at = at.AddMinutes(rng.Next(4, 30)))
            {
                if (at.Hour is < 19 and > 1)
                {
                    at = at.Date.AddHours(19);
                    continue;
                }

                int roll = rng.Next(10);
                long delta = roll < 4 ? rng.Next(300, 4200) : roll < 8 ? rng.Next(40, 400) : -rng.Next(100, 900);
                total += delta;
                bool kill = roll < 4;
                int who = rng.Next(names.Length);
                gains.Add(new(at, delta, total, "Boulenbouche", kill, kill ? names[who] : null, kill ? classes[who] : null));
            }

            gains.RemoveAll(g => g.At > now.AddMinutes(-20));
            gains.Add(new(now.AddMinutes(-18), 3_934, total + 3_934, "Boulenbouche", true, "Moewen", "Chanter"));
            gains.Add(new(now.AddMinutes(-15), 406, total + 4_340, "Boulenbouche", true, "Nekomaru", "Chanter"));
            DateTime hourStart = now.Date.AddHours(now.Hour);
            var panel = new Ui.RankPanel();
            panel.Apply(new Ui.MeterSettings { RankPanelLeft = -20000, RankPanelTop = 0, PetPanelsLocked = true });
            var stats = new Ui.RankStatsWindow(() => gains, () => "Boulenbouche") { Left = -20000, Top = 0, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual };
            stats.Show();
            void Save(System.Windows.Media.Visual visual, double w, double h, string path)
            {
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(w), (int)Math.Ceiling(h), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(visual);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using var file = File.Create(path);
                encoder.Save(file);
            }

            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            int step = 0;
            timer.Tick += (_, _) =>
            {
                if (step++ == 0)
                {
                    panel.Fill(gains, new Aion2.Aion2RankPoints.State(Aion2.Aion2RankPoints.Since(gains, hourStart).Points, TimeSpan.FromMinutes(42), 0), now);
                    if (!panel.IsVisible)
                    {
                        panel.Show();
                    }

                    return;
                }

                timer.Stop();
                Save((System.Windows.FrameworkElement)panel.Content, panel.ActualWidth, panel.ActualHeight, args[1]);
                if (args.Length > 2)
                {
                    Save(stats, stats.ActualWidth, stats.ActualHeight, args[2]);
                }

                Console.WriteLine($"rank-shot: panel {panel.ActualWidth:0}x{panel.ActualHeight:0}, window {stats.ActualWidth:0}x{stats.ActualHeight:0}");
                panel.ClosePanel();
                stats.Close();
                app.Shutdown();
            };
            timer.Start();
            app.Run();
            return;
        }

        if (args.Length > 1 && args[0] == "arrange-shot")
        {
            // The "arrange the screen" card over its grid, drawn into a picture (off screen): arrange-shot <file.png> [theme]
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Ui/Styles/Shared.xaml", UriKind.Relative)));
            Ui.ThemeManager.Apply(app, args.Length > 2 ? args[2] : null, null);
            Ui.LocalizationManager loc = Ui.LocalizationManager.Instance;
            var toggles = new List<(string Label, bool On, Action<bool> Set)>
            {
                (loc["Settings.Arrange.Timers"], true, _ => { }),
                (loc["Settings.Arrange.Heal"], true, _ => { }),
                (loc["Settings.Arrange.Taken"], false, _ => { }),
                (loc["Settings.Arrange.TargetPower"], true, _ => { }),
                (loc["Settings.Arrange.CastBar"], true, _ => { }),
                (loc["Settings.Arrange.Map"], true, _ => { }),
                (loc["Settings.Arrange.PetList"], false, _ => { }),
            };
            var host = new System.Windows.Controls.Grid { Background = Ui.ArrangeWindow.GridBrush() };
            host.Children.Add(Ui.ArrangeWindow.BuildCard(toggles, () => { }));
            var window = new System.Windows.Window
            {
                WindowStyle = System.Windows.WindowStyle.None, ShowInTaskbar = false, Left = -20000, Top = 0, Width = 760, Height = 470,
                WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2A, 0x33, 0x2E)),
                Content = host,
            };
            window.Show();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                host.UpdateLayout();
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(window);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var file = File.Create(args[1]))
                {
                    encoder.Save(file);
                }

                Console.WriteLine($"arrange-shot: written {window.ActualWidth:0}x{window.ActualHeight:0}");
                window.Close();
                app.Shutdown();
            };
            timer.Start();
            app.Run();
            return;
        }

        if (args.Length > 1 && args[0] == "craft-shot")
        {
            // The crafting calculator and its card over the game drawn into one picture (off screen, invented stock, the file left alone): craft-shot <file.png>
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Ui/Styles/Shared.xaml", UriKind.Relative)));
            Ui.ThemeManager.Apply(app, null, null);
            // Stacy's earrings of 2026-12-11 (« Boucles d'oreilles du Roi dragon sage »), with what the game showed: bound copies in the bag, the rest in storage
            // craft-shot <file.png> [recipe,recipe...] [trade to open]
            List<Aion2.CraftEntry> picks = args.Length > 2 ? args[2].Split(',').Select(id => new Aion2.CraftEntry { Recipe = int.Parse(id), Count = 1 }).ToList()
                : new List<Aion2.CraftEntry> { new() { Recipe = 213033014, Count = 1 } };
            var stock = Aion2.CraftStock.Fold(new Dictionary<int, long>
            {
                [610530010] = 2, [630530004] = 3, [610511013] = 1, [610511014] = 2, [630511014] = 1, [610511015] = 1, [630511015] = 3,
                [610610016] = 4, [630610004] = 3, [600590001] = 6, [630520009] = 11,
            });
            var window = new Ui.CraftWindow(() => null) { Left = -20000, Top = 0, ShowActivated = false, Height = 1300, PreviewSource = () => (picks, stock) };
            window.Render();
            window.OpenTrade(args.Length > 3 ? args[3] : "Jewelcrafting");
            window.Show();
            var panelCard = new Ui.CraftPanel(() => null);
            panelCard.Fill(Aion2.CraftCalc.Total(Aion2.CraftCalc.Compute(picks, stock, true, true)).Where(l => l.Missing > 0).ToList());
            panelCard.Left = -20000;
            panelCard.Top = 1000;
            panelCard.ShowActivated = false;
            panelCard.Show();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                void Save(System.Windows.FrameworkElement what, double w, double h, string path)
                {
                    var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(w), (int)Math.Ceiling(h), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    bitmap.Render(what);
                    var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                    using var file = File.Create(path);
                    encoder.Save(file);
                }

                Save((System.Windows.FrameworkElement)window.Content, window.ActualWidth, window.ActualHeight, args[1]);
                Save((System.Windows.FrameworkElement)panelCard.Content, panelCard.ActualWidth, panelCard.ActualHeight, Path.ChangeExtension(args[1], null) + "_jeu.png");
                Console.WriteLine($"craft-shot: written {window.ActualWidth:0}x{window.ActualHeight:0} + {panelCard.ActualWidth:0}x{panelCard.ActualHeight:0}");
                window.Close();
                panelCard.Close();
                app.Shutdown();
            };
            timer.Start();
            app.Run();
            return;
        }

        if (args.Length > 1 && args[0] == "recap-shot")
        {
            // The day recap drawn into a picture (off screen, invented characters): recap-shot <file.png>
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Ui/Styles/Shared.xaml", UriKind.Relative)));
            Ui.ThemeManager.Apply(app, null, null);
            Aion2.Aion2Tickets.Reset();
            DateTime at = DateTime.UtcNow;
            foreach ((string who, int level, int cls, int hoursAgo, int energy, int shugo, int nightmare, int invasion, int missions) in new[]
            {
                ("Kayzia", 40, 9, 48, 210, 0, 0, 0, 5), ("Mahérann", 55, 21, 3, 600, 4, 3, 2, 2), ("Azaede", 52, 25, 5, 810, 3, 2, 1, 1), ("Boulenbouche", 55, 30, 0, 420, 1, 0, 1, 3),
            })
            {
                DateTime when = at.AddHours(-hoursAgo);
                Aion2.Aion2Tickets.ReceiveList([
                    new Aion2.TicketReading(Aion2.Aion2Tickets.OdyleId, new Aion2.TicketValue(energy, 1350, 0)),
                    new Aion2.TicketReading(1, new Aion2.TicketValue(shugo, 0, 0)), new Aion2.TicketReading(4, new Aion2.TicketValue(nightmare, 0, 0)),
                    new Aion2.TicketReading(8, new Aion2.TicketValue(invasion, 0, 0)), new Aion2.TicketReading(80000001, new Aion2.TicketValue(2, 0, 0)),
                    new Aion2.TicketReading(101, new Aion2.TicketValue(6, 0, 0)), new Aion2.TicketReading(Aion2.Aion2Tickets.LudraId, new Aion2.TicketValue(hoursAgo > 3 ? 1 : 0, 0, 0)), new Aion2.TicketReading(Aion2.Aion2Tickets.AbyssTimeId, new Aion2.TicketValue(0, 0, 0, 7_449_000)),
                    new Aion2.TicketReading(Aion2.Aion2Tickets.ConvertServerId, new Aion2.TicketValue(12, 0, new DateTimeOffset(Aion2.ChecklistManual.LastWeeklyReset(DateTime.Now).AddDays(7)).ToUnixTimeMilliseconds())),
                    new Aion2.TicketReading(Aion2.Aion2Tickets.ConvertCharacterId, new Aion2.TicketValue(4, 0, new DateTimeOffset(Aion2.ChecklistManual.LastWeeklyReset(DateTime.Now).AddDays(7)).ToUnixTimeMilliseconds())),
                ], when);
                Aion2.Aion2Tickets.NoteCharacter(who, 2001, when.AddSeconds(2), level, cls);
                if (hoursAgo == 0) Aion2.Aion2Tickets.ReceiveUpdate(new Aion2.TicketReading(Aion2.Aion2Tickets.CorridorKeysId, new Aion2.TicketValue(5, 0, 0)), when.AddSeconds(3));
            }

            var recap = new Ui.RecapWindow { Left = -20000, Top = 0, Height = 1040, ShowActivated = false };
            recap.SelectedCharacter = "Boulenbouche";
            if (args.Length > 2 && args[2] == "overview")
            {
                recap.Width = 1080;
                recap.ShowOverview = true;
            }
            recap.Show();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                var content = (System.Windows.FrameworkElement)recap.Content;
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(recap.ActualWidth), (int)Math.Ceiling(recap.ActualHeight), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(content);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var file = File.Create(args[1]))
                {
                    encoder.Save(file);
                }

                Console.WriteLine($"recap-shot: written {recap.ActualWidth:0}x{recap.ActualHeight:0}");
                recap.Close();
                app.Shutdown();
            };
            timer.Start();
            app.Run();
            return;
        }

        if (args.Length > 1 && args[0] == "tour-shots")
        {
            // The pictures of the site's home tour: the real panels drawn off screen at double size, with invented characters: tour-shots <folder>
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Ui/Styles/Shared.xaml", UriKind.Relative)));
            Ui.ThemeManager.Apply(app, null, null);
            Directory.CreateDirectory(args[1]);
            void Save(System.Windows.FrameworkElement element, string name)
            {
                element.UpdateLayout();
                int w = (int)Math.Ceiling(element.ActualWidth * 2), h = (int)Math.Ceiling(element.ActualHeight * 2);
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(element);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var file = File.Create(Path.Combine(args[1], name)))
                {
                    encoder.Save(file);
                }

                Console.WriteLine($"tour-shots: {name} {w}x{h}");
            }

            // 1. the timers
            var timers = new Ui.TimerPanel();
            timers.Apply(new Ui.MeterSettings { TimerPanelLeft = -20000, TimerPanelTop = 0, PetPanelsLocked = true });
            timers.ShowLines([
                new Ui.TimerLine("", Ui.TimerTone.Plain, Label: "Faille", When: "1 h 12"),
                new Ui.TimerLine("", Ui.TimerTone.Open, Label: "Festival Shugo", When: "ouvert · 2:41"),
                new Ui.TimerLine("", Ui.TimerTone.Soon, Label: "Outland (Abysse)", When: "8:20"),
                new Ui.TimerLine("", Ui.TimerTone.Soon, Label: "Gartua (TP 33)", When: "7 min"),
                new Ui.TimerLine("", Ui.TimerTone.Plain, Label: "Ragnar", When: "48 min"),
            ]);

            // 2. the boss cast bar (the rows, inside the panel's own dark frame)
            var cast = new Ui.BossCastView { Width = 340 };
            cast.Show([
                new Ui.CastRowData("Onde de choc", "Ludra", "Kaelden", false, 900, 2600, false),
                new Ui.CastRowData("Souffle ardent", "Ludra", "Mirin", true, 1500, 2400, false),
            ]);
            var castFrame = new System.Windows.Controls.Border
            {
                Child = cast, Padding = new System.Windows.Thickness(10, 8, 10, 9), CornerRadius = new System.Windows.CornerRadius(8), BorderThickness = new System.Windows.Thickness(1),
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0xE6, 0x10, 0x16, 0x1D)),
                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2A, 0x38, 0x46)),
            };
            var castHost = new System.Windows.Window
            {
                WindowStyle = System.Windows.WindowStyle.None, ShowInTaskbar = false, Left = -20000, Top = 0, SizeToContent = System.Windows.SizeToContent.WidthAndHeight,
                WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, AllowsTransparency = true, Background = System.Windows.Media.Brushes.Transparent, Content = castFrame,
            };
            castHost.Show();

            // 3. the day recap (invented characters), 4. the recap's overview
            Aion2.Aion2Tickets.Reset();
            DateTime at = DateTime.UtcNow;
            foreach ((string who, int level, int cls, int hoursAgo, int energy, int shugo, int nightmare, int invasion, int missions) in new[]
            {
                ("Thorne", 40, 9, 48, 210, 0, 0, 0, 5), ("Lyra", 55, 21, 3, 600, 4, 3, 2, 2), ("Kaelden", 52, 25, 5, 810, 3, 2, 1, 1), ("Mirin", 55, 30, 0, 420, 1, 0, 1, 3),
            })
            {
                DateTime when = at.AddHours(-hoursAgo);
                Aion2.Aion2Tickets.ReceiveList([
                    new Aion2.TicketReading(Aion2.Aion2Tickets.OdyleId, new Aion2.TicketValue(energy, 1350, 0)),
                    new Aion2.TicketReading(1, new Aion2.TicketValue(shugo, 0, 0)), new Aion2.TicketReading(4, new Aion2.TicketValue(nightmare, 0, 0)),
                    new Aion2.TicketReading(8, new Aion2.TicketValue(invasion, 0, 0)), new Aion2.TicketReading(80000001, new Aion2.TicketValue(2, 0, 0)),
                    new Aion2.TicketReading(101, new Aion2.TicketValue(6, 0, 0)),
                ], when);
                Aion2.Aion2Tickets.NoteCharacter(who, 2001, when.AddSeconds(2), level, cls);
            }

            var recap = new Ui.RecapWindow { Left = -20000, Top = 0, ShowActivated = false, Width = 1080 };
            recap.SelectedCharacter = "Mirin";
            recap.ShowOverview = true;
            recap.Show();

            // 5. the target's power (a made-up target)
            var directory = new Aion2.Aion2EntityDirectory();
            directory.SetSeenProfile(4252, new Aion2.Aion2SeenProfile(5, 1, [], 195426));
            directory.SetLocalTarget(4252);
            var power = new Ui.TargetPowerPanel(directory);
            power.Apply(new Ui.MeterSettings { TargetPowerLeft = -20000, TargetPowerTop = 300, TargetPowerLocked = true, OwnCombatPower = 180338 });

            // 6. the hidden cube line of the overlay's footer (same text, same colours), 7. the pet map (a real map, invented dots)
            Ui.LocalizationManager tl = Ui.LocalizationManager.Instance;
            var cubeText = new System.Windows.Controls.TextBlock { FontSize = 13, FontWeight = System.Windows.FontWeights.SemiBold, Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x5B, 0xD7, 0x5B)), Text = string.Format(tl["Main.Overlay.CubeNear"], 42) + " ↗ ▲" };
            var cubeFrame = new System.Windows.Controls.Border
            {
                Child = cubeText, Padding = new System.Windows.Thickness(14, 9, 14, 9), CornerRadius = new System.Windows.CornerRadius(8), BorderThickness = new System.Windows.Thickness(1),
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0xE6, 0x10, 0x16, 0x1D)),
                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2A, 0x38, 0x46)),
            };
            var cubeHost = new System.Windows.Window
            {
                WindowStyle = System.Windows.WindowStyle.None, ShowInTaskbar = false, Left = -20000, Top = 0, SizeToContent = System.Windows.SizeToContent.WidthAndHeight,
                WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, AllowsTransparency = true, Background = System.Windows.Media.Brushes.Transparent, Content = cubeFrame,
            };
            cubeHost.Show();

            Aion2.Protocol.Aion2WorldMap? world = Aion2.Protocol.Aion2WorldMaps.All.FirstOrDefault();
            Ui.PetMapPanel? mapPanel = null;
            Ui.PetListPanel? listPanel = null;
            if (world is not null)
            {
                double px = world.Grid * world.TilePixels;
                mapPanel = new Ui.PetMapPanel();
                mapPanel.Left = -20000;
                mapPanel.Top = 400;
                mapPanel.ShowModel(new Ui.TrackerModel(world, "", (px * 0.5, px * 0.5),
                    [new Ui.TrackerDot(1, px * 0.5 - 90, px * 0.5 - 70), new Ui.TrackerDot(2, px * 0.5 + 80, px * 0.5 - 20), new Ui.TrackerDot(3, px * 0.5 - 30, px * 0.5 + 100), new Ui.TrackerDot(1, px * 0.5 + 110, px * 0.5 + 90)],
                    [new Ui.TrackerPet(1, "", 1, 0, 1, 2), new Ui.TrackerPet(2, "", 1, 0, 1, 1), new Ui.TrackerPet(3, "", 1, 0, 1, 1)]), false);
                mapPanel.Show();
                mapPanel.View.SetCubes([new Ui.MapCube(px * 0.5 + 60, px * 0.5 + 40, 23, "▲"), new Ui.MapCube(px * 0.5 - 70, px * 0.5 + 30, 41, "▼")]);

                listPanel = new Ui.PetListPanel();
                listPanel.Left = -20000;
                listPanel.Top = 1000;
                listPanel.ShowModel(new Ui.TrackerModel(world, "Forêt", null,
                    [new Ui.TrackerDot(1, 10, 10), new Ui.TrackerDot(2, 20, 20), new Ui.TrackerDot(3, 30, 30)],
                    [new Ui.TrackerPet(1, "Renardeau des brumes", 12, 2, 5, 2), new Ui.TrackerPet(2, "Hibou lunaire", 8, 0, 3, 1), new Ui.TrackerPet(3, "Cerf d'ambre", 15, 4, 6, 1)]));
                listPanel.Show();
            }

            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                Save(cubeFrame, "cube.png");
                if (mapPanel is not null)
                {
                    Save((System.Windows.FrameworkElement)mapPanel.Content, "pets.png");
                    mapPanel.Close();
                }

                if (listPanel is not null)
                {
                    Save((System.Windows.FrameworkElement)listPanel.Content, "petlist.png");
                    listPanel.Close();
                }

                cubeHost.Close();
                Save((System.Windows.FrameworkElement)timers.Content, "timers.png");
                Save(castFrame, "castbar.png");
                Save((System.Windows.FrameworkElement)recap.Content, "recap.png");
                Save((System.Windows.FrameworkElement)power.Content, "power.png");
                timers.ClosePanel();
                castHost.Close();
                recap.Close();
                power.ClosePanel();
                app.Shutdown();
            };
            timer.Start();
            app.Run();
            return;
        }

        if (args.Length > 0 && args[0] == "whisper-test")
        {
            // Whisper on the notes already recorded: what it hears next to what Windows heard and what Stacy corrected
            if (!Ui.MechanicWhisper.PrepareAsync().GetAwaiter().GetResult()) { Console.WriteLine("whisper-test: " + Ui.MechanicWhisper.Error); return; }
            int count = args.Length > 1 && int.TryParse(args[1], out int n) ? n : 30;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            foreach (var note in Ui.MechanicNotes.All().Where(x => x.Audio is { } a && File.Exists(a)).TakeLast(count))
            {
                var one = System.Diagnostics.Stopwatch.StartNew();
                string? heard = Ui.MechanicWhisper.TranscribeAsync(File.ReadAllBytes(note.Audio!)).GetAwaiter().GetResult();
                Console.WriteLine($"whisper-test: {one.ElapsedMilliseconds,5} ms | whisper « {heard} » | windows « {note.Heard} » | corrigé « {note.Text} »");
            }

            Console.WriteLine($"whisper-test: {watch.Elapsed.TotalSeconds:0.0} s in all");
            return;
        }

        if (args.Length > 0 && args[0] == "voice-test")
        {
            // the word list against the voices of this PC: each phrase is spoken into a .wav, then recognized from it (no microphone)
            using var synth = new System.Speech.Synthesis.SpeechSynthesizer();
            var voice = synth.GetInstalledVoices().FirstOrDefault(v => v.VoiceInfo.Culture.TwoLetterISOLanguageName == "fr");
            if (voice is null) { Console.WriteLine("voice-test: no French voice installed"); return; }
            synth.SelectVoice(voice.VoiceInfo.Name);
            var info = System.Speech.Recognition.SpeechRecognitionEngine.InstalledRecognizers().First(r => r.Culture.TwoLetterISOLanguageName == "fr");
            string[] phrases = args.Length > 1 ? args[1..] : ["croix", "laser de droite à gauche", "vague dans trois secondes", "la croix", "zikel", "attaque en pizza", "sortir de la zone", "dans cinq secondes bingo", "orbes", "météores", "crachat de feu", "on va manger des pâtes ce soir"];
            int good = 0;
            foreach (string phrase in phrases)
            {
                string wav = Path.Combine(Path.GetTempPath(), "voice-test.wav");
                synth.SetOutputToWaveFile(wav);
                synth.Speak(phrase);
                synth.SetOutputToNull();
                using var engine = new System.Speech.Recognition.SpeechRecognitionEngine(info);
                engine.LoadGrammar(Ui.MechanicVocabulary.Build(info.Culture));
                engine.SetInputToWaveFile(wav);
                // as in the meter: a phrase off the list is rejected, its sound still comes (for Whisper)
                System.Speech.Recognition.RecognitionResult? r = null, off = null;
                using var done = new ManualResetEventSlim();
                engine.SpeechRecognized += (_, e) => r = e.Result;
                engine.SpeechRecognitionRejected += (_, e) => off = e.Result;
                engine.RecognizeCompleted += (_, _) => done.Set();
                engine.RecognizeAsync(System.Speech.Recognition.RecognizeMode.Single);
                done.Wait(10_000);
                if (r is null && off?.Audio is { } offAudio) Console.WriteLine($"voice-test:   rejected, {offAudio.Duration.TotalSeconds:0.0} s of sound for Whisper");
                bool ok = r is not null && r.Grammar?.Name == "mechanics" && Ui.MechanicVocabulary.Clean(r.Text) == phrase && r.Confidence >= 0.5f;
                good += ok ? 1 : 0;
                Console.WriteLine($"voice-test: « {phrase} » -> {(r is null ? "(rien)" : $"« {Ui.MechanicVocabulary.Clean(r.Text)} » {r.Confidence:0.00} {r.Grammar?.Name}")}");
            }

            Console.WriteLine($"voice-test: {good}/{phrases.Length}");
            return;
        }

        if (args.Length > 1 && args[0] == "cast-shot")
        {
            // The boss cast bar with Ludra's named mechanics, one picture per moment, never shown: cast-shot <file.png>
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Ui/Styles/Shared.xaml", UriKind.Relative)));
            Ui.ThemeManager.Apply(app, null, null);
            var loc = Ui.LocalizationManager.Instance;
            string boss = "Ludra de perpétuité", all = loc["Combat.AllAround"];
            var moments = new (string Title, Ui.CastRowData[] Rows)[]
            {
                ("1", [new(Ui.BossCastBarData.SkillText(1803250, out _), boss, all, false, 600, 1500, false)]),
                ("2", [new(Ui.BossCastBarData.SkillText(1803120, out _), boss, all, false, 1200, 2330, false)]),
                ("3", [new(Ui.BossCastBarData.SkillText(1803011, out _), boss, all, false, 6000, 16000, false)]),
                ("4", [new(loc["Combat.Mechanic.LudraSafe"], boss, all, false, 13500, 16000, false)]),
                ("5", [new(loc["Combat.Mechanic.LudraNorth"], boss, all, false, 12000, 40000, false)]),
                ("6", [new(Ui.BossCastBarData.SkillText(1803390, out _), boss, all, false, 1500, 3000, false)]),
                ("7", [new(Ui.BossCastBarData.SkillText(1803290, out _), boss, all, false, 1500, 3000, false)]),
                ("8", [new(Ui.BossCastBarData.SkillText(1803370, out _), boss, all, false, 900, 2000, false)]),
                ("9", [new(Ui.BossCastBarData.SkillText(1803360, out _), boss, all, false, 1200, 2500, false)]),
                ("10", [new(Ui.BossCastBarData.SkillText(1803160, out _), boss, all, false, 700, 1500, false)]),
            };
            if (args.Length > 2 && args[2] == "dramata")
            {
                // Dying Dramata's Nest: cast-shot <file.png> dramata
                Ui.LocalizationManager.Instance.Language = "fr";
                all = loc["Combat.AllAround"];
                (string, Ui.CastRowData[]) Row(int id, string by, int ms, bool you = false) =>
                    ("", [new(you ? loc[Ui.BossCastBarData.MechanicKey(id) + "You"] : Ui.BossCastBarData.SkillText(id, out _), by, you ? loc["Combat.You"] : all, you, ms * 0.4, ms, false)]);
                const string first = "Nayatman d'éclosion", second = "Administrateur Nasium", last = "Durvati décomposée";
                moments = [Row(Ui.BossCastBarData.DramataLink, first, 10000), Row(Ui.BossCastBarData.DramataLink, first, 10000, true),
                    Row(1606200, second, 6000), Row(1604140, last, 4500), Row(1604230, last, 8500), Row(1604335, last, 4500), Row(1805110, last, 8000),
                    Row(1604190, last, 7000), Row(1805125, last, 7000), Row(1604090, last, 2000), Row(1604150, last, 6500), Row(1604330, last, 7500), Row(Ui.BossCastBarData.DramataHatch, last, 8000)];
            }

            if (args.Length > 2 && args[2] == "transcendance")
            {
                // the Transcendence spin, both ways: cast-shot <file.png> transcendance
                Ui.LocalizationManager.Instance.Language = "fr";
                all = loc["Combat.AllAround"];
                moments = [.. new[] { "S2SpinLeft", "S2BackRight", "S2SpinRight", "S2BackLeft" }.Select(key => ("", new Ui.CastRowData[] { new(loc["Combat.Mechanic." + key], "Pydeon des abysses", all, false, 700, 1670, false) }))];
            }

            if (args.Length > 2 && args[2] == "bingo")
            {
                // the Bingo's row with its safe cell and the grid: cast-shot <file.png> bingo [cell]
                Ui.LocalizationManager.Instance.Language = "fr";
                string safe = args.Length > 3 ? args[3] : "C4";
                moments = [("", [new(loc["Combat.Mechanic.LudraBingo"], boss, string.Format(loc["Combat.Mechanic.LudraBingoCell"], safe), false, 6000, 16000, false, Cell: safe)])];
            }

            var stack = new System.Windows.Controls.StackPanel { Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2A, 0x2F, 0x36)) };
            foreach (var (_, rows) in moments)
            {
                var view = new Ui.BossCastView { Width = 340, Margin = new System.Windows.Thickness(10, 6, 10, 6) };
                view.Show(rows);
                stack.Children.Add(view);
                if (rows.FirstOrDefault(r => r.Cell is not null)?.Cell is { } shownCell)
                {
                    var grid = new Ui.BingoGridView { Width = 340, Margin = new System.Windows.Thickness(10, 0, 10, 6) };
                    grid.Show(shownCell);
                    stack.Children.Add(grid);
                }
            }

            stack.Measure(new System.Windows.Size(360, double.PositiveInfinity));
            stack.Arrange(new System.Windows.Rect(stack.DesiredSize));
            stack.UpdateLayout();
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(stack.ActualWidth * 2), (int)Math.Ceiling(stack.ActualHeight * 2), 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(stack);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using (var file = File.Create(args[1]))
            {
                encoder.Save(file);
            }

            Console.WriteLine("cast-shot: written");
            return;
        }

        if (args.Length > 1 && args[0] == "boss-shot")
        {
            // The field boss window with an invented "my order" list, drawn into a picture (off screen): boss-shot <file.png>
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Ui/Styles/Shared.xaml", UriKind.Relative)));
            Ui.ThemeManager.Apply(app, null, null);
            var some = Aion2.Aion2FieldBosses.Maps.SelectMany(m => m.Bosses).Select(b => b.Npc).Take(40).ToList();
            var window = new Ui.FieldBossWindow([some[3], some[0], some[5], some[1]]) { Left = -20000, Top = 0, Height = 520, ShowActivated = false, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual };
            window.Show();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                var content = (System.Windows.FrameworkElement)window.Content;
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth * 2), (int)Math.Ceiling(window.ActualHeight * 2), 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(content);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var file = File.Create(args[1]))
                {
                    encoder.Save(file);
                }

                Console.WriteLine("boss-shot: written");
                window.Close();
                app.Shutdown();
            };
            timer.Start();
            app.Run();
            return;
        }

        if (args.Length > 1 && args[0] == "selfdebuff-shot")
        {
            // The crowd-control alert with invented debuffs, drawn into a picture (off screen): selfdebuff-shot <file.png>
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Ui/Styles/Shared.xaml", UriKind.Relative)));
            Ui.ThemeManager.Apply(app, null, null);
            var panel = new Ui.SelfDebuffPanel(new Aion2.Aion2EntityDirectory()) { Left = -20000, Top = 0, ShowActivated = false };
            Ui.LocalizationManager.Instance.Language = "fr";
            // real effects seen in Stacy's captures, their kind read like in a fight (debuff_kinds.json)
            Ui.SelfDebuffPanel.Row Real(long effect, double left, double total) => new(Ui.SelfDebuffPanel.StateOf(Aion2.Aion2PartyDebuffs.KindOf(effect)), Ui.SelfDebuffPanel.IconOf(effect), left, total);
            panel.Fill([Real(16009201, 2.4, 3), Real(140500002, 4.6, 6), Real(12000540, 1.3, 2)]);
            panel.Show();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                var content = (System.Windows.FrameworkElement)panel.Content;
                content.UpdateLayout();
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth * 2), (int)Math.Ceiling(content.ActualHeight * 2), 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(content);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var file = File.Create(args[1]))
                {
                    encoder.Save(file);
                }

                Console.WriteLine("selfdebuff-shot: written");
                panel.ClosePanel();
                app.Shutdown();
            };
            timer.Start();
            app.Run();
            return;
        }

        if (args.Length > 1 && args[0] == "debuff-shot")
        {
            // The healers' debuff card with invented debuffs, drawn into a picture (off screen): debuff-shot <file.png>
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Ui/Styles/Shared.xaml", UriKind.Relative)));
            Ui.ThemeManager.Apply(app, null, null);
            var panel = new Ui.DebuffPanel(new Aion2.Aion2EntityDirectory()) { Left = -20000, Top = 0, ShowActivated = false };
            Ui.LocalizationManager.Instance.Language = "fr";
            string Kind(long effect) => Aion2.Aion2PartyDebuffs.KindOf(effect) is { } k ? Ui.LocalizationManager.Instance["Debuff.Kind." + k] : Ui.LocalizationManager.Instance["Debuff.Generic"];
            panel.Fill([
                (Kind(18036604), new List<string?> { "Templar", "Ranger", "Cleric" }, 7.6),
                (Kind(12000540), new List<string?> { "Gladiator", "Sorcerer" }, 1.8),
                (Kind(18037204), new List<string?> { "Chanter" }, 12.1),
            ]);
            panel.Show();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                var content = (System.Windows.FrameworkElement)panel.Content;
                content.UpdateLayout();
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth * 2), (int)Math.Ceiling(content.ActualHeight * 2), 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(content);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var file = File.Create(args[1]))
                {
                    encoder.Save(file);
                }

                Console.WriteLine("debuff-shot: written");
                panel.ClosePanel();
                app.Shutdown();
            };
            timer.Start();
            app.Run();
            return;
        }

        if (args.Length > 1 && args[0] == "update-shot")
        {
            // The message shown before the meter closes to update, drawn into a picture (off screen): update-shot <file.png>
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Ui/Styles/Shared.xaml", UriKind.Relative)));
            Ui.ThemeManager.Apply(app, null, null);
            var card = Ui.UpdateNoticeWindow.BuildCard("1.1.121");
            var window = new System.Windows.Window
            {
                WindowStyle = System.Windows.WindowStyle.None, AllowsTransparency = true, Background = System.Windows.Media.Brushes.Transparent, ShowInTaskbar = false,
                Left = -20000, Top = 0, SizeToContent = System.Windows.SizeToContent.WidthAndHeight, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Content = card,
            };
            window.Show();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                card.UpdateLayout();
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth * 2), (int)Math.Ceiling(window.ActualHeight * 2), 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(card);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var file = File.Create(args[1]))
                {
                    encoder.Save(file);
                }

                Console.WriteLine("update-shot: written");
                window.Close();
                app.Shutdown();
            };
            timer.Start();
            app.Run();
            return;
        }

        if (args.Length > 1 && args[0] == "run-deaths")
        {
            // The "Morts du donjon" table from a recording, as the meter would build it live (a check once a second of the recording's time): run-deaths <recording.jsonl>
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            Ui.MainWindow.Headless = true;
            var window = new Ui.MainWindow();
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var type = typeof(Ui.MainWindow);
            var source = new Aion2.Aion2PacketCombatSource(Aion2.Protocol.Aion2Protocol.Load());
            type.GetField("_source", flags)!.SetValue(window, source);
            var tick = type.GetMethod("OnPollTimerTick", flags)!;
            var check = type.GetMethod("CheckLudraRun", flags)!;
            DateTime last = DateTime.MinValue;
            foreach (var segment in Aion2.Capture.SegmentRecording.Read(args[1])
                .Where(s => s.Source.EndsWith(":13328", StringComparison.Ordinal) || s.Destination.EndsWith(":13328", StringComparison.Ordinal))
                .Select(s => s with { FromServer = s.Source.EndsWith(":13328", StringComparison.Ordinal) }))
            {
                source.Ingest(segment);
                if (segment.Timestamp - last >= TimeSpan.FromSeconds(1))
                {
                    last = segment.Timestamp;
                    tick.Invoke(window, new object?[] { null, EventArgs.Empty });
                    check.Invoke(window, null);
                }
            }

            tick.Invoke(window, new object?[] { null, EventArgs.Empty });
            check.Invoke(window, null);
            var data = (Ui.RunDeathsData)type.GetMethod("BuildRunDeaths", flags)!.Invoke(window, null)!;
            Console.WriteLine("run-deaths: " + string.Join(" | ", data.Bosses.Select(b => $"{b.Name} {b.Start:HH:mm:ss}-{b.End:HH:mm:ss}")));
            foreach (var row in data.Rows)
            {
                Console.WriteLine($"run-deaths: {data.NameOf(row.PlayerId),-16} {string.Join(" ", row.PerBoss.Select(d => d?.ToString() ?? "-")),-14} total {row.Total?.ToString() ?? "-"}");
            }

            return;
        }

        if (args.Length > 2 && args[0] == "window-test")
        {
            // Before a release: the overlay as a real window (native handle, hooks, hotkeys, theme animations), kept far off the screen and never given the focus, fed with a recording:
            // window-test <recording> <file.png> [server-port]. Nothing is captured or sent (Headless), and it works on a throwaway data folder: the player's own meter may be running.
            string scratch = Directory.CreateTempSubdirectory("window-test-").FullName;
            typeof(AppDataFolder).GetField("_path", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.SetValue(null, scratch);
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Ui/Styles/Shared.xaml", UriKind.Relative)));
            string theme = Environment.GetEnvironmentVariable("SHOT_THEME") ?? "Dark";
            Ui.ThemeManager.Apply(app, theme, null);
            Ui.MainWindow.Headless = true;
            var errors = new List<string>();
            app.DispatcherUnhandledException += (_, e) => { errors.Add(e.Exception.ToString()); e.Handled = true; };
            var window = new Ui.MainWindow { WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
            Ui.ThemeManager.Apply(app, theme, null); // the constructor put the saved theme back
            var type = typeof(Ui.MainWindow);
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            type.GetField("_themeName", flags)!.SetValue(window, theme);
            var source = new Aion2.Aion2PacketCombatSource(Aion2.Protocol.Aion2Protocol.Load());
            type.GetField("_source", flags)!.SetValue(window, source);
            window.Show();
            type.GetMethod("ApplySeasonLooks", flags)!.Invoke(window, null);
            type.GetMethod("SetHideUi", flags)!.Invoke(window, null);
            window.Left = -20000;
            window.Opacity = 1;
            bool midnight = Environment.GetEnvironmentVariable("SHOT_MIDNIGHT") == "1"; // as if the date had just changed: Christmas still drawn, the theme now another one; the meter's own timer must follow
            if (midnight)
            {
                Ui.ThemeManager.Apply(app, "Christmas", null);
                type.GetField("_themeName", flags)!.SetValue(window, "Christmas");
                type.GetMethod("ApplySeasonLooks", flags)!.Invoke(window, null);
                type.GetField("_themeName", flags)!.SetValue(window, theme);
                Ui.ThemeManager.Mode = theme;
            }

            string port = ":" + (args.Length > 3 ? args[3] : "13328");
            foreach (var segment in Aion2.Capture.SegmentRecording.Read(args[1]).Where(s => s.Source.EndsWith(port, StringComparison.Ordinal) || s.Destination.EndsWith(port, StringComparison.Ordinal)))
            {
                source.Ingest(segment with { FromServer = segment.Source.EndsWith(port, StringComparison.Ordinal) });
            }

            IntPtr handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            var tick = type.GetMethod("OnPollTimerTick", flags)!;
            int ticks = 0;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += (_, _) =>
            {
                tick.Invoke(window, new object?[] { null, EventArgs.Empty });
                SendTestMessage(handle, 0x0400 + 77, unchecked((IntPtr)0x7FFF_FFFF_FFFF_FFF0), IntPtr.Zero); // a 64-bit wParam crashed 0.9.13 and 0.9.14
                SendTestMessage(handle, 0x0312, (IntPtr)0x7FFFFFF0, IntPtr.Zero); // WM_HOTKEY of nobody
                if (++ticks < 10)
                {
                    return;
                }

                timer.Stop();
                var content = (System.Windows.FrameworkElement)window.Content;
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(Math.Max(1, (int)(content.ActualWidth * 2)), Math.Max(1, (int)(content.ActualHeight * 2)), 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(content);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var file = File.Create(args[2]))
                {
                    encoder.Save(file);
                }

                int rows = ((System.Collections.IList)type.GetField("_rows", flags)!.GetValue(window)!).Count;
                bool good = errors.Count == 0 && window.IsVisible && handle != IntPtr.Zero && window.Left < -5000 && rows > 0 && window.ActualHeight < 170 + 40 * rows && Ui.ThemeManager.CurrentTheme == Ui.ThemeManager.Effective(theme, DateTime.Now); // no taller than its rows: a skin's frame once stretched it to the screen
                Console.WriteLine($"window-test: {(good ? "OK" : "FAILED")} - visible {window.IsVisible}, at {window.Left:0}, {window.ActualWidth:0} x {window.ActualHeight:0}, {rows} rows, theme {Ui.ThemeManager.CurrentTheme}, {errors.Count} error(s)");
                errors.ForEach(Console.WriteLine);
                Environment.Exit(good ? 0 : 1);
            };
            timer.Start();
            app.Run();
            return;
        }

        if (args.Length > 2 && args[0] == "overlay-shot")
        {
            // The overlay's rows drawn into a picture from a recording, never shown: overlay-shot <recording.jsonl> <file.png> [server-port]
            // SHOT_THEME=Christmas (or Winter, Halloween...) draws that theme instead of the one picked in the settings; Dark>Christmas>Dark goes through several, as a player who changes his mind.
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            var settings = Ui.MeterSettings.Load();
            if (Environment.GetEnvironmentVariable("SHOT_THEME") is { Length: > 0 } shotTheme)
            {
                settings.Theme = shotTheme.Split('>')[^1];
            }

            Ui.ThemeManager.Apply(app, settings.Theme, settings.FontSize);
            Ui.MainWindow.Headless = true;
            var window = new Ui.MainWindow();
            if (Environment.GetEnvironmentVariable("SHOT_THEME") is { Length: > 0 } again)
            {
                foreach (string step in again.Split('>'))
                {
                    Ui.ThemeManager.Apply(app, step, settings.FontSize); // the window's constructor put the saved theme back
                    typeof(Ui.MainWindow).GetField("_themeName", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(window, step);
                    typeof(Ui.MainWindow).GetMethod("ApplySeasonLooks", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(window, null);
                }
            }

            if (Environment.GetEnvironmentVariable("SHOT_LANG") is { Length: > 0 } shotLang)
            {
                Ui.LocalizationManager.Instance.Language = shotLang; // SHOT_LANG=en / fr / de: the overlay's words in that language
            }

            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var type = typeof(Ui.MainWindow);
            var source = new Aion2.Aion2PacketCombatSource(Aion2.Protocol.Aion2Protocol.Load());
            type.GetField("_source", flags)!.SetValue(window, source);
            type.GetField("_detailedRows", flags)!.SetValue(window, true);
            var tick = type.GetMethod("OnPollTimerTick", flags)!;
            int port = args.Length > 3 ? int.Parse(args[3]) : 13328;
            foreach (var segment in Aion2.Capture.SegmentRecording.Read(args[1])
                .Where(s => s.Source.EndsWith(":" + port, StringComparison.Ordinal) || s.Destination.EndsWith(":" + port, StringComparison.Ordinal))
                .Select(s => s with { FromServer = s.Source.EndsWith(":" + port, StringComparison.Ordinal) }))
            {
                source.Ingest(segment);
            }

            for (int i = 0; i < 3; i++)
            {
                tick.Invoke(window, new object?[] { null, EventArgs.Empty });
            }

            // SHOT_NAMES=Lyra,Kaelden,...: invented names in the rows, a picture for the site shows no real player
            if (Environment.GetEnvironmentVariable("SHOT_NAMES") is { Length: > 0 } shotNames)
            {
                string[] invented = shotNames.Split(',');
                var named = (System.Collections.IList)type.GetField("_rows", flags)!.GetValue(window)!;
                for (int i = 0; i < named.Count && i < invented.Length; i++)
                {
                    ((Ui.PlayerRow)named[i]!).Name = invented[i];
                }
            }

            type.GetMethod("UpdateEventTimers", flags)!.Invoke(window, null); // the footer (timers, ranking points) as it stands at the end

            // preview of the healers' cleanse mark on the second row
            if (args.Length > 4 && args[4] == "debuff" && ((System.Collections.IList)type.GetField("_rows", flags)!.GetValue(window)!) is { Count: > 1 } shown)
            {
                ((Ui.PlayerRow)shown[1]!).DebuffCount = 1;
            }

            // preview of the three detail figures (healing, damage received, deaths) with a death on the first row
            if (args.Length > 4 && args[4] == "debuff" && ((System.Collections.IList)type.GetField("_rows", flags)!.GetValue(window)!) is { Count: > 0 } all)
            {
                foreach (Ui.PlayerRow r in all)
                {
                    r.DetailParts = Ui.PlayerRow.DetailHeal | Ui.PlayerRow.DetailTaken | Ui.PlayerRow.DetailDeaths;
                }

                ((Ui.PlayerRow)all[0]!).DetailDeathCount = 2;
            }

            if (Environment.GetEnvironmentVariable("SHOT_FOOTER") == "1") // the footer line alone (it falls under the cut of an empty overlay)
            {
                var footer = (System.Windows.FrameworkElement)window.FindName("OverlayEventsText");
                footer.Measure(new System.Windows.Size(320, double.PositiveInfinity));
                footer.Arrange(new System.Windows.Rect(footer.DesiredSize));
                var fb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(footer.ActualWidth * 2) + 2, (int)Math.Ceiling(footer.ActualHeight * 2) + 2, 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
                fb.Render(footer);
                var fe = new System.Windows.Media.Imaging.PngBitmapEncoder();
                fe.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(fb));
                using var ff = File.Create(args[2]);
                fe.Save(ff);
                Console.WriteLine("overlay-shot: footer written");
                return;
            }

            var panel = (System.Windows.FrameworkElement)window.FindName("CompactOverlayPanel");
            panel.Visibility = System.Windows.Visibility.Visible;
            // SHOT_W / SHOT_H: the overlay's size in the picture (the frame of a skin needs room around the rows)
            double shotW = double.TryParse(Environment.GetEnvironmentVariable("SHOT_W"), System.Globalization.CultureInfo.InvariantCulture, out var sw) ? sw : panel.Width > 0 ? panel.Width : 320;
            bool fixedH = double.TryParse(Environment.GetEnvironmentVariable("SHOT_H"), System.Globalization.CultureInfo.InvariantCulture, out var sh);
            if (Environment.GetEnvironmentVariable("SHOT_W") is { Length: > 0 } || Environment.GetEnvironmentVariable("SHOT_ROOM") is { Length: > 0 })
            {
                panel.Width = shotW;
                var scale = (System.Windows.Media.ScaleTransform)window.FindName("CompactOverlayScale");
                scale.ScaleX = scale.ScaleY = 1; // the picture at size 1, the margin of a skin kept out of the drawing
                panel.Margin = new System.Windows.Thickness(0);
            }
            if (fixedH) { panel.Height = sh; }
            panel.Measure(new System.Windows.Size(Environment.GetEnvironmentVariable("SHOT_ROOM") is { Length: > 0 } ? double.PositiveInfinity : shotW, fixedH ? sh : double.PositiveInfinity));
            panel.Arrange(new System.Windows.Rect(panel.DesiredSize));
            panel.UpdateLayout();
            if (double.TryParse(Environment.GetEnvironmentVariable("SHOT_ROOM"), System.Globalization.CultureInfo.InvariantCulture, out var shotRoom))
            {
                // SHOT_ROOM=30: that many points kept around the panel, for what a skin draws outside it (the anvil of the Forge, a garland)
                var visual = new System.Windows.Media.DrawingVisual();
                System.Windows.Rect whole = System.Windows.Media.VisualTreeHelper.GetDescendantBounds(panel);
                using (var dc = visual.RenderOpen())
                {
                    dc.DrawRectangle(new System.Windows.Media.VisualBrush(panel) { ViewboxUnits = System.Windows.Media.BrushMappingMode.Absolute, Viewbox = whole, Stretch = System.Windows.Media.Stretch.Fill },
                        null, new System.Windows.Rect(shotRoom, shotRoom, whole.Width, whole.Height));
                }

                var around = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling((whole.Width + shotRoom * 2) * 2), (int)Math.Ceiling((whole.Height + shotRoom * 2) * 2), 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
                around.Render(visual);
                var aroundPng = new System.Windows.Media.Imaging.PngBitmapEncoder();
                aroundPng.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(around));
                using var aroundFile = File.Create(args[2]);
                aroundPng.Save(aroundFile);
                Console.WriteLine($"overlay-shot: written with {shotRoom} around");
                return;
            }

            // the margin a skin gives the panel (and the overlay's scale) push the drawing past ActualWidth: leave room for it
            double extra = Environment.GetEnvironmentVariable("SHOT_W") is { Length: > 0 } ? 300 : 0;
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling((panel.ActualWidth + extra) * 2), (int)Math.Ceiling((panel.ActualHeight + extra) * 2), 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(panel);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using (var file = File.Create(args[2]))
            {
                encoder.Save(file);
            }

            Console.WriteLine($"overlay-shot: written {panel.ActualWidth}x{panel.ActualHeight}");
            return;
        }

        if (args.Length > 1 && args[0] == "forge-shot")
        {
            // The moving parts of the basic theme's skin (crystals, embers) after a few seconds of life, off screen: forge-shot <file.png>; prints how many embers are seen
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            var skin = Ui.Skin.SkinPack.Load("forge")!;
            var host = new System.Windows.Controls.Grid { Width = 330, Height = 160, Margin = new System.Windows.Thickness(30) };
            host.Children.Add(Ui.Skin.SkinFrame.Build(skin)!);
            Ui.Skin.SkinForge.Start(host, skin);
            var back = new System.Windows.Controls.Border { Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x0B, 0x0F, 0x17)), Child = host };
            var window = new System.Windows.Window
            {
                WindowStyle = System.Windows.WindowStyle.None, ShowInTaskbar = false, ShowActivated = false, Left = -20000, Top = 0,
                SizeToContent = System.Windows.SizeToContent.WidthAndHeight, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Content = back,
            };
            window.Show();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(back.ActualWidth * 2), (int)Math.Ceiling(back.ActualHeight * 2), 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(back);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var file = File.Create(args[1]))
                {
                    encoder.Save(file);
                }

                Console.WriteLine($"forge-shot: written, {Ui.Skin.SkinForge.EmbersIn(host)} embers");
                window.Close();
                app.Shutdown();
            };
            timer.Start();
            app.Run();
            return;
        }

        if (args.Length > 1 && args[0] == "banner-shot")
        {
            // The message shown before the meter closes to update, drawn into a picture (off screen): banner-shot <file.png>
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Ui/Styles/Shared.xaml", UriKind.Relative)));
            Ui.ThemeManager.Apply(app, null, null);
            var card = Ui.TeaseBanner.BuildContent([("Cube à proximité · 23 m · ▲", true)], small: true);
            var window = new System.Windows.Window
            {
                WindowStyle = System.Windows.WindowStyle.None, AllowsTransparency = true, Background = System.Windows.Media.Brushes.Transparent, ShowInTaskbar = false,
                Left = -20000, Top = 0, SizeToContent = System.Windows.SizeToContent.WidthAndHeight, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Content = card,
            };
            window.Show();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                card.UpdateLayout();
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth * 2), (int)Math.Ceiling(window.ActualHeight * 2), 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(card);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var file = File.Create(args[1]))
                {
                    encoder.Save(file);
                }

                Console.WriteLine("banner-shot: written");
                window.Close();
                app.Shutdown();
            };
            timer.Start();
            app.Run();
            return;
        }

        if (args.Length > 0 && args[0] == "aion2-replay")
        {
            if (args.Length < 2)
            {
                Console.WriteLine("Usage: AionDPS aion2-replay <recording.jsonl> [server-port] [own-character-name]");
                Console.WriteLine("  Replays an aion2-record file through the same reassembly and decoder the live meter");
                Console.WriteLine("  uses and prints damage/heal per actor and per skill. No game, no network, no window.");
                return;
            }

            RunAion2ReplayMode(args[1], args.Length > 2 ? int.Parse(args[2]) : 13328, args.Length > 3 ? args[3] : null);
            return;
        }

        if (args.Length == 0 || args[0] == "gui")
        {
            // No App.xaml on purpose: an ApplicationDefinition item would generate its own Main
            // and collide with this one. Building System.Windows.Application by hand keeps the
            // console entry points and the GUI in the same exe without fighting over program entry.
            var app = new System.Windows.Application();
            AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write(e.ExceptionObject as Exception);
            try
            {
                // Before the first window exists: every window's brushes resolve through the
                // theme dictionary this merges in (see Ui/ThemeManager). Shared.xaml is
                // theme-independent (DynamicResource brush refs only) and merged once here so any
                // window can reference its styles (e.g. ShareBar) via StaticResource without
                // redefining them.
                app.Resources.MergedDictionaries.Add(
                    (System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Ui/Styles/Shared.xaml", UriKind.Relative)));
                Ui.MeterSettings startupSettings = Ui.MeterSettings.Load();
                Ui.ThemeManager.Apply(app, startupSettings.Theme, startupSettings.FontSize);
                app.Run(new Ui.MainWindow());
            }
            catch (Exception ex)
            {
                // Without a console there is nowhere for an unhandled startup exception to show
                // up, so the failure looks like nothing happening at all -- put it on screen
                // instead of letting the process die silently.
                System.Windows.MessageBox.Show(CrashLog.Message(CrashLog.Write(ex)), "Aion DPS Meter",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }

            return;
        }

        // Anything else is a typo far more often than it is an attempt at something real, so say
        // what the program accepts rather than failing silently or opening the window anyway.
        Console.WriteLine("Usage: AionDPS                       (no arguments: opens the meter window)");
        Console.WriteLine("       AionDPS selftest                     (runs the self-checks)");
        Console.WriteLine("       AionDPS aion2-record <out.jsonl> [ports]  (records Aion 2 game traffic for protocol calibration)");
    }

    /// <summary>
    /// Calibration recorder for the Aion 2 packet source (see Aion2/Protocol/Aion2Protocol.cs):
    /// captures the game-server TCP stream passively and writes it as JSON lines. The first real
    /// fight recorded this way is what turns opcodes.json from a template into a working layout,
    /// and then becomes a replayable SelfCheck fixture. Ports come from the argument, else from
    /// the shipped protocol file, else everything TCP is recorded.
    /// </summary>
    private static void RunAion2RecordMode(string outPath, string? portList)
    {
        var npcap = Aion2.Capture.NpcapAvailability.Detect();
        if (!npcap.IsInstalled)
        {
            Console.WriteLine($"aion2-record: Npcap is not installed - get it from {Aion2.Capture.NpcapAvailability.DownloadUrl}");
            Environment.Exit(1);
            return;
        }

        List<int> ports = portList is null
            ? Aion2.Protocol.Aion2Protocol.Load().ServerPorts.ToList()
            : portList.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();

        // Calibration defaults to every adapter (the game might run through a VPN adapter);
        // an explicit choice in Settings narrows it.
        string adapterId = Ui.MeterSettings.Load().CaptureAdapterId is { Length: > 0 } chosen ? chosen : Aion2.Capture.CaptureAdapters.AllAdapters;
        foreach (var adapter in Aion2.Capture.CaptureAdapters.List())
        {
            Console.WriteLine($"aion2-record: adapter {adapter.Label}{(adapter.Id == adapterId ? " <- selected" : "")}");
        }

        using var writer = new Aion2.Capture.SegmentRecording.Writer(outPath);
        using var capture = new Aion2.Capture.NpcapCaptureService(
            ports,
            writer.Write,
            (state, message) => Console.WriteLine($"aion2-record: [{state}] {message}"),
            adapterId);

        capture.Start();
        Console.WriteLine($"aion2-record: writing to {outPath} (filter \"{capture.Filter}\").");
        Console.WriteLine("aion2-record: to END the recording type  stop  and press Enter (closing this window also ends it).");
        Console.WriteLine("aion2-record: a plain Enter - for example one meant for the game's chat - does NOT stop it.");

        // A bare ReadLine() returned on any Enter and on end-of-input, which ended recordings by
        // accident (one stopped 13 minutes before the run it was meant for). Now only the word "stop"
        // ends it, and a closed input stream just keeps recording. A line every minute shows it lives.
        using var stopRequested = new ManualResetEventSlim();
        var reader = new Thread(() =>
        {
            while (Console.ReadLine() is { } line)
            {
                if (line.Trim().Equals("stop", StringComparison.OrdinalIgnoreCase))
                {
                    stopRequested.Set();
                    return;
                }

                Console.WriteLine("aion2-record: still recording - type  stop  to end it.");
            }
        }) { IsBackground = true };
        reader.Start();
        while (!stopRequested.Wait(TimeSpan.FromSeconds(60)))
        {
            Console.WriteLine($"aion2-record: recording ... {writer.Count} segment(s) so far ({DateTime.Now:HH:mm:ss}).");
        }

        Console.WriteLine($"aion2-record: {writer.Count} segment(s) from {capture.Packets} packet(s) written; server endpoint {capture.ServerEndpoint ?? "not seen"}.");
    }

    /// <summary>
    /// Runs the meter's real live path - the same Aion2PacketCombatSource with the same Settings
    /// (adapter, own character) - headless for a few seconds and prints what it sees: status text,
    /// frames, events and the top players. The fastest way to tell "capture sees nothing" from
    /// "decoder sees nothing" without a window.
    /// </summary>
    private static void RunAion2LiveMode(int seconds)
    {
        var settings = Ui.MeterSettings.Load();
        var protocol = Aion2.Protocol.Aion2Protocol.Load();
        using var source = new Aion2.Aion2PacketCombatSource(protocol, settings.CaptureAdapterId, settings.Aion2CharacterName);
        source.StatusChanged += status => Console.WriteLine($"aion2-live: [{status.State}] {status.Message}");
        Console.WriteLine($"aion2-live: adapter setting \"{settings.CaptureAdapterId ?? "(automatic)"}\", calibrated={protocol.IsCalibrated}, ports {string.Join(",", protocol.ServerPorts)}");
        source.Start();
        var events = new List<Combat.DamageEvent>();
        DateTime end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            Thread.Sleep(1000);
            events.AddRange(source.Poll(false).Damage);
        }

        Console.WriteLine($"aion2-live: {events.Count} damage/heal event(s) in {seconds}s");
        foreach (var actor in events.Where(e => !e.IsHeal).GroupBy(e => e.SourceObjectId).OrderByDescending(g => g.Sum(e => e.Amount)).Take(6))
        {
            Console.WriteLine($"  {source.Entities.NameFor(actor.Key) ?? actor.Key.ToString(),-22} damage {actor.Sum(e => e.Amount),9:N0}  hits {actor.Count(),4}");
        }
    }

    /// <summary>The real window logic with the real live capture, never shown: ticks once a second
    /// like the window's timer, presses Clear a third of the way through, and prints the row list
    /// every few seconds - to tell a capture/decoder problem from a window problem on a live game.</summary>
    private static void RunAion2UiLiveMode(int seconds)
    {
        // Write through at once and end the process by hand: the capture threads keep it alive
        // otherwise, and a killed process loses whatever stdout had buffered.
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
        var app = new System.Windows.Application();
        var settings = Ui.MeterSettings.Load();
        Ui.ThemeManager.Apply(app, settings.Theme, settings.FontSize);
        Ui.MainWindow.Headless = true;
        var window = new Ui.MainWindow();
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var type = typeof(Ui.MainWindow);
        Console.WriteLine("aion2-ui-live: window created, starting the live source...");
        type.GetMethod("StartChatLogTailing", flags)!.Invoke(window, new object?[] { settings });
        Console.WriteLine("aion2-ui-live: source started");
        var tick = type.GetMethod("OnPollTimerTick", flags)!;
        var clear = type.GetMethod("ClearDamageData", flags)!;
        var rows = (System.Collections.IList)type.GetField("_rows", flags)!.GetValue(window)!;
        var aggregator = type.GetField("_aggregator", flags)!.GetValue(window)!;
        var events = (System.Collections.ICollection)aggregator.GetType().GetProperty("Events")!.GetValue(aggregator)!;

        int clearAt = seconds / 3;
        for (int t = 1; t <= seconds; t++)
        {
            Thread.Sleep(1000);
            if (t <= 3)
            {
                Console.WriteLine($"[{t,3}s] ticking...");
            }

            tick.Invoke(window, new object?[] { null, EventArgs.Empty });
            if (t == clearAt)
            {
                clear.Invoke(window, null);
                Console.WriteLine($"[{t,3}s] >>> Clear pressed");
            }

            if (t % 5 == 0 || t == clearAt + 1)
            {
                string top = rows.Count > 0 ? string.Join(", ", rows.Cast<Ui.PlayerRow>().Take(3).Select(r => $"{r.Name} {r.Damage:N0}")) : "-";
                Console.WriteLine($"[{t,3}s] aggregator events {events.Count,5} | rows {rows.Count,3} | {top}");
            }
        }

        Environment.Exit(0);
    }

    private static void RunAion2UploadDryRun(string path, string serverName, int serverPort)
    {
        var app = new System.Windows.Application();
        var settings = Ui.MeterSettings.Load();
        Ui.ThemeManager.Apply(app, settings.Theme, settings.FontSize);
        Ui.MainWindow.Headless = true;
        var window = new Ui.MainWindow();
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var type = typeof(Ui.MainWindow);
        var source = new Aion2.Aion2PacketCombatSource(Aion2.Protocol.Aion2Protocol.Load());
        type.GetField("_source", flags)!.SetValue(window, source);
        var tick = type.GetMethod("OnPollTimerTick", flags)!;

        var segments = Aion2.Capture.SegmentRecording.Read(path)
            .Where(s => s.Source.EndsWith(":" + serverPort, StringComparison.Ordinal) || s.Destination.EndsWith(":" + serverPort, StringComparison.Ordinal))
            .Select(s => s with { FromServer = s.Source.EndsWith(":" + serverPort, StringComparison.Ordinal) })
            .ToList();
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
        var entries = (System.Collections.IList)type.GetField("_mobBossEntries", flags)!.GetValue(window)!;
        var build = type.GetMethod("BuildEncounterUpload", flags, null, new[] { typeof(int), typeof(string), typeof(string) }, null)!;
        string fingerprint = "aion2:" + serverName.ToLowerInvariant().Replace(' ', '-');

        // The meter clears its rows at a later map change, and an upload is built from the rows - so
        // like a real user, build while playing (after every step) and keep the fullest result per boss.
        var best = new Dictionary<int, Upload.EncounterUploadRequest>();
        int chunk = Math.Max(1, segments.Count / 400);
        for (int i = 0; i < segments.Count; i += chunk)
        {
            foreach (var segment in segments.Skip(i).Take(chunk))
            {
                source.Ingest(segment);
            }

            tick.Invoke(window, new object?[] { null, EventArgs.Empty });
            foreach (object entry in entries.Cast<object>().ToList())
            {
                var (targetId, _) = ((int, string))entry;
                if (build.Invoke(window, new object?[] { targetId, fingerprint, serverName }) is Upload.EncounterUploadRequest request
                    && (!best.TryGetValue(targetId, out var old) || request.Participants.Sum(p => p.TotalDamage) >= old.Participants.Sum(p => p.TotalDamage)))
                {
                    best[targetId] = request;
                }
            }
        }

        Console.WriteLine($"aion2-upload-dryrun: {segments.Count} segments played; uploads that would be sent:");
        int uploads = 0;
        foreach (var (targetId, request) in best)
        {
            uploads++;
            Console.WriteLine($"  {request.BossNpcName} (entity {targetId}) NPC id {request.BossNpcId}, game {request.Game}, server {request.ServerName} [{request.ServerFingerprint}], {request.StartedAt:HH:mm:ss}-{request.EndedAt:HH:mm:ss} UTC, {request.Participants.Count} participant(s), {request.Participants.Count(p => p.IsSelf)} self");
            foreach (var p in request.Participants.OrderByDescending(x => x.TotalDamage))
            {
                Console.WriteLine($"      {p.Name,-12} {p.ClassName,-13} self={p.IsSelf,-5} damage {p.TotalDamage,9:N0} taken {p.DamageTaken,8:N0} heal {p.TotalHealing,7:N0} guild {p.Guild ?? "-"} profile {(p.Profile is null ? "-" : p.Profile.Source)}");
            }
        }

        Console.WriteLine($"aion2-upload-dryrun: {uploads} upload(s) would be sent. Nothing was sent.");
        Environment.Exit(0);
    }

    private static void RunAion2UiTestMode(string path, int serverPort)
    {
        {
            var app = new System.Windows.Application();
            var settings = Ui.MeterSettings.Load();
            Ui.ThemeManager.Apply(app, settings.Theme, settings.FontSize);
            Ui.MainWindow.Headless = true;
        var window = new Ui.MainWindow();
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var type = typeof(Ui.MainWindow);

            // Not Start()ed: no capture, the recording is fed in by hand, one chunk per timer tick.
            var source = new Aion2.Aion2PacketCombatSource(Aion2.Protocol.Aion2Protocol.Load());
            type.GetField("_source", flags)!.SetValue(window, source);
            var tick = type.GetMethod("OnPollTimerTick", flags)!;
            var clear = type.GetMethod("ClearDamageData", flags)!;
            var rows = (System.Collections.IList)type.GetField("_rows", flags)!.GetValue(window)!;

            var segments = Aion2.Capture.SegmentRecording.Read(path)
                .Where(s => s.Source.EndsWith(":" + serverPort, StringComparison.Ordinal) || s.Destination.EndsWith(":" + serverPort, StringComparison.Ordinal))
                .Select(s => s with { FromServer = s.Source.EndsWith(":" + serverPort, StringComparison.Ordinal) })
                .ToList();
            int chunk = Math.Max(1, segments.Count / 60);
            int next = 0;

            string Describe() => $"{rows.Count} row(s)" + (rows.Count > 0 ? ": " + string.Join(", ", rows.Cast<Ui.PlayerRow>().Take(4).Select(r => $"{r.Name} {r.Damage:N0}")) : "");
            void Play(int ticks)
            {
                for (int i = 0; i < ticks && next < segments.Count; i++)
                {
                    foreach (var segment in segments.Skip(next).Take(chunk))
                    {
                        source.Ingest(segment);
                    }

                    next += chunk;
                    tick.Invoke(window, new object?[] { null, EventArgs.Empty });
                }
            }

            Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
            Console.WriteLine($"aion2-ui-test: {segments.Count} segments fed from a second thread (like the capture), the window ticks once per 500 ms");

            // The feeder is the "capture thread": it hands segments to the source in small bursts.
            bool feederDone = false;
            var feeder = new Thread(() =>
            {
                try
                {
                    while (next < segments.Count)
                    {
                        foreach (var segment in segments.Skip(next).Take(chunk))
                        {
                            source.Ingest(segment);
                        }

                        next += chunk;
                        Thread.Sleep(250);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  !! feeder thread died: {ex.GetType().Name}: {ex.Message}");
                }

                feederDone = true;
            });
            feeder.Start();

            int ticks = 0;
            bool cleared = false;
            while (!feederDone && ticks < 400)
            {
                Thread.Sleep(500);
                tick.Invoke(window, new object?[] { null, EventArgs.Empty });
                ticks++;
                if (!cleared && next > segments.Count / 3)
                {
                    clear.Invoke(window, null);
                    cleared = true;
                    Console.WriteLine($"  [tick {ticks}] >>> Clear pressed: {Describe()}");
                }

                if (ticks % 10 == 0)
                {
                    Console.WriteLine($"  [tick {ticks}] fed {next}/{segments.Count} | {Describe()}");
                }
            }

            Console.WriteLine($"  end: {Describe()} (feeder finished: {feederDone})");
            Environment.Exit(0);
        }
    }

    /// <summary>The hit points of a boss at a moment, in percent of the most seen ("?" when none was read in the 20 s before).</summary>
    private static string HpShare(Aion2.Aion2EntityDirectory entities, int actor, DateTime at)
    {
        var samples = entities.HitPoints.SamplesAround(actor, at.AddSeconds(-20), at);
        return samples.Count > 0 && entities.HitPoints.HighestSeen(actor) is long top and > 0 ? $"{samples[^1].Hp * 100.0 / top:F0} %" : "?";
    }

    private static void RunAion2ReplayMode(string path, int serverPort, string? ownName)
    {
        // A replay must never write the player's own weekly counters (NoteGoods saves the shop scrolls).
        Aion2.ChecklistManual.PathOverride = Path.Combine(Path.GetTempPath(), $"aion2-replay-checklist-{Environment.ProcessId}.json");
        var protocol = Aion2.Protocol.Aion2Protocol.Load();
        using var source = new Aion2.Aion2PacketCombatSource(protocol);
        if (Environment.GetEnvironmentVariable("REPLAY_AS")?.Split(':') is [var savedName, var savedServer, var savedClass] && source.Entities is Aion2.Aion2EntityDirectory savedIn)
        {
            savedIn.RestoreFrom(new Aion2.Aion2SavedCharacter { Name = savedName, ServerId = int.Parse(savedServer), ClassCode = int.Parse(savedClass), Level = 45 });
        }
        (source.Entities as Aion2.Aion2EntityDirectory)?.SetConfiguredLocalName(ownName);
        var marks = new List<int>();
        if (source.Entities is Aion2.Aion2EntityDirectory watched)
        {
            watched.LocalTargetChanged += marks.Add;
        }

        // REPLAY_CASTS=1 : chronologie des sorts préparés par les boss (0x0938) et des coups de ces sorts, pour nommer les
        // mécaniques d'un nouveau boss (skill « nouveau boss Aion », 14/12/2026). Rien n'est écrit, sortie console seulement.
        var windups = new List<Aion2.CastNotice>();
        if (Environment.GetEnvironmentVariable("REPLAY_CASTS") == "1" && source.Entities is Aion2.Aion2EntityDirectory castDir)
        {
            castDir.Casts.Windup += windups.Add;
        }

        DateTime? barStart = null;
        DateTime barLast = default;
        string barShown = "";
        var barCalls = new Ui.MechanicCalls();
        if (Environment.GetEnvironmentVariable("REPLAY_BAR") == "1")
        {
            Ui.LocalizationManager.Instance.Language = "fr";
            Ui.BossCastBarData.ShowBingoCell = true;
        }

        var events = new List<Combat.DamageEvent>();
        var kills = new List<Combat.Sources.KillEvent>();
        var watch = new Ui.PvpWatch();
        var alerts = new List<string>();
        int segments = 0;
        foreach (Aion2.Capture.TcpSegment segment in Aion2.Capture.SegmentRecording.Read(path))
        {
            // The recording holds every TCP stream of the machine; only the game server's counts,
            // and the direction is decided by the port (the recorder's own flag is a guess when it
            // ran without a port filter).
            bool fromServer = segment.Source.EndsWith(":" + serverPort, StringComparison.Ordinal);
            if (!fromServer && !segment.Destination.EndsWith(":" + serverPort, StringComparison.Ordinal))
            {
                continue;
            }

            segments++;
            source.Ingest(segment with { FromServer = fromServer });
            var polled = source.Poll(false);
            // REPLAY_BAR=1 : ce que la barre des sorts du boss affiche (et dirait) au fil du combat, pour régler un timing sans jouer (21/12/2026)
            if (Environment.GetEnvironmentVariable("REPLAY_BAR") == "1" && source.Entities is Aion2.Aion2EntityDirectory barDir)
            {
                barStart ??= segment.Timestamp;
                for (DateTime at = barLast == default ? segment.Timestamp : barLast.AddMilliseconds(100); at <= segment.Timestamp; at = at.AddMilliseconds(100))
                {
                    var barRows = Ui.BossCastBarData.Build(barDir, at, "fr");
                    foreach (string call in barCalls.New(barRows))
                    {
                        Console.WriteLine($"aion2-replay: say {at:HH:mm:ss.f} {(at - barStart.Value).TotalSeconds,7:0.0} s  {call}");
                    }

                    string shown = string.Join(" | ", barRows.Select(r => r.Skill));
                    if (shown != barShown)
                    {
                        Console.WriteLine($"aion2-replay: bar {at:HH:mm:ss.f} {(at - barStart.Value).TotalSeconds,7:0.0} s  {(shown.Length == 0 ? "(vide)" : shown)}");
                        barShown = shown;
                    }

                    barLast = at;
                }
            }
            events.AddRange(polled.Damage);
            kills.AddRange(polled.Kills);
            if (source.Entities is Aion2.Aion2EntityDirectory pvpDirectory)
            {
                // The PvP watch as the live meter runs it: in the zone the recording names (the Abyss when it names none, as the oldest recordings).
                int zone = source.Position.ZoneFromFrame ? source.Position.ZoneId : 20;
                foreach (var alert in watch.Poll(pvpDirectory, zone, segment.Timestamp, near: true, targeted: true))
                {
                    alerts.Add($"{segment.Timestamp:HH:mm:ss} {alert.Kind} {alert.Name} power {alert.Power} zone {zone}");
                }
            }
        }

        Console.WriteLine($"aion2-replay: {segments} segment(s) on port {serverPort}, {events.Count} damage/heal event(s), calibrated={protocol.IsCalibrated}");
        if (windups.Count > 0 && source.Entities is Aion2.Aion2EntityDirectory named)
        {
            // les sorts d'un boss partagent leurs premiers chiffres (Ludra : 1803xxx) ; les coups de ces familles = où et quand ça touche
            var families = windups.Select(w => w.SkillId / 1000).ToHashSet();
            var start = windups[0].Start;
            var lines = windups.Select(w => (At: w.Start, Text: $"cast {w.Start:HH:mm:ss.f} {(w.Start - start).TotalSeconds,7:F1} s  {w.SkillId}  {w.DurationMs / 1000.0:F2} s  by {w.Actor} {named.NameFor(w.Actor) ?? "?"}  -> {w.Target}  hp {HpShare(named, w.Actor, w.Start)}"))
                .Concat(events.Where(e => !e.IsHeal && families.Contains(e.SkillId / 1000))
                    .GroupBy(e => (e.SkillId, Sec: (long)(e.Timestamp - start).TotalSeconds))
                    .Select(g => (At: g.Min(e => e.Timestamp), Text: $"hit  {g.Min(e => e.Timestamp):HH:mm:ss.f} {(g.Min(e => e.Timestamp) - start).TotalSeconds,7:F1} s  {g.Key.SkillId}  x{g.Count()} on {g.Select(e => e.TargetObjectId).Distinct().Count()} target(s), {g.Sum(e => e.Amount):N0} dmg")))
                .OrderBy(l => l.At);
            foreach (var line in lines) Console.WriteLine("aion2-replay: " + line.Text);
        }
        if (Environment.GetEnvironmentVariable("REPLAY_GROUP") == "1" && source.Entities is Aion2.Aion2EntityDirectory grouped) Console.WriteLine("aion2-replay: group " + Uri.EscapeDataString(string.Join(",", grouped.GroupForForge(events.Select(e => e.SourceObjectId).Distinct()).Select(g => $"{g.Name}@{g.Server}"))));
        if (int.TryParse(Environment.GetEnvironmentVariable("REPLAY_FROM_ID"), out int fromId)) foreach (var ev in events.Where(e => e.SourceObjectId == fromId && !e.IsHeal)) Console.WriteLine($"aion2-replay: from {ev.Timestamp:HH:mm:ss.fff} {ev.Amount} skill {ev.SkillId} summon {ev.FromSummon} tick {ev.IsTick}");
        if (int.TryParse(Environment.GetEnvironmentVariable("REPLAY_KINDS"), out int kindsMin)) // REPLAY_KINDS=30: per player and skill with that many hits, how they landed
        {
            foreach (var g in events.Where(e => !e.IsHeal && !e.IsTick && e.MultiHits is not null).GroupBy(e => (e.SourceObjectId, e.SkillId, e.FromSummon)).Where(g => g.Count() >= kindsMin).OrderBy(g => g.Key.SourceObjectId).ThenByDescending(g => g.Count()))
            {
                double Rate(Func<Combat.DamageEvent, bool> which) => 100.0 * g.Count(which) / g.Count();
                double Median(Func<Combat.DamageEvent, bool> which) => g.Where(which).Select(e => (double)e.Amount).Order().ToList() is { Count: > 4 } a ? a[a.Count / 2] : double.NaN;
                bool Plain(Combat.DamageEvent e) => e.Kind == Combat.HitKind.None;
                Console.WriteLine($"kinds {g.Key.SourceObjectId} {g.Key.SkillId} {(g.Key.FromSummon ? "S" : "-")} n={g.Count()} crit={Rate(e => e.IsCritical):0} perfect={Rate(e => e.Kind.HasFlag(Combat.HitKind.Perfect)):0} double={Rate(e => e.Kind.HasFlag(Combat.HitKind.Double)):0} multi={Rate(e => e.MultiHits > 0):0} extra=[{string.Join(" ", g.GroupBy(e => e.MultiHits).OrderBy(k => k.Key).Select(k => $"{k.Key}:{k.Count()}"))}] x2={Median(e => e.Kind == Combat.HitKind.Double) / Median(Plain):0.00} xperf={Median(e => e.Kind == Combat.HitKind.Perfect) / Median(Plain):0.00} xmulti={Median(e => Plain(e) && e.MultiHits > 0) / Median(e => Plain(e) && e.MultiHits == 0):0.00}");
            }
        }

        if (Environment.GetEnvironmentVariable("REPLAY_BONUS") == "1") // what each kind of hit added, per player
        {
            foreach (var g in events.Where(e => !e.IsHeal).GroupBy(e => e.SourceObjectId).Where(g => g.Count() >= 300).OrderByDescending(g => g.Count()))
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                Combat.HitBonus.Result? r = Combat.HitBonus.Of(g);
                Console.WriteLine($"bonus {g.Key} n={g.Count()} " + (r is null ? "-" : $"crit x{r.CritFactor:0.000} perfect x{r.PerfectFactor:0.000} multi x{r.MultiFactor:0.000} normal {100.0 * r.Normal / r.Total:0} crit {100.0 * r.Crit / r.Total:0} perfect {100.0 * r.Perfect / r.Total:0} double {100.0 * r.Double / r.Total:0} multi {100.0 * r.Multi / r.Total:0} exact {r.Total == g.Sum(e => e.Amount)}") + $" {clock.ElapsedMilliseconds} ms");
                if (r is not null) // the same two minutes at a time, as a boss fight: how often it can tell, and how far the critical factor is from the whole recording's
                {
                    var pieces = g.GroupBy(e => e.Timestamp.Ticks / TimeSpan.FromMinutes(2).Ticks).Where(p => p.Count() >= 60).Select(p => Combat.HitBonus.Of(p)).ToList();
                    var off = pieces.Where(p => p is not null).Select(p => Math.Abs(p!.CritFactor / r.CritFactor - 1)).Order().ToList();
                    Console.WriteLine($"bonus2 {g.Key} pieces={pieces.Count} told={off.Count} off={(off.Count > 0 ? off[off.Count / 2] : 0):0.000} worst={(off.Count > 0 ? off[^1] : 0):0.000}");
                }

                foreach (var s in g.Where(e => !e.IsTick).GroupBy(e => (e.SkillId, e.FromSummon)).Where(s => s.Count() >= 60).OrderByDescending(s => s.Count())) // the same, one skill at a time: is a critical worth the same everywhere?
                {
                    Combat.HitBonus.Result? one = Combat.HitBonus.Of(s);
                    Console.WriteLine($"bonus1 {g.Key} {s.Key.SkillId} {(s.Key.FromSummon ? "summon" : "own")} n={s.Count()} dmg={100.0 * s.Sum(e => e.Amount) / g.Sum(e => e.Amount):0.0}% crits={s.Count(e => e.IsCritical)} " + (one is null ? "-" : $"crit x{one.CritFactor:0.00} perfect x{one.PerfectFactor:0.00} multi x{one.MultiFactor:0.00}"));
                }
            }
        }

        if (Environment.GetEnvironmentVariable("REPLAY_HP") == "1" && source.Entities is Aion2.Aion2EntityDirectory lives) // the damage read against the hit points a monster lost
        {
            foreach (var g in events.Where(e => !e.IsHeal).GroupBy(e => e.TargetObjectId))
            {
                var samples = lives.HitPoints.SamplesAround(g.Key, g.Min(e => e.Timestamp).AddSeconds(-5), g.Max(e => e.Timestamp).AddSeconds(5));
                if (samples.Count < 5) { continue; }
                Console.WriteLine($"hp {g.Key} hits={g.Count()} from={samples[0].Hp} to={samples[^1].Hp} max={lives.HitPoints.HighestSeen(g.Key)} damage={g.Sum(e => e.Amount)} player={lives.IsKnownPlayer(g.Key)}");
            }
        }

        if (long.TryParse(Environment.GetEnvironmentVariable("REPLAY_BIG"), out long big)) foreach (var ev in events.Where(e => e.Amount >= big)) Console.WriteLine($"aion2-replay: big {ev.Timestamp:HH:mm:ss.fff} {ev.Amount:N0} skill {ev.SkillId} from {ev.SourceObjectId} to {ev.TargetObjectId}");
        if (Environment.GetEnvironmentVariable("REPLAY_POWER") == "1" && source.Entities is Aion2.Aion2EntityDirectory powered)
        {
            // what the meter would send to the forge (ForgeUpload.BuildPower), a line per batch; the key is a stand-in
            // (REPLAY_AS=name:server:class code stands in for the character saved from an earlier run, as in a meter started in the middle of the game)
            while (powered.Power.Take(DateTime.MaxValue, TimeSpan.Zero) is var (powerChanges, powerSnapshot))
            {
                if (Upload.ForgeUpload.BuildPower(new string('a', 32), "replay", powerChanges, powerSnapshot) is { } powerPayload)
                {
                    Console.WriteLine("aion2-replay: power " + Upload.ForgeUpload.ToJson(powerPayload));
                }
            }
        }

        if ((source.Entities as Aion2.Aion2EntityDirectory)?.Pantheon.Now is { } pantheon) Console.WriteLine($"aion2-replay: pantheon {pantheon.Owned.Count} owned, placed {string.Join(",", pantheon.Placed)}, owned {string.Join(",", pantheon.Owned)}");
        Console.WriteLine($"aion2-replay: bag read={Aion2.Aion2Stock.HasData}, hidden cube keys in bag={(Aion2.Aion2Stock.HiddenCubeKeys()?.ToString() ?? "unknown")}, zone={source.Position.ZoneId} map={source.Position.Map?.Key ?? "none"}, own power={(source.Entities as Aion2.Aion2EntityDirectory)?.OwnCombatPower?.ToString() ?? "unknown"}, cubes seen={source.Cubes.Arrivals}, keys in all places={Aion2.Aion2Stock.HiddenCubeKeyItems.Sum(i => Aion2.Aion2Stock.Count(i, Aion2.StockSources.All))}");
        foreach (var ticketOwner in Aion2.Aion2Tickets.Snapshot()) Console.WriteLine($"aion2-replay: corridor keys of {ticketOwner.Name}: {Aion2.Aion2Tickets.CorridorKeys(ticketOwner, DateTime.Now)?.ToString() ?? "to do"} (raw {ticketOwner.Tickets.GetValueOrDefault(Aion2.Aion2Tickets.CorridorKeysId)})");
        if (source.Position.Last is { } lastPlace)
        {
            Console.WriteLine($"aion2-replay: height: own z={source.Position.LastZ:F0} cm, nearest cube delta={source.Cubes.NearestHeightDelta(lastPlace.X, lastPlace.Y, source.Position.LastZ, lastPlace.At, true, true)?.ToString("F1") ?? "unknown"} m");
        }
        if (source.Entities is Aion2.Aion2EntityDirectory seenIn)
        {
            foreach (int id in seenIn.SeenProfileIds())
            {
                Console.WriteLine($"aion2-replay: seen {id} {seenIn.NameFor(id) ?? "?"} class {seenIn.SeenProfileOf(id)?.ClassId} power {seenIn.SeenProfileOf(id)?.CombatPower}");
            }

            // class told by the "player appeared" record against the one told by the skills used (Stacy, 2026-12-31: a mage not shown as one in PvP)
            foreach (var (id, votes) in seenIn.ClassVotes())
            {
                int? told = seenIn.SeenProfileOf(id)?.ClassId;
                Console.WriteLine($"aion2-replay: classes {id} {seenIn.NameFor(id) ?? "?"} told {(told is int c ? Aion2.Protocol.Aion2SkillNames.ClassFromCode(c * 4 + 1) : "-")} shown {seenIn.ClassOf(id)} votes {string.Join(",", votes.OrderByDescending(v => v.Value).Select(v => v.Key + "=" + v.Value))}");
            }

            var appeared = seenIn.AppearedPlayers();
            Console.WriteLine($"aion2-replay: own id {seenIn.LocalPlayerId} faction {seenIn.OwnFaction}; appeared {appeared.Count}: faction1 {appeared.Count(a => a.Value.Faction == 1)}, faction2 {appeared.Count(a => a.Value.Faction == 2)}, untold {appeared.Count(a => a.Value.Faction == 0)}");
            Console.WriteLine($"aion2-replay: own server {seenIn.OwnServer}; servers of those seen: " + string.Join(", ", seenIn.SeenProfileIds().GroupBy(i => seenIn.ServerOfId(i)).Select(g => $"{g.Key}x{g.Count()}")));
            Console.WriteLine($"aion2-replay: kills {kills.Count} (of players {kills.Count(k => k.VictimIsPlayer)}); of the local player {kills.Count(k => k.VictimObjectId == seenIn.LocalPlayerId)}, by the local player {kills.Count(k => k.KillerObjectId == seenIn.LocalPlayerId)}");
            if (Environment.GetEnvironmentVariable("REPLAY_KILLS") == "1") foreach (var k in kills) Console.WriteLine($"aion2-replay: kill {k.Timestamp:HH:mm:ss} killer {k.KillerObjectId} {(k.KillerObjectId is int ki ? seenIn.NameFor(ki) ?? "?" : "-")} owner {(k.KillerObjectId is int ko ? seenIn.SummonOwnerOf(ko)?.ToString() ?? "-" : "-")} victim {k.VictimObjectId} {seenIn.NameFor(k.VictimObjectId) ?? "?"} player {k.VictimIsPlayer}");
            Console.WriteLine($"aion2-replay: rank points {(Aion2.Aion2RankPoints.Now(DateTime.MinValue.AddYears(2026)) is { } rp ? $"session {rp.Session:+#;-#;0}" : "none")}; " + string.Join(", ", Aion2.Aion2RankPoints.History().Select(g => $"{g.At:HH:mm:ss} {g.Delta:+#;-#;0}{(g.Kill ? $" kill {g.Victim} ({g.VictimClass})" : "")}")));
            Console.WriteLine($"aion2-replay: own side {seenIn.OwnSide}; enemies {seenIn.HostilePlayerIds().Count} of the {seenIn.AppearedPlayers().Count} players seen, {seenIn.HostilePlayersInView().Count} still in view at the end");
            Console.WriteLine("aion2-replay: pvp alerts: " + string.Join(" | ", alerts));
            var log = seenIn.TargetLog();
            Console.WriteLine($"aion2-replay: target log {log.Count}; most aimed at: " + string.Join(", ", log.Where(t => t.Target > 0).GroupBy(t => t.Target).OrderByDescending(g => g.Count()).Take(6).Select(g => $"{g.Key}={seenIn.NameFor(g.Key) ?? "?"}x{g.Count()}")));
            Console.WriteLine("aion2-replay: aimed at own id: " + string.Join(", ", log.Where(t => t.Target == seenIn.LocalPlayerId).Select(t => $"{seenIn.NameFor(t.Actor) ?? t.Actor.ToString()}@{t.At:HH:mm:ss}")));
            var aims = seenIn.ActorTargets();
            Console.WriteLine($"aion2-replay: actor targets {aims.Count}, of players {aims.Count(a => appeared.ContainsKey(a.Key))}; on me now: " + string.Join(", ", aims.Where(a => a.Value.Target == seenIn.LocalPlayerId).Select(a => $"{seenIn.NameFor(a.Key) ?? a.Key.ToString()}(f{(appeared.TryGetValue(a.Key, out var ap) ? ap.Faction : -1)})")));
            Console.WriteLine("aion2-replay: marked " + string.Join(", ", marks.Select(m => $"{m}={seenIn.NameFor(m) ?? "?"}/{seenIn.SeenProfileOf(m)?.CombatPower}")));
        }

        foreach (Aion2.Capture.SegmentRecording.Marker marker in Aion2.Capture.SegmentRecording.ReadMarkers(path))
        {
            Console.WriteLine($"aion2-replay: marker {marker.At:HH:mm:ss.fff} {marker.Word}");
        }

        foreach ((DateTime at, string note) in Aion2.Capture.SegmentRecording.ReadNotes(path))
        {
            Console.WriteLine($"aion2-replay: note {at:HH:mm:ss.fff} {note}");
        }

        if (events.Count == 0)
        {
            return;
        }

        TimeSpan span = events.Max(e => e.Timestamp) - events.Min(e => e.Timestamp);
        Console.WriteLine($"aion2-replay: span {span:hh\\:mm\\:ss}");
        foreach (var actor in events.Where(e => !e.IsHeal).GroupBy(e => e.SourceObjectId).OrderByDescending(g => g.Sum(e => e.Amount)).Take(12))
        {
            long total = actor.Sum(e => e.Amount);
            int crits = actor.Count(e => e.IsCritical);
            Console.WriteLine($"  {source.Entities.NameFor(actor.Key) ?? actor.Key.ToString(),-22} damage {total,9:N0}  hits {actor.Count(),5}  crit {100.0 * crits / actor.Count(),4:F0}%");
            foreach (var skill in actor.GroupBy(e => e.Skill).OrderByDescending(g => g.Sum(e => e.Amount)).Take(3))
            {
                Console.WriteLine($"      {skill.Key,-26} {skill.Sum(e => e.Amount),9:N0} in {skill.Count(),4} hit(s), avg {skill.Average(e => e.Amount):F0}");
            }
        }

        if (source.Entities is Aion2.Aion2EntityDirectory directory)
        {
            Console.WriteLine("aion2-replay: " + directory.Describe());
        }

        if ((source.Entities as Aion2.Aion2EntityDirectory)?.LocalCharacter is { } character)
        {
            Console.WriteLine($"aion2-replay: character {character.Name}, class code {character.ClassCode}, level {character.Level}, {character.Equipment.Count} equipped item(s), server id {character.ServerId} = {Aion2.Protocol.Aion2Servers.NameOf(character.ServerId)}");
            var directory2 = (Aion2.Aion2EntityDirectory)source.Entities;
            foreach (var item in directory2.LocalEquipment)
            {
                var info = Aion2.Protocol.Aion2ItemCatalog.Find(item.ItemId);
                Console.WriteLine($"    slot {item.SlotIndex,2}: {info?.Name ?? item.ItemId.ToString()}{(item.Enchant > 0 ? " +" + item.Enchant : "")} (item level {info?.ItemLevel}, grade {info?.Grade}, tier {info?.Tier})");
            }

            var skillNames = Aion2.Protocol.Aion2SkillNames.Load();
            foreach (var board in directory2.LocalDaevanion)
            {
                var sum = Aion2.Protocol.Aion2DaevanionCatalog.Summarize(board.BoardId, board.NodeIds);
                Console.WriteLine($"    daevanion {sum.Name}: {sum.ActiveNodes} nodes ({sum.KnownNodes} known) | skills {string.Join(", ", sum.SkillBonuses.Select(kv => skillNames.GetValueOrDefault(kv.Key, kv.Key.ToString()) + " +" + kv.Value))} | {string.Join(", ", sum.Stats.Select(kv => kv.Key + "+" + kv.Value))}");
            }

            Console.WriteLine($"    skills: {directory2.LocalSkills.Count}");
            foreach (var skill in directory2.LocalSkills.Where(k => k.SkillId % 10000 == 0))
            {
                Console.WriteLine($"      {skillNames.GetValueOrDefault(skill.SkillId, skill.SkillId.ToString()),-28} level {skill.Level}{(skill.Level > skill.BaseLevel ? $" ({skill.BaseLevel}+{skill.Level - skill.BaseLevel})" : "")}");
            }
        }

        int local = source.Entities.LocalPlayerId;
        if (source.Entities is Aion2.Aion2EntityDirectory bossDirectory)
        {
            foreach (var (entityId, npcId) in bossDirectory.KnownBosses())
            {
                var info = Aion2.Protocol.Aion2BossCatalog.Find(npcId);
                int hitCount = events.Count(e => !e.IsHeal && e.TargetObjectId == entityId);
                long taken = events.Where(e => !e.IsHeal && e.TargetObjectId == entityId).Sum(e => e.Amount);
                Console.WriteLine($"aion2-replay: boss entity {entityId} = NPC {npcId} {info?.Name} ({info?.Instance}): {hitCount} hits, {taken:N0} damage taken");
            }
        }

        Console.WriteLine($"aion2-replay: local player id {(local >= 0 ? local.ToString() : "unknown")} = {(local >= 0 ? source.Entities.NameFor(local) : "-")}");
        long heal = events.Where(e => e.IsHeal).Sum(e => e.Amount);
        Console.WriteLine($"aion2-replay: self-heals {heal:N0} ({events.Count(e => e.IsHeal)} event(s))");
        foreach (var healer in events.Where(e => e.IsHeal).GroupBy(e => e.SourceObjectId).OrderByDescending(g => g.Sum(e => e.Amount)).Take(8))
        {
            Console.WriteLine($"aion2-replay: useful heals {source.Entities.NameFor(healer.Key)}: {healer.Sum(e => e.Amount):N0} ({healer.Count()} event(s))");
        }

        if (source.Entities is Aion2.Aion2EntityDirectory debuffDirectory)
        {
            Console.WriteLine("aion2-replay: debuffs taken (cleanse marks): " + string.Join(", ", debuffDirectory.Debuffs.Noted.Select(d => $"{source.Entities.NameFor(d.Key) ?? d.Key.ToString()} {d.Value}")));
            Console.WriteLine("aion2-replay: debuffs by effect: " + string.Join(", ", debuffDirectory.Debuffs.NotedEffects.OrderByDescending(d => d.Value).Take(15).Select(d => $"{d.Key} {Aion2.Aion2PartyDebuffs.NameOf(d.Key)} [{Aion2.Aion2PartyDebuffs.KindOf(d.Key) ?? "Debuff"}] x{d.Value}")));
        }

        // détail des soins : par soigneur et par sort, avec les cibles (repérer un soin qui tombe sur tout le monde)
        foreach (var bySkill in events.Where(e => e.IsHeal).GroupBy(e => (e.SourceObjectId, e.Skill, e.SkillId)).OrderByDescending(g => g.Sum(e => e.Amount)).Take(20))
        {
            string targets = string.Join(", ", bySkill.GroupBy(e => e.TargetObjectId).Select(t => $"{source.Entities.NameFor(t.Key) ?? t.Key.ToString()} {t.Sum(e => e.Amount):N0}x{t.Count()}"));
            Console.WriteLine($"aion2-replay: heal {source.Entities.NameFor(bySkill.Key.SourceObjectId)} / {bySkill.Key.Skill ?? "?"} ({bySkill.Key.SkillId}): {bySkill.Sum(e => e.Amount):N0} in {bySkill.Count()} -> {targets}");
        }

        Console.WriteLine($"aion2-replay: recap tickets belong to {Aion2.Aion2Tickets.CurrentName ?? "nobody"}");
        foreach (Aion2.TicketCharacter ticketed in Aion2.Aion2Tickets.Snapshot())
        {
            ticketed.Tickets.TryGetValue(Aion2.Aion2Tickets.OdyleId, out Aion2.TicketValue odyle);
            ticketed.Tickets.TryGetValue(Aion2.Aion2Tickets.MissionsId, out Aion2.TicketValue missions);
            ticketed.Tickets.TryGetValue(Aion2.Aion2Tickets.ShopOdyleId, out Aion2.TicketValue shop);
            Console.WriteLine($"aion2-replay: Odyle bought by {ticketed.Name}: character {ticketed.Tickets.GetValueOrDefault(Aion2.Aion2Tickets.ShopOdyleCharId)}, server {ticketed.Tickets.GetValueOrDefault(Aion2.Aion2Tickets.ShopOdyleServerId)}");
            Console.WriteLine($"aion2-replay: recap of {ticketed.Name} (server {ticketed.ServerId}, level {ticketed.Level}): {ticketed.Tickets.Count} ticket(s), Odyle {odyle.Count} + {odyle.Bonus}, missions {missions.Count}/{Aion2.Aion2Tickets.MissionsPerDay}, Odyle bought {shop.Count}");
        }
    }
}
