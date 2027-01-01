using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AionDPS.Ui;

/// <summary>
/// The meter's own window frame for secondary windows (details, character): no OS title bar, the
/// same dark title strip with the app icon, title and minimize/close as MainWindow and
/// SettingsWindow, inside a bordered surface. Applied in code so windows built in code and windows
/// built in XAML get the identical frame. Call before the window is first shown
/// (AllowsTransparency cannot change afterwards).
/// </summary>
public static class ThemedChrome
{
    /// <summary>The settings' on/off switch for windows built in code, the switch in front of its text (a bare CheckBox is Windows' own white square).</summary>
    public static readonly Style Switch = (Style)System.Windows.Markup.XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="CheckBox">
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="CheckBox">
                        <DockPanel Background="Transparent">
                            <Border x:Name="Track" DockPanel.Dock="Left" Width="38" Height="22" CornerRadius="11" Margin="0,0,10,0" VerticalAlignment="Center"
                                    Background="{DynamicResource Brush.Frame}" BorderBrush="{DynamicResource Brush.Thumb}" BorderThickness="1">
                                <Ellipse x:Name="Knob" Width="16" Height="16" Fill="{DynamicResource Brush.BodySoft}" HorizontalAlignment="Left" Margin="2,0"/>
                            </Border>
                            <ContentPresenter VerticalAlignment="Center"/>
                        </DockPanel>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsChecked" Value="True">
                                <Setter TargetName="Track" Property="Background" Value="{DynamicResource Brush.Brand}"/>
                                <Setter TargetName="Track" Property="BorderBrush" Value="{DynamicResource Brush.BrandEdge}"/>
                                <Setter TargetName="Knob" Property="Fill" Value="{DynamicResource Brush.OnBrand}"/>
                                <Setter TargetName="Knob" Property="HorizontalAlignment" Value="Right"/>
                            </Trigger>
                            <Trigger Property="IsMouseOver" Value="True">
                                <Setter TargetName="Track" Property="BorderBrush" Value="{DynamicResource Brush.FrameStrong}"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
        """);

    public static void Apply(Window window)
    {
        UIElement? content = window.Content as UIElement;
        window.Content = null;
        window.WindowStyle = WindowStyle.None;
        window.AllowsTransparency = true;
        window.ResizeMode = ResizeMode.CanResizeWithGrip;
        window.Background = Brushes.Transparent;

        // The dark scroll bar lives in MainWindow's resources; without it a secondary window
        // shows the system's light one.
        if (Application.Current.MainWindow?.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] is Style scrollBar)
        {
            window.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = scrollBar;
        }
        else
        {
            window.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = PetLook.ThinScrollBar; // the off-screen pictures have no main window
        }

        var icon = new Image { Width = 16, Height = 16, Margin = new Thickness(8, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        try
        {
            using var appIcon = new System.Drawing.Icon(Path.Combine(AppContext.BaseDirectory, "assets", "app", "aiondps.ico"));
            icon.Source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(appIcon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            // No icon file: the title strip just starts with the text.
        }

        if (ForgeLogo.Anvil is { } anvil)
        {
            icon.Source = anvil;
            icon.Width = icon.Height = 20;
        }

        var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(30, 0, 0, 0) };
        title.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
        title.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Window.Title)) { Source = window });

        Button Caption(string glyph, Action action)
        {
            var button = new Button { Content = glyph, Width = 28, Height = 30, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Margin = new Thickness(0) };
            button.SetResourceReference(Control.ForegroundProperty, "Brush.TextMuted");
            button.Click += (_, _) => action();
            return button;
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(Caption("─", () => window.WindowState = WindowState.Minimized));
        buttons.Children.Add(Caption("✕", window.Close));

        var bar = new Grid { Height = 30 };
        bar.SetResourceReference(Panel.BackgroundProperty, "Brush.TitleBar");
        bar.Children.Add(icon);
        bar.Children.Add(title);
        bar.Children.Add(buttons);
        bar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                window.DragMove();
            }
        };

        var dock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);
        if (content is not null)
        {
            dock.Children.Add(content);
        }

        var frame = new Border { BorderThickness = new Thickness(1), Child = dock };
        frame.SetResourceReference(Border.BackgroundProperty, "Brush.Window");
        frame.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
        window.Content = frame;
    }
}
