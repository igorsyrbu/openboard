using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using Windows.System;

namespace OpenBoard.App;

/// <summary>
/// Ctrl+K: searches every active project for projects, work items, and modules (ranking lives in Rust,
/// search.rs), and runs commands (<see cref="PaletteCommand"/>). Up and Down move, Enter opens or runs,
/// Escape closes. With nothing typed it lists the projects, so it also works as a project switcher.
/// It opens from the search box in the title bar, like the search in Windows apps.
/// </summary>
public sealed class SearchPalette
{
    private enum Section { Projects, Tasks, Modules, Actions }

    private sealed record Item(string Id, Section Section, Project? Project = null, TaskItem? Task = null, Module? Module = null, PaletteCommand? Command = null);

    private readonly MainWindow shell;
    private readonly Button titleBarButton;
    private readonly Grid layer = new() { Visibility = Visibility.Collapsed };
    private readonly Border panel = new();
    private readonly TextBox field = new() { PlaceholderText = "Search or run a command", FontSize = 18, BorderThickness = new Thickness(0), Background = Ui.Transparent };
    private readonly StackPanel list = new() { Spacing = 1, Padding = new Thickness(6) };
    private readonly ScrollViewer scroll = new() { MaxHeight = 420 };
    private readonly TextBlock empty = Ui.Text("", 14);
    private List<Item> results = new();
    private string? highlighted;
    private bool actionsFirst;
    private bool shown;
    private bool attached;

    private AppModel Model => shell.Model;

    public SearchPalette(MainWindow shell)
    {
        this.shell = shell;
        titleBarButton = new Button
        {
            Content = Ui.Columns("auto,*,auto",
                Ui.Icon("", 12, Ui.TextSecondary).Margin(0, 0, 10, 0),
                Ui.Text("Search or run a command", 13, null, Ui.TextSecondary),
                Ui.Text("Ctrl+K", 12, null, Ui.TextTertiary).Margin(16, 0, 0, 0)),
            Width = 360,
            Height = 32,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
        }.Id("titlebar-search", "Search");
        titleBarButton.Click += (_, _) => Model.IsSearching = true;

        field.Id("search-field");
        field.TextChanged += (_, _) =>
        {
            if (Model.SearchQuery != field.Text) Model.SearchQuery = field.Text;
            Refresh();
        };
        field.KeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case VirtualKey.Down: Move(1); e.Handled = true; break;
                case VirtualKey.Up: Move(-1); e.Handled = true; break;
                case VirtualKey.Enter:
                    if ((results.FirstOrDefault(item => item.Id == highlighted) ?? results.FirstOrDefault()) is { } chosen) Open(chosen);
                    e.Handled = true;
                    break;
                case VirtualKey.Escape: Close(); e.Handled = true; break;
            }
        };
        field.LostFocus += (_, _) =>
        {
            // Clicking a result or the backdrop handles closing itself.
        };
        var clear = Ui.IconButton("", "Clear", () => field.Text = "", 11).Id("search-clear");
        var top = Ui.Columns("auto,*,auto", Ui.Icon("", 16, Ui.TextSecondary).Margin(4, 0, 6, 0), field, clear);
        top.Margin = new Thickness(10, 8, 10, 8);
        scroll.Content = list;
        var footer = Ui.Columns("auto,auto,auto,*,auto",
            Hint("", "Move"), Hint("", "Open"), Hint("", "Close").Margin(0, 0, 0, 0), null,
            Ui.Caption("Searches all projects · runs commands", Ui.TextTertiary));
        footer.Margin = new Thickness(14, 8, 14, 8);
        var column = Ui.Column(0, top, new Border { Height = 1, Background = Ui.Divider }, scroll, empty,
            new Border { Height = 1, Background = Ui.Divider }, footer);
        panel.Child = column;
        panel.Width = 640;
        panel.CornerRadius = new CornerRadius(8);
        panel.BorderThickness = new Thickness(1);
        panel.HorizontalAlignment = HorizontalAlignment.Center;
        panel.VerticalAlignment = VerticalAlignment.Top;
        panel.Margin = new Thickness(0, 70, 0, 0);
        panel.Shadow = new ThemeShadow();
        panel.Translation = new System.Numerics.Vector3(0, 0, 48);
        panel.Id("search-palette");

        var scrim = new Border { Background = Ui.Smoke };
        scrim.Tapped += (_, _) => Close();
        layer.Children.Add(scrim);
        layer.Children.Add(panel);
    }

    private static FrameworkElement Hint(string glyph, string text) =>
        Ui.Row(5, Ui.Icon(glyph, 11, Ui.TextTertiary), Ui.Caption(text, Ui.TextTertiary)).Margin(0, 0, 14, 0);

    public Button TitleBarButton() => titleBarButton;

    /// <summary>Shows or hides the palette as the model says.</summary>
    public void Sync()
    {
        if (!attached)
        {
            attached = true;
            Grid.SetRowSpan(layer, 2);
            Canvas.SetZIndex(layer, 50);
            shell.Root.Children.Add(layer);
        }
        titleBarButton.Background = Ui.SubtleSecondary;
        titleBarButton.BorderBrush = Ui.CardStroke;
        if (Model.IsSearching == shown) return;
        shown = Model.IsSearching;
        layer.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        if (!shown) return;
        panel.Background = Ui.SolidLayer;
        panel.BorderBrush = Ui.SurfaceStroke;
        field.Text = Model.SearchQuery;
        Refresh();
        field.Focus(FocusState.Programmatic);
        field.SelectAll();
    }

    private void Close() => Model.IsSearching = false;

    private void Refresh()
    {
        var query = field.Text.Trim();
        var items = new List<Item>();
        if (query.Length == 0)
        {
            items.AddRange(Model.Projects.Select(project => new Item("p-" + project.Id, Section.Projects, Project: project)));
        }
        else
        {
            var found = Model.SearchAll(query);
            items.AddRange(found.Projects.Select(project => new Item("p-" + project.Id, Section.Projects, Project: project)));
            items.AddRange(found.Tasks.Select(task => new Item("t-" + task.Id, Section.Tasks, Task: task)));
            items.AddRange(found.Modules.Select(module => new Item("m-" + module.Id, Section.Modules, Module: module)));
        }
        var words = PaletteCommand.Words(query);
        var commands = PaletteCommand.Available(Model);
        var matching = words.Length == 0
            ? commands.Where(command => command.Id is "new-task" or "new-project").ToList()
            : commands.Where(command => command.Matches(words)).Take(8).ToList();
        items.AddRange(matching.Select(command => new Item("a-" + command.Id, Section.Actions, Command: command)));
        // A query that starts like a command ("move", "new", "hide") lists the actions first.
        actionsFirst = words.Length > 0 && matching.Any(command =>
            command.Title.ToLowerInvariant().Split(' ').FirstOrDefault()?.StartsWith(words[0], StringComparison.Ordinal) == true);
        results = items.OrderBy(item => Order(item.Section)).ToList();
        highlighted = results.FirstOrDefault()?.Id;
        Render();
    }

    private int Order(Section section) => actionsFirst && section == Section.Actions ? -1 : (int)section;

    private void Render()
    {
        list.Children.Clear();
        empty.Visibility = results.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        empty.Text = field.Text.Length == 0 ? "Type to search." : $"No matches for “{field.Text}”.";
        empty.Foreground = Ui.TextSecondary;
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.Margin = new Thickness(0, 28, 0, 28);
        scroll.Visibility = results.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Section? last = null;
        foreach (var item in results)
        {
            if (item.Section != last)
            {
                last = item.Section;
                var title = item.Section switch
                {
                    Section.Projects => "Projects",
                    Section.Tasks => "Work items",
                    Section.Modules => "Modules",
                    _ => "Actions",
                };
                list.Children.Add(Ui.Text(title, 12, FontWeights.SemiBold, Ui.TextSecondary).Margin(10, 8, 0, 2));
            }
            list.Children.Add(Row(item));
        }
    }

    private FrameworkElement Row(Item item)
    {
        FrameworkElement content = item switch
        {
            { Project: { } project } => Ui.Columns("auto,*,auto",
                Parts.ProjectIcon(project, 18).Margin(0, 0, 10, 0),
                Ui.Text(project.Name, 14),
                Ui.Text(project.Key, 12, FontWeights.SemiBold, Ui.TextSecondary)),
            { Task: { } task } => Ui.Columns("auto,auto,*,auto,auto",
                Parts.KindIcon(task.Kind, 14).Margin(0, 0, 10, 0),
                Ui.Text(Model.Identifier(task), 12, FontWeights.Medium, Ui.TextSecondary).Width(64),
                Strike(Ui.Text(task.Title, 14), task.Status == TaskStatus.Done),
                Parts.StatusIcon(task.Status).Margin(8, 0, 8, 0),
                ProjectBadge(Model.ProjectOf(task))),
            { Module: { } module } => Ui.Columns("auto,*,auto",
                Ui.Icon("", 14, Ui.TextSecondary).Width(18).Margin(0, 0, 10, 0),
                Ui.Text(module.Name, 14),
                ProjectBadge(Model.ProjectWithId(module.ProjectId))),
            { Command: { } command } => Ui.Columns("auto,*,auto",
                Ui.Icon(command.Glyph, 14, Ui.TextSecondary).Width(18).Margin(0, 0, 10, 0),
                Ui.Text(command.Title, 14),
                command.Shortcut is { } shortcut ? Ui.Text(shortcut, 12, null, Ui.TextSecondary) : null),
            _ => new Grid(),
        };
        var row = new Border
        {
            Child = content,
            Padding = new Thickness(10, 7, 10, 7),
            CornerRadius = new CornerRadius(4),
            Background = item.Id == highlighted ? Ui.Solid(Ui.AccentColor with { A = 0x30 }) : Ui.Transparent,
        }.Id("search-" + item.Id);
        row.Tapped += (_, _) => Open(item);
        row.PointerEntered += (_, _) =>
        {
            if (highlighted == item.Id) return;
            highlighted = item.Id;
            foreach (var child in list.Children.OfType<Border>())
            {
                child.Background = Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(child) == "search-" + highlighted ? Ui.Solid(Ui.AccentColor with { A = 0x30 }) : Ui.Transparent;
            }
        };
        return row;
    }

    private static TextBlock Strike(TextBlock block, bool done)
    {
        if (done)
        {
            block.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
            block.Foreground = Ui.TextSecondary;
        }
        return block;
    }

    private static FrameworkElement? ProjectBadge(Project? project) => project is null ? null :
        Ui.Row(5, Parts.ProjectIcon(project, 14), Ui.Caption(project.Name));

    private void Move(int step)
    {
        if (results.Count == 0) return;
        var index = results.FindIndex(item => item.Id == highlighted);
        highlighted = results[Math.Clamp(index + step, 0, results.Count - 1)].Id;
        Render();
        list.Children.OfType<FrameworkElement>().FirstOrDefault(child => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(child) == "search-" + highlighted)?.StartBringIntoView();
    }

    private void Open(Item item)
    {
        Close();
        switch (item)
        {
            case { Project: { } project }:
                Model.Pager.Show(project.Id, Model);
                break;
            case { Task: { } task }:
                Model.Open(task);
                break;
            case { Module: { } module }:
                Model.Destination = Destination.Project(module.ProjectId);
                Model.ShowWorkItems(module);
                break;
            case { Command: { } command }:
                command.Run(Model);
                break;
        }
    }
}
