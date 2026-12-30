using Xunit;

namespace OpenBoard.Core.Tests;

public class ShortcutIconTests
{
    [Fact]
    public void OnlyUpdatesMatchingDefaultOrPreviouslyGeneratedShortcutIcons()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateTempSubdirectory("OpenBoard icons ");
        try
        {
            var exe = Environment.ProcessPath!;
            var path = Path.Combine(folder.FullName, "OpenBoard.lnk");
            var first = AppIconArt.EnsureIconFile(folder.FullName, AppIconStyle.Stack, AppIconLook.Light);
            var second = AppIconArt.EnsureIconFile(folder.FullName, AppIconStyle.Roadmap, AppIconLook.Dark);
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
            dynamic shortcut = shell.CreateShortcut(path);
            shortcut.TargetPath = exe;
            shortcut.Arguments = "--preserve";
            shortcut.Save();
            Assert.True(ShortcutIcons.Update(path, exe, first));
            shortcut.IconLocation = exe + ",0";
            shortcut.Save();

            Assert.False(ShortcutIcons.Update(path, exe + ".other", first));
            Assert.True(ShortcutIcons.Update(path, exe, first));
            Assert.False(ShortcutIcons.Update(path, exe, first));
            Assert.True(ShortcutIcons.Update(path, exe, second));
            shortcut = shell.CreateShortcut(path);
            Assert.StartsWith(second, (string)shortcut.IconLocation, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("--preserve", (string)shortcut.Arguments);
            shortcut.IconLocation = Path.Combine(folder.FullName, "custom.ico") + ",0";
            shortcut.Save();
            Assert.False(ShortcutIcons.Update(path, exe, first));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void RefreshFoldersUpdatesDesktopAndOtherMatchingShortcutsOnly()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("OpenBoard shortcut folders ");
        try
        {
            var desktop = Directory.CreateDirectory(Path.Combine(root.FullName, "Desktop")).FullName;
            var startMenu = Directory.CreateDirectory(Path.Combine(root.FullName, "Programs")).FullName;
            var missing = Path.Combine(root.FullName, "Missing");
            var exe = Environment.ProcessPath!;
            var icon = AppIconArt.EnsureIconFile(root.FullName, AppIconStyle.Columns, AppIconLook.Dark);

            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;

            var desktopLink = Path.Combine(desktop, "OpenBoard - Shortcut.lnk");
            dynamic s1 = shell.CreateShortcut(desktopLink);
            s1.TargetPath = exe;
            s1.IconLocation = exe + ",0";
            s1.Save();

            var otherLink = Path.Combine(desktop, "OtherApp.lnk");
            dynamic s2 = shell.CreateShortcut(otherLink);
            s2.TargetPath = Path.Combine(Environment.SystemDirectory, "notepad.exe");
            s2.Save();

            var startLink = Path.Combine(startMenu, "OpenBoard.lnk");
            dynamic s3 = shell.CreateShortcut(startLink);
            s3.TargetPath = exe;
            s3.Save();

            var count = ShortcutIcons.RefreshFolders(new[] { desktop, startMenu, missing, desktop }, exe, icon);
            Assert.Equal(2, count);

            dynamic updatedDesktop = shell.CreateShortcut(desktopLink);
            Assert.StartsWith(icon, (string)updatedDesktop.IconLocation, StringComparison.OrdinalIgnoreCase);

            dynamic updatedStart = shell.CreateShortcut(startLink);
            Assert.StartsWith(icon, (string)updatedStart.IconLocation, StringComparison.OrdinalIgnoreCase);

            dynamic untouchedOther = shell.CreateShortcut(otherLink);
            Assert.DoesNotContain(icon, (string)untouchedOther.IconLocation, StringComparison.OrdinalIgnoreCase);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void ShortcutFoldersIncludesDesktopStartMenuAndTaskbarPins()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folders = ShortcutIcons.ShortcutFolders().ToList();
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (desktop.Length > 0) Assert.Contains(desktop, folders, StringComparer.OrdinalIgnoreCase);
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        if (programs.Length > 0) Assert.Contains(programs, folders, StringComparer.OrdinalIgnoreCase);
    }
}
