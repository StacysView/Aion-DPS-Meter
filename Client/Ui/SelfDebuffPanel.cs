using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AionDPS.Aion2;

namespace AionDPS.Ui;

/// <summary>
/// The crowd-control alert (Stacy, 2026-12-06, from a screenshot of a game's « Stunned · 41 seconds »): when the player is stunned, silenced, sealed, rooted…, a
/// large line with the picture of the skill that did it, the state in gold and the seconds left, and a red bar that runs down. PvP first (players are casters
/// too), monsters as well. Three lines at most, the one that lasts longest first. An option, off by default; top left until the player moves it. Data:
/// <see cref="Aion2SelfDebuffs"/>. Topmost, never takes the keyboard, click-through when locked, dragged when unlocked. Nothing here may end the meter.
/// </summary>
public sealed class SelfDebuffPanel : PetPanelWindow
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan TopGap = TimeSpan.FromSeconds(2);
    private const int MaxLines = 3;
    private static readonly Brush Gold = PetLook.Frozen(Color.FromRgb(0xFF, 0xD4, 0x5C));
    private static readonly Brush Red = PetLook.Frozen(Color.FromRgb(0xE5, 0x3B, 0x3B));
    private static readonly Brush Track = PetLook.Frozen(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
    private static readonly Brush IconBack = PetLook.Frozen(Color.FromRgb(0x8E, 0x1F, 0x24));
    private static readonly Dictionary<string, BitmapImage?> Pictures = new();

    private readonly Aion2EntityDirectory _entities;
    private readonly StackPanel _lines = new();
    private readonly DispatcherTimer _timer;
    private DateTime _lastTop = DateTime.MinValue;
    private bool _placed, _hidden, _closed;

    public SelfDebuffPanel(Aion2EntityDirectory entities) : base("Aion DPS - crowd control")
    {
        _entities = entities;
        FramePadding = new Thickness(10, 7, 12, 7);
        Body = _lines;
        SizeToContent = SizeToContent.WidthAndHeight;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Tick };
        _timer.Tick += (_, _) => Refresh();
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
        };
    }

    public Aion2EntityDirectory Entities => _entities;

    public bool IsClosed => _closed;

    public bool Failed { get; private set; }

    /// <summary>One line of the alert: the state (already in the UI language), the skill picture (null = a plain red square), the seconds left and the whole length.</summary>
    public sealed record Row(string State, string? Icon, double SecondsLeft, double TotalSeconds);

    public void Apply(MeterSettings settings)
    {
        if (_closed)
        {
            return;
        }

        try
        {
            SetLocked(settings.PetPanelsLocked);
            SetBackgroundOpacity(0.85);
            if (!_placed)
            {
                _placed = true;
                Point place = settings.SelfDebuffLeft is double l && settings.SelfDebuffTop is double t ? new Point(l, t) : DefaultPlace(SystemParameters.WorkArea);
                Left = place.X;
                Top = place.Y;
            }

            _timer.Start();
            Refresh();
        }
        catch (Exception e)
        {
            Fail("apply", e);
        }
    }

    public void ClosePanel()
    {
        if (_closed)
        {
            return;
        }

        _timer.Stop();
        Close();
    }

    public void SetHidden(bool hidden)
    {
        _hidden = hidden;
        if (_placed && !_closed)
        {
            Refresh();
        }
    }

    /// <summary>The state of a kind in the UI language (« Étourdi », « Silence », « Scellé »…), « Debuff » when the kind is unknown.</summary>
    public static string StateOf(string? kind) => LocalizationManager.Instance[kind is null ? "SelfDebuff.Generic" : "SelfDebuff.Kind." + kind];

    /// <summary>The alert's content (also used by the off-screen preview).</summary>
    public void Fill(IReadOnlyList<Row> rows)
    {
        _lines.Children.Clear();
        foreach (Row row in rows.Take(MaxLines))
        {
            var line = new Grid { Margin = new Thickness(0, 2, 0, 3) };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            line.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            FrameworkElement picture = Picture(row.Icon) is { } image
                ? new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(4), ClipToBounds = true, BorderBrush = Red, BorderThickness = new Thickness(1), Child = new Image { Source = image, Stretch = Stretch.UniformToFill } }
                : new Border
                {
                    Width = 38, Height = 38, CornerRadius = new CornerRadius(4), Background = IconBack,
                    Child = new TextBlock { Text = "!", Foreground = Brushes.White, FontSize = 20, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                };
            picture.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(picture);

            var text = new StackPanel { Margin = new Thickness(10, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, MinWidth = 120 };
            text.Children.Add(new TextBlock { Text = row.State, Foreground = Gold, FontSize = 18, FontWeight = FontWeights.Bold });
            text.Children.Add(new TextBlock
            {
                Text = string.Format(CultureInfo.CurrentCulture, LocalizationManager.Instance["SelfDebuff.Seconds"], Math.Max(0, Math.Ceiling(row.SecondsLeft)).ToString("0", CultureInfo.CurrentCulture)),
                Foreground = Brushes.White, FontSize = 13, FontWeight = FontWeights.SemiBold,
            });
            Grid.SetColumn(text, 1);
            line.Children.Add(text);

            // the bar runs down with the time that is left
            double part = row.TotalSeconds > 0 ? Math.Clamp(row.SecondsLeft / row.TotalSeconds, 0, 1) : 1;
            var bar = new Grid { Height = 3, Margin = new Thickness(0, 5, 0, 0), Background = Track };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(part, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - part, GridUnitType.Star) });
            bar.Children.Add(new Border { Background = Red });
            Grid.SetRow(bar, 1);
            Grid.SetColumnSpan(bar, 2);
            line.Children.Add(bar);
            _lines.Children.Add(line);
        }
    }

    private static BitmapImage? Picture(string? path)
    {
        if (path is null)
        {
            return null;
        }

        if (!Pictures.TryGetValue(path, out BitmapImage? image))
        {
            try
            {
                image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.UriSource = new Uri(path);
                image.EndInit();
                image.Freeze();
            }
            catch (Exception)
            {
                image = null;
            }

            Pictures[path] = image;
        }

        return image;
    }

    /// <summary>The picture of the skill behind an effect (the effect id is the skill id and a level digit); null when the client has none (most boss effects).</summary>
    /// <summary>The skill's icon, else the icon of the effect (potions, scrolls, food: SkeeveTV's effect table), else none.</summary>
    public static string? IconOf(long effectId) =>
        Aion2.Protocol.Aion2SkillIcons.PathFor((int)Math.Min(effectId / 10, int.MaxValue)) ?? Aion2ItemIcons.EffectPathFor((int)Math.Min(effectId, int.MaxValue));

    private void Refresh()
    {
        if (_closed)
        {
            return;
        }

        try
        {
            DateTime now = DateTime.Now;
            var rows = _hidden
                ? new List<Row>()
                : _entities.SelfDebuffs.Active(now)
                    .Select(d => new Row(StateOf(d.Kind), IconOf(d.Effect), (d.Until - now).TotalSeconds, d.Length.TotalSeconds))
                    .ToList();
            bool placing = ArrangeWindow.IsOpen || Application.Current?.Windows.OfType<SettingsWindow>().Any() == true;
            if (rows.Count == 0 && !_hidden && !IsLocked && placing)
            {
                rows.Add(new Row(StateOf("Stun"), null, 4, 6));
            }

            if (rows.Count == 0)
            {
                if (IsVisible)
                {
                    Hide();
                }

                return;
            }

            Fill(rows);
            if (!IsVisible)
            {
                Show();
            }

            if (DateTime.UtcNow - _lastTop >= TopGap)
            {
                _lastTop = DateTime.UtcNow;
                KeepOnTop();
            }
        }
        catch (Exception e)
        {
            Fail("refresh", e);
        }
    }

    private void Fail(string during, Exception e)
    {
        Failed = true;
        System.Diagnostics.Trace.WriteLine($"[crowd control] closed after an error in {during}: {e.GetType().Name}: {e.Message}");
        try
        {
            ClosePanel();
        }
        catch (Exception)
        {
            _closed = true;
            _timer.Stop();
        }
    }

    protected override void SavePlace(double left, double top) => SaveSettings(s =>
    {
        s.SelfDebuffLeft = left;
        s.SelfDebuffTop = top;
    });

    protected override void ResizeBy(double dx, double dy)
    {
    }

    protected override void SaveSize()
    {
    }

    /// <summary>Top left, under the healers' debuff card (Stacy, 2026-12-06: not in the middle of the screen at first; it is moved from there).</summary>
    protected override Point DefaultPlace(Rect workArea) => new(workArea.Left + 24, workArea.Top + workArea.Height * 0.26);
}
