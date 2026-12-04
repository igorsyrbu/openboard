using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;
using Windows.Storage.Pickers;

namespace OpenBoard.App;

/// <summary>
/// Import and export through the Windows file pickers. The file is the same JSON export the Mac app
/// reads and writes. Import asks whether to merge or replace, then says what it brought in.
/// Test runs can name the file in APP_PICK_FILE instead of using a picker, which UI tests can't drive.
/// </summary>
public static class DataTransfer
{
    private static string? TestFile(MainWindow shell) =>
        shell.Launch.IsTest && Environment.GetEnvironmentVariable("APP_PICK_FILE") is { Length: > 0 } file ? file : null;

    public static Task Export(MainWindow shell, Window? owner = null) =>
        Save(shell, owner, $"OpenBoard Export {Day.Today}", () => shell.Model.ExportJson());

    /// <summary>One project, in the same file format, so it can be imported into another store.</summary>
    public static Task ExportProject(MainWindow shell, Project project) =>
        Save(shell, null, $"{project.Name} {Day.Today}", () => shell.Model.ExportProjectJson(project));

    private static async Task Save(MainWindow shell, Window? owner, string name, Func<string?> json)
    {
        string? path = TestFile(shell);
        if (path is null)
        {
            var picker = new FileSavePicker { SuggestedFileName = Clean(name), SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeChoices.Add("JSON", new List<string> { ".json" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(owner ?? shell));
            var file = await picker.PickSaveFileAsync();
            path = file?.Path;
        }
        if (path is null || json() is not { } text) return;
        try
        {
            var temp = path + ".tmp";
            await File.WriteAllTextAsync(temp, text);
            File.Move(temp, path, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            shell.ShowError(error.Message);
        }
    }

    private static string Clean(string name) =>
        string.Concat(name.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '-' : character));

    public static async Task Import(MainWindow shell, Window? owner = null)
    {
        string? path = TestFile(shell);
        if (path is null)
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add(".json");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(owner ?? shell));
            var file = await picker.PickSingleFileAsync();
            path = file?.Path;
        }
        if (path is null) return;
        string json;
        try
        {
            json = await File.ReadAllTextAsync(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            shell.ShowError(error.Message);
            return;
        }
        shell.Activate();
        var question = new ContentDialog
        {
            Title = $"Import “{Path.GetFileName(path)}”?",
            Content = new TextBlock
            {
                Text = "Merge adds the file’s projects and tasks and updates the ones you already have. Replace All deletes your current data first.",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "Merge",
            SecondaryButtonText = "Replace All",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        }.Id("import-question");
        var answer = await shell.ShowDialog(question);
        ImportMode? mode = answer switch
        {
            ContentDialogResult.Primary => ImportMode.Merge,
            ContentDialogResult.Secondary => ImportMode.Replace,
            _ => null,
        };
        if (mode is not { } chosen || shell.Model.ImportJson(json, chosen) is not { } summary) return;
        await shell.ShowDialog(new ContentDialog
        {
            Title = "Import Complete",
            Content = $"Imported {Day.Counted(summary.Projects, "project")} and {Day.Counted(summary.Tasks, "task")}.",
            CloseButtonText = "OK",
            DefaultButton = ContentDialogButton.Close,
        }.Id("import-complete"));
    }
}
