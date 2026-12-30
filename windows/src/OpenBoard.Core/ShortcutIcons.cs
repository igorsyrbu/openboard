using System.Runtime.InteropServices;

namespace OpenBoard.Core;

/// Explorer can use the shortcut icon instead of WM_SETICON. Keep the default AppUserModelID
/// so the running window still groups with its pin. Only run on an explicit icon change.
public static partial class ShortcutIcons
{
    public static void Refresh(string icon)
    {
        if (!OperatingSystem.IsWindows() || Environment.ProcessPath is not { } exe) return;
        RefreshFolders(ShortcutFolders(), exe, icon);
    }

    internal static IEnumerable<string> ShortcutFolders()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool Add(string path) => path.Length > 0 && seen.Add(path);

        var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        if (Add(programs)) yield return programs;
        if (programs.Length > 0)
        {
            var programGroup = Path.Combine(programs, "OpenBoard");
            if (Add(programGroup)) yield return programGroup;
        }
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (Add(desktop)) yield return desktop;
        var commonDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        if (Add(commonDesktop)) yield return commonDesktop;
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (roaming.Length > 0)
        {
            var pins = Path.Combine(roaming, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
            if (Add(pins)) yield return pins;
        }
    }

    internal static int RefreshFolders(IEnumerable<string> folders, string exe, string icon)
    {
        var updated = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders)
        {
            if (string.IsNullOrEmpty(folder) || !seen.Add(folder) || !Directory.Exists(folder)) continue;
            var folderUpdated = 0;
            try
            {
                foreach (var path in Directory.EnumerateFiles(folder, "*.lnk"))
                {
                    if (Update(path, exe, icon)) folderUpdated++;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (folderUpdated > 0)
            {
                updated += folderUpdated;
                NotifyDirectory(folder);
            }
        }
        return updated;
    }

    private static string NormalizePath(string value)
    {
        if (value.Length == 0) return value;
        var expanded = Environment.ExpandEnvironmentVariables(value);
        try { return Path.GetFullPath(expanded); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return expanded; }
    }

    private static unsafe void NotifyDirectory(string folder)
    {
        const int updateDir = 0x1000;
        const uint pathW = 5;
        fixed (char* dir = folder)
            SHChangeNotify(updateDir, pathW, (nint)dir, 0);
    }

    private static bool ManagedIcon(string current, string exe, string icon)
    {
        if (current.Length == 0 || NormalizePath(current).Equals(NormalizePath(exe), StringComparison.OrdinalIgnoreCase)) return true;
        if (!string.Equals(Path.GetDirectoryName(NormalizePath(current)), Path.GetDirectoryName(NormalizePath(icon)), StringComparison.OrdinalIgnoreCase))
            return false;
        var name = Path.GetFileName(current);
        return Enum.GetValues<AppIconStyle>().Any(style => Enum.GetValues<AppIconLook>().Any(look =>
            name.Equals(AppIconArt.FileName(style, look), StringComparison.OrdinalIgnoreCase)));
    }

    // IShellLinkW and IPersistFile via their COM slots to support NativeAOT without a runtime wrapper.
    internal static unsafe bool Update(string path, string exe, string icon)
    {
        if (!File.Exists(path)) return false;
        var clsid = new Guid("00021401-0000-0000-C000-000000000046");
        var shellLink = new Guid("000214F9-0000-0000-C000-000000000046");
        var persistFile = new Guid("0000010B-0000-0000-C000-000000000046");
        const uint inProcServer = 1, readWrite = 2, rawPath = 4;
        const int getPath = 3, getIconLocation = 16, setIconLocation = 17, load = 5, save = 6;
        nint link = 0, file = 0;
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) != 0)
                return false;
            if (CoCreateInstance(ref clsid, 0, inProcServer, ref shellLink, out link) != 0 ||
                Marshal.QueryInterface(link, ref persistFile, out file) != 0) return false;
            var shell = *(nint**)link;
            var persist = *(nint**)file;
            fixed (char* name = path, location = icon)
            {
                if (((delegate* unmanaged[Stdcall]<nint, char*, uint, int>)persist[load])(file, name, readWrite) != 0)
                    return false;
                const int capacity = 1024;
                char* buffer = stackalloc char[capacity];
                if (((delegate* unmanaged[Stdcall]<nint, char*, int, nint, uint, int>)shell[getPath])
                    (link, buffer, capacity, 0, rawPath) != 0 ||
                    !NormalizePath(exe).Equals(NormalizePath(new string(buffer)), StringComparison.OrdinalIgnoreCase)) return false;

                int index = 0;
                if (((delegate* unmanaged[Stdcall]<nint, char*, int, int*, int>)shell[getIconLocation])
                    (link, buffer, capacity, &index) != 0 || index != 0) return false;
                var current = new string(buffer);
                if (NormalizePath(current).Equals(NormalizePath(icon), StringComparison.OrdinalIgnoreCase) || !ManagedIcon(current, exe, icon))
                    return false;
                if (((delegate* unmanaged[Stdcall]<nint, char*, int, int>)shell[setIconLocation])(link, location, 0) != 0 ||
                    ((delegate* unmanaged[Stdcall]<nint, char*, int, int>)persist[save])(file, name, 1) != 0)
                    return false;
                const int updateItem = 0x2000;
                const uint pathW = 5;
                SHChangeNotify(updateItem, pathW, (nint)name, 0);
                return true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException) { return false; }
        finally
        {
            if (file != 0) Marshal.Release(file);
            if (link != 0) Marshal.Release(link);
        }
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(ref Guid clsid, nint outer, uint context, ref Guid iid, out nint result);

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);
}
