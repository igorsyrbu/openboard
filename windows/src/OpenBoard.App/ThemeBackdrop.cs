using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using OpenBoard.Core;
using Windows.Foundation;

namespace OpenBoard.App;

public sealed class ThemeBackdrop
{
    private readonly MainWindow shell;
    private readonly Grid root = new() { IsHitTestVisible = false };
    private readonly Microsoft.UI.Xaml.Shapes.Rectangle baseLayer = new();
    private readonly Microsoft.UI.Xaml.Shapes.Rectangle gradient = new();
    private readonly Canvas grain = new() { IsHitTestVisible = false };
    private readonly SolidColorBrush wash = new();
    private readonly LinearGradientBrush colors = new() { StartPoint = new(0, 0), EndPoint = new(1, 1) };
    private static WriteableBitmap? noise;
    private Size grainSize;

    public FrameworkElement Element => root;

    public (Project? Other, double Progress) Blend { get; set; }

    public ThemeBackdrop(MainWindow shell)
    {
        this.shell = shell;
        baseLayer.Fill = wash;
        gradient.Fill = colors;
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
        // Opaque stand-in for the Mac sidebar material, so the gradient tints a light (or dark) surface
        // instead of the desktop showing through Mica. The page card covers the middle of this layer.
        root.Width = double.NaN;
        root.HorizontalAlignment = HorizontalAlignment.Stretch;
        var neutral = dark ? Ui.Argb(0xFF, 0x1C, 0x1C, 0x1E) : Ui.Argb(0xFF, 0xFF, 0xFF, 0xFF);
        wash.Color = theme.BaseOpacity > 0 ? Ui.Hex(theme.Base, 1) : neutral;
        if (theme.BaseOpacity > 0 && theme.Intensity < 1)
            wash.Color = Mix(neutral, wash.Color, 0.92 * theme.Intensity);
        // The same strength over opaque white reads hotter than the Mac sidebar
        // (about #8E8AF1 versus #AA9EE4). Fold the strength into each stop, then
        // pull it toward grey so the blue stop does not stay neon.
        var strength = theme.Strength(isWash: false, isDark: dark);
        var cover = Math.Clamp(strength * (dark ? 1.05 : 1.22), 0, 1);
        Paint(colors, theme, wash.Color, cover, dark ? 0.16 : 0.34);
        gradient.Opacity = 1;
        grain.Opacity = theme.Grain * (dark ? 0.08 : 0.14);
        grain.Visibility = theme.Grain > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Windows.UI.Color Mix(Windows.UI.Color from, Windows.UI.Color to, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        return Ui.Argb(0xFF,
            (byte)(from.R + (to.R - from.R) * amount),
            (byte)(from.G + (to.G - from.G) * amount),
            (byte)(from.B + (to.B - from.B) * amount));
    }

    private static void Paint(LinearGradientBrush brush, SpaceTheme theme, Windows.UI.Color ground, double cover, double mute)
    {
        while (brush.GradientStops.Count > theme.Stops.Length)
            brush.GradientStops.RemoveAt(brush.GradientStops.Count - 1);
        for (var index = 0; index < theme.Stops.Length; index++)
        {
            if (index == brush.GradientStops.Count) brush.GradientStops.Add(new GradientStop());
            var stop = brush.GradientStops[index];
            stop.Color = Desaturate(Mix(ground, Ui.Hex(theme.Stops[index]), cover), mute);
            stop.Offset = index / (double)Math.Max(1, theme.Stops.Length - 1);
        }
    }

    private static Windows.UI.Color Desaturate(Windows.UI.Color color, double amount)
    {
        var grey = (byte)((color.R + color.G + color.B) / 3.0);
        return Mix(color, Ui.Argb(0xFF, grey, grey, grey), amount);
    }

    public bool SidebarIsDark()
    {
        var tint = shell.Settings.Choice(SettingKey.ThemeTint, ThemeTint.Window);
        if (tint == ThemeTint.Off || (shell.Model.Projects.Count == 0 && shell.Model.ProjectDraft is null)) return Ui.IsDark;
        return CurrentTheme().Mode switch { ThemeMode.Dark => true, ThemeMode.Light => false, _ => Ui.IsDark };
    }

    public bool TitleBarIsDark()
    {
        var tint = shell.Settings.Choice(SettingKey.ThemeTint, ThemeTint.Window);
        if (tint != ThemeTint.Window || (shell.Model.Projects.Count == 0 && shell.Model.ProjectDraft is null)) return Ui.IsDark;
        return CurrentTheme().Mode switch { ThemeMode.Dark => true, ThemeMode.Light => false, _ => Ui.IsDark };
    }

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
