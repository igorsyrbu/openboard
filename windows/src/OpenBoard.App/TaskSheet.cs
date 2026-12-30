using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using OpenBoard.Core;
using Windows.System;

namespace OpenBoard.App;

public static class TaskSheet
{
    public static ContentDialog Build(MainWindow shell, TaskDraft source, TaskDraft? baseline = null, Action? expand = null)
    {
        var isEditing = source.EditingTaskId is not null;
        var dialog = new ContentDialog
        {
            PrimaryButtonText = L10n.Get(isEditing ? "Common_Save" : "Common_Create"),
            CloseButtonText = L10n.Get("Common_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        }.Id("task-sheet");
        dialog.Resources["ContentDialogMaxWidth"] = 900.0;
        dialog.Resources["ContentDialogMinWidth"] = 820.0;
        dialog.Resources["ContentDialogMaxHeight"] = 1000.0;
        dialog.Content = BuildEditor(shell, source, baseline, dialog, dialog.Hide, leave: null, expand: expand, collapse: null);
        return dialog;
    }

    public static FrameworkElement BuildPage(
        MainWindow shell,
        TaskDraft source,
        TaskDraft? baseline,
        Action close,
        Action<SheetSession> leave,
        Action collapse) =>
        BuildEditor(shell, source, baseline, dialog: null, close, leave, expand: null, collapse: collapse);

    private static FrameworkElement BuildEditor(
        MainWindow shell,
        TaskDraft source,
        TaskDraft? baseline,
        ContentDialog? dialog,
        Action close,
        Action<SheetSession>? leave,
        Action? expand,
        Action? collapse)
    {
        var model = shell.Model;
        var draft = source with { LabelIds = new HashSet<string>(source.LabelIds) };
        var saved = baseline is null ? draft : baseline with { LabelIds = new HashSet<string>(baseline.LabelIds) };
        var isEditing = draft.EditingTaskId is not null;
        var lanes = model.LanesFor(draft.ProjectId);
        var labels = model.LabelsFor(draft.ProjectId);
        var modules = model.ModulesFor(draft.ProjectId);
        var project = model.ProjectWithId(draft.ProjectId);
        var heading = isEditing && model.Tasks.FirstOrDefault(task => task.Id == draft.EditingTaskId) is { } editing
            ? L10n.Ltr(model.Identifier(editing))
            : L10n.Get("Sheet_NewWorkItem");

        var title = new TextBox
        {
            PlaceholderText = L10n.Get("Panel_TitlePlaceholder"),
            Text = draft.Title,
            FontSize = dialog is null ? 24 : 20,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 110,
        }.Id("sheet-title", L10n.Get("Panel_TitlePlaceholder"));
        var notes = new MarkdownEditor(shell, () => draft.EditingTaskId)
        {
            Placeholder = L10n.Get("Sheet_DescriptionPlaceholder"),
            MinEditorHeight = dialog is null ? 360 : 180,
        };
        notes.Text = draft.Notes;
        notes.Element.Id("sheet-notes", L10n.Get("Sheet_DescriptionPlaceholder"));
        var properties = new FlowPanel { Spacing = 6 };
        var createsMore = new ToggleSwitch { OnContent = L10n.Get("Sheet_CreateMore"), OffContent = L10n.Get("Sheet_CreateMore"), IsOn = false }.Id("sheet-create-more");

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
            properties.Children.Add(Property(lane?.Status.Glyph() ?? TaskStatus.Todo.Glyph(), lane?.Name ?? L10n.Get("Parts_Status"), statusMenu, "sheet-status"));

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
            properties.Children.Add(Property("", draft.Priority == Priority.None ? L10n.Get("Parts_Priority") : draft.Priority.Title(), priorityMenu, "sheet-priority"));

            var labelMenu = Ui.Menu();
            if (labels.Count == 0) labelMenu.Items.Add(Ui.Header(L10n.Get("Sheet_NoLabelsInProject")));
            foreach (var label in labels)
            {
                labelMenu.Items.Add(Ui.Toggle(label.Name, draft.LabelIds.Contains(label.Id), isOn =>
                {
                    if (isOn) draft.LabelIds.Add(label.Id); else draft.LabelIds.Remove(label.Id);
                    RenderProperties();
                }));
            }
            var chosen = labels.Where(label => draft.LabelIds.Contains(label.Id)).ToList();
            var labelSummary = chosen.Count switch { 0 => L10n.Get("Parts_Labels"), 1 => chosen[0].Name, _ => L10n.Plural("Count_Label", chosen.Count) };
            properties.Children.Add(Property("", labelSummary, labelMenu, "sheet-labels"));

            var dueMenu = Ui.Menu();
            void Due(string text, string? day) => dueMenu.Items.Add(Ui.Item(text, () => { draft.DueDate = day; RenderProperties(); }));
            Due(L10n.Get("Day_Today"), Day.Today);
            Due(L10n.Get("Day_Tomorrow"), Day.DaysFromToday(1));
            Due(L10n.Get("Day_InAWeek"), Day.DaysFromToday(7));
            Due(L10n.Get("Day_InTwoWeeks"), Day.DaysFromToday(14));
            if (draft.DueDate is not null)
            {
                dueMenu.Items.Add(Ui.Separator());
                Due(L10n.Get("Panel_NoDueDate"), null);
            }
            properties.Children.Add(Property("", draft.DueDate is { } dueDate ? Day.Label(dueDate) : L10n.Get("Parts_DueDate"), dueMenu, "sheet-due"));

            if (modules.Count > 0)
            {
                var moduleMenu = Ui.Menu();
                moduleMenu.Items.Add(Ui.Radio(L10n.Get("Panel_NoModule"), "module", draft.ModuleId is null, () => { draft.ModuleId = null; RenderProperties(); }));
                foreach (var module in modules)
                {
                    moduleMenu.Items.Add(Ui.Radio(module.Name, "module", module.Id == draft.ModuleId, () => { draft.ModuleId = module.Id; RenderProperties(); }));
                }
                var moduleName = modules.FirstOrDefault(item => item.Id == draft.ModuleId)?.Name ?? L10n.Get("Parts_Module");
                properties.Children.Add(Property(Parts.ModuleIcon(12, Ui.TextSecondary), moduleName, moduleMenu, "sheet-module"));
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

        Button? saveButton = dialog is null
            ? Ui.Button(L10n.Get("Common_Save"), () => { if (Finish()) close(); }, accent: true).Id("task-save")
            : null;
        void SyncCanFinish()
        {
            var can = CanFinish();
            if (dialog is not null) dialog.IsPrimaryButtonEnabled = can;
            if (saveButton is not null) saveButton.IsEnabled = can;
        }
        void FocusTitle()
        {
            title.Focus(FocusState.Programmatic);
            title.DispatcherQueue.TryEnqueue(() =>
            {
                if (title.IsLoaded) title.Focus(FocusState.Programmatic);
            });
        }

        var isTitleComposing = Ui.TrackComposition(title, () =>
        {
            draft.Title = title.Text;
            SyncCanFinish();
        });
        title.TextChanged += (_, _) =>
        {
            if (isTitleComposing()) return;
            draft.Title = title.Text;
            SyncCanFinish();
        };
        title.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            // Unhandled, Enter would press the dialog's default button with the title from before composing.
            e.Handled = true;
            if (isTitleComposing()) return;
            if (Finish()) close();
        };
        SyncCanFinish();
        var save = new KeyboardAccelerator { Key = VirtualKey.Enter, Modifiers = VirtualKeyModifiers.Control };
        save.Invoked += (_, e) =>
        {
            e.Handled = true;
            if (Finish()) close();
        };

        var header = Ui.Row(6,
            project is null ? null : Parts.ProjectIcon(project, 18),
            project is null ? null : Ui.Text(project.Name, 14, FontWeights.SemiBold, Ui.TextSecondary),
            project is null ? null : Ui.Icon(L10n.Chevron(), 9, Ui.TextTertiary),
            Ui.Text(heading, 14, FontWeights.SemiBold));
        RenderProperties();
        void Capture()
        {
            draft.Title = title.Text;
            draft.Notes = notes.Text;
            model.TaskDraft = draft;
        }

        bool Clean() =>
            string.Equals(title.Text.Trim(), saved.Title.Trim(), StringComparison.Ordinal) &&
            string.Equals(notes.Text, saved.Notes, StringComparison.Ordinal) &&
            draft.LaneId == saved.LaneId &&
            draft.Kind == saved.Kind &&
            draft.Priority == saved.Priority &&
            draft.DueDate == saved.DueDate &&
            draft.ModuleId == saved.ModuleId &&
            draft.LabelIds.SetEquals(saved.LabelIds);

        var session = new SheetSession
        {
            IsClean = Clean,
            NotesEditing = () => notes.IsEditing,
            EndNotes = notes.EndEditing,
            NotesLinkOpen = () => notes.IsLinkBarOpen,
            CancelNotesLink = notes.CancelLink,
            Capture = Capture,
            Save = Finish,
        };

        if (dialog is null)
        {
            var page = new Grid { Background = Ui.SolidLayer, Padding = new Thickness(32, 16, 32, 24) }
                .Id("task-page", L10n.Format("Sheet_EditAccessibleName", heading));
            page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            page.RowDefinitions.Add(new RowDefinition());
            var bar = new Grid { Margin = new Thickness(0, 0, 0, 20) };
            bar.ColumnDefinitions.Add(new ColumnDefinition());
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.VerticalAlignment = VerticalAlignment.Center;
            bar.Children.Add(header);
            var collapseButton = collapse is null
                ? null
                : Ui.IconButton("", L10n.Get("Sheet_CollapseWindowTip"), collapse, 12)
                    .Id("task-collapse-window", L10n.Get("Sheet_CollapseWindowTip"));
            var cancelButton = Ui.Button(L10n.Get("Common_Cancel"), () =>
            {
                if (leave is not null) leave(session);
                else close();
            }).Id("task-cancel");
            var actions = Ui.Row(8, collapseButton, cancelButton, saveButton);
            Grid.SetColumn(actions, 1);
            bar.Children.Add(actions);
            page.Children.Add(bar);

            var fields = Ui.Column(20, title, properties, new Border { Height = 1, Background = Ui.Divider }, notes.Element);
            fields.MaxWidth = 960;
            var scroll = new ScrollViewer { Content = fields, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            Grid.SetRow(scroll, 1);
            page.Children.Add(scroll);
            page.KeyboardAccelerators.Add(save);
            page.Loaded += (_, _) => FocusTitle();
            page.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != VirtualKey.Escape || Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot).Count > 0) return;
                e.Handled = true;
                if (session.NotesLinkOpen()) session.CancelNotesLink();
                else if (session.NotesEditing()) session.EndNotes();
                else if (leave is not null) leave(session);
                else close();
            };
            page.Tag = session;
            return page;
        }

        var notesScroll = new ScrollViewer
        {
            Content = notes.Element,
            MaxHeight = 360,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var notesBlock = new Grid();
        notesBlock.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        notesBlock.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var notesToolbar = notes.DetachToolbar();
        notesBlock.Children.Add(notesToolbar);
        Grid.SetRow(notesScroll, 1);
        notesBlock.Children.Add(notesScroll);
        var notesFrame = new Border
        {
            Child = notesBlock,
            MaxHeight = 400,
            CornerRadius = new CornerRadius(6),
            Clip = new Microsoft.UI.Xaml.Media.RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 772, 400) },
        };
        notesFrame.SizeChanged += (_, e) =>
            notesFrame.Clip = new Microsoft.UI.Xaml.Media.RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        dialog.Opened += (_, _) => FocusTitle();
        dialog.PrimaryButtonClick += (_, e) =>
        {
            if (!Finish()) e.Cancel = true;
        };

        FrameworkElement headerRow = header;
        if (isEditing && expand is not null)
        {
            var bar = new Grid();
            bar.ColumnDefinitions.Add(new ColumnDefinition());
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.VerticalAlignment = VerticalAlignment.Center;
            bar.Children.Add(header);
            var expandButton = Ui.IconButton("", L10n.Get("Sheet_ExpandPageTip"), () => { Capture(); expand(); }, 12)
                .Id("sheet-expand-page", L10n.Get("Sheet_ExpandPageTip"));
            Grid.SetColumn(expandButton, 1);
            bar.Children.Add(expandButton);
            headerRow = bar;
        }

        var content = Ui.Column(14,
            headerRow,
            title,
            notesFrame,
            properties,
            new Border { Height = 1, Background = Ui.Divider },
            isEditing ? null : createsMore);
        content.Width = 772;
        content.KeyboardAccelerators.Add(save);
        dialog.Tag = session;
        return content;
    }

    public sealed class SheetSession
    {
        public required Func<bool> IsClean { get; init; }
        public required Func<bool> NotesEditing { get; init; }
        public required Action EndNotes { get; init; }
        public required Func<bool> NotesLinkOpen { get; init; }
        public required Action CancelNotesLink { get; init; }
        public required Action Capture { get; init; }
        public required Func<bool> Save { get; init; }
    }

    private static DropDownButton Property(string glyph, string title, MenuFlyout menu, string id) =>
        Property(Ui.Icon(glyph, 12), title, menu, id);

    private static DropDownButton Property(FrameworkElement icon, string title, MenuFlyout menu, string id) =>
        new DropDownButton
        {
            Content = Ui.Row(6, icon, Ui.Text(title, 12)),
            Flyout = menu,
            Padding = new Thickness(10, 4, 8, 4),
        }.Id(id, title);
}
