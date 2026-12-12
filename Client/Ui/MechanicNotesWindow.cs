using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AionDPS.Ui;

/// <summary>
/// The mechanics named aloud (developer mode): newest first, with the boss and its windup of that moment; the text can be corrected, the words heard again,
/// a line deleted. Claude reads mechanic-notes.json to turn them into alerts.
/// </summary>
public sealed class MechanicNotesWindow : Window
{
    private readonly StackPanel _list = new();
    private System.Media.SoundPlayer? _player;

    public MechanicNotesWindow()
    {
        LocalizationManager loc = LocalizationManager.Instance;
        Title = loc["Dev.Notes.Title"];
        Width = 760;
        Height = Math.Min(760, SystemParameters.WorkArea.Height - 40);
        MinWidth = 560;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(ForegroundProperty, "Brush.Body");
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

        var body = new StackPanel { Margin = new Thickness(22, 16, 16, 14) };
        body.Children.Add(Text(loc["Dev.Notes.Title"], "Brush.Heading", 20, bold: true));
        TextBlock hint = Text(loc["Dev.Notes.Hint"], "Brush.Muted", 12);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Margin = new Thickness(0, 2, 0, 8);
        body.Children.Add(hint);
        var folder = new Button { Content = loc["Dev.Notes.Folder"], HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 0, 12) };
        folder.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(AppDataFolder.Path);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "/select,\"" + MechanicNotes.FilePath + "\"") { UseShellExecute = true });
            }
            catch (Exception)
            {
            }
        };
        body.Children.Add(folder);
        body.Children.Add(_list);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body };
        ThemedChrome.Apply(this);
        MechanicNotes.Changed += OnChanged;
        Closed += (_, _) =>
        {
            MechanicNotes.Changed -= OnChanged;
            _player?.Dispose();
        };
        Render();
    }

    private void OnChanged() => Dispatcher.BeginInvoke(Render);

    private void Render()
    {
        _list.Children.Clear();
        List<MechanicNote> notes = MechanicNotes.All();
        if (notes.Count == 0)
        {
            TextBlock empty = Text(LocalizationManager.Instance["Dev.Notes.Empty"], "Brush.Muted", 13);
            empty.TextWrapping = TextWrapping.Wrap;
            _list.Children.Add(empty);
            return;
        }

        foreach (var day in notes.OrderByDescending(n => n.At).GroupBy(n => n.At.Date))
        {
            TextBlock head = Text(day.Key.ToString("dddd d MMMM"), "Brush.Muted", 12, bold: true);
            head.Margin = new Thickness(0, 8, 0, 4);
            _list.Children.Add(head);
            foreach (MechanicNote note in day)
            {
                _list.Children.Add(Row(note));
            }
        }
    }

    private UIElement Row(MechanicNote note)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(Text(note.At.ToString("HH:mm:ss"), "Brush.Muted", 12));

        var box = new TextBox { Text = note.Text, Padding = new Thickness(5, 2, 5, 2), Margin = new Thickness(0, 0, 10, 0), BorderThickness = new Thickness(1), ToolTip = "« " + note.Heard + " »" };
        box.SetResourceReference(BackgroundProperty, "Brush.Card");
        box.SetResourceReference(ForegroundProperty, "Brush.Heading");
        box.SetResourceReference(BorderBrushProperty, "Brush.Frame");
        box.SetResourceReference(TextBox.CaretBrushProperty, "Brush.Heading");
        box.LostFocus += (_, _) =>
        {
            if (box.Text.Trim() != note.Text)
            {
                note.Text = box.Text.Trim();
                MechanicNotes.Touch();
            }
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Keyboard.ClearFocus();
            }
        };
        Grid.SetColumn(box, 1);
        grid.Children.Add(box);

        string cast = note.SkillName is { } skill
            ? (note.BossName is { } boss ? boss + " · " : "") + skill + (note.Offset is double o ? $" ({o:+0.0;-0.0} s)" : "")
            : LocalizationManager.Instance["Dev.Voice.NoCast"];
        TextBlock what = Text(cast, note.SkillName is null ? "Brush.Muted" : "Brush.Body", 12);
        what.TextTrimming = TextTrimming.CharacterEllipsis;
        what.ToolTip = note.Recent.Count > 0 ? LocalizationManager.Instance["Dev.Notes.Recent"] + " " + string.Join(", ", note.Recent) : null;
        Grid.SetColumn(what, 2);
        grid.Children.Add(what);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0) };
        if (note.Audio is { } audio && File.Exists(audio))
        {
            buttons.Children.Add(Small("▶", () =>
            {
                try
                {
                    _player?.Dispose();
                    _player = new System.Media.SoundPlayer(audio);
                    _player.Play();
                }
                catch (Exception)
                {
                }
            }, LocalizationManager.Instance["Dev.Notes.Play"]));
        }

        buttons.Children.Add(Small("✕", () => MechanicNotes.Remove(note), LocalizationManager.Instance["Dev.Notes.Delete"]));
        Grid.SetColumn(buttons, 3);
        grid.Children.Add(buttons);
        return grid;
    }

    private static Button Small(string text, Action click, string tip)
    {
        var button = new Button { Content = text, Width = 26, Height = 24, Margin = new Thickness(2, 0, 2, 0), Padding = new Thickness(0), Cursor = Cursors.Hand, ToolTip = tip, BorderThickness = new Thickness(1) };
        button.SetResourceReference(BackgroundProperty, "Brush.Card");
        button.SetResourceReference(ForegroundProperty, "Brush.Heading");
        button.SetResourceReference(BorderBrushProperty, "Brush.Frame");
        button.Click += (_, _) => click();
        return button;
    }

    private static TextBlock Text(string text, string brush, double size, bool bold = false)
    {
        var block = new TextBlock { Text = text, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        block.SetResourceReference(TextBlock.FontSizeProperty, ThemeManager.FontKey(size));
        return block;
    }
}
