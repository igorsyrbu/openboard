using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using Windows.System;

namespace OpenBoard.App;

public sealed class Presenter
{
    private readonly MainWindow shell;
    private ContentDialog? current;
    private string? shownKey;
    private bool isPlainDialogOpen;
    private UserControl? taskPage;
    private readonly FrameAnimation pageMotion = new();
    private Control? returnFocus;
    private bool closingPage;
    public bool IsOpen => taskPage is not null || current is not null || isPlainDialogOpen;
    private readonly InfoBar errorBar = new() { Severity = InfoBarSeverity.Error, IsClosable = true, MaxWidth = 560 };

    public Presenter(MainWindow shell)
    {
        this.shell = shell;
        errorBar.Id("error-bar");
        errorBar.Title = L10n.Get("Common_ErrorTitle");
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

    private string? WantedKey() => Model.OpenPresentation switch
    {
        Presentation.NewTask => $"task:{Model.TaskDraft?.Id}",
        Presentation.ManageProjects => "manage",
        Presentation.Archive => $"archive:{Model.ArchiveProjectId}",
        Presentation.ProjectSettings => $"settings:{Model.ProjectBeingEdited?.Id}",
        Presentation.ProjectDeletion => $"delete-project:{Model.ProjectPendingDeletion?.Id}",
        Presentation.LaneRename => $"rename-lane:{Model.LaneBeingRenamed?.Id}",
        Presentation.LaneDeletion => $"delete-lane:{Model.LanePendingDeletion?.Id}",
        Presentation.ModuleDeletion => $"delete-module:{Model.ModulePendingDeletion?.Id}",
        Presentation.TaskDeletion => $"delete-task:{Model.TaskPendingDeletion?.Id}",
        Presentation.AddLink => $"add-link:{Model.TaskAddingLink?.Id}",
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
        if (taskPage is not null)
        {
            CloseTaskPage();
            return;
        }
        if (wanted is null) return;
        if (Model.OpenPresentation == Presentation.NewTask && Model.TaskDraft is { EditingTaskId: not null } draft)
        {
            shownKey = wanted;
            returnFocus = FocusManager.GetFocusedElement(shell.Root.XamlRoot) as Control;
            var page = new UserControl { Content = TaskSheet.EditPage(shell, draft, CloseTaskPage) };
            taskPage = page;
            Grid.SetRow(page, 1);
            shell.SetTaskPageVisible(true);
            shell.Root.Children.Add(page);
            pageMotion.Start(180, progress => AnimatePage(page, progress));
            return;
        }
        var dialog = Build();
        if (dialog is null) return;
        Show(dialog, wanted);
    }

    private static void AnimatePage(FrameworkElement page, double progress)
    {
        page.Opacity = progress;
        page.Translation = new System.Numerics.Vector3(0, (float)(16 * (1 - progress)), 0);
    }

    private void CloseTaskPage()
    {
        if (taskPage is not { } page || closingPage) return;
        closingPage = true;
        page.IsEnabled = false;
        var opacity = page.Opacity;
        pageMotion.Start(130, progress => AnimatePage(page, opacity * (1 - progress)), () =>
        {
            shell.Root.Children.Remove(page);
            shell.SetTaskPageVisible(false);
            if (shownKey == WantedKey()) Model.TaskDraft = null;
            taskPage = null;
            shownKey = null;
            closingPage = false;
            if (returnFocus is { IsLoaded: true } control) control.Focus(FocusState.Programmatic);
            returnFocus = null;
            shell.Invalidate();
        });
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
        Presentation.ModuleDeletion when Model.ModulePendingDeletion is { } module => Dialogs.DeleteModule(shell, module),
        Presentation.TaskDeletion when Model.TaskPendingDeletion is { } task => Dialogs.DeleteTask(shell, task),
        Presentation.AddLink when Model.TaskAddingLink is { } task => Dialogs.AddLink(shell, task),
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
            case "delete-module": Model.ModulePendingDeletion = null; break;
            case "delete-task": Model.TaskPendingDeletion = null; break;
            case "add-link": Model.TaskAddingLink = null; break;
            case "module": Model.ModuleBeingEdited = null; break;
            case "new-module": Model.IsCreatingModule = false; break;
        }
    }

    public void ApplyLanguage()
    {
        errorBar.Title = L10n.Get("Common_ErrorTitle");
    }

    public void Prepare(ContentDialog dialog)
    {
        dialog.XamlRoot = shell.Root.XamlRoot;
        dialog.RequestedTheme = shell.Root.ActualTheme;
        dialog.FlowDirection = shell.Root.FlowDirection;
        dialog.Style ??= (Style)Application.Current.Resources["DefaultContentDialogStyle"];
        AttachDismissHandlers(dialog);
    }

    private void AttachDismissHandlers(ContentDialog dialog)
    {
        var basePopupCount = 2;
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Escape) return;
            if (dialog.XamlRoot is { } root && VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Count > basePopupCount) return;
            e.Handled = true;
            dialog.Hide();
        };

        PointerEventHandler? backdropHandler = null;
        var hookedTargets = new List<UIElement>();
        dialog.Opened += (_, _) =>
        {
            if (backdropHandler is not null || dialog.XamlRoot is not { } root) return;
            var card = FindNamedDescendant(dialog, "BackgroundElement") ?? (FrameworkElement)dialog;
            var popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(root);
            basePopupCount = Math.Max(1, popups.Count);
            backdropHandler = (_, e) =>
            {
                if (!shell.Settings.Bool(SettingKey.DismissDialogsOnOutsideClick)) return;
                if (dialog.XamlRoot is { } xamlRoot && VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot).Count > basePopupCount) return;
                var point = e.GetCurrentPoint(card).Position;
                var inside = point.X >= 0 && point.Y >= 0 && point.X <= card.ActualWidth && point.Y <= card.ActualHeight;
                if (inside || (dialog.Tag is Func<bool> canDismiss && !canDismiss())) return;
                e.Handled = true;
                dialog.Hide();
            };
            dialog.AddHandler(UIElement.PointerPressedEvent, backdropHandler, true);
            hookedTargets.Add(dialog);
            foreach (var popup in popups)
            {
                if (popup.Child is { } child && !hookedTargets.Contains(child))
                {
                    child.AddHandler(UIElement.PointerPressedEvent, backdropHandler, true);
                    hookedTargets.Add(child);
                }
            }
            if (root.Content is { } rootContent && !hookedTargets.Contains(rootContent))
            {
                rootContent.AddHandler(UIElement.PointerPressedEvent, backdropHandler, true);
                hookedTargets.Add(rootContent);
            }
        };
        dialog.Closed += (_, _) =>
        {
            if (backdropHandler is null) return;
            foreach (var target in hookedTargets)
            {
                target.RemoveHandler(UIElement.PointerPressedEvent, backdropHandler);
            }
            hookedTargets.Clear();
            backdropHandler = null;
        };
    }

    private static FrameworkElement? FindNamedDescendant(DependencyObject root, string name)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement element && element.Name == name) return element;
            if (FindNamedDescendant(child, name) is { } found) return found;
        }
        return null;
    }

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
            CloseButtonText = L10n.Get("Common_OK"),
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
