using System.IO;
using System.Windows;
using AionDPS.Ui;

namespace AionDPS.Combat;

/// <summary>The remembered window places: written and read back per window, held to the screens that are there, a broken file ignored.</summary>
internal static class SelfCheckWindowMemory
{
    public static bool Run()
    {
        var screen = new Rect(0, 0, 3840, 1080);
        var min = new Size(720, 480);
        var saved = new WindowMemory.Place { Left = 2000, Top = 50, Width = 1000, Height = 900 };
        var kept = WindowMemory.Fit(saved, min, screen);
        bool same = kept.Size == new Size(1000, 900) && kept.At == new Point(2000, 50);
        // the second screen is gone: same size, opens centred
        var gone = WindowMemory.Fit(saved, min, new Rect(0, 0, 1920, 1080));
        bool centred = gone.Size == new Size(1000, 900) && gone.At is null;
        var tiny = WindowMemory.Fit(new WindowMemory.Place { Width = 10, Height = 5000 }, min, screen);
        bool held = tiny.Size == new Size(720, 1080);

        string file = Path.Combine(Path.GetTempPath(), $"aion-window-places-{Guid.NewGuid():N}.json");
        bool files, broken, live = false;
        try
        {
            WindowMemory.Save(file, "recap", saved);
            WindowMemory.Save(file, "craft", new WindowMemory.Place { Left = 1, Top = 2, Width = 800, Height = 600 });
            var back = WindowMemory.Load(file);
            files = back.Count == 2 && back["recap"].Left == 2000 && back["craft"].Width == 800;
            // real windows, far off every screen and never activated: resized and closed, the next one opens with that size
            var thread = new Thread(() => live = Live(file));
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            live = thread.Join(TimeSpan.FromSeconds(20)) && live;
            File.WriteAllText(file, "{not json");
            broken = WindowMemory.Load(file).Count == 0;
        }
        finally
        {
            File.Delete(file);
        }

        bool ok = same && centred && held && files && broken && live;
        Console.WriteLine($"[window memory] place kept {same}, screen gone {centred}, size held {held}, file {files}, broken file {broken}, real window {live}: {ok}");
        return ok;
    }

    private static bool Live(string file)
    {
        Window Open(string key, bool track)
        {
            var w = new Window { Width = 400, Height = 300, Left = -20000, Top = -20000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false, Content = new System.Windows.Controls.TextBlock { Text = key } }; // with content: an empty window never raises ContentRendered
            if (track)
            {
                WindowMemory.Track(w, key, sizeOnly: true, file);
            }

            w.Show();
            Pump();
            return w;
        }

        Window untouched = Open("untouched", true);
        untouched.Close();
        Window first = Open("live", true);
        first.Width = 520;
        first.Height = 410;
        Pump();
        first.Close();
        Window second = Open("live", true);
        bool ok = Math.Abs(second.ActualWidth - 520) < 1 && Math.Abs(second.ActualHeight - 410) < 1 && !WindowMemory.Load(file).ContainsKey("untouched");
        second.Close();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
        return ok;
    }

    private static void Pump()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }
}
