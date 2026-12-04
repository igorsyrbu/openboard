using System.Diagnostics;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using Windows.System;

namespace OpenBoard.App;

/// <summary>
/// The sidebar: Home, then one project's page at a time (its tabs Overview, Board, Modules, Labels, then
/// pins, modules, and labels), and the project bar along the bottom. Pages slide from one project to the
/// next on a click in the bottom bar, Ctrl+Alt+Left/Right, Alt+1…9, or a two-finger swipe on a touchpad.
/// After the last project comes the New Project page.
/// </summary>
public sealed class SidebarView
{
    private readonly MainWindow shell;
    private readonly Grid root = new();
    private readonly Grid pages = new();
    private readonly Grid spaceBar = new() { Height = 52 };
    private readonly StackPanel homeArea = new() { Margin = new Thickness(8, 4, 8, 4) };
    private Flyout? openFlyout;
    private string? openFlyoutKey;

    public SidebarPager Pager { get; }
    public FrameworkElement Element => root;
    private AppModel Model => shell.Model;

    public SidebarView(MainWindow shell)
    {
        this.shell = shell;
        Pager = new SidebarPager(shell, this);
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(homeArea);
        Grid.SetRow(pages, 1);
        pages.Clip = new RectangleGeometry();
        pages.SizeChanged += (_, e) =>
        {
            ((RectangleGeometry)pages.Clip).Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
            Pager.Width = e.NewSize.Width;
        };
        pages.Background = Ui.Solid(Microsoft.UI.Colors.Transparent);
        pages.PointerWheelChanged += (_, e) => Pager.OnWheel(e, pages);
        root.Children.Add(pages);
        Grid.SetRow(spaceBar, 2);
        root.Children.Add(spaceBar);
        root.Id("sidebar");
    }

    public void ShowAdjacent(int step) => Pager.ShowAdjacent(step);

    public void Render()
    {
        var dark = shell.Backdrop.SidebarIsDark();
        var saved = Ui.IsDark;
        Ui.IsDark = dark;
        root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        try
        {
            RenderHome();
            Pager.RenderPages(pages);
            RenderSpaceBar();
        }
        finally
        {
            Ui.IsDark = saved;
        }
        SyncFlyouts();
    }

    private void RenderHome()
    {
        homeArea.Children.Clear();
        homeArea.Children.Add(NavItem("", "Home", Model.Destination.IsHome, () => Model.Destination = Destination.Home, "sidebar-home"));
    }

    /// <summary>A row in the style of a NavigationView item: an accent pill marks the selected one.</summary>
    public static FrameworkElement NavItem(string glyph, string title, bool selected, Action click, string id, UIElement? trailing = null,
        FrameworkElement? icon = null)
    {
        var pill = new Border
        {
            Width = 3,
            Height = 16,
            CornerRadius = new CornerRadius(1.5),
            Background = Ui.Accent,
            Visibility = selected ? Visibility.Visible : Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        var content = Ui.Columns("auto,*,auto",
            (UIElement?)icon ?? Ui.Icon(glyph, 16, Ui.TextPrimary).Margin(0, 0, 12, 0),
            Ui.Text(title, 14, selected ? FontWeights.SemiBold : FontWeights.Normal),
            trailing);
        if (icon is not null) icon.Margin = new Thickness(0, 0, 12, 0);
        var grid = new Grid();
        grid.Children.Add(content);
        content.Margin = new Thickness(12, 0, 8, 0);
        grid.Children.Add(pill);
        var row = new Border
        {
            Child = grid,
            Height = 36,
            CornerRadius = new CornerRadius(4),
            Background = selected ? Ui.SubtleSecondary : Ui.Transparent,
            Margin = new Thickness(0, 1, 0, 1),
        };
        Hover(row, selected);
        row.Tapped += (_, _) => click();
        row.Id(id, title);
        return row;
    }

    /// <summary>The subtle fill a list item takes under the pointer.</summary>
    public static void Hover(Border row, bool selected)
    {
        row.PointerEntered += (_, _) => row.Background = selected ? Ui.SubtleTertiary : Ui.SubtleSecondary;
        row.PointerExited += (_, _) => row.Background = selected ? Ui.SubtleSecondary : Ui.Transparent;
    }

    // MARK: A project's page

    public FrameworkElement Page(string? id)
    {
        if (id == AppModel.DraftId) return NewProjectPage.Build(shell);
        var project = id is null ? null : Model.ProjectWithId(id);
        if (project is null)
        {
            return Ui.Unavailable("", "No Projects", "Projects show here one at a time.",
                Ui.Button("New Project", Model.BeginNewProject, accent: true).Id("sidebar-new-project"));
        }
        var column = new StackPanel { Margin = new Thickness(8, 0, 8, 12) };
        column.Children.Add(Header(project));
        var isCurrent = Model.Destination.ProjectId == project.Id;
        foreach (var tab in ProjectTabs.All)
        {
            column.Children.Add(NavItem(tab.Glyph(), tab.Title(), isCurrent && Model.ProjectTab == tab, () =>
            {
                Model.Destination = Destination.Project(project.Id);
                Model.ProjectTab = tab;
            }, $"sidebar-tab-{AppSettings.RawValue(tab)}"));
        }
        var pinned = Model.PinnedItems(project.Id);
        if (pinned.Count > 0)
        {
            column.Children.Add(Section("pinned", "Pinned", pinned.Select(item => PinnedRow(project, item)).ToList()));
        }
        if (shell.Settings.Bool(SettingKey.SidebarShowsPlanning))
        {
            var modules = Model.ModulesFor(project.Id);
            if (modules.Count > 0)
            {
                column.Children.Add(Section("modules", "Modules", modules.Select(module =>
                {
                    var selected = isCurrent && Model.ProjectTab == ProjectTab.WorkItems && Model.ModuleFilter == module.Id;
                    var row = NavItem("", module.Name, selected, () =>
                    {
                        Model.Destination = Destination.Project(project.Id);
                        Model.ShowWorkItems(module: module);
                    }, $"sidebar-module-{module.Name}");
                    row.ContextFlyout = Parts.ModuleMenu(shell, module);
                    return row;
                }).ToList()));
            }
            var labels = Model.LabelsFor(project.Id);
            if (labels.Count > 0)
            {
                column.Children.Add(Section("labels", "Labels", labels.Select(label =>
                {
                    var selected = isCurrent && Model.ProjectTab == ProjectTab.WorkItems && Model.LabelFilter.Count == 1 && Model.LabelFilter.Contains(label.Id);
                    return NavItem("", label.Name, selected, () =>
                    {
                        Model.Destination = Destination.Project(project.Id);
                        Model.ShowWorkItems(label: label);
                    }, $"sidebar-label-{label.Name}", icon: Ui.Dot(Ui.Token(label.Color), 9).Width(16));
                }).ToList()));
            }
        }
        var scroll = Ui.Scroll(column);
        scroll.ContextFlyout = Parts.ProjectMenu(shell, project);
        return scroll;
    }

    private FrameworkElement Header(Project project)
    {
        var icon = new Button
        {
            Content = Parts.ProjectIcon(project, 18),
            Width = 36,
            Height = 36,
            Padding = new Thickness(0),
            Background = Ui.Transparent,
            BorderBrush = Ui.Transparent,
        }.Tip("Change icon").Id("sidebar-project-icon");
        icon.Click += (_, _) => Model.ChangeIcon(project);
        iconAnchors[project.Id] = icon;

        FrameworkElement name;
        if (Model.RenamingProjectId == project.Id)
        {
            var box = new TextBox { Text = project.Name, FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }.Id("sidebar-rename-project");
            var done = false;
            void Commit()
            {
                if (done) return;
                done = true;
                var text = box.Text.Trim();
                if (text.Length > 0 && text != project.Name) Model.RenameProject(project, text);
                else Model.RenamingProjectId = null;
            }
            box.KeyDown += (_, e) =>
            {
                if (e.Key == VirtualKey.Enter) { Commit(); e.Handled = true; }
                if (e.Key == VirtualKey.Escape) { done = true; Model.RenamingProjectId = null; e.Handled = true; }
            };
            box.LostFocus += (_, _) => Commit();
            box.Loaded += (_, _) =>
            {
                box.Focus(FocusState.Programmatic);
                box.SelectAll();
            };
            name = box;
        }
        else
        {
            var title = Ui.Text(project.Name.Length == 0 ? "Untitled" : project.Name, 16, FontWeights.SemiBold).Id("sidebar-project-name");
            title.DoubleTapped += (_, _) => Model.BeginRename(project);
            name = title;
        }
        var more = Ui.IconButton("", "Project menu", () => { }, 14).Id("sidebar-project-menu");
        more.Flyout = Parts.ProjectMenu(shell, project);
        var header = Ui.Columns("auto,*,auto", icon, name.Margin(6, 0, 4, 0), more);
        header.Margin = new Thickness(4, 8, 0, 8);
        header.ContextFlyout = Parts.ProjectMenu(shell, project);
        headerAnchors[project.Id] = header;
        return header;
    }

    /// <summary>The New Project page's icon button and form, where its popovers open.</summary>
    public void RegisterDraftAnchors(FrameworkElement icon, FrameworkElement form)
    {
        iconAnchors[AppModel.DraftId] = icon;
        headerAnchors[AppModel.DraftId] = form;
    }

    private readonly Dictionary<string, FrameworkElement> iconAnchors = new();
    private readonly Dictionary<string, FrameworkElement> headerAnchors = new();
    private Button? listButton;

    private FrameworkElement PinnedRow(Project project, PinnedItem item)
    {
        FrameworkElement row;
        if (item.Task is { } task)
        {
            var selected = Model.SelectedTaskId == task.Id;
            row = NavItem("", task.Title, selected, () => Model.Open(task), $"sidebar-pin-{Model.Identifier(task)}",
                icon: Parts.KindIcon(task.Kind, 14).Width(16));
            row.ContextFlyout = Ui.Menu(
                Ui.Item("Open", () => Model.Open(task), ""),
                Ui.Item("Unpin from Sidebar", () => Model.Unpin(PinKind.Task, task.Id), ""),
                Ui.Separator(),
                Ui.Item("Move Up", () => Model.MovePin(item.Pin.Id, Index(project, item) - 1), ""),
                Ui.Item("Move Down", () => Model.MovePin(item.Pin.Id, Index(project, item) + 1), ""));
        }
        else
        {
            var module = item.Module!;
            row = NavItem("", module.Name, false, () =>
            {
                Model.Destination = Destination.Project(project.Id);
                Model.ShowWorkItems(module: module);
            }, $"sidebar-pin-module-{module.Name}");
            row.ContextFlyout = Ui.Menu(
                Ui.Item("View on Board", () =>
                {
                    Model.Destination = Destination.Project(project.Id);
                    Model.ShowWorkItems(module: module);
                }, ""),
                Ui.Item("Unpin from Sidebar", () => Model.Unpin(PinKind.Module, module.Id), ""),
                Ui.Separator(),
                Ui.Item("Move Up", () => Model.MovePin(item.Pin.Id, Index(project, item) - 1), ""),
                Ui.Item("Move Down", () => Model.MovePin(item.Pin.Id, Index(project, item) + 1), ""));
        }
        // Drag a pin onto another to reorder.
        row.CanDrag = true;
        row.AllowDrop = true;
        row.DragStarting += (_, e) =>
        {
            e.Data.SetText("pin:" + item.Pin.Id);
            e.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        };
        row.DragOver += (_, e) => e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        row.Drop += async (_, e) =>
        {
            var text = await e.DataView.GetTextAsync();
            if (text.StartsWith("pin:", StringComparison.Ordinal)) Model.MovePin(text[4..], Index(project, item));
        };
        return row;
    }

    private int Index(Project project, PinnedItem item) =>
        Model.PinsFor(project.Id).ToList().FindIndex(pin => pin.Id == item.Pin.Id);

    /// <summary>A section with a title that folds it; folded sections are remembered.</summary>
    private FrameworkElement Section(string key, string title, List<FrameworkElement> rows)
    {
        var folded = shell.Settings.String(SettingKey.FoldedSidebarSections).Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var isFolded = folded.Contains(key);
        var chevron = Ui.Icon(isFolded ? "" : "", 10, Ui.TextTertiary);
        var header = new Border
        {
            Child = Ui.Columns("*,auto", Ui.Caption(title, Ui.TextSecondary), chevron).Margin(12, 0, 12, 0),
            Height = 32,
            Background = Ui.Transparent,
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 12, 0, 0),
        }.Id($"sidebar-section-{key}", title);
        Hover(header, false);
        header.Tapped += (_, _) =>
        {
            if (!folded.Remove(key)) folded.Add(key);
            shell.Settings.Set(SettingKey.FoldedSidebarSections, string.Join(",", folded));
        };
        var column = Ui.Column(0, header);
        if (!isFolded) foreach (var row in rows) column.Children.Add(row);
        return column;
    }

    // MARK: The project bar

    private void RenderSpaceBar()
    {
        spaceBar.Children.Clear();
        spaceBar.ColumnDefinitions.Clear();
        spaceBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        spaceBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        spaceBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        listButton = Ui.IconButton("", "All projects (Ctrl+P)", Model.ShowProjectList).Id("spacebar-list");
        listButton.Margin = new Thickness(8, 0, 0, 0);
        listButton.VerticalAlignment = VerticalAlignment.Center;
        spaceBar.Children.Add(listButton);

        var dots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var current = Pager.TargetId ?? Pager.CurrentId(Model);
        foreach (var project in Model.Projects)
        {
            var isCurrent = project.Id == current;
            var content = isCurrent ? Parts.ProjectIcon(project, 16, dotWhenEmpty: true) : Ui.Dot(Ui.IsDark ? Ui.Argb(0x87, 0xFF, 0xFF, 0xFF) : Ui.Argb(0x72, 0, 0, 0), 6);
            var dot = new Button
            {
                Content = content,
                Width = 32,
                Height = 32,
                Padding = new Thickness(0),
                Background = isCurrent ? Ui.SubtleSecondary : Ui.Transparent,
                BorderBrush = Ui.Transparent,
                CornerRadius = new CornerRadius(16),
            }.Tip(project.Name).Id($"spacebar-project-{project.Key}", project.Name);
            var id = project.Id;
            dot.Click += (_, _) => Pager.Show(id, Model);
            dot.ContextFlyout = Parts.ProjectMenu(shell, project);
            dots.Children.Add(dot);
        }
        var scroller = new ScrollViewer
        {
            Content = dots,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxWidth = 4 * 34 + 8,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        Grid.SetColumn(scroller, 1);
        spaceBar.Children.Add(scroller);
        var add = Ui.IconButton("", "New project (Ctrl+Shift+N)", Model.BeginNewProject).Id("spacebar-new-project");
        add.Margin = new Thickness(0, 0, 8, 0);
        add.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(add, 2);
        spaceBar.Children.Add(add);
        // Keep the current project's dot in view when there are more than four.
        var index = Model.Projects.ToList().FindIndex(project => project.Id == current);
        if (index > 3) scroller.Loaded += (_, _) => scroller.ChangeView((index - 3) * 34, null, null, true);
    }

    // MARK: Popovers beside the sidebar

    /// <summary>The theme editor, icon picker, and project list are flyouts; the model says which is open.</summary>
    private void SyncFlyouts()
    {
        string? key = null;
        Func<(FrameworkElement Anchor, UIElement Content, FlyoutPlacementMode Placement)?>? build = null;
        if (Model.ThemeEditorProjectId is { } themeId)
        {
            key = "theme:" + themeId;
            build = () => headerAnchors.TryGetValue(themeId, out var anchor) && Model.ProjectWithId(themeId) is { } project
                ? (anchor, ThemeEditor.Build(shell, project), FlyoutPlacementMode.RightEdgeAlignedTop)
                : null;
        }
        else if (Model.IconEditorProjectId is { } iconId)
        {
            key = "icon:" + iconId;
            build = () => iconAnchors.TryGetValue(iconId, out var anchor) && Model.ProjectWithId(iconId) is { } project
                ? (anchor, IconPicker.Build(shell, project, icon => ApplyIcon(project.Id, icon)), FlyoutPlacementMode.RightEdgeAlignedTop)
                : null;
        }
        else if (Model.IsShowingProjectList && listButton is not null)
        {
            key = "list";
            var anchor = listButton;
            build = () => (anchor, ProjectList.Build(shell), FlyoutPlacementMode.TopEdgeAlignedLeft);
        }
        if (key == openFlyoutKey) return;
        if (openFlyout is not null)
        {
            var closing = openFlyout;
            openFlyout = null;
            openFlyoutKey = null;
            closing.Hide();
        }
        if (key is null || build is null) return;
        var parts = build();
        if (parts is null) return;
        var (anchorElement, content, placement) = parts.Value;
        if (!anchorElement.IsLoaded)
        {
            anchorElement.Loaded += Retry;
            void Retry(object sender, RoutedEventArgs e)
            {
                anchorElement.Loaded -= Retry;
                shell.Invalidate();
            }
            return;
        }
        var flyout = new Flyout { Content = content, Placement = placement, ShouldConstrainToRootBounds = false };
        flyout.FlyoutPresenterStyle = FlyoutStyle();
        var flyoutKey = key;
        flyout.Closed += (_, _) =>
        {
            if (openFlyoutKey != flyoutKey) return;
            openFlyout = null;
            openFlyoutKey = null;
            Closed(flyoutKey);
        };
        openFlyout = flyout;
        openFlyoutKey = key;
        flyout.ShowAt(anchorElement);
    }

    private static Style FlyoutStyle()
    {
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 640.0));
        style.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, 720.0));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(8)));
        return style;
    }

    /// <summary>A popover closed (light dismiss or Escape): the theme saves, the model forgets it.</summary>
    private void Closed(string key)
    {
        if (key.StartsWith("theme:", StringComparison.Ordinal))
        {
            var id = key["theme:".Length..];
            if (Model.ThemeEditorProjectId == id)
            {
                Model.SaveTheme(id);
                Model.ThemeEditorProjectId = null;
            }
        }
        else if (key.StartsWith("icon:", StringComparison.Ordinal))
        {
            if (Model.IconEditorProjectId == key["icon:".Length..]) Model.IconEditorProjectId = null;
        }
        else if (key == "list")
        {
            Model.IsShowingProjectList = false;
        }
    }

    private void ApplyIcon(string projectId, string icon)
    {
        if (projectId == AppModel.DraftId)
        {
            Model.EditDraft(draft => draft with { Icon = icon });
            return;
        }
        if (Model.ProjectWithId(projectId) is { } project) Model.UpdateProject(project with { Icon = icon });
    }
}

/// <summary>
/// The sidebar's pager. A slide plays on a set-length curve; the page under the pointer follows a
/// touchpad's horizontal scroll and, on release, finishes past 30 % (or on a flick) or springs back. The
/// content area switches projects near the end of a slide, and the pages keep their anchor until it ends.
/// </summary>
public sealed class SidebarPager : IPager
{
    private readonly MainWindow shell;
    private readonly SidebarView sidebar;
    private readonly TranslateTransform currentShift = new();
    private readonly TranslateTransform neighborShift = new();
    private string? anchorId;
    private string? neighborId;
    private double side = 1;
    private double offset;
    private string? pendingTarget;
    private bool landed;
    private Stopwatch? clock;
    private double from;
    private double to;
    private double duration;
    private bool animating;
    // Swipe tracking.
    private double velocity;
    private long lastWheel;
    private DispatcherTimer? release;

    public double Width { get; set; } = 250;
    public string? TargetId => pendingTarget;

    public SidebarPager(MainWindow shell, SidebarView sidebar)
    {
        this.shell = shell;
        this.sidebar = sidebar;
    }

    public string? CurrentId(AppModel model) => anchorId ?? (model.ProjectDraft is not null ? AppModel.DraftId : model.SpaceId);

    public void Hold(string? id) => anchorId = id;

    private List<string> Ids(AppModel model, bool allowsNew = false)
    {
        var ids = model.Projects.Select(project => project.Id).ToList();
        if (model.ProjectDraft is not null || allowsNew) ids.Add(AppModel.DraftId);
        return ids;
    }

    public void Show(string id, AppModel model)
    {
        FinishPending(model);
        var current = CurrentId(model);
        if (current is null || current == id)
        {
            model.LandPager(id);
            shell.Invalidate();
            return;
        }
        var ids = model.Projects.Select(project => project.Id).Append(AppModel.DraftId).ToList();
        var forward = ids.IndexOf(id) > ids.IndexOf(current);
        anchorId = current;
        neighborId = id;
        side = forward ? 1 : -1;
        offset = 0;
        pendingTarget = id;
        landed = false;
        Animate(-side * Width, 0.42);
        shell.Invalidate();
    }

    public void ShowAdjacent(int step)
    {
        var model = shell.Model;
        var ids = Ids(model);
        var current = pendingTarget ?? CurrentId(model);
        var index = current is null ? -1 : ids.IndexOf(current);
        if (index < 0 || index + step < 0 || index + step >= ids.Count) return;
        Show(ids[index + step], model);
    }

    public void FinishPending(AppModel model)
    {
        if (!animating && pendingTarget is null) return;
        var target = pendingTarget;
        Stop();
        if (target is not null && !landed) model.LandPager(target);
        Reset();
    }

    private void Reset()
    {
        anchorId = null;
        neighborId = null;
        pendingTarget = null;
        offset = 0;
        currentShift.X = 0;
        neighborShift.X = 0;
        shell.Backdrop.Blend = (null, 0);
    }

    public void RenderPages(Grid pages)
    {
        var model = shell.Model;
        var current = sidebar.Page(CurrentId(model));
        // A page kept alive (the New Project form) stays in place, so its fields keep focus.
        if (neighborId is null && pages.Children.Count == 1 && ReferenceEquals(pages.Children[0], current))
        {
            Apply();
            return;
        }
        pages.Children.Clear();
        current.RenderTransform = currentShift;
        pages.Children.Add(current);
        if (neighborId is not null)
        {
            var neighbor = sidebar.Page(neighborId);
            neighbor.RenderTransform = neighborShift;
            pages.Children.Add(neighbor);
        }
        Apply();
    }

    private void Apply()
    {
        currentShift.X = offset;
        neighborShift.X = offset + side * Width;
        var progress = Width > 0 ? Math.Min(1, Math.Abs(offset) / Width) : 0;
        var neighbor = neighborId is null ? null : shell.Model.ProjectWithId(neighborId);
        shell.Backdrop.Blend = (neighbor, neighborId is null ? 0 : progress);
        shell.Backdrop.Render();
    }

    // MARK: Animation

    private void Animate(double target, double seconds)
    {
        from = offset;
        to = target;
        duration = seconds;
        clock = Stopwatch.StartNew();
        if (!animating)
        {
            animating = true;
            CompositionTarget.Rendering += Tick;
        }
    }

    private void Stop()
    {
        if (!animating) return;
        animating = false;
        CompositionTarget.Rendering -= Tick;
    }

    private void Tick(object? sender, object e)
    {
        if (clock is null) return;
        var t = Math.Min(1, clock.Elapsed.TotalSeconds / duration);
        offset = from + (to - from) * Ease(t);
        Apply();
        var model = shell.Model;
        // The content switches near the end of the slide, when the page has a few pixels left to go.
        if (!landed && pendingTarget is not null && to != 0 && t >= 0.78)
        {
            landed = true;
            model.LandPager(pendingTarget);
        }
        if (t < 1) return;
        Stop();
        if (to == 0)
        {
            // Snapped back: the neighbor leaves, nothing switches.
            pendingTarget = null;
            Reset();
        }
        else
        {
            if (!landed && pendingTarget is not null) model.LandPager(pendingTarget);
            Reset();
        }
        shell.Invalidate();
    }

    /// <summary>The slide's timing curve, cubic Bézier (0.3, 0.55, 0.25, 1).</summary>
    private static double Ease(double t)
    {
        const double x1 = 0.3, y1 = 0.55, x2 = 0.25, y2 = 1;
        double X(double s) => 3 * x1 * s * (1 - s) * (1 - s) + 3 * x2 * s * s * (1 - s) + s * s * s;
        double Y(double s) => 3 * y1 * s * (1 - s) * (1 - s) + 3 * y2 * s * s * (1 - s) + s * s * s;
        double low = 0, high = 1, mid = t;
        for (var i = 0; i < 24; i++)
        {
            mid = (low + high) / 2;
            if (X(mid) < t) low = mid; else high = mid;
        }
        return Y(mid);
    }

    // MARK: Touchpad swipes

    public void OnWheel(PointerRoutedEventArgs e, UIElement over)
    {
        var point = e.GetCurrentPoint(over);
        if (!point.Properties.IsHorizontalMouseWheel || !shell.Settings.Bool(SettingKey.SwipeBetweenProjects)) return;
        var model = shell.Model;
        if (animating && to != 0) FinishPending(model);
        var delta = -point.Properties.MouseWheelDelta;
        e.Handled = true;
        if (neighborId is null)
        {
            var step = delta > 0 ? 1 : -1;
            var ids = Ids(model, allowsNew: true);
            var current = CurrentId(model);
            var index = current is null ? -1 : ids.IndexOf(current);
            if (index < 0) return;
            var next = index + step;
            anchorId = current;
            side = step;
            neighborId = next >= 0 && next < ids.Count ? ids[next] : null;
            if (neighborId == AppModel.DraftId && model.ProjectDraft is null)
            {
                // Past the last project: the "+" page, which opens the New Project form when it lands.
                model.BeginNewProject();
                return;
            }
            shell.Invalidate();
        }
        Stop();
        var now = Environment.TickCount64;
        var elapsed = Math.Max(1, now - lastWheel);
        lastWheel = now;
        var move = -delta * 0.5;
        velocity = move / elapsed;
        var limit = neighborId is null ? Width * 0.12 : Width;
        // Past the ends, the page resists.
        offset = Math.Clamp(offset + (neighborId is null ? move * 0.4 : move), -limit, limit);
        if (neighborId is not null && Math.Sign(offset) == Math.Sign(side)) offset = 0;
        Apply();
        release ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        release.Stop();
        release.Tick -= OnRelease;
        release.Tick += OnRelease;
        release.Start();
    }

    private void OnRelease(object? sender, object e)
    {
        release?.Stop();
        var fraction = Width > 0 ? Math.Abs(offset) / Width : 0;
        var flick = Math.Abs(velocity) > 4 && Math.Sign(-velocity) == Math.Sign(side);
        if (neighborId is not null && (fraction > 0.3 || flick))
        {
            pendingTarget = neighborId;
            landed = false;
            Animate(-side * Width, 0.32 + 0.25 * (1 - fraction));
        }
        else
        {
            pendingTarget = null;
            Animate(0, 0.32 + 0.25 * fraction);
        }
    }
}
