using System.Globalization;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace OpenBoard.App;

public sealed class TaskPanel
{
    private static readonly TimeSpan TypingPause = TimeSpan.FromSeconds(2);

    private readonly MainWindow shell;
    public const double PanelWidth = 330;
    private static readonly Brush TabInk = Ui.Solid(Ui.Argb(0xE4, 0, 0, 0));

    private readonly Grid root = new() { Padding = new Thickness(12, 12, 12, 0), Background = Ui.Transparent };
    private readonly Grid tabGrid = new();
    private readonly Border tabThumb = new()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
        CornerRadius = new CornerRadius(12),
        IsHitTestVisible = false,
    };
    private readonly TextBlock detailsLabel = Ui.Text("Details", 14, FontWeights.SemiBold);
    private readonly TextBlock historyLabel = Ui.Text("History", 14, FontWeights.Medium);
    private readonly ScrollViewer detailsScroll = new() { HorizontalScrollMode = ScrollMode.Disabled };
    private readonly ScrollViewer historyScroll = new() { HorizontalScrollMode = ScrollMode.Disabled };
    private readonly TextBlock breadcrumb = Ui.Caption("");
    private readonly TextBlock identifier = Ui.Text("", 12, FontWeights.SemiBold, null).Id("panel-id");
    private readonly TextBox title = new() { TextWrapping = TextWrapping.Wrap, FontSize = 17, FontWeight = FontWeights.SemiBold, PlaceholderText = "Title", AcceptsReturn = false };
    private readonly Button saveTitle;
    private readonly ComboBox status = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox kind = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox priority = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox module = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CalendarDatePicker due = new() { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "No due date" };
    private readonly Button clearDue;
    private readonly FlowPanel labels = new() { Spacing = 4 };
    private readonly Button saveNotes;
    private readonly MarkdownEditor notes;
    private readonly StackPanel dates = new() { Spacing = 4 };
    private readonly List<(FontIcon Icon, TextBlock Label)> propertyLabels = new();
    private readonly TextBlock notesLabel = Ui.BodyStrong("Notes");
    private readonly DispatcherTimer pause = new() { Interval = TypingPause };
    private string? taskId;
    private string loadedTitle = "";
    private string loadedNotes = "";
    private bool? renderedDark;
    private bool syncing;
    private bool showsHistory;

    public FrameworkElement Element => root;
    private AppModel Model => shell.Model;

    public TaskPanel(MainWindow shell)
    {
        this.shell = shell;
        notes = new MarkdownEditor(shell) { Placeholder = "Add notes…" };
        root.Id("task-panel", "Work item panel");
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var tabs = BuildTabs();
        var expand = Ui.IconButton("", "Open in a larger window (Ctrl+O)", () =>
        {
            if (Model.SelectedTask is { } task) Model.OpenInSheet(task);
        }, 12).Id("panel-expand");
        var close = Ui.IconButton("", "Close (Esc)", () => Model.SelectedTaskId = null, 12).Id("panel-close");
        var more = Ui.IconButton("", "More", () => { }, 12).Id("panel-more");
        more.Click += (_, _) =>
        {
            if (Model.SelectedTask is { } task) Parts.TaskMenu(shell, task).ShowAt(more);
        };
        root.Children.Add(Ui.Columns("*,auto,auto,auto", tabs, expand, more, close));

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
        notes.Element.Id("panel-notes", "Notes");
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
        clearDue = Ui.IconButton("", "No due date", () => due.Date = null, 10).Id("panel-clear-due");
        var copy = Ui.IconButton("", "Copy ID", () =>
        {
            if (Model.SelectedTask is not { } task) return;
            var package = new DataPackage();
            package.SetText(Model.Identifier(task));
            Clipboard.SetContent(package);
        }, 11).Id("panel-copy-id");

        var head = Ui.Column(6,
            Ui.Columns("*,auto", Ui.Row(6, breadcrumb, Ui.Icon("", 9, Ui.TextTertiary), identifier), copy),
            Ui.Columns("*,auto", title, saveTitle));
        var properties = Ui.Column(6,
            Property("Status", "", status),
            Property("Type", "", kind),
            Property("Priority", "", priority),
            Property("Labels", "", labels),
            Property("Due date", "", Ui.Columns("*,auto", due, clearDue)),
            Property("Module", "", module));
        var notesGroup = Ui.Column(6,
            Ui.Columns("*,auto", notesLabel, saveNotes),
            notes.Element);
        var details = Ui.Column(10, Group(head), Group(properties), Group(notesGroup), Group(dates));
        details.Padding = new Thickness(0, 10, 0, 16);
        detailsScroll.Content = details;
        Grid.SetRow(detailsScroll, 1);
        Grid.SetRow(historyScroll, 1);
        root.Children.Add(detailsScroll);
        root.Children.Add(historyScroll);
        historyScroll.Id("panel-history", "Work item history");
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
        }.Tip("Save");
        button.Click += (_, _) => save();
        return button;
    }

    private static Border Group(UIElement content) => new()
    {
        Child = content,
        Padding = new Thickness(12),
        CornerRadius = new CornerRadius(8),
        Background = Ui.GroupFill,
        BorderBrush = Ui.CardStroke,
        BorderThickness = new Thickness(1),
    };

    private FrameworkElement Property(string name, string glyph, FrameworkElement control)
    {
        var icon = Ui.Icon(glyph, 13, Ui.TextSecondary);
        var label = Ui.Text(name, 13, null, Ui.TextSecondary);
        propertyLabels.Add((icon, label));
        return Ui.Columns("96,*", Ui.Row(8, icon, label), control);
    }

    private void ApplyLabelTheme()
    {
        var brush = Ui.IsDark ? Ui.TextPrimary : Ui.TextSecondary;
        foreach (var (icon, label) in propertyLabels)
        {
            icon.Foreground = brush;
            label.Foreground = brush;
        }
        notesLabel.Foreground = Ui.TextPrimary;
    }

    /// <summary>
    /// Combo rows build their own text brushes. Those stay at the color from when the row was
    /// created, so a dark window still showed black values. Repaint them with the theme each time.
    /// </summary>
    private void TintChoices()
    {
        var brush = Ui.TextPrimary;
        foreach (var box in new[] { status, kind, priority, module })
        {
            box.Foreground = brush;
            foreach (var item in box.Items.OfType<ComboBoxItem>())
            {
                item.Foreground = brush;
                TintText(item.Content, brush);
            }
        }
        due.Foreground = brush;
    }

    private static void TintText(object? node, Brush brush)
    {
        switch (node)
        {
            case TextBlock text:
                text.Foreground = brush;
                break;
            case Panel panel:
                foreach (var child in panel.Children) TintText(child, brush);
                break;
        }
    }

    private void PopulateStaticChoices()
    {
        kind.Items.Clear();
        foreach (var value in Names.Kinds) kind.Items.Add(new ComboBoxItem { Content = Ui.Row(8, Parts.KindIcon(value), Ui.Text(value.Title())), Tag = value });
        priority.Items.Clear();
        foreach (var value in Names.Priorities) priority.Items.Add(new ComboBoxItem { Content = Ui.Row(8, Parts.PriorityIcon(value), Ui.Text(value.Title())), Tag = value });
        renderedDark = Ui.IsDark;
    }

    private FrameworkElement BuildTabs()
    {
        tabGrid.ColumnDefinitions.Add(new ColumnDefinition());
        tabGrid.ColumnDefinitions.Add(new ColumnDefinition());
        tabGrid.Children.Add(tabThumb);
        var details = TabButton(detailsLabel, () => SelectTab(false)).Id("panel-tab-details");
        var history = TabButton(historyLabel, () => SelectTab(true)).Id("panel-tab-history");
        Grid.SetColumn(details, 0);
        Grid.SetColumn(history, 1);
        tabGrid.Children.Add(details);
        tabGrid.Children.Add(history);
        tabGrid.SizeChanged += (_, _) => PlaceThumb(false);
        SelectTab(false, animate: false);
        return new Border
        {
            Child = tabGrid,
            Background = Ui.Solid(Ui.Argb(0xD0, 0xFF, 0xFF, 0xFF)),
            BorderBrush = Ui.Solid(Ui.Argb(0x55, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(2),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
    }

    private static Button TabButton(TextBlock label, Action select)
    {
        var button = new Button
        {
            Content = label,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(8, 4, 8, 4),
            MinWidth = 0,
            MinHeight = 0,
            Background = Ui.Transparent,
            BorderBrush = Ui.Transparent,
            BorderThickness = new Thickness(0),
        };
        button.Resources["ButtonBackground"] = Ui.Transparent;
        button.Resources["ButtonBackgroundPointerOver"] = Ui.Solid(Ui.Argb(0x14, 0, 0, 0));
        button.Resources["ButtonBackgroundPressed"] = Ui.Solid(Ui.Argb(0x22, 0, 0, 0));
        button.Resources["ButtonBorderBrush"] = Ui.Transparent;
        button.Resources["ButtonBorderBrushPointerOver"] = Ui.Transparent;
        button.Resources["ButtonBorderBrushPressed"] = Ui.Transparent;
        button.Click += (_, _) => select();
        return button;
    }

    private void SelectTab(bool history, bool animate = true)
    {
        showsHistory = history;
        var onAccent = Application.Current.Resources["AccentButtonForeground"] is Brush brush ? brush : Ui.Solid(Microsoft.UI.Colors.White);
        detailsLabel.Foreground = history ? TabInk : onAccent;
        detailsLabel.FontWeight = history ? FontWeights.Medium : FontWeights.SemiBold;
        historyLabel.Foreground = history ? onAccent : TabInk;
        historyLabel.FontWeight = history ? FontWeights.SemiBold : FontWeights.Medium;
        tabThumb.Background = Ui.Accent;
        PlaceThumb(animate);
        ShowTab();
    }

    private void PlaceThumb(bool animate)
    {
        var target = showsHistory ? (float)(tabGrid.ActualWidth / 2) : 0;
        var from = tabThumb.Translation;
        tabThumb.Translation = new Vector3(target, 0, 0);
        if (!animate || !Motion.Enabled || tabGrid.ActualWidth <= 0 || Math.Abs(from.X - target) < 0.5) return;
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(0, from);
        slide.InsertKeyFrame(1, tabThumb.Translation, compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.85f), new Vector2(0.2f, 1)));
        slide.Duration = TimeSpan.FromMilliseconds(220);
        slide.Target = "Translation";
        tabThumb.StartAnimation(slide);
    }

    private void ShowTab()
    {
        detailsScroll.Visibility = showsHistory ? Visibility.Collapsed : Visibility.Visible;
        historyScroll.Visibility = showsHistory ? Visibility.Visible : Visibility.Collapsed;
        if (showsHistory && Model.SelectedTask is { } task) RenderHistory(task);
    }


    public void Render()
    {
        if (!Model.ShowsInspector || Model.SelectedTask is not { } task)
        {
            if (taskId is not null) SaveText();
            taskId = null;
            return;
        }
        root.Visibility = Visibility.Visible;
        tabThumb.Background = Ui.Accent;
        var isNew = task.Id != taskId;
        if (isNew && taskId is not null) SaveText();
        taskId = task.Id;
        syncing = true;
        try
        {
            var themeChanged = renderedDark != Ui.IsDark;
            if (themeChanged) PopulateStaticChoices();
            foreach (var group in ((StackPanel)detailsScroll.Content).Children.OfType<Border>())
            {
                group.Background = Ui.GroupFill;
                group.BorderBrush = Ui.CardStroke;
            }
            ApplyLabelTheme();
            TintChoices();
            breadcrumb.Text = Model.ProjectOf(task)?.Name ?? "";
            breadcrumb.Foreground = Ui.TextSecondary;
            identifier.Text = Model.Identifier(task);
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
            var none = new ComboBoxItem { Content = "None", Tag = null };
            module.Items.Add(none);
            module.SelectedItem = none;
            foreach (var value in Model.ModulesFor(task.ProjectId))
            {
                var item = new ComboBoxItem { Content = value.Name, Tag = value.Id };
                module.Items.Add(item);
                if (value.Id == task.ModuleId) module.SelectedItem = item;
            }
            due.Date = Day.Date(task.DueDate) is { } date ? new DateTimeOffset(date) : null;
            clearDue.Visibility = task.DueDate is null ? Visibility.Collapsed : Visibility.Visible;
            RenderLabels(task);
            RenderDates(task);
            UpdateSaveButtons();
            if (showsHistory) RenderHistory(task);
        }
        finally
        {
            syncing = false;
        }
    }

    private void RenderLabels(TaskItem task)
    {
        labels.Children.Clear();
        var taskLabels = Model.LabelsOf(task);
        if (taskLabels.Count == 0) labels.Children.Add(Ui.Text("None", 13, null, Ui.TextTertiary));
        foreach (var label in taskLabels) labels.Children.Add(Parts.LabelChip(label));
        var add = new Button { Content = Ui.Icon("", 10), Padding = new Thickness(6, 3, 6, 3) }.Tip("Add or remove labels").Id("panel-labels");
        var menu = Ui.Menu();
        foreach (var label in Model.LabelsFor(task.ProjectId))
        {
            menu.Items.Add(Ui.Toggle(label.Name, task.LabelIds.Contains(label.Id), _ =>
            {
                if (Model.SelectedTask is { } current) Model.ToggleLabel(label, current);
            }));
        }
        if (menu.Items.Count > 0) menu.Items.Add(Ui.Separator());
        menu.Items.Add(Ui.Item("Manage Labels…", () => Model.ProjectBeingEdited = Model.ProjectOf(task), ""));
        add.Flyout = menu;
        labels.Children.Add(add);
    }

    private void RenderDates(TaskItem task)
    {
        dates.Children.Clear();
        void Line(string name, long millis) =>
            dates.Children.Add(Ui.Columns("96,*", Ui.Caption(name), Ui.Text(Day.Timestamp(millis), 12, null, Ui.TextSecondary)));
        Line("Created", task.CreatedAt);
        var history = Model.History(task);
        if (history.Count > 0 && history[^1].At > task.CreatedAt) Line("Updated", history.Max(change => change.At));
        if (task.CompletedAt is { } completed) Line("Completed", completed);
    }

    private void RenderHistory(TaskItem task)
    {
        var changes = Model.History(task);
        if (changes.Count == 0)
        {
            historyScroll.Content = Ui.Unavailable("", "No Changes Yet", "Edits to this work item show here.").Margin(0, 60, 0, 0);
            return;
        }
        var column = Ui.Column(8);
        column.Padding = new Thickness(0, 10, 0, 16);
        foreach (var change in changes.OrderByDescending(change => change.At))
        {
            var heading = change.Field == "created" ? "Created" : char.ToUpperInvariant(change.Field[0]) + change.Field[1..];
            var body = Ui.Column(4, Ui.Columns("*,auto", Ui.Text(heading, 13, FontWeights.SemiBold), Ui.Caption(Day.Relative(change.At)).Tip(Day.Timestamp(change.At))));
            if (change.Field == "created")
            {
                body.Children.Add(Ui.Caption($"In {change.NewValue}"));
            }
            else if (change.Field is not ("archived" or "restored"))
            {
                body.Children.Add(Value(change.OldValue, change.Field, isOld: true));
                body.Children.Add(Ui.Row(6, Ui.Icon("", 11, Ui.TextTertiary), Value(change.NewValue, change.Field, isOld: false)));
            }
            column.Children.Add(Group(Ui.Columns("auto,*", Ui.Icon(Names.HistoryGlyph(change.Field), 14, Ui.TextSecondary).Margin(0, 2, 10, 0).Align(vertical: VerticalAlignment.Top), body)));
        }
        historyScroll.Content = column;
    }

    private static TextBlock Value(string text, string field, bool isOld)
    {
        var block = Ui.Text(text.Length == 0 ? "None" : text, 13, null, isOld ? Ui.TextTertiary : Ui.TextPrimary, wrap: true);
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
