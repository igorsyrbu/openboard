using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenBoard.Core;

/// <summary>Setting names: the same keys the macOS app keeps in UserDefaults.</summary>
public static class SettingKey
{
    public const string Appearance = "appearance";
    public const string Accent = "accent";
    public const string AppIcon = "appIcon";
    public const string AppIconLook = "appIconLook";
    public const string Density = "cardDensity";
    public const string ShowTaskId = "showTaskID";
    public const string ShowPriority = "showPriority";
    public const string ShowDueDate = "showDueDate";
    public const string ShowLabels = "showLabels";
    public const string ShowModule = "showModule";
    public const string ShowBacklogColumn = "showBacklogColumn";
    public const string WorkLayout = "workLayout";
    public const string DoneWindow = "doneWindow";
    public const string LaunchPage = "launchPage";
    public const string LastProjectId = "lastProjectID";
    public const string NewTaskPosition = "newTaskPosition";
    public const string ConfirmDeletes = "confirmDeletes";
    public const string AutomaticBackups = "automaticBackups";
    public const string LastBackupAt = "lastBackupAt";
    public const string SettingsTab = "settingsTab";
    public const string SwipeBetweenProjects = "swipeBetweenProjects";
    public const string ThemeTint = "themeTint";
    public const string SidebarShowsPlanning = "sidebarShowsPlanning";
    public const string SidebarWidth = "sidebarWidth";
    public const string FoldedSidebarSections = "foldedSidebarSections";
    public const string SidebarAutoHides = "sidebarAutoHides";
    public const string CardStyle = "cardStyle";
    public const string PageFrame = "pageFrame";
    public const string PageFrameWidth = "pageFrameWidth";
    public const string PageCornerRadius = "pageCornerRadius";
    public const string PageFrameInFullScreen = "pageFrameInFullScreen";
    /// <summary>Windows only: the main window's last bounds, "x,y,width,height,maximized".</summary>
    public const string WindowBounds = "windowBounds";
}

public static class Sidebar
{
    public const double DefaultWidth = 250;
    public const double MinWidth = 210;
    public const double MaxWidth = 320;
}

public static class PageFrame
{
    public const double DefaultWidth = 8;
    public const double DefaultCornerRadius = 10;
    public const double MinWidth = 2, MaxWidth = 16;
    public const double MinCorner = 0, MaxCorner = 20;
}

/// <summary>
/// The app's settings, kept as JSON next to the data (<c>%APPDATA%\OpenBoard\settings.json</c>). Values
/// are the macOS app's raw values ("kanban", "month", true, 250), so the meaning of every setting is the
/// same on both. Writes go to disk at once; <see cref="Changed"/> tells views to redraw.
/// </summary>
public sealed class AppSettings
{
    private static readonly Dictionary<string, JsonNode> Defaults = new()
    {
        [SettingKey.Appearance] = "system",
        [SettingKey.Accent] = "system",
        [SettingKey.AppIcon] = "columns",
        [SettingKey.AppIconLook] = "light",
        [SettingKey.Density] = "comfortable",
        [SettingKey.ShowTaskId] = true,
        [SettingKey.ShowPriority] = true,
        [SettingKey.ShowDueDate] = true,
        [SettingKey.ShowLabels] = true,
        [SettingKey.ShowModule] = true,
        [SettingKey.ShowBacklogColumn] = true,
        [SettingKey.WorkLayout] = "kanban",
        [SettingKey.DoneWindow] = "month",
        [SettingKey.LaunchPage] = "lastProject",
        [SettingKey.NewTaskPosition] = "bottom",
        [SettingKey.ConfirmDeletes] = true,
        [SettingKey.AutomaticBackups] = true,
        [SettingKey.SwipeBetweenProjects] = true,
        [SettingKey.ThemeTint] = "window",
        [SettingKey.SidebarShowsPlanning] = true,
        [SettingKey.SidebarWidth] = Sidebar.DefaultWidth,
        [SettingKey.FoldedSidebarSections] = "",
        [SettingKey.SidebarAutoHides] = true,
        [SettingKey.CardStyle] = "glass",
        [SettingKey.PageFrame] = true,
        [SettingKey.PageFrameWidth] = PageFrame.DefaultWidth,
        [SettingKey.PageCornerRadius] = PageFrame.DefaultCornerRadius,
        [SettingKey.PageFrameInFullScreen] = "keep",
        [SettingKey.SettingsTab] = "general",
    };

    private readonly string? path;
    private readonly JsonObject values;
    private readonly object gate = new();

    /// <summary>Raised with the key after every change.</summary>
    public event Action<string>? Changed;

    private AppSettings(string? path, JsonObject values)
    {
        this.path = path;
        this.values = values;
    }

    /// <summary>Settings kept in a file. A missing or unreadable file starts from the defaults.</summary>
    public static AppSettings Load(string path)
    {
        JsonObject values;
        try
        {
            values = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject() : new JsonObject();
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            values = new JsonObject();
        }
        return new AppSettings(path, values);
    }

    /// <summary>
    /// A test run's settings: cleared, then <c>APP_SET=key=value,key=value</c> applied (the macOS app's
    /// test hook), written next to the test store so they never touch the user's.
    /// </summary>
    public static AppSettings ForTest(string path, string? assignments)
    {
        var settings = new AppSettings(path, new JsonObject());
        foreach (var pair in (assignments ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length != 2) continue;
            JsonNode value = bool.TryParse(parts[1], out var flag) ? flag
                : double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number
                : parts[1];
            settings.values[parts[0]] = value;
        }
        settings.Save();
        return settings;
    }

    public static AppSettings InMemory() => new(null, new JsonObject());

    public string String(string key)
    {
        var node = Node(key);
        return node is JsonValue value && value.TryGetValue<string>(out var text) ? text : node?.ToString() ?? "";
    }

    public bool Bool(string key)
    {
        var node = Node(key);
        if (node is JsonValue value)
        {
            if (value.TryGetValue<bool>(out var flag)) return flag;
            if (value.TryGetValue<string>(out var text)) return text == "true" || text == "1";
            if (value.TryGetValue<double>(out var number)) return number != 0;
        }
        return false;
    }

    public double Double(string key)
    {
        var node = Node(key);
        if (node is JsonValue value)
        {
            if (value.TryGetValue<double>(out var number)) return number;
            if (value.TryGetValue<string>(out var text) && double.TryParse(text, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsed)) return parsed;
        }
        return 0;
    }

    /// <summary>A setting that holds one of an enum's raw values; anything else reads as the fallback.</summary>
    public T Choice<T>(string key, T fallback) where T : struct, Enum =>
        Enum.TryParse<T>(String(key), ignoreCase: true, out var value) && Enum.IsDefined(value) ? value : fallback;

    public bool Has(string key)
    {
        lock (gate) return values.ContainsKey(key);
    }

    public void Set(string key, string value) => Put(key, value);
    public void Set(string key, bool value) => Put(key, value);
    public void Set(string key, double value) => Put(key, value);
    public void Set<T>(string key, T value) where T : struct, Enum => Put(key, RawValue(value));

    /// <summary>The macOS raw value of an enum case: lastProject, comfortable.</summary>
    public static string RawValue<T>(T value) where T : struct, Enum
    {
        var name = value.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    private JsonNode? Node(string key)
    {
        lock (gate)
        {
            if (values.TryGetPropertyValue(key, out var node) && node is not null) return node;
        }
        return Defaults.TryGetValue(key, out var fallback) ? fallback : null;
    }

    private void Put(string key, JsonNode value)
    {
        lock (gate)
        {
            if (values.TryGetPropertyValue(key, out var old) && JsonNode.DeepEquals(old, value)) return;
            values[key] = value;
        }
        Save();
        Changed?.Invoke(key);
    }

    private void Save()
    {
        if (path is null) return;
        string text;
        lock (gate) text = values.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, text);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Settings are a convenience; failing to save one must never stop the app.
        }
    }
}

public enum AppAppearance { System, Light, Dark }

public enum AccentChoice { System, Indigo, Blue, Purple, Pink, Red, Orange, Green, Teal, Graphite }

public enum CardDensity { Comfortable, Compact }

public enum DoneWindow { Week, Month, All }

public enum LaunchPage { Home, LastProject }

public enum WorkLayout { Kanban, List }

/// <summary>"glass" in the data: on Windows the card is translucent Acrylic over the lane.</summary>
public enum CardStyle { Solid, Glass }

public enum FullScreenFrame { Keep, Hide }

public enum NewTaskPosition { Top, Bottom }

/// <summary>Where the project theme tints the window.</summary>
public enum ThemeTint { Window, Sidebar, Off }

public enum SettingsTab { General, Appearance, Sidebar, Board, Data, Icon }

public enum AppIconStyle { Columns, Roadmap, Checkmark, Stack, Cycle, Forward, Modules, Progress, Checklist, Focus }

public enum AppIconLook { Light, Dark }

public static class SettingTitles
{
    public static string Title(this AppAppearance value) => value switch { AppAppearance.Light => "Light", AppAppearance.Dark => "Dark", _ => "Use system setting" };
    public static string Title(this AccentChoice value) => value == AccentChoice.System ? "Windows accent color" : value.ToString();
    public static string? Hex(this AccentChoice value) => value switch
    {
        AccentChoice.System => null,
        AccentChoice.Graphite => "#69797E",
        _ => Palette.Hex(SettingsRaw(value)),
    };
    public static string Title(this CardDensity value) => value == CardDensity.Compact ? "Compact" : "Comfortable";
    public static double Padding(this CardDensity value) => value == CardDensity.Compact ? 8 : 12;
    public static double Spacing(this CardDensity value) => value == CardDensity.Compact ? 6 : 8;
    public static string Title(this DoneWindow value) => value switch { DoneWindow.Week => "Last 7 days", DoneWindow.Month => "Last 30 days", _ => "All tasks" };

    /// <summary>Done tasks completed before this moment are hidden from Done lanes.</summary>
    public static long? CutoffMillis(this DoneWindow value) => value switch
    {
        DoneWindow.Week => Day.NowMillis - 7L * 86_400_000,
        DoneWindow.Month => Day.NowMillis - 30L * 86_400_000,
        _ => null,
    };

    public static string Title(this LaunchPage value) => value == LaunchPage.Home ? "Home" : "Last viewed project";
    public static string Title(this WorkLayout value) => value == WorkLayout.List ? "List" : "Kanban";
    public static string Glyph(this WorkLayout value) => value == WorkLayout.List ? "" : "";
    public static string Title(this CardStyle value) => value == CardStyle.Solid ? "Solid" : "Acrylic";
    public static string Title(this FullScreenFrame value) => value == FullScreenFrame.Hide ? "Hide frame" : "Keep frame";
    public static string Title(this NewTaskPosition value) => value == NewTaskPosition.Top ? "Top of the lane" : "Bottom of the lane";
    public static string Title(this ThemeTint value) => value switch { ThemeTint.Sidebar => "Sidebar only", ThemeTint.Off => "Off", _ => "Sidebar and window" };
    public static string Title(this AppIconLook value) => value == AppIconLook.Dark ? "Dark" : "Light";
    public static string Title(this AppIconStyle value) => value switch
    {
        AppIconStyle.Checkmark => "Check",
        _ => value.ToString(),
    };

    private static string SettingsRaw<T>(T value) where T : struct, Enum => AppSettings.RawValue(value);
}
