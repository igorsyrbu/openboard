using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using OpenBoard.Core;
using Windows.System;

namespace OpenBoard.App;

/// <summary>A project's page: a header with the tab's actions, then Overview, Board (Kanban or List), Modules, or Labels.</summary>
public sealed class ProjectView
{
    private readonly MainWindow shell;
    private readonly Grid root = new();
    private readonly Grid header = new() { Padding = new Thickness(24, 14, 16, 12) };
    private readonly ContentControl content = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly BoardView board;
    private readonly ScrollViewer scroll = new() { HorizontalScrollMode = ScrollMode.Disabled };
    private (string?, ProjectTab) lastPage;

    public FrameworkElement Element => root;
    private AppModel Model => shell.Model;
    private AppSettings Settings => shell.Settings;

    public ProjectView(MainWindow shell)
    {
        this.shell = shell;
        board = new BoardView(shell);
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(header);
        var divider = new Border { Background = Ui.Divider };
        Grid.SetRow(divider, 1);
        root.Children.Add(divider);
        Grid.SetRow(content, 2);
        root.Children.Add(content);
        root.Id("project-page");
    }

    public void Render()
    {
        if (Model.SelectedProject is not { } project) return;
        ((Border)root.Children[1]).Background = Ui.Divider;
        RenderHeader(project);
        var page = (project.Id, Model.ProjectTab);
        var keepScroll = page == lastPage;
        lastPage = page;
        switch (Model.ProjectTab)
        {
            case ProjectTab.Overview:
                Show(Overview(project), keepScroll);
                break;
            case ProjectTab.WorkItems:
                if (Settings.Choice(SettingKey.WorkLayout, WorkLayout.Kanban) == WorkLayout.List) Show(ListLayout(), keepScroll);
                else
                {
                    content.Content = board.Element;
                    board.Render();
                }
                break;
            case ProjectTab.Modules:
                Show(Modules(project), keepScroll);
                break;
            default:
                Show(Labels(project), keepScroll);
                break;
        }
    }

    private void Show(FrameworkElement page, bool keepScroll)
    {
        var offset = keepScroll ? scroll.VerticalOffset : 0;
        scroll.Content = page;
        content.Content = scroll;
        if (offset > 0) scroll.ChangeView(null, offset, null, true);
        else scroll.ChangeView(null, 0, null, true);
    }

    // MARK: Header

    private void RenderHeader(Project project)
    {
        header.Children.Clear();
        header.ColumnDefinitions.Clear();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tab = Model.ProjectTab;
        var crumbs = Ui.Row(10,
            Parts.ProjectIcon(project, 18),
            Ui.Text(project.Name, 20, FontWeights.SemiBold).Id("project-title"),
            Ui.Icon("", 10, Ui.TextTertiary),
            Ui.Text(tab.Title(), 14, null, Ui.TextSecondary).Id("project-tab-title"));
        crumbs.VerticalAlignment = VerticalAlignment.Center;
        if (tab == ProjectTab.WorkItems && Model.ModuleFilter is { } moduleId && Model.Modules.FirstOrDefault(module => module.Id == moduleId) is { } scoped)
        {
            var clear = new Button
            {
                Content = Ui.Icon("", 10),
                Padding = new Thickness(4),
                Background = Ui.Transparent,
                BorderBrush = Ui.Transparent,
            }.Tip("Show all work items").Id("scope-clear");
            clear.Click += (_, _) => Model.ModuleFilter = null;
            crumbs.Children.Add(Parts.Chip(Ui.Icon("", 11, Ui.TextSecondary), scoped.Name).Id("scope-chip"));
            crumbs.Children.Add(clear);
        }
        header.Children.Add(crumbs);
        var actions = Ui.Row(8);
        actions.VerticalAlignment = VerticalAlignment.Center;
        switch (tab)
        {
            case ProjectTab.Overview:
                actions.Children.Add(Ui.Button("Edit Project…", () => Model.ProjectBeingEdited = project, glyph: "").Id("overview-edit-project"));
                break;
            case ProjectTab.WorkItems:
                actions.Children.Add(LayoutMenu());
                actions.Children.Add(FilterMenu());
                actions.Children.Add(DisplayMenu());
                actions.Children.Add(Ui.Button("Add work item", () => Model.BeginNewTask(), accent: true, glyph: "")
                    .Tip("Add work item (Ctrl+N)").Id("add-work-item"));
                break;
            case ProjectTab.Modules:
                actions.Children.Add(Ui.Button("New Module", () => Model.IsCreatingModule = true, accent: true, glyph: "").Id("modules-new"));
                break;
            default:
                actions.Children.Add(Ui.Button("Edit Labels", () => Model.ProjectBeingEdited = project, accent: true, glyph: "").Id("labels-edit"));
                break;
        }
        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);
    }

    private FrameworkElement LayoutMenu()
    {
        var layout = Settings.Choice(SettingKey.WorkLayout, WorkLayout.Kanban);
        var button = new DropDownButton { Content = Ui.Row(8, Ui.Icon(layout.Glyph(), 14), Ui.Text(layout.Title())) }.Tip("Layout").Id("layout-menu");
        button.Flyout = Ui.Menu(
            Ui.Radio("Kanban", "layout", layout == WorkLayout.Kanban, () => Settings.Set(SettingKey.WorkLayout, WorkLayout.Kanban)),
            Ui.Radio("List", "layout", layout == WorkLayout.List, () => Settings.Set(SettingKey.WorkLayout, WorkLayout.List)));
        return button;
    }

    private FrameworkElement FilterMenu()
    {
        var active = Model.HasActiveFilters;
        var button = new DropDownButton
        {
            Content = Ui.Row(8, Ui.Icon(active ? "" : "", 14, active ? Ui.Accent : null), Ui.Text("Filter")),
        }.Tip("Filters").Id("filter-menu");
        var menu = new MenuFlyout();
        menu.Items.Add(Ui.Header("Type"));
        foreach (var kind in Names.Kinds)
        {
            menu.Items.Add(Ui.Toggle(kind.Title(), Model.KindFilter.Contains(kind), on =>
            {
                var set = Model.KindFilter.ToHashSet();
                if (on) set.Add(kind); else set.Remove(kind);
                Model.KindFilter = set;
            }));
        }
        menu.Items.Add(Ui.Separator());
        menu.Items.Add(Ui.Header("Priority"));
        foreach (var priority in Names.Priorities)
        {
            menu.Items.Add(Ui.Toggle(priority.Title(), Model.PriorityFilter.Contains(priority), on =>
            {
                var set = Model.PriorityFilter.ToHashSet();
                if (on) set.Add(priority); else set.Remove(priority);
                Model.PriorityFilter = set;
            }));
        }
        if (Model.Labels.Count > 0)
        {
            menu.Items.Add(Ui.Separator());
            menu.Items.Add(Ui.Header("Labels"));
            foreach (var label in Model.Labels)
            {
                menu.Items.Add(Ui.Toggle(label.Name, Model.LabelFilter.Contains(label.Id), on =>
                {
                    var set = Model.LabelFilter.ToHashSet();
                    if (on) set.Add(label.Id); else set.Remove(label.Id);
                    Model.LabelFilter = set;
                }));
            }
        }
        if (Model.Modules.Count > 0)
        {
            menu.Items.Add(Ui.Separator());
            var items = new List<MenuFlyoutItemBase> { Ui.Radio("Any", "module-filter", Model.ModuleFilter is null, () => Model.ModuleFilter = null) };
            items.AddRange(Model.Modules.Select(module =>
                (MenuFlyoutItemBase)Ui.Radio(module.Name, "module-filter", Model.ModuleFilter == module.Id, () => Model.ModuleFilter = module.Id)));
            menu.Items.Add(Ui.Submenu("Module", "", items.ToArray()));
        }
        menu.Items.Add(Ui.Separator());
        menu.Items.Add(Ui.Item("Clear Filters", Model.ClearFilters, "", "filter-clear", active));
        button.Flyout = menu;
        return button;
    }

    private FrameworkElement DisplayMenu()
    {
        var button = new DropDownButton { Content = Ui.Row(8, Ui.Icon("", 14), Ui.Text("Display")) }.Tip("Display options").Id("display-menu");
        var density = Settings.Choice(SettingKey.Density, CardDensity.Comfortable);
        var doneWindow = Settings.Choice(SettingKey.DoneWindow, DoneWindow.Month);
        var menu = new MenuFlyout();
        menu.Items.Add(Ui.Header("Show on cards"));
        foreach (var (key, title) in CardProperties) menu.Items.Add(Ui.Toggle(title, Settings.Bool(key), on => Settings.Set(key, on)));
        menu.Items.Add(Ui.Separator());
        menu.Items.Add(Ui.Toggle("Backlog column", Settings.Bool(SettingKey.ShowBacklogColumn), on => Settings.Set(SettingKey.ShowBacklogColumn, on)));
        menu.Items.Add(Ui.Submenu("Density", null,
            Ui.Radio("Comfortable", "density", density == CardDensity.Comfortable, () => Settings.Set(SettingKey.Density, CardDensity.Comfortable)),
            Ui.Radio("Compact", "density", density == CardDensity.Compact, () => Settings.Set(SettingKey.Density, CardDensity.Compact))));
        menu.Items.Add(Ui.Submenu("Done lanes show", null, new[] { DoneWindow.Week, DoneWindow.Month, DoneWindow.All }.Select(value =>
            (MenuFlyoutItemBase)Ui.Radio(value.Title(), "done-window", doneWindow == value, () => Settings.Set(SettingKey.DoneWindow, value))).ToArray()));
        button.Flyout = menu;
        return button;
    }

    public static readonly (string Key, string Title)[] CardProperties =
    {
        (SettingKey.ShowTaskId, "Type and ID"),
        (SettingKey.ShowPriority, "Priority"),
        (SettingKey.ShowDueDate, "Due date"),
        (SettingKey.ShowLabels, "Labels"),
        (SettingKey.ShowModule, "Module"),
    };

    // MARK: Overview

    private static string StatusBarColor(TaskStatus status) => status switch
    {
        TaskStatus.Done => Palette.Hex("green"),
        TaskStatus.Doing => Palette.Hex("orange"),
        TaskStatus.Todo => Palette.Hex("blue"),
        _ => Palette.Hex("gray"),
    };

    private FrameworkElement Overview(Project project)
    {
        var tasks = Model.Tasks;
        var open = tasks.Where(task => task.Status != TaskStatus.Done).ToList();
        var overdue = open.Where(task => task.DueDate is { } due && Day.IsOverdue(due)).ToList();
        var horizon = Day.DaysFromToday(7);
        var dueSoon = open.Where(task => task.DueDate is { } due && string.CompareOrdinal(due, horizon) <= 0)
            .OrderBy(task => task.DueDate, StringComparer.Ordinal).Take(8).ToList();
        var recentlyDone = tasks.Where(task => task.Status == TaskStatus.Done).OrderByDescending(task => task.CompletedAt ?? 0).Take(8).ToList();

        var column = Ui.Column(20);
        column.Padding = new Thickness(28, 24, 28, 28);
        column.MaxWidth = 1100;
        column.HorizontalAlignment = HorizontalAlignment.Left;

        column.Children.Add(Ui.Row(16,
            new Border { Width = 56, Height = 56, CornerRadius = new CornerRadius(8), Background = Ui.SubtleSecondary, Child = Parts.ProjectIcon(project, 30) },
            Ui.Column(4,
                Ui.Subtitle(project.Name),
                Ui.Text(project.Notes.Length == 0 ? "No description yet." : project.Notes, 14, null, Ui.TextSecondary, wrap: true))));

        var stats = new Grid { ColumnSpacing = 12 };
        var tiles = new[]
        {
            Stat("Open", open.Count, TaskStatus.Todo.Glyph(), Ui.TextSecondary),
            Stat("In progress", tasks.Count(task => task.Status == TaskStatus.Doing), TaskStatus.Doing.Glyph(), Ui.HexBrush(Palette.Hex("orange"))),
            Stat("Overdue", overdue.Count, "", Ui.HexBrush(Palette.Hex("red"))),
            Stat("Done", tasks.Count - open.Count, TaskStatus.Done.Glyph(), Ui.HexBrush(Palette.Hex("green"))),
        };
        for (var index = 0; index < tiles.Length; index++)
        {
            stats.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(tiles[index], index);
            stats.Children.Add(tiles[index]);
        }
        column.Children.Add(stats.Id("overview-stats"));

        // Progress: a stacked bar by status.
        var total = Math.Max(tasks.Count, 1);
        var statuses = new[] { TaskStatus.Done, TaskStatus.Doing, TaskStatus.Todo, TaskStatus.Backlog };
        var bar = new Grid { Height = 10, CornerRadius = new CornerRadius(5), ColumnSpacing = 2, Background = Ui.Divider };
        foreach (var status in statuses)
        {
            var count = tasks.Count(task => task.Status == status);
            if (count == 0) continue;
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(count / (double)total, GridUnitType.Star) });
            var segment = new Border { Background = Ui.HexBrush(StatusBarColor(status)) };
            Grid.SetColumn(segment, bar.ColumnDefinitions.Count - 1);
            bar.Children.Add(segment);
        }
        var legend = Ui.Row(16);
        foreach (var status in statuses)
        {
            legend.Children.Add(Ui.Row(6, Ui.Dot(Ui.Hex(StatusBarColor(status)), 8), Ui.Caption($"{status.Title()} {tasks.Count(task => task.Status == status)}")));
        }
        column.Children.Add(Ui.Card(Ui.Column(12, Title("", "Progress"), bar,
            Ui.Columns("*,auto", legend, Ui.Text($"{Parts.Progress(tasks).Percent} done", 12, FontWeights.SemiBold)))).Id("overview-progress"));

        column.Children.Add(Pair(
            TaskList("Due soon", "", dueSoon, "Nothing due in the next 7 days.", "overview-due-soon"),
            TaskList("Recently completed", TaskStatus.Done.Glyph(), recentlyDone, "Nothing finished yet.", "overview-recently-done")));

        var labelRows = Model.Labels.Select(label =>
        {
            var progress = Parts.Progress(Model.TasksWithLabel(label));
            return ProgressRow(Ui.Dot(Ui.Token(label.Color), 9), label.Name, progress, () => Model.ShowWorkItems(label: label));
        }).ToList();
        var moduleRows = Model.Modules.Select(module =>
        {
            var progress = Parts.Progress(Model.TasksInModule(module));
            return ProgressRow(Ui.Icon("", 14, Ui.TextSecondary), module.Name, progress, () => Model.ShowWorkItems(module: module));
        }).ToList();
        column.Children.Add(Pair(
            Ui.Card(Ui.Column(8, new[] { Title("", "Labels") }.Concat(labelRows.Count > 0 ? labelRows
                : new[] { EmptyLine("No labels yet.", "Add Labels", () => Model.ProjectBeingEdited = project) }).ToArray())).Id("overview-labels"),
            Ui.Card(Ui.Column(8, new[] { Title("", "Modules") }.Concat(moduleRows.Count > 0 ? moduleRows
                : new[] { EmptyLine("No modules yet.", "New Module", () => Model.IsCreatingModule = true) }).ToArray())).Id("overview-modules")));
        return column;
    }

    private static FrameworkElement Title(string glyph, string title) => Ui.Row(8, Ui.Icon(glyph, 14, Ui.TextSecondary), Ui.BodyStrong(title));

    private static Grid Pair(FrameworkElement left, FrameworkElement right)
    {
        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    private static FrameworkElement Stat(string title, int value, string glyph, Microsoft.UI.Xaml.Media.Brush tint) =>
        Ui.Card(Ui.Column(6,
            Ui.Row(6, Ui.Icon(glyph, 14, tint), Ui.Caption(title)),
            Ui.Text(value.ToString(CultureInfo.InvariantCulture), 28, FontWeights.SemiBold)), 14);

    private static FrameworkElement EmptyLine(string text, string action, Action perform) =>
        Ui.Columns("*,auto", Ui.Text(text, 13, null, Ui.TextSecondary), Ui.Button(action, perform));

    private static FrameworkElement ProgressRow(FrameworkElement icon, string name, (int Done, int Total, double Fraction, string Percent) progress, Action open)
    {
        var row = new Border
        {
            Padding = new Thickness(8, 6, 8, 6),
            CornerRadius = new CornerRadius(4),
            Background = Ui.Transparent,
            Child = Ui.Column(6,
                Ui.Columns("auto,*,auto", icon.Margin(0, 0, 8, 0), Ui.Text(name, 14, FontWeights.Medium), Ui.Caption($"{progress.Done}/{progress.Total}")),
                Parts.ProgressBar(progress.Fraction, Ui.Accent)),
        }.Id($"progress-{name}", name);
        SidebarView.Hover(row, false);
        row.Tapped += (_, _) => open();
        return row;
    }

    private FrameworkElement TaskList(string title, string glyph, List<TaskItem> tasks, string empty, string id)
    {
        var column = Ui.Column(2, Ui.Row(8, Ui.Icon(glyph, 14, Ui.TextSecondary), Ui.BodyStrong(title), Ui.Caption(tasks.Count.ToString(CultureInfo.InvariantCulture), Ui.TextTertiary)).Margin(0, 0, 0, 8));
        if (tasks.Count == 0) column.Children.Add(Ui.Text(empty, 13, null, Ui.TextTertiary).Margin(0, 4, 0, 4));
        foreach (var task in tasks) column.Children.Add(WorkItemRow(task, compact: true));
        return Ui.Card(column).Id(id);
    }

    /// <summary>A work item as a row: used on Overview and the List layout.</summary>
    public FrameworkElement WorkItemRow(TaskItem task, bool compact)
    {
        var selected = Model.SelectedTaskId == task.Id;
        var labels = compact ? new List<TaskLabel>() : Model.LabelsOf(task);
        var chips = Ui.Row(6);
        if (!compact)
        {
            if (Model.ModuleOf(task) is { } module) chips.Children.Add(Parts.ModuleChip(module));
            foreach (var label in labels) chips.Children.Add(Parts.LabelChip(label));
        }
        var grid = Ui.Columns("auto,auto,auto,*,auto,auto",
            compact ? null : Parts.PriorityIcon(task.Priority).Width(18).Margin(0, 0, 8, 0),
            Parts.KindIcon(task.Kind, 14).Margin(0, 0, 10, 0),
            Ui.Text(Model.Identifier(task), 12, FontWeights.Medium, Ui.TextSecondary).Width(64),
            Ui.Row(8, compact ? null : Parts.StatusIcon(task.Status), Ui.Text(task.Title, 14, null, task.Status == TaskStatus.Done ? Ui.TextSecondary : Ui.TextPrimary)),
            chips,
            task.DueDate is { } due ? Parts.DueChip(due, task.Status == TaskStatus.Done).Margin(8, 0, 0, 0) : null);
        var row = new Border
        {
            Child = grid,
            Padding = new Thickness(10, 7, 10, 7),
            CornerRadius = new CornerRadius(4),
            Background = selected ? Ui.SubtleSecondary : Ui.Transparent,
        }.Id($"row-{Model.Identifier(task)}", task.Title);
        SidebarView.Hover(row, selected);
        row.Tapped += (_, _) =>
        {
            if (Model.ProjectTab == ProjectTab.WorkItems) Model.SelectedTaskId = task.Id;
            else Model.Open(task);
        };
        row.DoubleTapped += (_, _) => Model.OpenInSheet(task);
        row.ContextFlyout = Parts.TaskMenu(shell, task);
        return row;
    }

    // MARK: List layout

    private FrameworkElement ListLayout()
    {
        var cutoff = Settings.Choice(SettingKey.DoneWindow, DoneWindow.Month).CutoffMillis();
        var column = Ui.Column(4);
        column.Padding = new Thickness(16, 12, 16, 24);
        foreach (var lane in Model.Lanes)
        {
            var tasks = Model.VisibleTasks(lane, cutoff);
            var add = Ui.IconButton("", $"Add a work item to {lane.Name}", () => Model.BeginNewTask(lane), 12).Id($"list-add-{lane.Name}");
            column.Children.Add(Ui.Columns("auto,auto,auto,*,auto",
                Parts.StatusIcon(lane.Status).Margin(0, 0, 8, 0),
                Ui.Text(lane.Name, 14, FontWeights.SemiBold).Margin(0, 0, 8, 0),
                Ui.Caption(tasks.Count.ToString(CultureInfo.InvariantCulture)),
                null,
                add).Margin(10, 14, 4, 4).Id($"list-lane-{lane.Name}"));
            foreach (var task in tasks) column.Children.Add(WorkItemRow(task, compact: false));
        }
        column.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Delete && Model.SelectedTask is { } task) Model.RequestDelete(task);
        };
        return column.Id("list-layout");
    }

    // MARK: Modules

    private FrameworkElement Modules(Project project)
    {
        if (Model.Modules.Count == 0)
        {
            return Ui.Unavailable("", "No Modules Yet", "A module groups related work, like an epic or a feature, so you can see how far it is.",
                Ui.Button("New Module", () => Model.IsCreatingModule = true, accent: true)).Margin(0, 80, 0, 0);
        }
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 300, ItemHeight = 196, Margin = new Thickness(24) };
        foreach (var module in Model.Modules)
        {
            var progress = Parts.Progress(Model.TasksInModule(module));
            var more = Ui.IconButton("", "More", () => { }, 14);
            more.Flyout = Ui.Menu(Ui.Item("Edit…", () => Model.ModuleBeingEdited = module, ""), Ui.Item("Delete", () => Model.DeleteModule(module), ""));
            var card = Ui.Card(Ui.Column(10,
                Ui.Columns("auto,*,auto", Ui.Icon("", 16, Ui.TextSecondary).Margin(0, 0, 8, 0), Ui.BodyStrong(module.Name), more),
                Ui.Text(module.Description.Length == 0 ? "No description." : module.Description, 13, null, Ui.TextSecondary, wrap: true).Height(38),
                Parts.ProgressBar(progress.Fraction, Ui.Accent),
                Ui.Columns("*,auto", Ui.Caption($"{progress.Done} of {progress.Total} done"), Ui.Text(progress.Percent, 12, FontWeights.SemiBold)),
                Ui.Button("View on Board", () => Model.ShowWorkItems(module: module)).Id($"module-view-{module.Name}"))).Margin(0, 0, 12, 12).Id($"module-card-{module.Name}");
            card.ContextFlyout = Parts.ModuleMenu(shell, module);
            grid.Children.Add(card);
        }
        return grid.Id("modules-page");
    }

    // MARK: Labels

    private FrameworkElement Labels(Project project)
    {
        if (Model.Labels.Count == 0)
        {
            return Ui.Unavailable("", "No Labels Yet", "Labels sort work across modules, like Bug, Design, or Docs.",
                Ui.Button("Add Labels", () => Model.ProjectBeingEdited = project, accent: true)).Margin(0, 80, 0, 0);
        }
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 260, ItemHeight = 156, Margin = new Thickness(24) };
        foreach (var label in Model.Labels)
        {
            var tasks = Model.TasksWithLabel(label);
            var progress = Parts.Progress(tasks);
            var card = Ui.Card(Ui.Column(10,
                Ui.Columns("auto,*,auto", Ui.Dot(Ui.Token(label.Color), 10).Margin(0, 0, 8, 0), Ui.BodyStrong(label.Name),
                    Ui.Caption($"{tasks.Count} {(tasks.Count == 1 ? "item" : "items")}")),
                Parts.ProgressBar(progress.Fraction, Ui.Solid(Ui.Token(label.Color))),
                Ui.Columns("*,auto", Ui.Caption($"{progress.Done} of {progress.Total} done"), Ui.Text(progress.Percent, 12, FontWeights.SemiBold)),
                Ui.Button("View on Board", () => Model.ShowWorkItems(label: label)).Id($"label-view-{label.Name}"))).Margin(0, 0, 12, 12).Id($"label-card-{label.Name}");
            grid.Children.Add(card);
        }
        return grid.Id("labels-page");
    }
}
