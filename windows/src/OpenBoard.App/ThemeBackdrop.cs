using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using OpenBoard.Core;
using Windows.Foundation;

namespace OpenBoard.App;

/// <summary>
/// The project's theme over the window's Mica: its gradient (up to three colors), a light or dark base
/// when the project picks one, and film grain. Settings › Appearance › Project theme puts it behind the
/// whole window, the sidebar only, or nowhere. While the sidebar slides between projects the two themes
/// blend by how far the slide has gone.
/// </summary>
public sealed class ThemeBackdrop
{
    private readonly MainWindow shell;
    private readonly Grid root = new() { IsHitTestVisible = false };
    private readonly Microsoft.UI.Xaml.Shapes.Rectangle baseLayer = new();
    private readonly Microsoft.UI.Xaml.Shapes.Rectangle gradient = new();
    private readonly Canvas grain = new() { IsHitTestVisible = false };
    private static WriteableBitmap? noise;
    private Size grainSize;

    public FrameworkElement Element => root;

    /// <summary>The project being slid toward, and how far (0–1). Set by the sidebar's pager.</summary>
    public (Project? Other, double Progress) Blend { get; set; }

    public ThemeBackdrop(MainWindow shell)
    {
        this.shell = shell;
        root.Children.Add(baseLayer);
        root.Children.Add(gradient);
        root.Children.Add(grain);
        root.SizeChanged += (_, e) => LayoutGrain(e.NewSize);
    }

    public SpaceTheme CurrentTheme()
    {
        var model = shell.Model;
        var id = model.Pager.CurrentId(model);
        var theme = SpaceTheme.Of(id is null ? null : model.ProjectWithId(id));
        if (Blend.Other is { } other) theme = theme.MixedWith(SpaceTheme.Of(other), Blend.Progress);
        return theme;
    }

    public void Render()
    {
        var tint = shell.Settings.Choice(SettingKey.ThemeTint, ThemeTint.Window);
        if (tint == ThemeTint.Off || shell.Model.Projects.Count == 0 && shell.Model.ProjectDraft is null)
        {
            root.Visibility = Visibility.Collapsed;
            return;
        }
        root.Visibility = Visibility.Visible;
        var theme = CurrentTheme();
        var dark = theme.Mode switch { ThemeMode.Dark => true, ThemeMode.Light => false, _ => Ui.IsDark };
        var width = tint == ThemeTint.Sidebar && shell.Model.IsSidebarVisible ? shell.Sidebar.Element.ActualWidth : double.NaN;
        foreach (var layer in new FrameworkElement[] { baseLayer, gradient, grain })
        {
            layer.Width = width;
            layer.HorizontalAlignment = HorizontalAlignment.Left;
            if (double.IsNaN(width)) layer.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
        baseLayer.Fill = Ui.HexBrush(theme.Base, theme.BaseOpacity * (tint == ThemeTint.Sidebar ? 1 : 0.85));
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        for (var index = 0; index < theme.Stops.Length; index++)
        {
            brush.GradientStops.Add(new GradientStop { Color = Ui.Hex(theme.Stops[index]), Offset = index / (double)Math.Max(1, theme.Stops.Length - 1) });
        }
        gradient.Fill = brush;
        gradient.Opacity = theme.Strength(isWash: false, isDark: dark) * 0.75;
        grain.Opacity = theme.Grain * (dark ? 0.22 : 0.3);
        grain.Visibility = theme.Grain > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Whether the sidebar should draw in dark: the project's own look, else the app's.</summary>
    public bool SidebarIsDark()
    {
        var tint = shell.Settings.Choice(SettingKey.ThemeTint, ThemeTint.Window);
        if (tint == ThemeTint.Off) return Ui.IsDark;
        return CurrentTheme().Mode switch { ThemeMode.Dark => true, ThemeMode.Light => false, _ => Ui.IsDark };
    }

    /// <summary>Grain: one 256-pixel tile of noise, repeated over the window.</summary>
    private void LayoutGrain(Size size)
    {
        var columns = (int)Math.Ceiling(size.Width / 256);
        var rows = (int)Math.Ceiling(size.Height / 256);
        if (grainSize.Width == columns && grainSize.Height == rows) return;
        grainSize = new Size(columns, rows);
        grain.Children.Clear();
        noise ??= MakeNoise();
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var image = new Image { Source = noise, Width = 256, Height = 256, Stretch = Stretch.None };
                Canvas.SetLeft(image, column * 256);
                Canvas.SetTop(image, row * 256);
                grain.Children.Add(image);
            }
        }
    }

    private static WriteableBitmap MakeNoise()
    {
        const int side = 256;
        var bitmap = new WriteableBitmap(side, side);
        var pixels = new byte[side * side * 4];
        var random = new Random(7);
        for (var index = 0; index < side * side; index++)
        {
            var value = (byte)random.Next(0, 256);
            var alpha = (byte)random.Next(0, 90);
            // Premultiplied BGRA.
            var premultiplied = (byte)(value * alpha / 255);
            pixels[index * 4] = premultiplied;
            pixels[index * 4 + 1] = premultiplied;
            pixels[index * 4 + 2] = premultiplied;
            pixels[index * 4 + 3] = alpha;
        }
        using (var stream = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsStream(bitmap.PixelBuffer))
        {
            stream.Write(pixels, 0, pixels.Length);
        }
        bitmap.Invalidate();
        return bitmap;
    }
}
