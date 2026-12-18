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
        title.Id("panel-title");
        title.TextChanged += (_, _) => TextEdited();
        title.KeyDown += (_, e) =>
        {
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
            Model.Save(task with { Kind = value });
        };
        priority.SelectionChanged += (_, _) =>
        {
            if (syncing || Model.SelectedTask is not { } task || priority.SelectedItem is not ComboBoxItem { Tag: Priority value }) return;
            Model.SetPriority(value, task);
        };
        module.SelectionChanged += (_, _) =>
        {
            if (syncing || Model.SelectedTask is not { } task || module.SelectedItem is not ComboBoxItem item) return;
            Model.Save(task with { ModuleId = item.Tag as string });
        };
        due.DateChanged += (_, _) =>
        {
            if (syncing || Model.SelectedTask is not { } task) return;
            var day = due.Date is { } date ? Day.String(date.DateTime) : null;
            if (day != task.DueDate) Model.Save(task with { DueDate = day });
        };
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
            Property("Parts_DueDate", "", Ui.Columns("*,auto", due, clearDue)),
            Property("Parts_Module", "", module),
            agentRow = Property("Panel_Agent", "\uE945", agent));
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
        var details = Ui.Column(10, Group(head), Group(properties), Group(notesGroup), Group(linksGroup), Group(dates));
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
        var lang = L10n.Culture.TwoLetterISOLanguageName;
        due.Language = L10n.Culture.Name;
        due.DateFormat = lang is "ar" or "es"
            ? "{day.integer}/{month.integer}/{year.full}"
            : "{month.integer}/{day.integer}/{year.full}";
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
            due.Date = Day.Date(task.DueDate) is { } date ? new DateTimeOffset(date) : null;
            clearDue.Visibility = task.DueDate is null ? Visibility.Collapsed : Visibility.Visible;
            RenderLabels(task);
            RenderAgent(task);
            RenderLinks(task);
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
        if (items.Count == 0)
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
        foreach (var change in changes.OrderByDescending(change => change.At))
        {
            var heading = Names.HistoryTitle(change.Field);
            var actor = string.IsNullOrWhiteSpace(change.Actor) ? "" : $"{L10n.Ltr(change.Actor)} · ";
            var body = Ui.Column(4, Ui.Columns("*,auto", Ui.Text(heading, 13, FontWeights.SemiBold), Ui.Caption($"{actor}{Day.Relative(change.At)}").Tip(Day.Timestamp(change.At))));
            if (change.Field == "created")
            {
                body.Children.Add(Ui.Caption(L10n.Format("Panel_CreatedIn", change.NewValue)));
            }
            else if (change.Field is not ("archived" or "restored"))
            {
                body.Children.Add(Value(change.OldValue, change.Field, isOld: true));
                body.Children.Add(Ui.Row(6, Ui.Icon(L10n.Arrow(forward: true), 11, Ui.TextTertiary), Value(change.NewValue, change.Field, isOld: false)));
            }
            column.Children.Add(Group(Ui.Columns("auto,*", Ui.Icon(Names.HistoryGlyph(change.Field), 14, Ui.TextSecondary).Margin(0, 2, 10, 0).Align(vertical: VerticalAlignment.Top), body)));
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
        if (!edited.Same(task)) Model.Save(edited);
        if (Model.Tasks.FirstOrDefault(item => item.Id == taskId) is { } current)
        {
            if (savedTitle && current.Title == edited.Title) loadedTitle = title.Text;
            if (notesDirty && current.Notes == edited.Notes) loadedNotes = current.Notes;
        }
        UpdateSaveButtons();
    }
}
