using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using Windows.UI;

namespace OpenBoard.App;

public static class Ui
{
    public static bool IsDark { get; set; }
    private static readonly Windows.UI.ViewManagement.AccessibilitySettings Accessibility = new();
    public static string? OverlayTint { private get; set; }
    public static bool UsesTintedOverlays => OverlayTint is not null && !Accessibility.HighContrast;

    public static Color TextPrimaryColor => IsDark ? Argb(0xFF, 0xFF, 0xFF, 0xFF) : Argb(0xE4, 0, 0, 0);
    public static Brush TextPrimary => Solid(TextPrimaryColor);
    public static Brush TextSecondary => Solid(IsDark ? Argb(0xC5, 0xFF, 0xFF, 0xFF) : Argb(0x9E, 0, 0, 0));
    public static Brush TextTertiary => Solid(IsDark ? Argb(0x87, 0xFF, 0xFF, 0xFF) : Argb(0x72, 0, 0, 0));
    public static Brush CardBackground => Solid(IsDark ? Argb(0x0D, 0xFF, 0xFF, 0xFF) : Argb(0xB3, 0xFF, 0xFF, 0xFF));
    /// <summary>Home, overview, and inspector groups. Light is the Mac grey. Dark is the same charcoal as the Mac cards, a step above the page.</summary>
    public static Brush GroupFill => Solid(IsDark ? Argb(0xFF, 0x32, 0x30, 0x38) : Argb(0xFF, 0xEF, 0xEA, 0xF3));
    /// <summary>Kanban cards. Light is white; dark is the near-black Mac card, darker than the page.</summary>
    public static Brush BoardCard => Solid(IsDark ? Argb(0xFF, 0x1E, 0x1E, 0x1E) : Argb(0xFF, 0xFF, 0xFF, 0xFF));
    public static Brush CardBackgroundSecondary => Solid(IsDark ? Argb(0x08, 0xFF, 0xFF, 0xFF) : Argb(0x80, 0xF6, 0xF6, 0xF6));
    public static Brush CardStroke => Solid(IsDark ? Argb(0x16, 0xFF, 0xFF, 0xFF) : Argb(0x0F, 0, 0, 0));
    /// <summary>Lane panels. Light is a slight shade. Dark is the charcoal the cards sit on, lighter than the page around them.</summary>
    public static Brush LaneFill => Solid(IsDark ? Argb(0xFF, 0x2C, 0x29, 0x30) : Argb(0x09, 0, 0, 0));
    public static Brush SurfaceStroke => Solid(IsDark ? Argb(0x66, 0x75, 0x75, 0x75) : Argb(0x66, 0x75, 0x75, 0x75));
    public static Brush Divider => Solid(IsDark ? Argb(0x15, 0xFF, 0xFF, 0xFF) : Argb(0x0F, 0, 0, 0));
    public static Brush SubtleSecondary => Solid(IsDark ? Argb(0x0F, 0xFF, 0xFF, 0xFF) : Argb(0x09, 0, 0, 0));
    public static Brush SubtleTertiary => Solid(IsDark ? Argb(0x0A, 0xFF, 0xFF, 0xFF) : Argb(0x06, 0, 0, 0));
    public static Brush ControlStrong => Solid(IsDark ? Argb(0x8B, 0xFF, 0xFF, 0xFF) : Argb(0x72, 0, 0, 0));
    public static Brush Layer => Solid(IsDark ? Argb(0x4C, 0x3A, 0x3A, 0x3A) : Argb(0x80, 0xFF, 0xFF, 0xFF));
    /// <summary>Opaque page fill. The project gradient stays in the sidebar and the frame around this surface.</summary>
    public static Brush PageSurface => Solid(IsDark ? Argb(0xFF, 0x21, 0x21, 0x21) : Argb(0xFF, 0xF6, 0xF6, 0xF6));

    /// <summary>
    /// The Mac page is a light or dark grey with a little of the project color in it, not a second gradient.
    /// </summary>
    public static Brush PageTone(SpaceTheme theme)
    {
        // Dark page is the card color. The lane panels are the lighter charcoal on top of it.
        var neutral = IsDark ? Argb(0xFF, 0x1E, 0x1E, 0x1E) : Argb(0xFF, 0xF7, 0xF5, 0xF8);
        if (theme.Stops.Length == 0 || theme.Intensity <= 0) return Solid(neutral);
        var count = theme.Stops.Length;
        var red = 0;
        var green = 0;
        var blue = 0;
        foreach (var stop in theme.Stops)
        {
            var color = Hex(stop);
            red += color.R;
            green += color.G;
            blue += color.B;
        }
        var tint = Argb(0xFF, (byte)(red / count), (byte)(green / count), (byte)(blue / count));
        var amount = (IsDark ? 0 : 0.07) * Math.Clamp(theme.Intensity, 0, 1);
        return Solid(Blend(neutral, tint, amount));
    }

    public static Color Blend(Color from, Color to, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        return Argb(0xFF,
            (byte)(from.R + (to.R - from.R) * amount),
            (byte)(from.G + (to.G - from.G) * amount),
            (byte)(from.B + (to.B - from.B) * amount));
    }
    public static Brush LayerOnMicaAlt => Solid(IsDark ? Argb(0x73, 0x3A, 0x3A, 0x3A) : Argb(0xB3, 0xFF, 0xFF, 0xFF));
    public static Brush SolidBase => Solid(IsDark ? Argb(0xFF, 0x20, 0x20, 0x20) : Argb(0xFF, 0xF3, 0xF3, 0xF3));
    public static Brush SolidLayer => Solid(IsDark ? Argb(0xFF, 0x2C, 0x2C, 0x2C) : Argb(0xFF, 0xFB, 0xFB, 0xFB));
    public static Brush Smoke => Solid(Argb(0x4D, 0, 0, 0));
    public static Brush Transparent => Solid(Colors.Transparent);
    public static Color AccentColor { get; set; } = Argb(0xFF, 0x00, 0x78, 0xD4);
    public static Brush Accent => Solid(AccentColor);
    public static Brush AccentText => Solid(IsDark ? Lighten(AccentColor, 0.45) : Darken(AccentColor, 0.2));
    public static Brush OnAccent => Solid(IsDark ? Colors.Black : Colors.White);
    public static Brush Critical => Solid(IsDark ? Argb(0xFF, 0xFF, 0x99, 0xA4) : Argb(0xFF, 0xC4, 0x2B, 0x1C));
    public static Brush Success => Solid(IsDark ? Argb(0xFF, 0x6C, 0xCB, 0x5F) : Argb(0xFF, 0x0F, 0x7B, 0x0F));
    public static Brush Caution => Solid(IsDark ? Argb(0xFF, 0xFC, 0xE1, 0x00) : Argb(0xFF, 0x9D, 0x5D, 0x00));

    public const string MonoFont = "Cascadia Mono, Consolas";
    public static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    public static readonly FontFamily Mono = new(MonoFont);

    public static Color Argb(byte a, byte r, byte g, byte b) => Color.FromArgb(a, r, g, b);
    public static SolidColorBrush Solid(Color color) => new(color);

    public static Color Hex(string hex, double opacity = 1)
    {
        var digits = hex.TrimStart('#');
        if (digits.Length != 6 || !int.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) return Colors.Gray;
        return Color.FromArgb((byte)Math.Round(255 * Math.Clamp(opacity, 0, 1)), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }

    public static SolidColorBrush HexBrush(string hex, double opacity = 1) => new(Hex(hex, opacity));

    public static Color Token(string token, double opacity = 1) => Hex(token.StartsWith('#') ? token : Palette.Hex(token), opacity);

    public static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    public static Color Lighten(Color color, double amount) => Color.FromArgb(color.A,
        (byte)(color.R + (255 - color.R) * amount), (byte)(color.G + (255 - color.G) * amount), (byte)(color.B + (255 - color.B) * amount));

    public static Color Darken(Color color, double amount) => Color.FromArgb(color.A,
        (byte)(color.R * (1 - amount)), (byte)(color.G * (1 - amount)), (byte)(color.B * (1 - amount)));


    public static T Id<T>(this T element, string id, string? name = null) where T : FrameworkElement
    {
        AutomationProperties.SetAutomationId(element, id);
        if (name is not null) AutomationProperties.SetName(element, name);
        return element;
    }

    public static T Tip<T>(this T element, string tip) where T : FrameworkElement
    {
        ToolTipService.SetToolTip(element, tip);
        if (string.IsNullOrEmpty(AutomationProperties.GetName(element))) AutomationProperties.SetName(element, tip);
        return element;
    }

    public static T Margin<T>(this T element, double left, double top, double right, double bottom) where T : FrameworkElement
    {
        element.Margin = new Thickness(left, top, right, bottom);
        return element;
    }

    public static T Margin<T>(this T element, double all) where T : FrameworkElement
    {
        element.Margin = new Thickness(all);
        return element;
    }

    public static T Align<T>(this T element, HorizontalAlignment horizontal = HorizontalAlignment.Stretch,
        VerticalAlignment vertical = VerticalAlignment.Stretch) where T : FrameworkElement
    {
        element.HorizontalAlignment = horizontal;
        element.VerticalAlignment = vertical;
        return element;
    }

    public static T Center<T>(this T element) where T : FrameworkElement => element.Align(HorizontalAlignment.Center, VerticalAlignment.Center);

    public static T Width<T>(this T element, double width) where T : FrameworkElement
    {
        element.Width = width;
        return element;
    }

    public static T Height<T>(this T element, double height) where T : FrameworkElement
    {
        element.Height = height;
        return element;
    }

    public static TextBlock Text(string text, double size = 14, FontWeight? weight = null, Brush? brush = null, bool wrap = false)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = weight ?? FontWeights.Normal,
            Foreground = brush ?? TextPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return block;
    }

    public static TextBlock Caption(string text, Brush? brush = null) => Text(text, 13, null, brush ?? TextSecondary);
    public static TextBlock BodyStrong(string text) => Text(text, 14, FontWeights.SemiBold);
    public static TextBlock Subtitle(string text) => Text(text, 20, FontWeights.SemiBold);
    public static TextBlock Title(string text) => Text(text, 28, FontWeights.SemiBold);

    public static FontIcon Icon(string glyph, double size = 16, Brush? brush = null)
    {
        var icon = new FontIcon { Glyph = glyph, FontSize = size, FontFamily = Icons, VerticalAlignment = VerticalAlignment.Center };
        if (brush is not null) icon.Foreground = brush;
        return icon;
    }

    public static StackPanel Row(double spacing, params UIElement?[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
        foreach (var child in children) if (child is not null) panel.Children.Add(child);
        return panel;
    }

    public static StackPanel Column(double spacing, params UIElement?[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Vertical, Spacing = spacing };
        foreach (var child in children) if (child is not null) panel.Children.Add(child);
        return panel;
    }

    public static Grid Columns(string definition, params UIElement?[] children)
    {
        var grid = new Grid { ColumnSpacing = 0 };
        foreach (var part in definition.Split(',', StringSplitOptions.TrimEntries))
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Length(part) });
        }
        for (var index = 0; index < children.Length; index++)
        {
            if (children[index] is not { } child) continue;
            Grid.SetColumn((FrameworkElement)child, index);
            grid.Children.Add(child);
        }
        return grid;
    }

    public static Grid Rows(string definition, params UIElement?[] children)
    {
        var grid = new Grid();
        foreach (var part in definition.Split(',', StringSplitOptions.TrimEntries))
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = Length(part) });
        }
        for (var index = 0; index < children.Length; index++)
        {
            if (children[index] is not { } child) continue;
            Grid.SetRow((FrameworkElement)child, index);
            grid.Children.Add(child);
        }
        return grid;
    }

    private static GridLength Length(string part) => part switch
    {
        "auto" => GridLength.Auto,
        "*" => new GridLength(1, GridUnitType.Star),
        _ when part.EndsWith('*') => new GridLength(double.Parse(part[..^1], CultureInfo.InvariantCulture), GridUnitType.Star),
        _ => new GridLength(double.Parse(part, CultureInfo.InvariantCulture)),
    };

    public static Border Card(UIElement content, double padding = 16, double radius = 8) => new()
    {
        Child = content,
        Padding = new Thickness(padding),
        CornerRadius = new CornerRadius(radius),
        Background = GroupFill,
        BorderBrush = CardStroke,
        BorderThickness = new Thickness(1),
    };

    public static Button Button(string text, Action click, bool accent = false, string? glyph = null)
    {
        var label = Text(text, 14, accent ? FontWeights.SemiBold : null);
        label.ClearValue(TextBlock.ForegroundProperty);
        var button = new Button
        {
            Content = glyph is null ? label : Row(8, Icon(glyph, 14), label),
            MinHeight = 32,
        };
        if (accent) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => click();
        return button;
    }

    public static Button IconButton(string glyph, string tip, Action click, double size = 16)
    {
        var button = new Button
        {
            Content = Icon(glyph, size),
            Padding = new Thickness(8, 6, 8, 6),
            Background = Transparent,
            BorderBrush = Transparent,
        };
        button.Tip(tip);
        button.Click += (_, _) => click();
        return button;
    }

    public static Button Subtle(UIElement content, Action click)
    {
        var button = new Button
        {
            Content = content,
            Background = Transparent,
            BorderBrush = Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 6, 8, 6),
        };
        button.Click += (_, _) => click();
        return button;
    }

    public static MenuFlyoutItem Item(string text, Action click, string? glyph = null, string? id = null, bool enabled = true)
    {
        var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
        if (glyph is not null) item.Icon = new FontIcon { Glyph = glyph, FontFamily = Icons };
        if (id is not null) AutomationProperties.SetAutomationId(item, id);
        item.Click += (_, _) => click();
        return item;
    }

    public static ToggleMenuFlyoutItem Toggle(string text, bool isOn, Action<bool> changed)
    {
        var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = isOn };
        item.Click += (_, _) => changed(item.IsChecked);
        return item;
    }

    public static RadioMenuFlyoutItem Radio(string text, string group, bool isOn, Action pick)
    {
        var item = new RadioMenuFlyoutItem { Text = text, GroupName = group, IsChecked = isOn };
        item.Click += (_, _) => pick();
        return item;
    }

    public static MenuFlyoutSubItem Submenu(string text, string? glyph, params MenuFlyoutItemBase[] items)
    {
        var sub = new MenuFlyoutSubItem { Text = text };
        if (glyph is not null) sub.Icon = new FontIcon { Glyph = glyph, FontFamily = Icons };
        foreach (var item in items) sub.Items.Add(item);
        return sub;
    }

    public static MenuFlyout Menu(params MenuFlyoutItemBase?[] items)
    {
        var menu = new MenuFlyout();
        if (UsesTintedOverlays) menu.MenuFlyoutPresenterStyle = OverlayStyle<MenuFlyoutPresenter>();
        foreach (var item in items) if (item is not null) menu.Items.Add(item);
        return menu;
    }

    public static Brush OverlayBackground()
    {
        if (!UsesTintedOverlays) return SolidLayer;
        var neutral = IsDark ? "#232329" : "#FBFAFC";
        return HexBrush(Hsb.Mix(neutral, OverlayTint!, IsDark ? 0.17 : 0.10));
    }

    public static Style OverlayStyle<T>() where T : Control
    {
        var style = new Style(typeof(T));
        style.Setters.Add(new Setter(Control.BackgroundProperty, OverlayBackground()));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, SurfaceStroke));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(12)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6)));
        return style;
    }

    public static MenuFlyoutSeparator Separator() => new();

    public static MenuFlyoutItem Header(string text) => new() { Text = text, IsEnabled = false, FontSize = 12 };

    public static FrameworkElement Unavailable(string glyph, string title, string description, params UIElement[] actions)
    {
        var column = Column(12,
            Icon(glyph, 40, TextTertiary).Center(),
            Subtitle(title).Center(),
            Text(description, 14, null, TextSecondary, wrap: true).Center());
        ((TextBlock)column.Children[2]).TextAlignment = TextAlignment.Center;
        ((TextBlock)column.Children[2]).MaxWidth = 420;
        if (actions.Length > 0) column.Children.Add(Row(8, actions).Center());
        column.Center();
        return column;
    }

    public static ScrollViewer Scroll(UIElement content, bool horizontal = false) => new()
    {
        Content = content,
        HorizontalScrollBarVisibility = horizontal ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
        HorizontalScrollMode = horizontal ? ScrollMode.Enabled : ScrollMode.Disabled,
        VerticalScrollBarVisibility = horizontal ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto,
        VerticalScrollMode = horizontal ? ScrollMode.Disabled : ScrollMode.Enabled,
    };

    public static Microsoft.UI.Xaml.Shapes.Ellipse Dot(Color color, double size = 8) => new()
    {
        Width = size,
        Height = size,
        Fill = Solid(color),
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static void Flyout(FrameworkElement anchor, UIElement content, FlyoutPlacementMode placement = FlyoutPlacementMode.Bottom, Action? closed = null)
    {
        var flyout = new Flyout { Content = content, Placement = placement };
        if (closed is not null) flyout.Closed += (_, _) => closed();
        flyout.ShowAt(anchor);
    }
}

public static class Accent
{
    private static readonly Windows.UI.ViewManagement.UISettings SystemSettings = new();
    public static Color SystemColor => SystemSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);

    public static void Apply(ResourceDictionary resources, AppSettings settings)
    {
        var choice = settings.Choice(SettingKey.Accent, AccentChoice.System);
        Color color;
        if (choice.Hex() is { } hex)
        {
            color = Ui.Hex(hex);
        }
        else
        {
            color = SystemColor;
        }
        Ui.AccentColor = color;
        resources["SystemAccentColor"] = color;
        resources["SystemAccentColorLight1"] = Ui.Lighten(color, 0.2);
        resources["SystemAccentColorLight2"] = Ui.Lighten(color, 0.4);
        resources["SystemAccentColorLight3"] = Ui.Lighten(color, 0.6);
        resources["SystemAccentColorDark1"] = Ui.Darken(color, 0.2);
        resources["SystemAccentColorDark2"] = Ui.Darken(color, 0.4);
        resources["SystemAccentColorDark3"] = Ui.Darken(color, 0.6);
    }
}
