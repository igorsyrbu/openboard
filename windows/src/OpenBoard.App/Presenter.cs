using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;

namespace OpenBoard.App;

/// <summary>
/// Shows what the model says is open over the window as a dialog: the work item sheet, project settings,
/// confirmations. WinUI shows one ContentDialog at a time, as the model allows one thing open at a time:
/// when the model swaps one for another, the open dialog closes first. Closing a dialog (Cancel, Escape)
/// clears the model's state for it. Errors show in an InfoBar over the page, which never blocks.
/// </summary>
public sealed class Presenter
{
    private readonly MainWindow shell;
    private ContentDialog? current;
    private string? shownKey;
    private bool isPlainDialogOpen;
    private readonly InfoBar errorBar = new() { Severity = InfoBarSeverity.Error, IsClosable = true, MaxWidth = 560 };

    public Presenter(MainWindow shell)
    {
        this.shell = shell;
        errorBar.Id("error-bar");
        errorBar.Title = "Something went wrong";
        errorBar.HorizontalAlignment = HorizontalAlignment.Center;
        errorBar.VerticalAlignment = VerticalAlignment.Top;
        errorBar.Margin = new Thickness(0, 56, 0, 0);
        errorBar.IsOpen = false;
        errorBar.Closed += (_, _) => errorBar.Visibility = Visibility.Collapsed;
        shell.Root.Loaded += (_, _) =>
        {
            Grid.SetRowSpan(errorBar, 2);
            Canvas.SetZIndex(errorBar, 100);
            shell.Root.Children.Add(errorBar);
        };
    }

    private AppModel Model => shell.Model;

    /// <summary>The dialog the model wants open, as a key that changes when it should change.</summary>
    private string? WantedKey() => Model.OpenPresentation switch
    {
        Presentation.NewTask => $"task:{Model.TaskDraft?.Id}",
        Presentation.ManageProjects => "manage",
        Presentation.Archive => $"archive:{Model.ArchiveProjectId}",
        Presentation.ProjectSettings => $"settings:{Model.ProjectBeingEdited?.Id}",
        Presentation.ProjectDeletion => $"delete-project:{Model.ProjectPendingDeletion?.Id}",
        Presentation.LaneRename => $"rename-lane:{Model.LaneBeingRenamed?.Id}",
        Presentation.LaneDeletion => $"delete-lane:{Model.LanePendingDeletion?.Id}",
        Presentation.TaskDeletion => $"delete-task:{Model.TaskPendingDeletion?.Id}",
        Presentation.ModuleEditor => $"module:{Model.ModuleBeingEdited?.Id}",
        Presentation.NewModule => "new-module",
        _ => null,
    };

    public void Sync()
    {
        if (shell.Root.XamlRoot is null || isPlainDialogOpen) return;
        var wanted = WantedKey();
        if (wanted == shownKey) return;
        if (current is not null)
        {
            current.Hide();
            return;
        }
        if (wanted is null) return;
        var dialog = Build();
        if (dialog is null) return;
        Show(dialog, wanted);
    }

    private ContentDialog? Build() => Model.OpenPresentation switch
    {
        Presentation.NewTask when Model.TaskDraft is { } draft => TaskSheet.Build(shell, draft),
        Presentation.ManageProjects => Dialogs.ManageProjects(shell),
        Presentation.Archive when Model.ArchiveProjectId is { } id => Dialogs.Archive(shell, id),
        Presentation.ProjectSettings when Model.ProjectBeingEdited is { } project => ProjectSettingsDialog.Build(shell, project),
        Presentation.ProjectDeletion when Model.ProjectPendingDeletion is { } project => Dialogs.DeleteProject(shell, project),
        Presentation.LaneRename when Model.LaneBeingRenamed is { } lane => Dialogs.RenameLane(shell, lane),
        Presentation.LaneDeletion when Model.LanePendingDeletion is { } lane => Dialogs.DeleteLane(shell, lane),
        Presentation.TaskDeletion when Model.TaskPendingDeletion is { } task => Dialogs.DeleteTask(shell, task),
        Presentation.ModuleEditor when Model.ModuleBeingEdited is { } module => Dialogs.ModuleEditor(shell, module, isNew: false),
        Presentation.NewModule when Model.SelectedProject is { } project =>
            Dialogs.ModuleEditor(shell, new Module { ProjectId = project.Id }, isNew: true),
        _ => null,
    };

    private async void Show(ContentDialog dialog, string key)
    {
        Prepare(dialog);
        current = dialog;
        shownKey = key;
        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // Another dialog was already open (a system one); try again on the next render.
        }
        current = null;
        if (WantedKey() == key) ClearModel(key);
        shownKey = null;
        shell.Invalidate();
    }

    private void ClearModel(string key)
    {
        switch (key.Split(':')[0])
        {
            case "task": Model.TaskDraft = null; break;
            case "manage": Model.IsManagingProjects = false; break;
            case "archive": Model.ArchiveProjectId = null; break;
            case "settings": Model.ProjectBeingEdited = null; break;
            case "delete-project": Model.ProjectPendingDeletion = null; break;
            case "rename-lane": Model.LaneBeingRenamed = null; break;
            case "delete-lane": Model.LanePendingDeletion = null; break;
            case "delete-task": Model.TaskPendingDeletion = null; break;
            case "module": Model.ModuleBeingEdited = null; break;
            case "new-module": Model.IsCreatingModule = false; break;
        }
    }

    public void Prepare(ContentDialog dialog)
    {
        dialog.XamlRoot = shell.Root.XamlRoot;
        dialog.RequestedTheme = shell.Root.ActualTheme;
        dialog.Style ??= (Style)Application.Current.Resources["DefaultContentDialogStyle"];
    }

    /// <summary>A dialog that isn't model state (an alert, an import question): closes the model's first.</summary>
    public async Task<ContentDialogResult> ShowDialog(ContentDialog dialog)
    {
        if (current is not null)
        {
            Model.CloseAll();
            var waiting = current;
            var closed = new TaskCompletionSource();
            waiting.Closed += (_, _) => closed.TrySetResult();
            waiting.Hide();
            await closed.Task;
        }
        Prepare(dialog);
        isPlainDialogOpen = true;
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            isPlainDialogOpen = false;
            shell.Invalidate();
        }
    }

    public async Task Alert(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            CloseButtonText = "OK",
            DefaultButton = ContentDialogButton.Close,
        };
        await ShowDialog(dialog);
    }

    public async Task<bool> Confirm(string title, string message, string confirm, bool destructive)
    {
        var dialog = Dialogs.Confirmation(title, message, confirm, destructive);
        return await ShowDialog(dialog) == ContentDialogResult.Primary;
    }

    public void ShowError(string message)
    {
        errorBar.Message = message;
        errorBar.Visibility = Visibility.Visible;
        errorBar.IsOpen = true;
    }
}
