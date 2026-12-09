using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using OpenBoard.Core;
using Windows.System;

namespace OpenBoard.App;

public static class TaskSheet
{
    public static ContentDialog Build(MainWindow shell, TaskDraft source)
    {
        var model = shell.Model;
        var draft = source with { LabelIds = new HashSet<string>(source.LabelIds) };
        var isEditing = draft.EditingTaskId is not null;
        var lanes = model.LanesFor(draft.ProjectId);
        var labels = model.LabelsFor(draft.ProjectId);
        var modules = model.ModulesFor(draft.ProjectId);
        var project = model.ProjectWithId(draft.ProjectId);
        var heading = isEditing && model.Tasks.FirstOrDefault(task => task.Id == draft.EditingTaskId) is { } editing
            ? model.Identifier(editing)
            : "New work item";

        var dialog = new ContentDialog().Id("task-sheet");
        dialog.Resources["ContentDialogMaxWidth"] = 900.0;
        dialog.Resources["ContentDialogMinWidth"] = 820.0;
        dialog.Resources["ContentDialogMaxHeight"] = 1000.0;

        var title = new TextBox
        {
            PlaceholderText = "Title",
            Text = draft.Title,
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 110,
            BorderThickness = new Thickness(0),
            Background = Ui.Transparent,
            Padding = new Thickness(0, 2, 0, 2),
        }.Id("sheet-title");
        var notes = new MarkdownEditor(shell) { Placeholder = "Add a description…", MinEditorHeight = 220 };
        notes.Text = draft.Notes;
        notes.Element.Id("sheet-notes");
        var notesScroll = new ScrollViewer { Content = notes.Element, MaxHeight = 460, HorizontalScrollMode = ScrollMode.Disabled };
        var properties = new FlowPanel { Spacing = 6 };
        var createsMore = new ToggleSwitch { OnContent = "Create more", OffContent = "Create more", IsOn = false }.Id("sheet-create-more");

        bool CanFinish() => draft.Title.Trim().Length > 0;

        void RenderProperties()
        {
            properties.Children.Clear();
            var lane = lanes.FirstOrDefault(item => item.Id == draft.LaneId);
            var statusMenu = Ui.Menu();
            foreach (var item in lanes)
            {
                statusMenu.Items.Add(Ui.Radio(item.Name, "status", item.Id == draft.LaneId, () => { draft.LaneId = item.Id; RenderProperties(); }));
            }
            properties.Children.Add(Property(lane?.Status.Glyph() ?? TaskStatus.Todo.Glyph(), lane?.Name ?? "Status", statusMenu, "sheet-status"));

            var kindMenu = Ui.Menu();
            foreach (var kind in Names.Kinds)
            {
                kindMenu.Items.Add(Ui.Radio(kind.Title(), "kind", kind == draft.Kind, () => { draft.Kind = kind; RenderProperties(); }));
            }
            properties.Children.Add(Property(draft.Kind.Glyph(), draft.Kind.Title(), kindMenu, "sheet-type"));

            var priorityMenu = Ui.Menu();
            foreach (var priority in Names.Priorities)
            {
                priorityMenu.Items.Add(Ui.Radio(priority.Title(), "priority", priority == draft.Priority, () => { draft.Priority = priority; RenderProperties(); }));
            }
            properties.Children.Add(Property("", draft.Priority == Priority.None ? "Priority" : draft.Priority.Title(), priorityMenu, "sheet-priority"));

            var labelMenu = Ui.Menu();
            if (labels.Count == 0) labelMenu.Items.Add(Ui.Header("No labels in this project"));
            foreach (var label in labels)
            {
                labelMenu.Items.Add(Ui.Toggle(label.Name, draft.LabelIds.Contains(label.Id), isOn =>
                {
                    if (isOn) draft.LabelIds.Add(label.Id); else draft.LabelIds.Remove(label.Id);
                    RenderProperties();
                }));
            }
            var chosen = labels.Where(label => draft.LabelIds.Contains(label.Id)).ToList();
            var labelSummary = chosen.Count switch { 0 => "Labels", 1 => chosen[0].Name, _ => $"{chosen.Count} labels" };
            properties.Children.Add(Property("", labelSummary, labelMenu, "sheet-labels"));

            var dueMenu = Ui.Menu();
            void Due(string text, string? day) => dueMenu.Items.Add(Ui.Item(text, () => { draft.DueDate = day; RenderProperties(); }));
            Due("Today", Day.Today);
            Due("Tomorrow", Day.DaysFromToday(1));
            Due("In a week", Day.DaysFromToday(7));
            Due("In two weeks", Day.DaysFromToday(14));
            if (draft.DueDate is not null)
            {
                dueMenu.Items.Add(Ui.Separator());
                Due("No due date", null);
            }
            properties.Children.Add(Property("", draft.DueDate is { } dueDate ? Day.Label(dueDate) : "Due date", dueMenu, "sheet-due"));

            if (modules.Count > 0)
            {
                var moduleMenu = Ui.Menu();
                moduleMenu.Items.Add(Ui.Radio("No module", "module", draft.ModuleId is null, () => { draft.ModuleId = null; RenderProperties(); }));
                foreach (var module in modules)
                {
                    moduleMenu.Items.Add(Ui.Radio(module.Name, "module", module.Id == draft.ModuleId, () => { draft.ModuleId = module.Id; RenderProperties(); }));
                }
                var moduleName = modules.FirstOrDefault(item => item.Id == draft.ModuleId)?.Name ?? "Module";
                properties.Children.Add(Property("", moduleName, moduleMenu, "sheet-module"));
            }
        }

        bool Finish()
        {
            draft.Title = title.Text;
            draft.Notes = notes.Text;
            if (!CanFinish()) return false;
            if (isEditing) return model.Apply(draft);
            if (!model.Create(draft)) return false;
            if (!createsMore.IsOn) return true;
            draft.Title = "";
            draft.Notes = "";
            title.Text = "";
            notes.Text = "";
            title.Focus(FocusState.Programmatic);
            return false;
        }

        var cancel = Ui.Button("Cancel", () => dialog.Hide()).Id("sheet-cancel");
        var finish = Ui.Button(isEditing ? "Save" : "Create", () =>
        {
            if (Finish()) dialog.Hide();
        }, accent: true).Id("sheet-finish");
        title.TextChanged += (_, _) =>
        {
            draft.Title = title.Text;
            finish.IsEnabled = CanFinish();
        };
        finish.IsEnabled = CanFinish();
        title.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            if (Finish()) dialog.Hide();
        };
        title.Loaded += (_, _) => title.Focus(FocusState.Programmatic);
        var save = new KeyboardAccelerator { Key = VirtualKey.Enter, Modifiers = VirtualKeyModifiers.Control };
        save.Invoked += (_, e) =>
        {
            e.Handled = true;
            if (Finish()) dialog.Hide();
        };

        var header = Ui.Row(6,
            project is null ? null : Parts.ProjectIcon(project, 18),
            project is null ? null : Ui.Text(project.Name, 14, FontWeights.SemiBold, Ui.TextSecondary),
            project is null ? null : Ui.Icon("", 9, Ui.TextTertiary),
            Ui.Text(heading, 14, FontWeights.SemiBold));
        RenderProperties();
        var actions = Ui.Row(8, cancel, finish);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        var footer = isEditing ? (UIElement)actions : Ui.Columns("auto,*", createsMore, actions);
        var content = Ui.Column(14,
            header,
            title,
            notesScroll,
            properties,
            new Border { Height = 1, Background = Ui.Divider },
            footer);
        content.Width = 772;
        content.KeyboardAccelerators.Add(save);
        dialog.Content = content;
        return dialog;
    }

    private static DropDownButton Property(string glyph, string title, MenuFlyout menu, string id) =>
        new DropDownButton
        {
            Content = Ui.Row(6, Ui.Icon(glyph, 12), Ui.Text(title, 12)),
            Flyout = menu,
            Padding = new Thickness(10, 4, 8, 4),
        }.Id(id, title);
}
