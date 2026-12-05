using System.Globalization;

namespace OpenBoard.Core;

public static class Backups
{
    public const int Kept = 14;

    public static string Folder(string storePath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(storePath)) ?? ".", "Backups");

    public static DateTime? LastBackup(AppSettings settings)
    {
        var seconds = settings.Double(SettingKey.LastBackupAt);
        return seconds > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds * 1000)).LocalDateTime : null;
    }

    public static bool RunIfDue(AppModel model)
    {
        if (!model.Settings.Bool(SettingKey.AutomaticBackups)) return false;
        if (LastBackup(model.Settings) is { } last && Day.Now() - last < TimeSpan.FromDays(1)) return false;
        return BackUp(model);
    }

    public static bool BackUp(AppModel model)
    {
        if (model.ExportJson() is not { } json) return false;
        var folder = Folder(model.StorePath);
        var now = Day.Now();
        var stamp = now.ToString("yyyy-MM-ddTHH-mm-ss", CultureInfo.InvariantCulture);
        try
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"OpenBoard {stamp}.json");
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, path, overwrite: true);
            model.Settings.Set(SettingKey.LastBackupAt, new DateTimeOffset(now).ToUnixTimeMilliseconds() / 1000.0);
            Prune(folder);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            model.ErrorMessage = $"Backup failed: {error.Message}";
            return false;
        }
    }

    private static void Prune(string folder)
    {
        var backups = Directory.GetFiles(folder, "*.json").OrderByDescending(Path.GetFileName, StringComparer.Ordinal).ToList();
        foreach (var old in backups.Skip(Kept))
        {
            try { File.Delete(old); }
            catch (IOException) { }
        }
    }
}
