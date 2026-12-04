using System.Globalization;

namespace OpenBoard.Core;

/// <summary>Due dates cross into Rust as YYYY-MM-DD strings in the user's time zone.</summary>
public static class Day
{
    /// <summary>Tests pin "now" so dates and greetings are repeatable.</summary>
    public static Func<DateTime> Now { get; set; } = () => DateTime.Now;

    public static string Today => String(Now());

    public static string String(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateTime? Date(string? day) =>
        DateTime.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    public static string DaysFromToday(int offset) => String(Now().AddDays(offset));

    /// <summary>"Today", "Tomorrow", "Yesterday", "Mar 4", or "Mar 4, 2027" in another year.</summary>
    public static string Label(string day)
    {
        if (day == Today) return "Today";
        if (day == DaysFromToday(1)) return "Tomorrow";
        if (day == DaysFromToday(-1)) return "Yesterday";
        if (Date(day) is not { } date) return day;
        var culture = CultureInfo.CurrentCulture;
        return date.Year == Now().Year
            ? date.ToString("MMM d", culture)
            : date.ToString("MMM d, yyyy", culture);
    }

    public static bool IsOverdue(string day) => string.CompareOrdinal(day, Today) < 0;

    /// <summary>A store timestamp (milliseconds since 1970) as local time.</summary>
    public static DateTime FromMillis(long millis) => DateTimeOffset.FromUnixTimeMilliseconds(millis).LocalDateTime;

    public static long NowMillis => new DateTimeOffset(Now()).ToUnixTimeMilliseconds();

    /// <summary>"Dec 4, 2026, 4:39 PM", as the macOS app's abbreviated date and short time.</summary>
    public static string Timestamp(long millis)
    {
        var date = FromMillis(millis);
        return $"{date.ToString("MMM d, yyyy", CultureInfo.CurrentCulture)}, {date.ToString("t", CultureInfo.CurrentCulture)}";
    }

    /// <summary>"5 minutes ago", "yesterday", "3 days ago": the archive sheet's relative times.</summary>
    public static string Relative(long millis)
    {
        var seconds = (Now() - FromMillis(millis)).TotalSeconds;
        if (seconds < 60) return "now";
        if (seconds < 3600) return Counted((int)(seconds / 60), "minute") + " ago";
        if (seconds < 86400) return Counted((int)(seconds / 3600), "hour") + " ago";
        var days = (int)(seconds / 86400);
        if (days == 1) return "yesterday";
        if (days < 7) return Counted(days, "day") + " ago";
        if (days < 30) return days / 7 == 1 ? "last week" : Counted(days / 7, "week") + " ago";
        if (days < 365) return days / 30 == 1 ? "last month" : Counted(days / 30, "month") + " ago";
        return days / 365 == 1 ? "last year" : Counted(days / 365, "year") + " ago";
    }

    public static string Counted(long count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";

    /// <summary>Good morning (5–12), afternoon (12–18), evening.</summary>
    public static string Greeting(DateTime now) => now.Hour switch
    {
        >= 5 and < 12 => "Good morning",
        >= 12 and < 18 => "Good afternoon",
        _ => "Good evening",
    };
}

/// <summary>Display names, as the macOS app shows them.</summary>
public static class Names
{
    public static readonly TaskStatus[] BoardKinds = { TaskStatus.Todo, TaskStatus.Doing, TaskStatus.Done };
    public static readonly TaskKind[] Kinds = { TaskKind.Task, TaskKind.Feature, TaskKind.Improvement, TaskKind.Bug };
    public static readonly Priority[] Priorities = { Priority.Urgent, Priority.High, Priority.Medium, Priority.Low, Priority.None };

    public static string Title(this TaskStatus status) => status switch
    {
        TaskStatus.Backlog => "Backlog",
        TaskStatus.Todo => "To Do",
        TaskStatus.Doing => "In Progress",
        _ => "Done",
    };

    public static string Title(this TaskKind kind) => kind switch
    {
        TaskKind.Feature => "Feature",
        TaskKind.Improvement => "Improvement",
        TaskKind.Bug => "Bug",
        _ => "Task",
    };

    public static string Title(this Priority priority) => priority switch
    {
        Priority.Urgent => "Urgent",
        Priority.High => "High",
        Priority.Medium => "Medium",
        Priority.Low => "Low",
        _ => "No priority",
    };

    /// <summary>Segoe Fluent Icons glyph for a lane status.</summary>
    public static string Glyph(this TaskStatus status) => status switch
    {
        TaskStatus.Backlog => "",  // CircleRingBadge-like dashed ring (ProgressRingDots)
        TaskStatus.Todo => "",     // CircleRing
        TaskStatus.Doing => "",    // half-filled circle (StatusCircleBlock2)
        _ => "",                   // CompletedSolid
    };

    /// <summary>Segoe Fluent Icons glyph for a task type.</summary>
    public static string Glyph(this TaskKind kind) => kind switch
    {
        TaskKind.Feature => "",     // FavoriteStar
        TaskKind.Improvement => "", // Switch/arrow up-right
        TaskKind.Bug => "",         // Bug
        _ => "",                    // CheckboxComposite
    };

    /// <summary>#RRGGBB accent for a task type.</summary>
    public static string Color(this TaskKind kind) => kind switch
    {
        TaskKind.Feature => Palette.Hex("indigo"),
        TaskKind.Improvement => Palette.Hex("green"),
        TaskKind.Bug => Palette.Hex("red"),
        _ => Palette.Hex("blue"),
    };

    /// <summary>#RRGGBB for a status icon; null means the theme's secondary text color.</summary>
    public static string? Color(this TaskStatus status) => status switch
    {
        TaskStatus.Doing => Palette.Hex("orange"),
        TaskStatus.Done => Palette.Hex("green"),
        _ => null,
    };

    public static string? Color(this Priority priority) => priority switch
    {
        Priority.Urgent => Palette.Hex("red"),
        Priority.High => Palette.Hex("orange"),
        Priority.Medium => Palette.Hex("yellow"),
        Priority.Low => Palette.Hex("blue"),
        _ => null,
    };

    /// <summary>How many of three signal bars a priority fills (urgent shows a badge instead).</summary>
    public static int Bars(this Priority priority) => priority switch
    {
        Priority.Urgent or Priority.High => 3,
        Priority.Medium => 2,
        Priority.Low => 1,
        _ => 0,
    };

    /// <summary>Segoe Fluent Icons glyph for a history entry's field.</summary>
    public static string HistoryGlyph(string field) => field switch
    {
        "created" => "",
        "title" => "",
        "notes" => "",
        "status" => "",
        "type" => "",
        "priority" => "",
        "due date" => "",
        "module" => "",
        "labels" => "",
        "archived" => "",
        "restored" => "",
        _ => "",
    };
}

/// <summary>The color tokens projects and labels store, and the colors they draw with.</summary>
public static class Palette
{
    public static readonly string[] Tokens = { "indigo", "blue", "teal", "green", "yellow", "orange", "red", "pink", "purple", "gray" };

    /// <summary>The Fluent palette's equivalents of the macOS system colors the tokens name.</summary>
    public static string Hex(string token) => token switch
    {
        "indigo" => "#5856D6",
        "blue" => "#0078D4",
        "teal" => "#00B7C3",
        "green" => "#10893E",
        "yellow" => "#FFB900",
        "orange" => "#F7630C",
        "red" => "#E81123",
        "pink" => "#E3008C",
        "purple" => "#8764B8",
        _ => "#7A7574",
    };

    public static string Title(string token) => token.Length == 0 ? token : char.ToUpperInvariant(token[0]) + token[1..];
}

/// <summary>A color as hue, saturation, brightness (each 0–1), stored as #RRGGBB.</summary>
public readonly record struct Hsb(double Hue, double Saturation, double Brightness)
{
    public static Hsb? FromHex(string hex)
    {
        var digits = hex.StartsWith('#') ? hex[1..] : hex;
        if (digits.Length != 6 || !int.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) return null;
        return FromRgb(((value >> 16) & 0xFF) / 255.0, ((value >> 8) & 0xFF) / 255.0, (value & 0xFF) / 255.0);
    }

    public static Hsb FromRgb(double r, double g, double b)
    {
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        double hue = 0;
        if (delta > 0)
        {
            if (max == r) hue = (g - b) / delta % 6;
            else if (max == g) hue = (b - r) / delta + 2;
            else hue = (r - g) / delta + 4;
            hue /= 6;
            if (hue < 0) hue += 1;
        }
        return new Hsb(hue, max == 0 ? 0 : delta / max, max);
    }

    public (double R, double G, double B) Rgb()
    {
        var h = (Hue % 1 + 1) % 1 * 6;
        var s = Math.Clamp(Saturation, 0, 1);
        var v = Math.Clamp(Brightness, 0, 1);
        var c = v * s;
        var x = c * (1 - Math.Abs(h % 2 - 1));
        var m = v - c;
        var (r, g, b) = (int)h switch
        {
            0 => (c, x, 0.0),
            1 => (x, c, 0.0),
            2 => (0.0, c, x),
            3 => (0.0, x, c),
            4 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return (r + m, g + m, b + m);
    }

    public string Hex
    {
        get
        {
            var (r, g, b) = Rgb();
            static int Byte(double component) => (int)Math.Round(Math.Clamp(component, 0, 1) * 255);
            return $"#{Byte(r):X2}{Byte(g):X2}{Byte(b):X2}";
        }
    }

    /// <summary>Mixes two #RRGGBB colors in RGB, <paramref name="t"/> of the way from a to b.</summary>
    public static string Mix(string a, string b, double t)
    {
        var (ar, ag, ab) = (FromHex(a) ?? default).Rgb();
        var (br, bg, bb) = (FromHex(b) ?? default).Rgb();
        t = Math.Clamp(t, 0, 1);
        return FromRgb(ar + (br - ar) * t, ag + (bg - ag) * t, ab + (bb - ab) * t).Hex;
    }
}

/// <summary>
/// A project's window theme: three gradient stops, a light/dark/system look for the sidebar, how
/// strongly it tints, and grain. Two themes blend by any fraction, so a swipe carries the window from
/// one project's colors to the next.
/// </summary>
public sealed record SpaceTheme(string[] Stops, ThemeMode Mode, string Base, double BaseOpacity, double Intensity, double Grain)
{
    public static readonly SpaceTheme None = Make(new[] { Palette.Hex("gray") }, ThemeMode.Auto, 0, 0);

    public static SpaceTheme Make(IReadOnlyList<string> colors, ThemeMode mode, double intensity, double grain)
    {
        if (colors.Count == 0) colors = new[] { Palette.Hex("gray") };
        var stops = colors.Count switch
        {
            1 => new[] { colors[0], colors[0], colors[0] },
            2 => new[] { colors[0], Hsb.Mix(colors[0], colors[1], 0.5), colors[1] },
            _ => colors.Take(3).ToArray(),
        };
        var (baseColor, opacity) = mode switch
        {
            ThemeMode.Light => ("#F6F6F6", 1.0),
            ThemeMode.Dark => ("#212121", 1.0),
            _ => ("#808080", 0.0),
        };
        return new SpaceTheme(stops, mode, baseColor, opacity, intensity, grain);
    }

    public static SpaceTheme Of(Project? project) => project is null
        ? None
        : Make(Colors(project), project.ThemeMode, Math.Clamp(project.ThemeIntensity, 0, 100) / 100.0,
            Math.Clamp(project.ThemeGrain, 0, 100) / 100.0);

    /// <summary>The theme colors, or the project color when none are set.</summary>
    public static List<string> Colors(Project project)
    {
        var colors = project.ThemeColors.Where(color => Hsb.FromHex(color) is not null).ToList();
        return colors.Count > 0 ? colors : new List<string> { Palette.Hex(project.Color) };
    }

    /// <summary>This theme moved <paramref name="fraction"/> of the way toward <paramref name="other"/>.</summary>
    public SpaceTheme MixedWith(SpaceTheme other, double fraction)
    {
        var t = Math.Clamp(fraction, 0, 1);
        if (t == 0) return this;
        if (t == 1) return other;
        return new SpaceTheme(
            Stops.Zip(other.Stops, (a, b) => Hsb.Mix(a, b, t)).ToArray(),
            t < 0.5 ? Mode : other.Mode,
            Hsb.Mix(Base, other.Base, t),
            BaseOpacity + (other.BaseOpacity - BaseOpacity) * t,
            Intensity + (other.Intensity - Intensity) * t,
            Grain + (other.Grain - Grain) * t);
    }

    /// <summary>How opaque the gradient over the sidebar (or, for the wash, over the page) is.</summary>
    public double Strength(bool isWash, bool isDark) => isWash
        ? Intensity * (isDark ? 0.55 : 0.7) * 0.22
        : (0.25 + 0.55 * Intensity) * (isDark ? 0.8 : 1);
}
