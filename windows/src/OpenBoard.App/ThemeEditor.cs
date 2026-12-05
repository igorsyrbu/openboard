using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using OpenBoard.Core;
using Windows.System;

namespace OpenBoard.App;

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
        StackPanel root = new StackPanel { Spacing = 14, Padding = new Thickness(14), Width = 340 }.Id("theme-editor", "Project theme");

        var modes = Ui.Row(14);
        modes.HorizontalAlignment = HorizontalAlignment.Center;
        var modeButtons = new Dictionary<ThemeMode, Microsoft.UI.Xaml.Controls.Primitives.ToggleButton>();
        var field = new Canvas
        {
            Width = FieldWidth, Height = FieldHeight, Background = Ui.Transparent,
            IsTabStop = true, UseSystemFocusVisuals = true,
        }.Id("theme-field", "Color field. Left and right change hue. Up and down change saturation.");
        var spectrum = new Image { Width = FieldWidth, Height = FieldHeight, IsHitTestVisible = false };
        field.Children.Add(spectrum);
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
        spectrum.Source = ColorField(radius);

        void ApplyMode()
        {
            root.RequestedTheme = draft.ThemeMode switch
            {
                ThemeMode.Light => ElementTheme.Light,
                ThemeMode.Dark => ElementTheme.Dark,
                _ => ElementTheme.Default,
            };
        }

        void Publish()
        {
            draft.ThemeColors = handles.Select(handle => handle.Hex).ToList();
            draft.Color = draft.ThemeColors[0];
            model.PreviewTheme(draft with { });
        }

        var preview = new LinearGradientBrush
        {
            StartPoint = new(0, 0), EndPoint = new(1, 0.7),
        };
        var stopRow = Ui.Row(5);
        var stopButtons = new Button[3];
        var markers = new Ellipse[3];
        var hexEntry = new TextBox { MaxLength = 7, Width = 108 }.Id("theme-hex", "Selected color hex");
        var dragging = (int?)null;
        for (var i = 0; i < markers.Length; i++)
        {
            var index = i;
            var fill = new SolidColorBrush();
            var marker = new Ellipse
            {
                Width = 26, Height = 26, Fill = fill, Stroke = Ui.Solid(Microsoft.UI.Colors.White),
            };
            markers[i] = marker;
            handleLayer.Children.Add(marker);
            preview.GradientStops.Add(new GradientStop());
            var swatch = new Border
            {
                Width = 16, Height = 16, CornerRadius = new CornerRadius(8),
                Background = fill, BorderBrush = Ui.ControlStrong, BorderThickness = new Thickness(1),
            };
            var stop = new Button { Content = swatch, Padding = new Thickness(8) }
                .Id($"theme-stop-{i + 1}", $"Select color {i + 1}");
            stop.Click += (_, _) => Select(index);
            stopButtons[i] = stop;
            stopRow.Children.Add(stop);
        }

        void Select(int index)
        {
            ApplyHex();
            Motion.Scale(markers[selected], 1);
            selected = index;
            RenderHandles();
            Motion.Scale(markers[index], dragging is null ? 1.1f : 1.2f);
        }

        void RenderHandles()
        {
            for (var index = 0; index < markers.Length; index++)
            {
                var active = index < handles.Count;
                var marker = markers[index];
                marker.Visibility = stopButtons[index].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                var color = Ui.Hex(handles[Math.Min(index, handles.Count - 1)].Hex);
                preview.GradientStops[index].Color = color;
                preview.GradientStops[index].Offset = Math.Min(1, index / (double)Math.Max(1, handles.Count - 1));
                if (!active) continue;
                ((SolidColorBrush)marker.Fill).Color = color;
                marker.StrokeThickness = index == selected ? 4 : 2;
                stopButtons[index].BorderBrush = index == selected ? Ui.Accent : Ui.ControlStrong;
                Canvas.SetZIndex(marker, index == selected ? 1 : 0);
                var spot = Point(handles[index]);
                Canvas.SetLeft(marker, spot.X - marker.Width / 2);
                Canvas.SetTop(marker, spot.Y - marker.Height / 2);
            }
            hexEntry.Text = handles[selected].Hex;
            addButton.IsEnabled = handles.Count < markers.Length;
            removeButton.IsEnabled = handles.Count > 1;
        }

        void ApplyHex()
        {
            if (!hexEntry.Text.Equals(handles[selected].Hex, StringComparison.OrdinalIgnoreCase) &&
                Hsb.FromHex(hexEntry.Text) is { } color)
            {
                handles[selected] = color;
                if (intensity.Value == 0) intensity.Value = 50;
                Publish();
            }
            RenderHandles();
        }

        hexEntry.LostFocus += (_, _) => ApplyHex();
        hexEntry.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            ApplyHex();
            e.Handled = true;
        };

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

        field.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(field).Position;
            var nearest = handles.Select((handle, index) =>
            {
                var spot = Point(handle);
                return (index, distance: Math.Sqrt(Math.Pow(spot.X - point.X, 2) + Math.Pow(spot.Y - point.Y, 2)));
            }).Where(item => item.distance < 28).OrderBy(item => item.distance).Select(item => (int?)item.index).FirstOrDefault();
            dragging = nearest ?? selected;
            Select(dragging.Value);
            field.CapturePointer(e.Pointer);
            if (nearest is null) Drag(point);
            e.Handled = true;
        };
        field.PointerMoved += (_, e) =>
        {
            if (dragging is not null) Drag(e.GetCurrentPoint(field).Position);
        };
        field.PointerReleased += (_, e) =>
        {
            EndDrag();
            field.ReleasePointerCapture(e.Pointer);
        };

        field.PointerCaptureLost += (_, _) => EndDrag();
        field.KeyDown += (_, e) =>
        {
            var color = handles[selected];
            var (turn, reach) = e.Key switch
            {
                VirtualKey.Left => (-0.025, 0.0),
                VirtualKey.Right => (0.025, 0.0),
                VirtualKey.Up => (0.0, 0.05),
                VirtualKey.Down => (0.0, -0.05),
                _ => (0.0, 0.0),
            };
            if (turn == 0 && reach == 0) return;
            AdjustColor(selected, (color.Hue + turn + 1) % 1, Math.Clamp(color.Saturation + reach, 0, 1));
            e.Handled = true;
        };

        void EndDrag()
        {
            if (dragging is not { } index) return;
            dragging = null;
            Motion.Scale(markers[index], 1);
            RenderSwatches();
        }

        void Drag(Windows.Foundation.Point point)
        {
            if (dragging is not { } index || index >= handles.Count) return;
            var (hue, saturation) = At(point);
            AdjustColor(index, hue, saturation);
        }

        void AdjustColor(int index, double hue, double saturation)
        {
            if (draft.ThemeIntensity == 0) intensity.Value = 50;
            if (index == 0)
            {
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
            Publish();
        }

        addButton.Click += (_, _) =>
        {
            if (handles.Count >= 3) return;
            ApplyHex();
            var last = handles[^1];
            handles.Add(new Hsb((last.Hue + 0.18) % 1, Math.Max(0.35, last.Saturation), last.Brightness));
            selected = handles.Count - 1;
            RenderHandles();
            Publish();
        };
        removeButton.Click += (_, _) =>
        {
            if (handles.Count <= 1) return;
            ApplyHex();
            handles.RemoveAt(selected < handles.Count ? selected : handles.Count - 1);
            selected = Math.Min(selected, handles.Count - 1);
            RenderHandles();
            Publish();
        };

        void RenderModes()
        {
            foreach (var (mode, glyph, tip) in new[] { (ThemeMode.Auto, "", "Follow the system"), (ThemeMode.Light, "", "Light sidebar"), (ThemeMode.Dark, "", "Dark sidebar") })
            {
                if (modeButtons.TryGetValue(mode, out var existing))
                {
                    existing.IsChecked = draft.ThemeMode == mode;
                    continue;
                }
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
                    ApplyMode();
                    Publish();
                };
                modeButtons.Add(mode, button);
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
                    Content = PageNames[index],
                    FontSize = 12,
                    FontWeight = index == page ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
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
        var buttons = Ui.Row(8, stopRow, addButton, removeButton, hexEntry);
        buttons.HorizontalAlignment = HorizontalAlignment.Center;
        buttons.Margin = new Thickness(0, 0, 0, 10);
        var top = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = Ui.SubtleSecondary,
            Child = Ui.Column(0, field.Center(), buttons),
        };
        var banner = new Border
        {
            Background = preview, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 9, 12, 9),
            Child = new Border
            {
                Child = Ui.Text("Project theme", 14, null, Ui.Solid(Microsoft.UI.Colors.White)),
                Padding = new Thickness(9, 5, 9, 5), CornerRadius = new CornerRadius(5),
                Background = Ui.Solid(Ui.Argb(0xC8, 0x13, 0x15, 0x1A)),
                HorizontalAlignment = HorizontalAlignment.Left,
            },
        };
        root.Children.Add(banner);
        root.Children.Add(top);
        root.Children.Add(swatches);
        root.Children.Add(modes);
        root.Children.Add(Ui.Columns("*,16,*", intensity, null, grain));
        ApplyMode();
        return root;
    }

    private static WriteableBitmap? spectrum;

    private static WriteableBitmap ColorField(double radius)
    {
        if (spectrum is not null) return spectrum;
        var width = (int)FieldWidth;
        var height = (int)FieldHeight;
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var dx = x + 0.5 - FieldWidth / 2;
                var dy = FieldHeight / 2 - y - 0.5;
                var distance = Math.Sqrt(dx * dx + dy * dy);
                var alpha = Math.Clamp(radius + 0.5 - distance, 0, 1);
                if (alpha == 0) continue;
                var hue = (Math.Atan2(dy, dx) / (2 * Math.PI) + 1) % 1;
                var (r, g, b) = new Hsb(hue, Math.Min(1, distance / radius), 0.96).Rgb();
                var index = (y * width + x) * 4;
                pixels[index] = (byte)(b * 255 * alpha);
                pixels[index + 1] = (byte)(g * 255 * alpha);
                pixels[index + 2] = (byte)(r * 255 * alpha);
                pixels[index + 3] = (byte)(255 * alpha);
            }
        }
        spectrum = new WriteableBitmap(width, height);
        using (var stream = spectrum.PixelBuffer.AsStream()) stream.Write(pixels, 0, pixels.Length);
        spectrum.Invalidate();
        return spectrum;
    }
}
