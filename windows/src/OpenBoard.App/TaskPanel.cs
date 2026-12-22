using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace OpenBoard.App;

public sealed class TaskPanel
{
    private static readonly TimeSpan TypingPause = TimeSpan.FromSeconds(2);

    private readonly MainWindow shell;
    private readonly StackPanel commit = new() { Spacing = 6 };
    private readonly Grid root = new() { Padding = new Thickness(12, 12, 12, 0) };
    private readonly SelectorBar tabs = new();
    private readonly SelectorBarItem detailsTab = new() { Text = L10n.Get("Panel_Details") };
    private readonly SelectorBarItem historyTab = new() { Text = L10n.Get("Panel_History") };
    private readonly ScrollViewer detailsScroll = new() { HorizontalScrollMode = ScrollMode.Disabled };
    private readonly ScrollViewer historyScroll = new() { HorizontalScrollMode = ScrollMode.Disabled };
    private readonly TextBlock breadcrumb = Ui.Caption("");
    private readonly FontIcon breadcrumbChevron = Ui.Icon(L10n.Chevron(), 9, Ui.TextTertiary);
    private readonly TextBlock identifier = Ui.Text("", 12, FontWeights.SemiBold, null).Id("panel-id");
    private readonly TextBlock notesHeading = Ui.BodyStrong(L10n.Get("Panel_Notes"));
    private readonly TextBlock linksHeading = Ui.BodyStrong(L10n.Get("Panel_Links"));
    private readonly List<FontIcon> propertyIcons = new();
    private readonly List<(string Key, TextBlock Block)> propertyLabels = new();
    private readonly TextBox title = new() { TextWrapping = TextWrapping.Wrap, FontSize = 17, FontWeight = FontWeights.SemiBold, PlaceholderText = L10n.Get("Panel_TitlePlaceholder"), AcceptsReturn = false };
    private readonly Button saveTitle;
    private readonly ComboBox status = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox kind = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox priority = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox module = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox parent = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CalendarDatePicker due = new() { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = L10n.Get("Panel_NoDueDate") };
    private readonly Button clearDue;
    private readonly Button expandButton;
    private readonly Button closeButton;
    private readonly Button moreButton;
    private readonly Button copyButton;
    private readonly Button addLinkButton;
    private readonly FlowPanel labels = new() { Spacing = 4 };
    private readonly FlowPanel agent = new() { Spacing = 8 };
    private FrameworkElement? agentRow;
    private readonly Button saveNotes;
    private readonly MarkdownEditor notes;
    private readonly StackPanel links = new() { Spacing = 6 };
    private readonly StackPanel subtasks = new() { Spacing = 4 };
    private readonly TextBlock subtasksSummary = Ui.Caption("");
    private readonly TextBox newSubtask = new() { PlaceholderText = "Add a subtask…", AcceptsReturn = false };
    private readonly StackPanel dates = new() { Spacing = 4 };
    private readonly DispatcherTimer pause = new() { Interval = TypingPause };
    private string? taskId;
    private string loadedTitle = "";
    private string loadedNotes = "";
    private bool? renderedDark;
    private bool syncing;
    private bool showsHistory;
    private long dataRevision;
    private string? lastRenderKey;
    private string? cachedHistoryKey;
    private IReadOnlyList<TaskChange>? cachedHistory;

    public FrameworkElement Element => root;
    private AppModel Model => shell.Model;

    public TaskPanel(MainWindow shell)
    {
        this.shell = shell;
        Model.Reloaded += () => dataRevision++;
        notes = new MarkdownEditor(shell) { Placeholder = L10n.Get("Panel_NotesPlaceholder") };
        root.Id("task-panel", L10n.Get("Panel_AccessibleName"));
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        tabs.Items.Add(detailsTab);
        tabs.Items.Add(historyTab);
        tabs.SelectedItem = detailsTab;
        detailsTab.Id("panel-tab-details");
        historyTab.Id("panel-tab-history");
        tabs.SelectionChanged += (_, _) =>
        {
            showsHistory = tabs.SelectedItem == historyTab;
            ShowTab();
        };
        expandButton = Ui.IconButton("", L10n.Get("Panel_ExpandTip"), () =>
        {
            if (Model.SelectedTask is { } task) Model.OpenInSheet(task);
        }, 12).Id("panel-expand");
        closeButton = Ui.IconButton("", L10n.Get("Panel_CloseTip"), () => Model.SelectedTaskId = null, 12).Id("panel-close");
        moreButton = Ui.IconButton("", L10n.Get("Common_More"), () => { }, 12).Id("panel-more");
        moreButton.Click += (_, _) =>
        {
            if (Model.SelectedTask is { } task) Parts.TaskMenu(shell, task).ShowAt(moreButton);
        };
        root.Children.Add(Ui.Columns("*,auto,auto,auto", tabs, expandButton, moreButton, closeButton));

        saveTitle = SaveButton(SaveText).Id("panel-save-title");
        saveNotes = SaveButton(SaveText).Id("panel-save-notes");
        var isTitleComposing = Ui.TrackComposition(title, TextEdited);
        title.Id("panel-title");
        title.TextChanged += (_, _) =>
        {
            if (!isTitleComposing()) TextEdited();
        };
        title.KeyDown += (_, e) =>
        {
            if (isTitleComposing()) return;
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                SaveText();
            }
        };
        title.LostFocus += (_, _) => SaveText();
        notes.Changed += TextEdited;
        notes.FocusLost += SaveText;
        notes.Element.Id("panel-notes", L10n.Get("Panel_Notes"));
        pause.Tick += (_, _) =>
        {
            pause.Stop();
            SaveText();
        };

        PopulateStaticChoices();
        status.Id("panel-status");
        kind.Id("panel-type");
        priority.Id("panel-priority");
        module.Id("panel-module");
        due.Id("panel-due");
        ApplyDueDateFormat();
        status.SelectionChanged += (_, _) =>
        {
            if (syncing || Model.SelectedTask is not { } task || status.SelectedItem is not ComboBoxItem { Tag: Lane lane } || lane.Id == task.LaneId) return;
            Model.MoveTask(task.Id, lane, 0);
        };
        kind.SelectionChanged += (_, _) =>
        {
            if (syncing || Model.SelectedTask is not { } task || kind.SelectedItem is not ComboBoxItem { Tag: TaskKind value }) return;
            Model.Save(task with { Kind = value }, task);
        };
        priority.SelectionChanged += (_, _) =>
        {
            if (syncing || Model.SelectedTask is not { } task || priority.SelectedItem is not ComboBoxItem { Tag: Priority value }) return;
            Model.SetPriority(value, task);
        };
        module.SelectionChanged += (_, _) =>
        {
            if (syncing || Model.SelectedTask is not { } task || module.SelectedItem is not ComboBoxItem item) return;
            Model.Save(task with { ModuleId = item.Tag as string }, task);
        };
        parent.Id("panel-parent");
        parent.SelectionChanged += (_, _) =>
        {
            if (syncing || Model.SelectedTask is not { } task || parent.SelectedItem is not ComboBoxItem item) return;
            var nextParent = item.Tag as string;
            if (nextParent == task.ParentId) return;
            Model.Save(task with { ParentId = nextParent }, task);
        };
        newSubtask.Id("panel-new-subtask");
        newSubtask.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter || Model.SelectedTask is not { } task) return;
            e.Handled = true;
            if (Model.AddSubtask(task, newSubtask.Text)) newSubtask.Text = "";
        };
        due.DateChanged += (_, _) =>
        {
            if (syncing || Model.SelectedTask is not { } task) return;
            var day = due.Date is { } date ? Day.String(date.DateTime) : null;
            if (day != task.DueDate) Model.Save(task with { DueDate = day }, task);
        };
        // An icon, like the clear button beside it: the date keeps its room in a narrow panel.
        var today = Ui.IconButton("\uE8D1", L10n.Get("Day_Today"), () => due.Date = new DateTimeOffset(Day.Now().Date), 14)
            .Id("panel-today", "Set due date to today");
        clearDue = Ui.IconButton("", L10n.Get("Panel_NoDueDate"), () => due.Date = null, 10).Id("panel-clear-due");
        copyButton = Ui.IconButton("", L10n.Get("Parts_CopyId"), () =>
        {
            if (Model.SelectedTask is not { } task) return;
            var package = new DataPackage();
            package.SetText(Model.Identifier(task));
            Clipboard.SetContent(package);
        }, 11).Id("panel-copy-id");

        var head = Ui.Column(6,
            Ui.Columns("*,auto", Ui.Row(6, breadcrumb, breadcrumbChevron, identifier), copyButton),
            Ui.Columns("*,auto", title, saveTitle));
        var properties = Ui.Column(6,
            Property("Parts_Status", "", status),
            Property("Parts_Type", "", kind),
            Property("Parts_Priority", "", priority),
            Property("Parts_Labels", "", labels),
            Property("Parts_DueDate", "", Ui.Columns("*,auto,auto", due, today, clearDue)),
            Property("Parts_Module", "", module),
            agentRow = Property("Panel_Agent", "\uE945", agent),

            Property("Parent", "", parent));
        var notesGroup = Ui.Column(6,
            Ui.Columns("*,auto", notesHeading, saveNotes),
            notes.Element);
        addLinkButton = Ui.IconButton("", L10n.Get("Panel_AddLinkTip"), () =>
        {
            if (Model.SelectedTask is { } task) Model.TaskAddingLink = task;
        }, 11).Id("panel-add-link");
        var linksGroup = Ui.Column(6,
            Ui.Columns("*,auto", linksHeading, addLinkButton),
            links);
        var subtasksGroup = Ui.Column(6,
            Ui.Columns("*,auto", Ui.BodyStrong("Subtasks"), subtasksSummary),
            subtasks,
            newSubtask);
        var details = Ui.Column(10, Group(head), Group(properties), Group(notesGroup), Group(subtasksGroup), Group(linksGroup), Group(commit), Group(dates));
        details.Padding = new Thickness(0, 10, 0, 16);
        detailsScroll.Content = details;
        Grid.SetRow(detailsScroll, 1);
        Grid.SetRow(historyScroll, 1);
        root.Children.Add(detailsScroll);
        root.Children.Add(historyScroll);
        historyScroll.Id("panel-history", L10n.Get("Panel_HistoryAccessible"));
        ShowTab();
    }

    private static Button SaveButton(Action save)
    {
        var button = new Button
        {
            Content = Ui.Icon("", 12),
            Padding = new Thickness(6),
            Visibility = Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(6, 0, 0, 0),
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
        }.Tip(L10n.Get("Common_Save"));
        button.Click += (_, _) => save();
        return button;
    }

    private static Border Group(UIElement content) => new()
    {
        Child = content,
        Padding = new Thickness(12),
        CornerRadius = new CornerRadius(8),
        Background = Ui.CardBackground,
        BorderBrush = Ui.CardStroke,
        BorderThickness = new Thickness(1),
    };

    private FrameworkElement Property(string key, string glyph, FrameworkElement control)
    {
        var icon = Ui.Icon(glyph, 13, Ui.TextSecondary);
        var label = Ui.Text(L10n.Get(key), 13, null, Ui.TextSecondary);
        label.Tip(L10n.Get(key));
        propertyIcons.Add(icon);
        propertyLabels.Add((key, label));
        return Ui.Columns("118,*", Ui.Row(6, icon, label).Margin(0, 0, 8, 0), control);
    }

    public void ApplyLanguage()
    {
        detailsTab.Text = L10n.Get("Panel_Details");
        historyTab.Text = L10n.Get("Panel_History");
        breadcrumbChevron.Glyph = L10n.Chevron();
        notesHeading.Text = L10n.Get("Panel_Notes");
        linksHeading.Text = L10n.Get("Panel_Links");
        title.PlaceholderText = L10n.Get("Panel_TitlePlaceholder");
        notes.Placeholder = L10n.Get("Panel_NotesPlaceholder");
        due.PlaceholderText = L10n.Get("Panel_NoDueDate");
        ApplyDueDateFormat();
        expandButton.Tip(L10n.Get("Panel_ExpandTip"));
        closeButton.Tip(L10n.Get("Panel_CloseTip"));
        moreButton.Tip(L10n.Get("Common_More"));
        copyButton.Tip(L10n.Get("Parts_CopyId"));
        clearDue.Tip(L10n.Get("Panel_NoDueDate"));
        addLinkButton.Tip(L10n.Get("Panel_AddLinkTip"));
        saveTitle.Tip(L10n.Get("Common_Save"));
        saveNotes.Tip(L10n.Get("Common_Save"));
        foreach (var (key, label) in propertyLabels)
        {
            var text = L10n.Get(key);
            label.Text = text;
            label.Tip(text);
        }
        PopulateStaticChoices();
        dataRevision++;
    }

    private void ApplyDueDateFormat()
    {
        due.Language = L10n.FormatCulture.Name;
        due.DateFormat = L10n.DatePickerFormat;
    }

    private void ApplyTheme()
    {
        PopulateStaticChoices();
        breadcrumbChevron.Foreground = Ui.TextTertiary;
        notesHeading.Foreground = Ui.TextPrimary;
        linksHeading.Foreground = Ui.TextPrimary;
        foreach (var icon in propertyIcons) icon.Foreground = Ui.TextSecondary;
        foreach (var (_, label) in propertyLabels) label.Foreground = Ui.TextSecondary;
    }

    private void PopulateStaticChoices()
    {
        kind.Items.Clear();
        foreach (var value in Names.Kinds) kind.Items.Add(new ComboBoxItem { Content = Ui.Row(8, Parts.KindIcon(value), Ui.Text(value.Title())), Tag = value });
        priority.Items.Clear();
        foreach (var value in Names.Priorities) priority.Items.Add(new ComboBoxItem { Content = Ui.Row(8, Parts.PriorityIcon(value), Ui.Text(value.Title())), Tag = value });
        renderedDark = Ui.IsDark;
    }

    private void ShowTab()
    {
        detailsScroll.Visibility = showsHistory ? Visibility.Collapsed : Visibility.Visible;
        historyScroll.Visibility = showsHistory ? Visibility.Visible : Visibility.Collapsed;
        if (showsHistory && Model.SelectedTask is { } task) RenderHistory(HistoryFor(task));
    }

    private IReadOnlyList<TaskChange> HistoryFor(TaskItem task)
    {
        var key = $"{task.Id}|{dataRevision}";
        if (key == cachedHistoryKey && cachedHistory is not null) return cachedHistory;
        cachedHistoryKey = key;
        cachedHistory = Model.History(task);
        return cachedHistory;
    }

    public void FlushPending()
    {
        if (taskId is not null) SaveText();
    }

    internal void FocusSubtask()
    {
        tabs.SelectedItem = detailsTab;
        newSubtask.Focus(FocusState.Programmatic);
        newSubtask.StartBringIntoView();
    }

    public void Render()
    {
        if (!Model.ShowsInspector || Model.SelectedTask is not { } task)
        {
            if (taskId is not null) SaveText();
            root.Visibility = Visibility.Collapsed;
            taskId = null;
            lastRenderKey = null;
            cachedHistoryKey = null;
            cachedHistory = null;
            return;
        }
        root.Visibility = Visibility.Visible;
        var isNew = task.Id != taskId;
        var renderKey = $"{task.Id}|{dataRevision}|{Ui.IsDark}|{showsHistory}";
        if (!isNew && renderKey == lastRenderKey) return;
        lastRenderKey = renderKey;
        if (isNew && taskId is not null) SaveText();
        if (isNew) newSubtask.Text = "";
        taskId = task.Id;
        syncing = true;
        try
        {
            var themeChanged = renderedDark != Ui.IsDark;
            if (themeChanged) ApplyTheme();
            foreach (var group in ((StackPanel)detailsScroll.Content).Children.OfType<Border>())
            {
                group.Background = Ui.CardBackground;
                group.BorderBrush = Ui.CardStroke;
            }
            breadcrumb.Text = Model.ProjectOf(task)?.Name ?? "";
            breadcrumb.Foreground = Ui.TextSecondary;
            identifier.Text = L10n.Ltr(Model.Identifier(task));
            identifier.Foreground = Ui.TextPrimary;
            if (isNew || (!TitleUnsaved() && title.FocusState == FocusState.Unfocused))
            {
                loadedTitle = task.Title;
                title.Text = task.Title;
            }
            if (isNew || (!NotesUnsaved() && !notes.IsFocused))
            {
                loadedNotes = task.Notes;
                notes.Text = task.Notes;
            }
            if (themeChanged) notes.RefreshTheme();
            if (isNew) detailsScroll.ChangeView(null, 0, null, true);

            status.Items.Clear();
            foreach (var lane in Model.LanesFor(task.ProjectId))
            {
                var item = new ComboBoxItem { Content = Ui.Row(8, Parts.StatusIcon(lane.Status), Ui.Text(lane.Name)), Tag = lane };
                status.Items.Add(item);
                if (lane.Id == task.LaneId) status.SelectedItem = item;
            }
            kind.SelectedItem = kind.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (TaskKind)item.Tag == task.Kind);
            priority.SelectedItem = priority.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (Priority)item.Tag == task.Priority);
            module.Items.Clear();
            var none = new ComboBoxItem { Content = Ui.Text(L10n.Get("Common_None")), Tag = null };
            module.Items.Add(none);
            module.SelectedItem = none;
            string? selectedModuleName = null;
            foreach (var value in Model.ModulesFor(task.ProjectId))
            {
                var item = new ComboBoxItem { Content = Ui.Text(value.Name), Tag = value.Id };
                module.Items.Add(item);
                if (value.Id == task.ModuleId)
                {
                    module.SelectedItem = item;
                    selectedModuleName = value.Name;
                }
            }
            ToolTipService.SetToolTip(module, selectedModuleName ?? L10n.Get("Panel_NoModule"));
            parent.Items.Clear();
            var noParent = new ComboBoxItem { Content = L10n.Get("Common_None"), Tag = null };
            parent.Items.Add(noParent);
            parent.SelectedItem = noParent;
            foreach (var candidate in Model.TasksFor(task.ProjectId).Where(t => t.Id != task.Id))
            {
                var item = new ComboBoxItem { Content = $"{Model.Identifier(candidate)} · {candidate.Title}", Tag = candidate.Id };
                parent.Items.Add(item);
                if (candidate.Id == task.ParentId) parent.SelectedItem = item;
            }
            due.Date = Day.Date(task.DueDate) is { } date ? new DateTimeOffset(date) : null;
            clearDue.Visibility = task.DueDate is null ? Visibility.Collapsed : Visibility.Visible;
            GitDialogs.RenderCommit(shell, commit, task);
            RenderLabels(task);
            RenderAgent(task);
            RenderLinks(task);
            RenderSubtasks(task);
            var history = HistoryFor(task);
            RenderDates(task, history);
            UpdateSaveButtons();
            if (showsHistory) RenderHistory(history);
        }
        finally
        {
            syncing = false;
        }
    }

    /// Who holds the item. Agents claim; here a person can only hand a held item back.
    private void RenderAgent(TaskItem task)
    {
        agent.Children.Clear();
        if (agentRow is not null) agentRow.Visibility = task.Agent.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (task.Agent.Length == 0) return;
        var state = task.AgentSession == AgentSession.None ? "" : $" · {task.AgentSession.Title()}";
        agent.Children.Add(Ui.Text(L10n.Ltr(task.Agent) + state, 13, null, Ui.TextSecondary).Id("panel-agent"));
        if (task.AgentSession.Holds())
        {
            // The task this row was drawn for, not whatever is selected by the time of the click.
            agent.Children.Add(Ui.Button(L10n.Get("Panel_Release"), () => Model.ReleaseTask(task)).Tip(L10n.Format("Panel_ReleaseTip", task.Agent)).Id("panel-release-agent"));
        }
    }

    private void RenderLabels(TaskItem task)
    {
        labels.Children.Clear();
        var taskLabels = Model.LabelsOf(task);
        if (taskLabels.Count == 0) labels.Children.Add(Ui.Text(L10n.Get("Common_None"), 13, null, Ui.TextTertiary));
        foreach (var label in taskLabels) labels.Children.Add(Parts.LabelChip(label));
        var add = new Button { Content = Ui.Icon("", 10), Padding = new Thickness(6, 3, 6, 3) }.Tip(L10n.Get("Panel_EditLabelsTip")).Id("panel-labels");
        var menu = Ui.Menu();
        foreach (var label in Model.LabelsFor(task.ProjectId))
        {
            menu.Items.Add(Ui.Toggle(label.Name, task.LabelIds.Contains(label.Id), _ =>
            {
                if (Model.SelectedTask is { } current) Model.ToggleLabel(label, current);
            }));
        }
        if (menu.Items.Count > 0) menu.Items.Add(Ui.Separator());
        menu.Items.Add(Ui.Item(L10n.Get("Panel_ManageLabels"), () => Model.ProjectBeingEdited = Model.ProjectOf(task), ""));
        add.Flyout = menu;
        labels.Children.Add(add);
    }

    private void RenderLinks(TaskItem task)
    {
        links.Children.Clear();
        var items = Model.LinksFor(task.Id);
        try
        {
            foreach (var outside in Model.Store.OutsideLinks(task.Id))
            {
                var open = Ui.Button($"{outside.Connector} · {outside.OutsideId}", () =>
                {
                    if (Uri.TryCreate(outside.Url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                        _ = Launcher.LaunchUriAsync(uri);
                });
                open.IsEnabled = Uri.TryCreate(outside.Url, UriKind.Absolute, out var target)
                    && target.Scheme is "http" or "https";
                var copy = Ui.Button("Copy ID", () =>
                {
                    var data = new DataPackage();
                    data.SetText(outside.OutsideId);
                    Clipboard.SetContent(data);
                });
                var copyUrl = Ui.Button("Copy URL", () =>
                {
                    var data = new DataPackage();
                    data.SetText(outside.Url);
                    Clipboard.SetContent(data);
                });
                var unlink = Ui.Button("Disconnect", async () =>
                {
                    var prompt = new ContentDialog
                    {
                        XamlRoot = links.XamlRoot, Title = "Disconnect " + outside.Connector + "?",
                        Content = "Both items will stay in place. A later sync may link them again or import another copy.",
                        PrimaryButtonText = "Disconnect", CloseButtonText = "Cancel"
                    };
                    try
                    {
                        if (await prompt.ShowAsync() != ContentDialogResult.Primary) return;
                        Model.Store.Disconnect(task.Id, outside.Connector);
                        if (taskId == task.Id) RenderLinks(task);
                    }
                    catch (Exception error) { Model.ErrorMessage = error.Message; }
                });
                links.Children.Add(Ui.Column(4, open, Ui.Row(4, copy, open.IsEnabled ? copyUrl : null, unlink)));
            }
        }
        catch (CoreException error) { links.Children.Add(Ui.Caption(error.UserMessage)); }
        if (items.Count == 0 && links.Children.Count == 0)
        {
            links.Children.Add(Ui.Text(L10n.Get("Panel_NoLinksYet"), 12, null, Ui.TextTertiary));
            return;
        }
        foreach (var link in items)
        {
            var outgoing = link.SourceItem == task.Id;
            var badge = (link.Kind, outgoing) switch
            {
                (LinkKind.Blocks, true) => L10n.Get("Panel_LinkBlocks"),
                (LinkKind.Blocks, false) => L10n.Get("Panel_LinkBlockedBy"),
                (LinkKind.Relates, _) => L10n.Get("Panel_LinkRelatesTo"),
                _ => L10n.Get("Panel_LinkEvidence"),
            };
            var otherId = outgoing ? link.TargetItem : link.SourceItem;
            var targetTask = link.Kind == LinkKind.Evidence || string.IsNullOrEmpty(otherId)
                ? null
                : Model.FindTaskById(otherId);
            var labelText = link.Kind == LinkKind.Evidence
                ? L10n.Ltr(link.TargetRef ?? "")
                : targetTask is not null
                    ? $"{L10n.Ltr(Model.Identifier(targetTask))} · {targetTask.Title}"
                    : L10n.Ltr(otherId ?? "");
            var targetRef = link.TargetRef;

            var openBtn = new Button
            {
                Content = Ui.Column(2,
                    Ui.Caption(badge),
                    Ui.Text(labelText, 12, null, link.Kind == LinkKind.Blocks && !outgoing ? Ui.Critical : Ui.TextPrimary)),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = Ui.Transparent,
                BorderBrush = Ui.Transparent,
                Padding = new Thickness(4, 2, 4, 2),
            };
            openBtn.Click += (_, _) =>
            {
                if (targetTask is not null) Model.Open(targetTask);
                else if (!string.IsNullOrWhiteSpace(targetRef)
                    && Uri.TryCreate(targetRef, UriKind.Absolute, out var uri)
                    && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                {
                    _ = Launcher.LaunchUriAsync(uri);
                }
            };
            var linkId = link.Id;
            var remove = Ui.IconButton("", L10n.Get("Panel_RemoveLinkTip"), () => Model.DeleteItemLink(linkId), 10);
            links.Children.Add(Ui.Columns("*,auto", openBtn, remove));
        }
    }

    private void RenderSubtasks(TaskItem task)
    {
        subtasks.Children.Clear();
        var children = Model.SubtasksOf(task);
        var doneCount = children.Count(c => c.Status == TaskStatus.Done);
        subtasksSummary.Text = children.Count == 0 ? "" : $"{doneCount} of {children.Count} done";
        foreach (var child in children)
        {
            var captured = child;
            var row = new Button
            {
                Content = Ui.Row(6,
                    Parts.StatusIcon(child.Status, 12),
                    Ui.Text(Model.Identifier(child), 11, FontWeights.Medium, Ui.TextSecondary),
                    Ui.Text(child.Title, 12, null, child.Status == TaskStatus.Done ? Ui.TextSecondary : Ui.TextPrimary)),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = Ui.Transparent,
                BorderBrush = Ui.Transparent,
                Padding = new Thickness(4, 2, 4, 2),
            };
            row.Click += (_, _) => Model.Open(captured);
            subtasks.Children.Add(row);
        }
    }

    private void RenderDates(TaskItem task, IReadOnlyList<TaskChange> history)
    {
        dates.Children.Clear();
        void Line(string name, long millis) =>
            dates.Children.Add(Ui.Columns("104,*", Ui.Caption(name), Ui.Text(Day.Timestamp(millis), 12, null, Ui.TextSecondary)));
        Line(L10n.Get("Panel_Created"), task.CreatedAt);
        if (history.Count > 0 && history[^1].At > task.CreatedAt) Line(L10n.Get("Panel_Updated"), history.Max(change => change.At));
        if (task.CompletedAt is { } completed) Line(L10n.Get("Panel_Completed"), completed);
    }

    private void RenderHistory(TaskItem task) => RenderHistory(Model.History(task));

    private void RenderHistory(IReadOnlyList<TaskChange> changes)
    {
        if (changes.Count == 0)
        {
            historyScroll.Content = Ui.Unavailable("", L10n.Get("Panel_NoChangesTitle"), L10n.Get("Panel_NoChangesMessage")).Margin(0, 60, 0, 0);
            return;
        }
        var column = Ui.Column(8);
        column.Padding = new Thickness(0, 10, 0, 16);
        foreach (var change in changes.OrderByDescending(change => change.At).ThenByDescending(change => change.Seq))
        {
            var heading = Names.HistoryTitle(change.Field);
            var actor = string.IsNullOrWhiteSpace(change.Actor) ? "" : $"{L10n.Ltr(change.Actor)} · ";
            var headerRight = Ui.Row(4);
            headerRight.VerticalAlignment = VerticalAlignment.Center;
            Button? revert = null;
            if (change.CanRestore)
            {
                var entry = change;
                var tip = entry.Field == "deleted" ? "Bring this work item back" : "Revert the change";
                var alwaysVisible = entry.Field == "deleted";
                revert = Ui.IconButton("\uE7A7", tip, () => Model.RestoreChange(entry), 11)
                    .Id($"history-revert-{entry.Seq}", tip);
                revert.Width = 22;
                revert.Height = 18;
                revert.MinWidth = 0;
                revert.MinHeight = 0;
                revert.Padding = new Thickness(0);
                revert.CornerRadius = new CornerRadius(9);
                revert.Opacity = alwaysVisible ? 1 : 0;
                revert.IsHitTestVisible = alwaysVisible;
                headerRight.Children.Add(revert);
            }
            headerRight.Children.Add(Ui.Caption($"{actor}{Day.Relative(change.At)}")
                .Tip(Day.Timestamp(change.At))
                .Align(vertical: VerticalAlignment.Center));

            var body = Ui.Column(4, Ui.Columns("*,auto",
                Ui.Text(heading, 13, FontWeights.SemiBold).Align(vertical: VerticalAlignment.Center),
                headerRight));
            if (change.Field == "created")
            {
                body.Children.Add(Ui.Caption(L10n.Format("Panel_CreatedIn", change.NewValue)));
            }
            else if (change.Field is not ("archived" or "restored"))
            {
                body.Children.Add(Value(change.OldValue, change.Field, isOld: true));
                body.Children.Add(Ui.Row(6, Ui.Icon(L10n.Arrow(forward: true), 11, Ui.TextTertiary), Value(change.NewValue, change.Field, isOld: false)));
            }
            var card = Group(Ui.Columns("auto,*", Ui.Icon(Names.HistoryGlyph(change.Field), 14, Ui.TextSecondary).Margin(0, 2, 10, 0).Align(vertical: VerticalAlignment.Top), body));
            if (revert is not null && change.Field != "deleted")
            {
                var hovering = false;
                void SyncRevert()
                {
                    var show = hovering || revert.FocusState != FocusState.Unfocused;
                    revert.Opacity = show ? 1 : 0;
                    revert.IsHitTestVisible = show;
                }
                card.PointerEntered += (_, _) => { hovering = true; SyncRevert(); };
                card.PointerExited += (_, _) => { hovering = false; SyncRevert(); };
                revert.GotFocus += (_, _) => SyncRevert();
                revert.LostFocus += (_, _) => SyncRevert();
            }
            column.Children.Add(card);
        }
        historyScroll.Content = column;
    }

    private static TextBlock Value(string text, string field, bool isOld)
    {
        var display = Names.HistoryValue(field, text);
        var block = Ui.Text(display.Length == 0 ? L10n.Get("Common_None") : display, 13, null, isOld ? Ui.TextTertiary : Ui.TextPrimary, wrap: true);
        block.MaxLines = field == "notes" ? 4 : 2;
        if (isOld) block.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
        return block;
    }


    private bool TitleUnsaved() => title.Text != loadedTitle;
    private bool NotesUnsaved() => notes.Text != loadedNotes;

    private void TextEdited()
    {
        if (syncing || Model.SelectedTask is null) return;
        UpdateSaveButtons();
        pause.Stop();
        pause.Start();
    }

    private void UpdateSaveButtons()
    {
        saveTitle.Visibility = TitleUnsaved() ? Visibility.Visible : Visibility.Collapsed;
        saveNotes.Visibility = NotesUnsaved() ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SaveText()
    {
        pause.Stop();
        if (syncing || taskId is null) return;
        var task = Model.Tasks.FirstOrDefault(item => item.Id == taskId);
        if (task is null) return;
        var titleDirty = TitleUnsaved();
        var notesDirty = NotesUnsaved();
        if (!titleDirty && !notesDirty)
        {
            syncing = true;
            try
            {
                if (title.FocusState == FocusState.Unfocused && task.Title != loadedTitle)
                {
                    loadedTitle = task.Title;
                    title.Text = task.Title;
                }
                if (!notes.IsFocused && task.Notes != loadedNotes)
                {
                    loadedNotes = task.Notes;
                    notes.Text = task.Notes;
                }
            }
            finally
            {
                syncing = false;
            }
            return;
        }
        var edited = task;
        var savedTitle = false;
        if (titleDirty)
        {
            var newTitle = title.Text.Trim();
            if (newTitle.Length > 0)
            {
                edited = edited with { Title = newTitle };
                savedTitle = true;
            }
            else if (title.FocusState == FocusState.Unfocused)
            {
                syncing = true;
                try { title.Text = task.Title; }
                finally { syncing = false; }
                loadedTitle = task.Title;
            }
        }
        if (notesDirty) edited = edited with { Notes = notes.Text };
        if (!edited.Same(task)) Model.Save(edited, task);
        if (Model.Tasks.FirstOrDefault(item => item.Id == taskId) is { } current)
        {
            if (savedTitle && current.Title == edited.Title) loadedTitle = title.Text;
            if (notesDirty && current.Notes == edited.Notes) loadedNotes = current.Notes;
        }
        UpdateSaveButtons();
    }
}
