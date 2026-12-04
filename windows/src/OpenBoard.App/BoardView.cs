using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using Windows.Foundation;
using Windows.System;

namespace OpenBoard.App;

/// <summary>
/// The Kanban board: the backlog (if shown) and the board lanes side by side, then Add Lane. Cards are
/// dragged with the pointer, not system drag and drop: the lifted card is a live copy over the window,
/// a dashed slot shows where it will land, the board scrolls when the card nears an edge, and on release
/// the copy glides into the slot (0.17 s) before the move is saved, so the card never jumps.
/// </summary>
public sealed class BoardView
{
    public const double LaneSpacing = 12;
    public const double MinLaneWidth = 240;
    public const double MaxLaneWidth = 300;
    private const double AddLaneWidth = 36;
    private const double EdgeZone = 64;
    private const double EdgeStep = 22;

    private readonly MainWindow shell;
    private readonly Grid root = new() { Background = Ui.Solid(Microsoft.UI.Colors.Transparent) };
    private readonly ScrollViewer scroll = new()
    {
        HorizontalScrollMode = ScrollMode.Enabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollMode = ScrollMode.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };
    private readonly StackPanel lanesPanel = new() { Orientation = Orientation.Horizontal, Spacing = LaneSpacing, Padding = new Thickness(16) };
    private readonly Dictionary<string, (Lane Lane, StackPanel Items, ScrollViewer Scroll, Border Column)> laneViews = new();
    private readonly Dictionary<string, double> laneOffsets = new();
    private bool addingLane;
    private Drag? drag;
    private bool rendering;

    public FrameworkElement Element => root;
    private AppModel Model => shell.Model;
    private AppSettings Settings => shell.Settings;

    public BoardView(MainWindow shell)
    {
        this.shell = shell;
        scroll.Content = lanesPanel;
        root.Children.Add(scroll);
        root.Id("board");
        root.SizeChanged += (_, _) => shell.Invalidate();
        root.Tapped += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, root) || ReferenceEquals(e.OriginalSource, lanesPanel) || ReferenceEquals(e.OriginalSource, scroll)) Model.SelectedTaskId = null;
        };
        root.IsTabStop = true;
        root.KeyDown += (_, e) =>
        {
            if (e.OriginalSource is TextBox) return;
            if (e.Key == VirtualKey.Delete && Model.SelectedTask is { } task)
            {
                Model.RequestDelete(task);
                e.Handled = true;
            }
            if (e.Key == VirtualKey.Escape)
            {
                Model.SelectedTaskId = null;
                e.Handled = true;
            }
        };
    }

    private List<Lane> Columns => Settings.Bool(SettingKey.ShowBacklogColumn) ? Model.Lanes.ToList() : Model.BoardLanes;

    private double LaneWidth
    {
        get
        {
            var count = Math.Max(1, Columns.Count);
            var room = root.ActualWidth - 32 - LaneSpacing * count - AddLaneWidth;
            return Math.Clamp(room / count, MinLaneWidth, MaxLaneWidth);
        }
    }

    public void Render()
    {
        if (drag is not null) return;
        rendering = true;
        try
        {
            foreach (var (id, view) in laneViews) laneOffsets[id] = view.Scroll.VerticalOffset;
            var horizontal = scroll.HorizontalOffset;
            laneViews.Clear();
            lanesPanel.Children.Clear();
            foreach (var lane in Columns) lanesPanel.Children.Add(LaneColumn(lane));
            lanesPanel.Children.Add(AddLaneColumn());
            if (horizontal > 0) scroll.ChangeView(horizontal, null, null, true);
        }
        finally
        {
            rendering = false;
        }
    }

    // MARK: Lanes

    private FrameworkElement LaneColumn(Lane lane)
    {
        var cutoff = Settings.Choice(SettingKey.DoneWindow, DoneWindow.Month).CutoffMillis();
        var tasks = Model.VisibleTasks(lane, cutoff);
        var hidden = lane.Status == TaskStatus.Done ? Model.TasksIn(lane).Count(Model.MatchesFilters) - tasks.Count : 0;
        var density = Settings.Choice(SettingKey.Density, CardDensity.Comfortable);
        var spacing = density.Spacing();
        var adding = Model.AddingTaskInLaneId == lane.Id;
        var onTop = Settings.Choice(SettingKey.NewTaskPosition, NewTaskPosition.Bottom) == NewTaskPosition.Top;

        var items = new StackPanel { Spacing = spacing, Padding = new Thickness(8, 0, 8, 8) };
        if (adding && onTop) items.Children.Add(NewTaskField(lane));
        foreach (var task in tasks) items.Children.Add(Card(task));
        if (adding && !onTop) items.Children.Add(NewTaskField(lane));
        if (tasks.Count == 0 && !adding)
        {
            items.Children.Add(new Border
            {
                MinHeight = 64,
                CornerRadius = new CornerRadius(6),
                BorderBrush = Ui.Divider,
                BorderThickness = new Thickness(1),
                Child = Ui.Text(Model.HasActiveFilters ? "No matching tasks" : "Drop tasks here", 13, null, Ui.TextTertiary).Center(),
                Tag = "empty",
            });
        }
        if (!adding)
        {
            var add = new Button
            {
                Content = Ui.Row(8, Ui.Icon("", 12, Ui.TextSecondary), Ui.Text("New task", 12, FontWeights.Medium, Ui.TextSecondary)),
                Background = Ui.Transparent,
                BorderBrush = Ui.Transparent,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(6, 4, 6, 4),
                Tag = "add",
            }.Id($"lane-new-task-{lane.Name}", $"New task in {lane.Name}");
            add.Click += (_, _) => Model.AddingTaskInLaneId = lane.Id;
            items.Children.Add(add);
        }
        if (hidden > 0)
        {
            var window = Settings.Choice(SettingKey.DoneWindow, DoneWindow.Month);
            items.Children.Add(Ui.Caption($"{hidden} older hidden · {window.Title().ToLowerInvariant()} shown", Ui.TextTertiary).Margin(4, 0, 4, 0));
        }

        var laneScroll = new ScrollViewer
        {
            Content = items,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Disabled,
        };
        if (laneOffsets.TryGetValue(lane.Id, out var offset) && offset > 0) laneScroll.Loaded += (_, _) => laneScroll.ChangeView(null, offset, null, true);
        var column = new Border
        {
            Width = LaneWidth,
            CornerRadius = new CornerRadius(8),
            Background = Ui.SubtleSecondary,
            BorderBrush = Ui.CardStroke,
            BorderThickness = new Thickness(1),
            Child = Ui.Rows("auto,*", LaneHeader(lane, tasks.Count), laneScroll),
            VerticalAlignment = VerticalAlignment.Stretch,
        }.Id($"lane-{lane.Name}", lane.Name);
        column.ContextFlyout = LaneMenu(lane);
        laneViews[lane.Id] = (lane, items, laneScroll, column);
        return column;
    }

    private FrameworkElement LaneHeader(Lane lane, int count)
    {
        var badge = new Border
        {
            MinWidth = 20,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            Background = Ui.SubtleSecondary,
            Padding = new Thickness(6, 0, 6, 0),
            Child = Ui.Text(count.ToString(CultureInfo.InvariantCulture), 11, FontWeights.SemiBold, Ui.TextSecondary).Center(),
        };
        var add = Ui.IconButton("", $"Add a task to {lane.Name}", () => Model.AddingTaskInLaneId = lane.Id, 12).Id($"lane-add-{lane.Name}");
        var more = Ui.IconButton("", "Lane options", () => { }, 12).Id($"lane-menu-{lane.Name}");
        more.Flyout = LaneMenu(lane);
        var header = Ui.Columns("auto,auto,auto,*,auto,auto",
            Parts.StatusIcon(lane.Status).Margin(0, 0, 8, 0),
            Ui.Text(lane.Name, 14, FontWeights.SemiBold).Margin(0, 0, 8, 0),
            badge, null, add, more);
        header.Margin = new Thickness(12, 8, 6, 6);
        return header;
    }

    private MenuFlyout LaneMenu(Lane lane)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(Ui.Item("Rename…", () => Model.LaneBeingRenamed = lane, "", "lane-rename"));
        if (lane.Status == TaskStatus.Backlog) return menu;
        var countsAs = Ui.Submenu("Counts As", "", Names.BoardKinds.Select(status =>
            (MenuFlyoutItemBase)Ui.Radio(status.Title(), $"counts-{lane.Id}", lane.Status == status, () => Model.SetLaneStatus(status, lane))).ToArray());
        countsAs.Items.Add(Ui.Separator());
        countsAs.Items.Add(Ui.Header("Tasks in this lane count as this status in"));
        countsAs.Items.Add(Ui.Header("progress, Home, and completion dates."));
        menu.Items.Add(countsAs);
        menu.Items.Add(Ui.Separator());
        menu.Items.Add(Ui.Item("Move Left", () => Model.MoveLane(lane, -1), "", "lane-move-left", Model.CanMoveLane(lane, -1)));
        menu.Items.Add(Ui.Item("Move Right", () => Model.MoveLane(lane, 1), "", "lane-move-right", Model.CanMoveLane(lane, 1)));
        menu.Items.Add(Ui.Separator());
        menu.Items.Add(Ui.Item("Delete Lane…", () => Model.LanePendingDeletion = lane, "", "lane-delete"));
        return menu;
    }

    private FrameworkElement AddLaneColumn()
    {
        if (addingLane)
        {
            var box = new TextBox { PlaceholderText = "Lane name", Width = LaneWidth }.Id("add-lane-name");
            var done = false;
            void Finish(bool save)
            {
                if (done) return;
                done = true;
                addingLane = false;
                if (save && box.Text.Trim().Length > 0) Model.CreateLane(box.Text.Trim());
                shell.Invalidate();
            }
            box.KeyDown += (_, e) =>
            {
                if (e.Key == VirtualKey.Enter) { Finish(true); e.Handled = true; }
                if (e.Key == VirtualKey.Escape) { Finish(false); e.Handled = true; }
            };
            box.LostFocus += (_, _) =>
            {
                if (!rendering) Finish(true);
            };
            box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
            return box.Align(vertical: VerticalAlignment.Top);
        }
        var button = new Button
        {
            Content = Ui.Icon("", 14),
            Width = AddLaneWidth,
            Height = AddLaneWidth,
            VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(0),
        }.Tip("Add Lane").Id("add-lane");
        button.Click += (_, _) =>
        {
            addingLane = true;
            shell.Invalidate();
        };
        return button;
    }

    private FrameworkElement NewTaskField(Lane lane)
    {
        var box = new TextBox { PlaceholderText = "Task title", AcceptsReturn = false }.Id($"new-task-field-{lane.Name}");
        var finished = false;
        box.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                var title = box.Text.Trim();
                if (title.Length == 0)
                {
                    finished = true;
                    Model.AddingTaskInLaneId = null;
                    return;
                }
                finished = true;
                // The field stays open for the next title.
                Model.AddTask(title, lane);
            }
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                finished = true;
                Model.AddingTaskInLaneId = null;
            }
        };
        box.LostFocus += (_, _) =>
        {
            if (finished || rendering || box.XamlRoot is null) return;
            finished = true;
            var title = box.Text.Trim();
            if (title.Length > 0) Model.AddTask(title, lane);
            Model.AddingTaskInLaneId = null;
        };
        box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
        return box;
    }

    // MARK: Cards

    public FrameworkElement Card(TaskItem task, bool isGhost = false)
    {
        var density = Settings.Choice(SettingKey.Density, CardDensity.Comfortable);
        var selected = !isGhost && Model.SelectedTaskId == task.Id;
        var labels = Model.LabelsOf(task);
        var module = Model.ModuleOf(task);
        var showsPriority = Settings.Bool(SettingKey.ShowPriority) && task.Priority != Priority.None;
        var showsDue = Settings.Bool(SettingKey.ShowDueDate) && task.DueDate is not null;
        var showsLabels = Settings.Bool(SettingKey.ShowLabels) && labels.Count > 0;
        var showsModule = Settings.Bool(SettingKey.ShowModule) && module is not null;
        var isDone = task.Status == TaskStatus.Done;

        var column = new StackPanel { Spacing = density.Spacing() };
        if (Settings.Bool(SettingKey.ShowTaskId))
        {
            column.Children.Add(Ui.Row(6, Parts.KindIcon(task.Kind, 12), Ui.Text(Model.Identifier(task), 11, FontWeights.Medium, Ui.TextSecondary)));
        }
        if (!isGhost && Model.RenamingTaskId == task.Id)
        {
            column.Children.Add(TitleField(task));
        }
        else
        {
            var title = new TextBlock
            {
                Text = task.Title,
                FontSize = 14,
                FontWeight = FontWeights.Medium,
                Foreground = isDone ? Ui.TextSecondary : Ui.TextPrimary,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 3,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            if (!isGhost)
            {
                title.Tapped += (_, e) =>
                {
                    if (drag is not null) return;
                    Model.ClickTitle(task);
                    e.Handled = true;
                };
            }
            column.Children.Add(title);
        }
        if (showsPriority || showsDue || showsLabels || showsModule)
        {
            var chips = new FlowPanel { Spacing = 4 };
            if (showsPriority) chips.Children.Add(Parts.Chip(Parts.PriorityIcon(task.Priority, 11), task.Priority.Title()));
            if (showsLabels)
            {
                if (labels.Count > 2)
                {
                    chips.Children.Add(Parts.Chip(Ui.Dot(Ui.Token(labels[0].Color), 7), $"{labels.Count} labels", tip: string.Join(", ", labels.Select(label => label.Name))));
                }
                else
                {
                    foreach (var label in labels) chips.Children.Add(Parts.LabelChip(label));
                }
            }
            if (showsModule && module is not null) chips.Children.Add(Parts.Chip(Ui.Icon("", 11, Ui.TextSecondary), module.Name, tip: $"Module: {module.Name}"));
            if (showsDue && task.DueDate is { } due) chips.Children.Add(Parts.DueChip(due, isDone));
            column.Children.Add(chips);
        }

        var style = Settings.Choice(SettingKey.CardStyle, CardStyle.Glass);
        var card = new Border
        {
            Child = column,
            Padding = new Thickness(density.Padding()),
            CornerRadius = new CornerRadius(6),
            Background = style == CardStyle.Solid ? Ui.SolidLayer : Ui.CardBackground,
            BorderBrush = selected ? Ui.Accent : Ui.CardStroke,
            BorderThickness = new Thickness(selected ? 2 : 1),
            Tag = task.Id,
        };
        if (isGhost)
        {
            card.Background = Ui.SolidLayer;
            card.Shadow = new ThemeShadow();
            card.Translation = new System.Numerics.Vector3(0, 0, 24);
            return card;
        }
        card.Id($"card-{Model.Identifier(task)}", task.Title);
        card.PointerEntered += (_, _) =>
        {
            if (!selected && drag is null) card.BorderBrush = Ui.SurfaceStroke;
        };
        card.PointerExited += (_, _) =>
        {
            if (!selected) card.BorderBrush = Ui.CardStroke;
        };
        card.Tapped += (_, _) =>
        {
            if (drag is not null) return;
            Model.SelectedTaskId = task.Id;
            root.Focus(FocusState.Programmatic);
        };
        card.DoubleTapped += (_, _) => Model.OpenInSheet(task);
        card.ContextFlyout = Parts.TaskMenu(shell, task);
        card.PointerPressed += (_, e) => Press(card, task, e);
        card.PointerMoved += (_, e) => MoveDrag(e);
        card.PointerReleased += (_, e) => Release(e);
        card.PointerCaptureLost += (_, _) => CaptureLost();
        return card;
    }

    private FrameworkElement TitleField(TaskItem task)
    {
        var box = new TextBox { Text = task.Title, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.Medium }.Id("card-rename");
        var done = false;
        box.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                done = true;
                e.Handled = true;
                Model.RenameTask(task, box.Text);
            }
            if (e.Key == VirtualKey.Escape)
            {
                done = true;
                e.Handled = true;
                Model.RenamingTaskId = null;
            }
        };
        box.LostFocus += (_, _) =>
        {
            if (done || rendering) return;
            done = true;
            Model.RenameTask(task, box.Text);
        };
        box.Loaded += (_, _) =>
        {
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        };
        return box;
    }

    // MARK: Dragging

    private sealed class Drag
    {
        public required TaskItem Task;
        public required Border Card;
        public required Point Start;
        public required Point Grab;
        public required Pointer Pointer;
        public FrameworkElement? Ghost;
        public Border? Placeholder;
        public string? TargetLane;
        public int Slot;
        public bool Lifted;
        public bool Landing;
    }

    private void Press(Border card, TaskItem task, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(card);
        if (!point.Properties.IsLeftButtonPressed || drag is not null || Model.RenamingTaskId == task.Id) return;
        drag = new Drag
        {
            Task = task,
            Card = card,
            Start = e.GetCurrentPoint(shell.Overlay).Position,
            Grab = point.Position,
            Pointer = e.Pointer,
        };
        card.CapturePointer(e.Pointer);
    }

    private void MoveDrag(PointerRoutedEventArgs e)
    {
        if (drag is null || drag.Landing) return;
        var position = e.GetCurrentPoint(shell.Overlay).Position;
        if (!drag.Lifted)
        {
            if (Math.Abs(position.X - drag.Start.X) < 4 && Math.Abs(position.Y - drag.Start.Y) < 4) return;
            Lift();
        }
        if (drag.Ghost is { } ghost)
        {
            Canvas.SetLeft(ghost, position.X - drag.Grab.X);
            Canvas.SetTop(ghost, position.Y - drag.Grab.Y);
        }
        AutoScroll(position);
        UpdateTarget(position);
    }

    private void Lift()
    {
        if (drag is null) return;
        drag.Lifted = true;
        Model.IsDragging = true;
        var ghost = Card(drag.Task, isGhost: true);
        ghost.Width = drag.Card.ActualWidth;
        ghost.IsHitTestVisible = false;
        ghost.Id("drag-ghost");
        shell.Overlay.Children.Add(ghost);
        drag.Ghost = ghost;
        // The real card waits in its slot as a dashed outline.
        drag.Card.Opacity = 0.35;
        drag.Placeholder = new Border
        {
            Height = Math.Max(drag.Card.ActualHeight, 44),
            CornerRadius = new CornerRadius(6),
            BorderBrush = Ui.Accent,
            BorderThickness = new Thickness(1.5),
            Background = Ui.Solid(Ui.Hex(Ui.ToHex(Ui.AccentColor), 0.08)),
            Tag = "placeholder",
        }.Id("drop-placeholder");
    }

    /// <summary>Which lane is under the pointer, and the slot among its other cards.</summary>
    private void UpdateTarget(Point position)
    {
        if (drag?.Placeholder is not { } placeholder) return;
        string? laneId = null;
        foreach (var (id, view) in laneViews)
        {
            var bounds = view.Column.TransformToVisual(shell.Overlay).TransformBounds(new Rect(0, 0, view.Column.ActualWidth, view.Column.ActualHeight));
            if (position.X >= bounds.Left && position.X <= bounds.Right) laneId = id;
        }
        if (laneId is null) return;
        var items = laneViews[laneId].Items;
        var slot = 0;
        foreach (var child in items.Children.OfType<Border>())
        {
            if (child.Tag is not string id || id == drag.Task.Id || id == "placeholder" || id == "empty") continue;
            var bounds = child.TransformToVisual(shell.Overlay).TransformBounds(new Rect(0, 0, child.ActualWidth, child.ActualHeight));
            if (position.Y > bounds.Top + bounds.Height / 2) slot++;
        }
        if (laneId == drag.TargetLane && slot == drag.Slot && placeholder.Parent is not null) return;
        drag.TargetLane = laneId;
        drag.Slot = slot;
        (placeholder.Parent as Panel)?.Children.Remove(placeholder);
        // Before the slot-th other card, or after the last one.
        var index = items.Children.Count;
        var seen = 0;
        for (var i = 0; i < items.Children.Count; i++)
        {
            var child = items.Children[i];
            if (child is TextBox) continue;
            if (child is Border { Tag: string id } && id != "empty")
            {
                if (id == drag.Task.Id) continue;
                if (seen == slot)
                {
                    index = i;
                    break;
                }
                seen++;
                continue;
            }
            index = i;
            break;
        }
        items.Children.Insert(Math.Min(index, items.Children.Count), placeholder);
        // In its own lane the original collapses, so the slot shows where it goes.
        drag.Card.Visibility = laneId == drag.Task.LaneId ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AutoScroll(Point position)
    {
        var bounds = scroll.TransformToVisual(shell.Overlay).TransformBounds(new Rect(0, 0, scroll.ActualWidth, scroll.ActualHeight));
        if (position.X < bounds.Left + EdgeZone) scroll.ChangeView(Math.Max(0, scroll.HorizontalOffset - EdgeStep), null, null, true);
        else if (position.X > bounds.Right - EdgeZone) scroll.ChangeView(scroll.HorizontalOffset + EdgeStep, null, null, true);
    }

    private void Release(PointerRoutedEventArgs e)
    {
        if (drag is null) return;
        drag.Card.ReleasePointerCapture(e.Pointer);
        if (!drag.Lifted)
        {
            drag = null;
            return;
        }
        Land();
    }

    private void CaptureLost()
    {
        if (drag is null || drag.Landing) return;
        if (!drag.Lifted)
        {
            drag = null;
            return;
        }
        Land();
    }

    /// <summary>The lifted card glides into its slot, then the move is saved and the board redraws.</summary>
    private void Land()
    {
        if (drag is not { Ghost: { } ghost } current) return;
        current.Landing = true;
        var target = current.Placeholder is { Parent: not null } slot
            ? slot.TransformToVisual(shell.Overlay).TransformPoint(new Point(0, 0))
            : current.Card.TransformToVisual(shell.Overlay).TransformPoint(new Point(0, 0));
        var from = new Point(Canvas.GetLeft(ghost), Canvas.GetTop(ghost));
        var clock = Stopwatch.StartNew();
        void Tick(object? sender, object e)
        {
            var t = Math.Min(1, clock.Elapsed.TotalSeconds / 0.17);
            var eased = Glide(t);
            Canvas.SetLeft(ghost, from.X + (target.X - from.X) * eased);
            Canvas.SetTop(ghost, from.Y + (target.Y - from.Y) * eased);
            if (t < 1) return;
            CompositionTarget.Rendering -= Tick;
            Finish(current);
        }
        CompositionTarget.Rendering += Tick;
    }

    private void Finish(Drag finished)
    {
        if (finished.Ghost is { } ghost) shell.Overlay.Children.Remove(ghost);
        drag = null;
        Model.IsDragging = false;
        if (finished.TargetLane is { } laneId && laneViews.TryGetValue(laneId, out var view))
        {
            var lane = view.Lane;
            var others = Model.TasksIn(lane).Where(task => task.Id != finished.Task.Id).ToList();
            // The slot counts visible cards; the store's index counts every card in the lane.
            var visible = Model.VisibleTasks(lane, Settings.Choice(SettingKey.DoneWindow, DoneWindow.Month).CutoffMillis())
                .Where(task => task.Id != finished.Task.Id).ToList();
            var index = finished.Slot >= visible.Count ? others.Count : others.FindIndex(task => task.Id == visible[finished.Slot].Id);
            var unchanged = lane.Id == finished.Task.LaneId && Model.TasksIn(lane).ToList().FindIndex(task => task.Id == finished.Task.Id) == index;
            if (!unchanged) Model.MoveTask(finished.Task.Id, lane, index);
        }
        Model.SelectedTaskId = finished.Task.Id;
        shell.RenderNow();
    }

    /// <summary>The landing curve, cubic Bézier (0.2, 0.9, 0.25, 1): it ends on time, without a spring's tail.</summary>
    private static double Glide(double t)
    {
        const double x1 = 0.2, y1 = 0.9, x2 = 0.25, y2 = 1;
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
}

/// <summary>Lays children out left to right and wraps to a new line: chips on cards and in the task panel.</summary>
public sealed class FlowPanel : Panel
{
    public double Spacing { get; set; } = 4;

    protected override Size MeasureOverride(Size availableSize)
    {
        double x = 0, y = 0, line = 0, widest = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > availableSize.Width)
            {
                y += line + Spacing;
                x = 0;
                line = 0;
            }
            x += size.Width + Spacing;
            line = Math.Max(line, size.Height);
            widest = Math.Max(widest, x - Spacing);
        }
        return new Size(double.IsInfinity(availableSize.Width) ? widest : Math.Min(widest, availableSize.Width), y + line);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0, y = 0, line = 0;
        foreach (var child in Children)
        {
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > finalSize.Width)
            {
                y += line + Spacing;
                x = 0;
                line = 0;
            }
            child.Arrange(new Rect(x, y, Math.Min(size.Width, finalSize.Width), size.Height));
            x += size.Width + Spacing;
            line = Math.Max(line, size.Height);
        }
        return finalSize;
    }
}
