using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using OpenBoard.Core;

// The editor's state lives in locals its local functions share; the compiler can't follow their
// order of calls through the event handlers and reports them as maybe null. They never are.
#pragma warning disable CS8602

namespace OpenBoard.App;

/// <summary>
/// The theme editor in a flyout beside the sidebar. Every change shows on the sidebar and window at
/// once; closing the flyout saves.
/// - Top: Auto, Light, or Dark sidebar.
/// - Field: drag up to three color handles. The angle around the center picks the hue, the distance
///   from it the saturation. The big handle turns the whole set; the small ones move alone. Plus adds a
///   matching color, minus removes the selected one.
/// - Swatches: Vivid, Pastel, and Neutral. A swatch recolors every handle and keeps their spacing; the
///   empty ring turns the tint off.
/// - Sliders: how solid the tint is, and grain.
/// </summary>
public static class ThemeEditor
{
    private const double FieldWidth = 312;
    private const double FieldHeight = 230;

    private static readonly string[][] Presets =
    {
        new[] { "#E5484D", "#F76B15", "#FFC53D", "#46A758", "#12A594", "#0090FF", "#3E63DD", "#8E4EC6", "#D6409F" },
        new[] { "#F4C2C2", "#F8D5B5", "#F6E7A8", "#C8E6C0", "#B8E3DC", "#BBD8F2", "#C9C8F2", "#DCC6EE", "#F1C4DD" },
        new[] { "#FFFFFF", "#E4E4E4", "#C4C4C4", "#9C9C9C", "#747474", "#4E4E4E", "#2C2C2C", "#000000" },
    };
    private static readonly string[] PageNames = { "Vivid", "Pastel", "Neutral" };

    public static FrameworkElement Build(MainWindow shell, Project project)
    {
        var model = shell.Model;
        Project draft = project with { ThemeColors = project.ThemeColors.ToList() };
        var handles = SpaceTheme.Colors(project).Select(hex => Hsb.FromHex(hex) ?? new Hsb(0.6, 0.5, 0.9)).ToList();
        var selected = 0;
        var page = 0;
        StackPanel root = new StackPanel { Spacing = 14, Padding = new Thickness(14), Width = 340 }.Id("theme-editor");

        var modes = Ui.Row(14);
        modes.HorizontalAlignment = HorizontalAlignment.Center;
        modes.Margin = new Thickness(0, 12, 0, 0);
        var field = new Canvas { Width = FieldWidth, Height = FieldHeight, Background = Ui.Transparent }.Id("theme-field");
        var dots = new Image { Width = FieldWidth, Height = FieldHeight, IsHitTestVisible = false };
        field.Children.Add(dots);
        var handleLayer = new Canvas { IsHitTestVisible = false };
        field.Children.Add(handleLayer);
        var addButton = Ui.IconButton("", "Add a color", () => { }, 12).Id("theme-add");
        var removeButton = Ui.IconButton("", "Remove the selected color", () => { }, 12).Id("theme-remove");
        var swatches = new StackPanel { Spacing = 6 };
        Slider intensity = new Slider { Minimum = 0, Maximum = 100, Header = "Tint", StepFrequency = 1 }.Id("theme-intensity");
        Slider grain = new Slider { Minimum = 0, Maximum = 100, Header = "Grain", StepFrequency = 1 }.Id("theme-grain");
        ToolTipService.SetToolTip(intensity, "How strongly the theme colors the sidebar and window");

        var center = new Windows.Foundation.Point(FieldWidth / 2, FieldHeight / 2);
        var radius = Math.Min(FieldWidth, FieldHeight) / 2 - 18;
        dots.Source = DotField(radius);

        void Publish()
        {
            draft.ThemeColors = handles.Select(handle => handle.Hex).ToList();
            draft.Color = draft.ThemeColors.FirstOrDefault() ?? draft.Color;
            model.PreviewTheme(draft);
            root.RequestedTheme = draft.ThemeMode switch
            {
                ThemeMode.Light => ElementTheme.Light,
                ThemeMode.Dark => ElementTheme.Dark,
                _ => ElementTheme.Default,
            };
        }

        void RenderHandles()
        {
            handleLayer.Children.Clear();
            for (var index = handles.Count - 1; index >= 0; index--)
            {
                var handle = handles[index];
                var size = index == 0 ? 42.0 : 30.0;
                var (r, g, b) = handle.Rgb();
                var dot = new Ellipse
                {
                    Width = size,
                    Height = size,
                    Fill = Ui.Solid(Ui.Argb(0xFF, (byte)(r * 255), (byte)(g * 255), (byte)(b * 255))),
                    Stroke = Ui.Solid(Microsoft.UI.Colors.White),
                    StrokeThickness = index == selected ? 5 : 3,
                };
                var spot = Point(handle);
                Canvas.SetLeft(dot, spot.X - size / 2);
                Canvas.SetTop(dot, spot.Y - size / 2);
                handleLayer.Children.Add(dot);
            }
            addButton.IsEnabled = handles.Count < 3;
            removeButton.IsEnabled = handles.Count > 1;
        }

        Windows.Foundation.Point Point(Hsb handle)
        {
            var angle = handle.Hue * 2 * Math.PI;
            var distance = handle.Saturation * radius;
            return new(center.X + Math.Cos(angle) * distance, center.Y - Math.Sin(angle) * distance);
        }

        (double Hue, double Saturation) At(Windows.Foundation.Point point)
        {
            var dx = point.X - center.X;
            var dy = center.Y - point.Y;
            var hue = Math.Atan2(dy, dx) / (2 * Math.PI);
            if (hue < 0) hue += 1;
            return (hue, Math.Min(1, Math.Sqrt(dx * dx + dy * dy) / radius));
        }

        int? dragging = null;
        field.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(field).Position;
            var nearest = handles.Select((handle, index) =>
            {
                var spot = Point(handle);
                return (index, distance: Math.Sqrt(Math.Pow(spot.X - point.X, 2) + Math.Pow(spot.Y - point.Y, 2)));
            }).Where(item => item.distance < 28).OrderBy(item => item.distance).Select(item => (int?)item.index).FirstOrDefault();
            dragging = nearest ?? selected;
            selected = dragging.Value;
            field.CapturePointer(e.Pointer);
            Drag(point);
            e.Handled = true;
        };
        field.PointerMoved += (_, e) =>
        {
            if (dragging is not null) Drag(e.GetCurrentPoint(field).Position);
        };
        field.PointerReleased += (_, e) =>
        {
            dragging = null;
            field.ReleasePointerCapture(e.Pointer);
        };

        void Drag(Windows.Foundation.Point point)
        {
            if (dragging is not { } index || index >= handles.Count) return;
            var (hue, saturation) = At(point);
            if (draft.ThemeIntensity == 0) intensity.Value = 50;
            if (index == 0)
            {
                // The big handle turns the whole set: every color moves by the same hue and saturation.
                var old = handles[0];
                var turn = hue - old.Hue;
                var reach = saturation - old.Saturation;
                for (var other = 0; other < handles.Count; other++)
                {
                    var handle = handles[other];
                    handles[other] = other == 0
                        ? handle with { Hue = hue, Saturation = saturation }
                        : handle with { Hue = ((handle.Hue + turn) % 1 + 1) % 1, Saturation = Math.Clamp(handle.Saturation + reach, 0, 1) };
                }
            }
            else
            {
                handles[index] = handles[index] with { Hue = hue, Saturation = saturation };
            }
            RenderHandles();
            RenderSwatches();
            Publish();
        }

        addButton.Click += (_, _) =>
        {
            if (handles.Count >= 3) return;
            var last = handles[^1];
            handles.Add(new Hsb((last.Hue + 0.18) % 1, Math.Max(0.35, last.Saturation), last.Brightness));
            selected = handles.Count - 1;
            RenderHandles();
            Publish();
        };
        removeButton.Click += (_, _) =>
        {
            if (handles.Count <= 1) return;
            handles.RemoveAt(selected < handles.Count ? selected : handles.Count - 1);
            selected = Math.Min(selected, handles.Count - 1);
            RenderHandles();
            Publish();
        };

        void RenderModes()
        {
            modes.Children.Clear();
            foreach (var (mode, glyph, tip) in new[] { (ThemeMode.Auto, "", "Follow the system"), (ThemeMode.Light, "", "Light sidebar"), (ThemeMode.Dark, "", "Dark sidebar") })
            {
                var button = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
                {
                    Content = Ui.Icon(glyph, 15),
                    IsChecked = draft.ThemeMode == mode,
                    Width = 40,
                    Height = 36,
                    Padding = new Thickness(0),
                }.Tip(tip).Id($"theme-mode-{mode.ToString().ToLowerInvariant()}");
                button.Click += (_, _) =>
                {
                    draft.ThemeMode = mode;
                    RenderModes();
                    Publish();
                };
                modes.Children.Add(button);
            }
        }

        void Recolor(Hsb swatch)
        {
            if (draft.ThemeIntensity == 0) intensity.Value = 50;
            var first = handles[0];
            for (var index = 0; index < handles.Count; index++)
            {
                var handle = handles[index];
                handles[index] = swatch.Saturation < 0.05
                    ? new Hsb(handle.Hue, 0, swatch.Brightness)
                    : new Hsb(((swatch.Hue + handle.Hue - first.Hue) % 1 + 1) % 1, Math.Clamp(swatch.Saturation + handle.Saturation - first.Saturation, 0.15, 1), swatch.Brightness);
            }
            handles[0] = swatch;
            RenderHandles();
            RenderSwatches();
            Publish();
        }

        void RenderSwatches()
        {
            swatches.Children.Clear();
            var row = Ui.Row(6);
            row.HorizontalAlignment = HorizontalAlignment.Center;
            var currentHex = draft.ThemeIntensity == 0 ? null : handles[0].Hex;
            Border Ring(bool chosen, UIElement? inner, Brush? fill) => new()
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                Background = fill ?? Ui.Transparent,
                BorderBrush = chosen ? Ui.Accent : Ui.ControlStrong,
                BorderThickness = new Thickness(chosen ? 2.5 : 1),
                Child = inner,
            };
            if (page == 2)
            {
                var off = new Button { Content = Ring(draft.ThemeIntensity == 0, null, null), Padding = new Thickness(0), Background = Ui.Transparent, BorderThickness = new Thickness(0), MinWidth = 0 }
                    .Tip("No color").Id("theme-no-color");
                off.Click += (_, _) =>
                {
                    intensity.Value = 0;
                    RenderSwatches();
                };
                row.Children.Add(off);
            }
            foreach (var hex in Presets[page])
            {
                var swatch = Hsb.FromHex(hex) ?? new Hsb(0, 0, 0.5);
                var button = new Button
                {
                    Content = Ring(string.Equals(currentHex, swatch.Hex, StringComparison.OrdinalIgnoreCase), null, Ui.HexBrush(hex)),
                    Padding = new Thickness(0),
                    Background = Ui.Transparent,
                    BorderThickness = new Thickness(0),
                    MinWidth = 0,
                }.Tip(hex).Id($"theme-swatch-{hex.TrimStart('#')}");
                button.Click += (_, _) => Recolor(swatch);
                row.Children.Add(button);
            }
            var pages = Ui.Row(4);
            pages.HorizontalAlignment = HorizontalAlignment.Center;
            for (var index = 0; index < PageNames.Length; index++)
            {
                var target = index;
                var name = new Button
                {
                    Content = Ui.Text(PageNames[index], 12, null, index == page ? Ui.TextPrimary : Ui.TextTertiary),
                    Padding = new Thickness(8, 2, 8, 2),
                    Background = Ui.Transparent,
                    BorderThickness = new Thickness(0),
                }.Id($"theme-page-{PageNames[index].ToLowerInvariant()}");
                name.Click += (_, _) =>
                {
                    page = target;
                    RenderSwatches();
                };
                pages.Children.Add(name);
            }
            swatches.Children.Add(row);
            swatches.Children.Add(pages);
        }

        intensity.Value = draft.ThemeIntensity;
        grain.Value = draft.ThemeGrain;
        intensity.ValueChanged += (_, _) =>
        {
            draft.ThemeIntensity = (long)Math.Round(intensity.Value);
            RenderSwatches();
            Publish();
        };
        grain.ValueChanged += (_, _) =>
        {
            draft.ThemeGrain = (long)Math.Round(grain.Value);
            Publish();
        };

        RenderModes();
        RenderHandles();
        RenderSwatches();
        var buttons = Ui.Row(36, removeButton, addButton);
        buttons.HorizontalAlignment = HorizontalAlignment.Center;
        buttons.Margin = new Thickness(0, 0, 0, 10);
        var top = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = Ui.SubtleSecondary,
            Child = Ui.Column(0, modes, field.Center(), buttons),
        };
        root.Children.Add(top);
        root.Children.Add(swatches);
        root.Children.Add(Ui.Columns("*,16,*", intensity, null, grain));
        root.RequestedTheme = draft.ThemeMode switch
        {
            ThemeMode.Light => ElementTheme.Light,
            ThemeMode.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        return root;
    }

    /// <summary>The dotted field: a faint dot every 11 px in the color under it.</summary>
    private static WriteableBitmap DotField(double radius)
    {
        const int step = 11;
        var width = (int)FieldWidth;
        var height = (int)FieldHeight;
        var pixels = new byte[width * height * 4];
        var cx = FieldWidth / 2;
        var cy = FieldHeight / 2;
        for (var y = step / 2; y < height; y += step)
        {
            for (var x = step / 2; x < width; x += step)
            {
                var dx = x - cx;
                var dy = cy - y;
                var hue = Math.Atan2(dy, dx) / (2 * Math.PI);
                if (hue < 0) hue += 1;
                var (r, g, b) = new Hsb(hue, Math.Min(1, Math.Sqrt(dx * dx + dy * dy) / radius), 0.9).Rgb();
                for (var oy = -1; oy <= 0; oy++)
                {
                    for (var ox = -1; ox <= 0; ox++)
                    {
                        var px = x + ox;
                        var py = y + oy;
                        if (px < 0 || py < 0 || px >= width || py >= height) continue;
                        var i = (py * width + px) * 4;
                        const double alpha = 0.7;
                        pixels[i] = (byte)(b * 255 * alpha);
                        pixels[i + 1] = (byte)(g * 255 * alpha);
                        pixels[i + 2] = (byte)(r * 255 * alpha);
                        pixels[i + 3] = (byte)(255 * alpha);
                    }
                }
            }
        }
        var bitmap = new WriteableBitmap(width, height);
        using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels, 0, pixels.Length);
        bitmap.Invalidate();
        return bitmap;
    }
}
