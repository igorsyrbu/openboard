using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using OpenBoard.Core;

namespace OpenBoard.App;

/// <summary>
/// The app icon the user picked in Settings › Icon: drawn by <see cref="AppIconArt"/> and set on the
/// window (title bar, taskbar, Alt+Tab) as soon as it changes. The .exe carries the default icon.
/// </summary>
public static class AppIcon
{
    private static (AppIconStyle, AppIconLook) Choice(AppSettings settings) =>
        (settings.Choice(SettingKey.AppIcon, AppIconStyle.Columns), settings.Choice(SettingKey.AppIconLook, AppIconLook.Light));

    /// <summary>An .ico of the chosen icon in the app's cache folder, written once per style and look.</summary>
    public static string IconFile(AppSettings settings)
    {
        var (style, look) = Choice(settings);
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenBoard", "Icons");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"{Settings.RawValueOf(style)}-{Settings.RawValueOf(look)}.ico");
        if (!File.Exists(file))
        {
            var temp = file + ".tmp";
            File.WriteAllBytes(temp, AppIconArt.Ico(style, look));
            File.Move(temp, file, true);
        }
        return file;
    }

    public static void Apply(Window window, AppSettings settings)
    {
        try
        {
            window.AppWindow.SetIcon(IconFile(settings));
        }
        catch (IOException)
        {
            // The cache folder can't be written: the window keeps the .exe's icon.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public static ImageSource Source(AppSettings settings, int size = 32)
    {
        var (style, look) = Choice(settings);
        return Bitmap(style, look, size);
    }

    public static ImageSource Bitmap(AppIconStyle style, AppIconLook look, int size)
    {
        var png = AppIconArt.Png(AppIconArt.Render(style, look, size), size);
        var bitmap = new BitmapImage();
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        using (var writer = new Windows.Storage.Streams.DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(png);
            writer.StoreAsync().AsTask().GetAwaiter().GetResult();
        }
        stream.Seek(0);
        bitmap.SetSource(stream);
        return bitmap;
    }

    private static class Settings
    {
        public static string RawValueOf<T>(T value) where T : struct, Enum => AppSettings.RawValue(value);
    }
}
