using System.ComponentModel;
using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using Windows.Graphics;

namespace OpenBoard.App;

/// <summary>
/// The window: Mica behind everything, a tall title bar with the app's menus and search, the sidebar on
/// the left and the page on a rounded content layer beside it (like Windows Settings), the task panel
/// on the right of the page. Views are rebuilt from the model when it changes, a frame at a time.
/// </summary>
public sealed class MainWindow : Window
{
    public AppModel Model { get; }
    public AppSettings Settings => Model.Settings;
    public Launch Launch { get; }

    public Grid Root { get; } = new();
    /// <summary>Above everything: the dragged card, the search palette.</summary>
    public Canvas Overlay { get; } = new() { IsHitTestVisible = true };
    public SidebarView Sidebar { get; }
    public ThemeBackdrop Backdrop { get; }

    private readonly MenuBar menuBar = new();
    private readonly Grid titleBar = new() { Height = 48 };
    private readonly Grid body = new();
    private readonly ColumnDefinition sidebarColumn = new();
    private readonly Border pageCard = new();
    private readonly Grid pageGrid = new();
    private readonly ContentControl pageHost = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly ColumnDefinition inspectorColumn = new() { Width = new GridLength(0) };
    private readonly TaskPanel taskPanel;
    private readonly HomeView home;
    private readonly ProjectView projectView;
    private readonly Presenter presenter;
    private readonly SearchPalette palette;
    private readonly Border edgePeek = new() { Width = 8, Background = Ui.Solid(Colors.Transparent), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ResizeGrip sidebarGrip = new();
    private readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer backups = new() { Interval = TimeSpan.FromHours(1) };
    private bool renderQueued;
    private bool isPeeking;
    private bool hadDraft;
    private SettingsWindow? settingsWindow;

    public MainWindow(AppModel model, Launch launch)
    {
        Model = model;
        Launch = launch;
        Title = "OpenBoard";
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        SystemBackdrop = new MicaBackdrop { Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.Base };
        AppIcon.Apply(this, Settings);
        RestoreBounds();

        Backdrop = new ThemeBackdrop(this);
        Sidebar = new SidebarView(this);
        model.Pager = Sidebar.Pager;
        taskPanel = new TaskPanel(this);
        home = new HomeView(this);
        projectView = new ProjectView(this);
        presenter = new Presenter(this);
        palette = new SearchPalette(this);

        BuildLayout();
        ApplyAppearance();
        Content = Root;

        model.PropertyChanged += OnModelChanged;
        model.Reloaded += Invalidate;
        Settings.Changed += OnSettingChanged;
        Root.ActualThemeChanged += (_, _) =>
        {
            Ui.IsDark = Root.ActualTheme == ElementTheme.Dark;
            UpdateCaptionButtons();
            RenderNow();
        };
        Root.Loaded += (_, _) =>
        {
            Ui.IsDark = Root.ActualTheme == ElementTheme.Dark;
            UpdateCaptionButtons();
            RenderNow();
        };
        poll.Tick += (_, _) => model.PollOutsideChanges();
        poll.Start();
        backups.Tick += (_, _) => Backups.RunIfDue(model);
        backups.Start();
        if (!launch.IsTest) Backups.RunIfDue(model);
        Closed += (_, _) =>
        {
            SaveBounds();
            poll.Stop();
            backups.Stop();
            settingsWindow?.Close();
        };
        AppWindow.Changed += (_, e) =>
        {
            if (e.DidSizeChange) KeepMinimumSize();
            if (e.DidSizeChange || e.DidPositionChange) SaveBoundsSoon();
            if (e.DidPresenterChange) Invalidate();
        };
    }

    // MARK: Layout

    private void BuildLayout()
    {
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Root.Children.Add(Backdrop.Element);
        Grid.SetRowSpan(Backdrop.Element, 2);

        // Title bar: icon and name, the menus, then search in the middle. The empty parts drag the window.
        var icon = new Image { Width = 16, Height = 16, Source = AppIcon.Source(Settings), Margin = new Thickness(16, 0, 10, 0) };
        var name = Ui.Caption("OpenBoard", Ui.TextPrimary);
        menuBar.Margin = new Thickness(6, 0, 0, 0);
        menuBar.VerticalAlignment = VerticalAlignment.Center;
        menuBar.Id("menu-bar");
        var search = palette.TitleBarButton();
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        titleBar.Background = Ui.Solid(Colors.Transparent);
        titleBar.Children.Add(icon);
        Grid.SetColumn(name, 1);
        titleBar.Children.Add(name);
        Grid.SetColumn(menuBar, 2);
        titleBar.Children.Add(menuBar);
        Grid.SetColumn(search, 3);
        search.HorizontalAlignment = HorizontalAlignment.Center;
        titleBar.Children.Add(search);
        Root.Children.Add(titleBar);
        SetTitleBar(titleBar);
        titleBar.SizeChanged += (_, _) => UpdateTitleBarRegions();
        menuBar.SizeChanged += (_, _) => UpdateTitleBarRegions();
        search.SizeChanged += (_, _) => UpdateTitleBarRegions();

        // Body: sidebar, grip, page.
        sidebarColumn.Width = new GridLength(SidebarWidth);
        body.ColumnDefinitions.Add(sidebarColumn);
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.Children.Add(Sidebar.Element);
        sidebarGrip.HorizontalAlignment = HorizontalAlignment.Right;
        sidebarGrip.Margin = new Thickness(0, 0, -4, 0);
        sidebarGrip.Resized += width =>
        {
            sidebarColumn.Width = new GridLength(Math.Clamp(width, OpenBoard.Core.Sidebar.MinWidth, OpenBoard.Core.Sidebar.MaxWidth));
        };
        sidebarGrip.Finished += () => Settings.Set(SettingKey.SidebarWidth, sidebarColumn.Width.Value);
        sidebarGrip.CurrentWidth = () => sidebarColumn.Width.Value;
        body.Children.Add(sidebarGrip);
        Canvas.SetZIndex(sidebarGrip, 5);

        pageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pageGrid.ColumnDefinitions.Add(inspectorColumn);
        pageGrid.Children.Add(pageHost);
        Grid.SetColumn(taskPanel.Element, 1);
        pageGrid.Children.Add(taskPanel.Element);
        pageCard.Child = pageGrid;
        pageCard.BorderThickness = new Thickness(1);
        Grid.SetColumn(pageCard, 1);
        body.Children.Add(pageCard);

        edgePeek.PointerEntered += (_, _) => Peek(true);
        Grid.SetColumnSpan(edgePeek, 2);
        body.Children.Add(edgePeek);

        Grid.SetRow(body, 1);
        Root.Children.Add(body);
        Grid.SetRowSpan(Overlay, 2);
        Root.Children.Add(Overlay);
        Commands.RegisterShortcuts(Root, this);
    }

    private double SidebarWidth => Math.Clamp(Settings.Double(SettingKey.SidebarWidth), OpenBoard.Core.Sidebar.MinWidth, OpenBoard.Core.Sidebar.MaxWidth);

    /// <summary>The menus and search take clicks; the rest of the title bar drags the window.</summary>
    private void UpdateTitleBarRegions()
    {
        if (Content?.XamlRoot is not { } xamlRoot) return;
        var scale = xamlRoot.RasterizationScale;
        RectInt32 Rect(FrameworkElement element)
        {
            var bounds = element.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
            return new RectInt32((int)(bounds.X * scale), (int)(bounds.Y * scale), (int)(bounds.Width * scale), (int)(bounds.Height * scale));
        }
        var source = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        source.SetRegionRects(NonClientRegionKind.Passthrough, new[] { Rect(menuBar), Rect(palette.TitleBarButton()) });
    }

    private void UpdateCaptionButtons()
    {
        var bar = AppWindow.TitleBar;
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = Ui.TextPrimaryColor;
        bar.ButtonHoverBackgroundColor = Ui.IsDark ? Ui.Argb(0x15, 0xFF, 0xFF, 0xFF) : Ui.Argb(0x0F, 0, 0, 0);
        bar.ButtonHoverForegroundColor = Ui.TextPrimaryColor;
        bar.ButtonPressedBackgroundColor = Ui.IsDark ? Ui.Argb(0x0B, 0xFF, 0xFF, 0xFF) : Ui.Argb(0x0A, 0, 0, 0);
        bar.ButtonInactiveForegroundColor = Ui.IsDark ? Ui.Argb(0x5D, 0xFF, 0xFF, 0xFF) : Ui.Argb(0x5C, 0, 0, 0);
    }

    // MARK: Rendering

    /// <summary>Schedules one render for the next frame, however many changes come in before it.</summary>
    public void Invalidate()
    {
        if (renderQueued) return;
        renderQueued = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, RenderNow);
    }

    public void RenderNow()
    {
        renderQueued = false;
        Commands.Fill(menuBar, this);
        Commands.RegisterShortcuts(Root, this);
        var showsFrame = Settings.Bool(SettingKey.PageFrame)
            && !(AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen
                 && Settings.Choice(SettingKey.PageFrameInFullScreen, FullScreenFrame.Keep) == FullScreenFrame.Hide);
        var frame = showsFrame ? Settings.Double(SettingKey.PageFrameWidth) : 0;
        var corner = showsFrame ? Settings.Double(SettingKey.PageCornerRadius) : 0;
        var sidebarShown = Model.IsSidebarVisible || isPeeking;
        sidebarColumn.Width = new GridLength(Model.IsSidebarVisible ? SidebarWidth : 0);
        Sidebar.Element.Visibility = sidebarShown ? Visibility.Visible : Visibility.Collapsed;
        sidebarGrip.Visibility = Model.IsSidebarVisible ? Visibility.Visible : Visibility.Collapsed;
        edgePeek.Visibility = !Model.IsSidebarVisible && Settings.Bool(SettingKey.SidebarAutoHides) ? Visibility.Visible : Visibility.Collapsed;
        if (isPeeking && !Model.IsSidebarVisible)
        {
            Grid.SetColumnSpan(Sidebar.Element, 2);
            Sidebar.Element.Width = SidebarWidth;
            Sidebar.Element.HorizontalAlignment = HorizontalAlignment.Left;
            Canvas.SetZIndex(Sidebar.Element, 10);
        }
        else
        {
            Grid.SetColumnSpan(Sidebar.Element, 1);
            Sidebar.Element.Width = double.NaN;
            Sidebar.Element.HorizontalAlignment = HorizontalAlignment.Stretch;
            Canvas.SetZIndex(Sidebar.Element, 0);
        }
        pageCard.Margin = new Thickness(Model.IsSidebarVisible ? 0 : frame, 0, frame, frame);
        pageCard.CornerRadius = new CornerRadius(corner);
        pageCard.Background = Ui.Layer;
        pageCard.BorderBrush = showsFrame ? Ui.CardStroke : Ui.Transparent;
        pageCard.BorderThickness = new Thickness(showsFrame ? 1 : 0);

        Backdrop.Render();
        Sidebar.Render();
        if (Model.Destination.IsHome || Model.SelectedProject is null)
        {
            if (!ReferenceEquals(pageHost.Content, home.Element)) pageHost.Content = home.Element;
            home.Render();
        }
        else
        {
            if (!ReferenceEquals(pageHost.Content, projectView.Element)) pageHost.Content = projectView.Element;
            projectView.Render();
        }
        inspectorColumn.Width = new GridLength(Model.ShowsInspector ? 330 : 0);
        taskPanel.Render();
        presenter.Sync();
        palette.Sync();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppModel.ErrorMessage):
                if (Model.ErrorMessage is { } message)
                {
                    Model.ErrorMessage = null;
                    LastError = message;
                    ShowError(message);
                }
                return;
            case nameof(AppModel.SearchQuery):
                return;
            case nameof(AppModel.ProjectDraft):
                // Typing in the New Project form changes the draft; only its start and end redraw.
                var hasDraft = Model.ProjectDraft is not null;
                if (hasDraft == hadDraft)
                {
                    Backdrop.Render();
                    NewProjectPage.Update(this);
                    return;
                }
                hadDraft = hasDraft;
                Invalidate();
                return;
            case nameof(AppModel.RenamingTaskId):
            case nameof(AppModel.RenamingProjectId):
                Invalidate();
                return;
            default:
                Invalidate();
                return;
        }
    }

    private void OnSettingChanged(string key)
    {
        if (key == SettingKey.Appearance)
        {
            ApplyAppearance();
            return;
        }
        if (key == SettingKey.Accent)
        {
            Accent.Apply(Application.Current.Resources, Settings);
            RebuildForTheme();
            return;
        }
        if (key is SettingKey.AppIcon or SettingKey.AppIconLook)
        {
            AppIcon.Apply(this, Settings);
            return;
        }
        if (key is SettingKey.LastProjectId or SettingKey.LastBackupAt or SettingKey.WindowBounds or SettingKey.SidebarWidth) return;
        Invalidate();
    }

    private void ApplyAppearance()
    {
        Root.RequestedTheme = Settings.Choice(SettingKey.Appearance, AppAppearance.System) switch
        {
            AppAppearance.Light => ElementTheme.Light,
            AppAppearance.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        if (settingsWindow?.Content is FrameworkElement settingsRoot) settingsRoot.RequestedTheme = Root.RequestedTheme;
    }

    /// <summary>Controls read the accent when created; a new accent rebuilds the views.</summary>
    private void RebuildForTheme()
    {
        var theme = Root.RequestedTheme;
        Root.RequestedTheme = theme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
        Root.RequestedTheme = theme;
        RenderNow();
    }

    // MARK: Sidebar

    /// <summary>While the sidebar is hidden, pointing at the left edge shows it over the page.</summary>
    private void Peek(bool show)
    {
        if (Model.IsSidebarVisible || isPeeking == show) return;
        isPeeking = show;
        if (show)
        {
            Sidebar.Element.PointerExited += EndPeek;
        }
        RenderNow();
    }

    private void EndPeek(object sender, PointerRoutedEventArgs e)
    {
        Sidebar.Element.PointerExited -= EndPeek;
        Peek(false);
    }

    // MARK: Things over the window

    /// <summary>The last error the store reported, for dialogs that show it inline.</summary>
    public string? LastError { get; set; }

    public void ShowError(string message) => presenter.ShowError(message);

    public void OpenSettings()
    {
        if (settingsWindow is null)
        {
            settingsWindow = new SettingsWindow(this);
            settingsWindow.Closed += (_, _) => settingsWindow = null;
        }
        settingsWindow.Activate();
    }

    public void ShowAbout() => _ = presenter.Alert("About OpenBoard",
        $"Version {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}\n\nA local project manager. Your data stays in\n{Model.StorePath}");

    public void ShowAgentGuide() => _ = presenter.Alert("Agents and the openboard command",
        "OpenBoard ships an openboard command next to the app. Agents read and change work items with it, or with its MCP server:\n\n" +
        "claude mcp add openboard -- openboard mcp\n\nTurn on Settings › General › “Add openboard to PATH” to use it from any terminal. " +
        "Every change shows in the app within a second, and each edit is kept in the work item's History.");

    public Task<bool> Confirm(string title, string message, string confirm, bool destructive = true) =>
        presenter.Confirm(title, message, confirm, destructive);

    public Task<ContentDialogResult> ShowDialog(ContentDialog dialog) => presenter.ShowDialog(dialog);

    public nint Handle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    // MARK: Window bounds

    /// <summary>The window doesn't get smaller than 800 × 560 (in view pixels).</summary>
    private void KeepMinimumSize()
    {
        if (AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Restored }) return;
        var scale = Content?.XamlRoot?.RasterizationScale ?? 1;
        var size = AppWindow.Size;
        var width = Math.Max(size.Width, (int)(800 * scale));
        var height = Math.Max(size.Height, (int)(560 * scale));
        if (width != size.Width || height != size.Height) AppWindow.Resize(new SizeInt32(width, height));
    }

    private DispatcherTimer? boundsTimer;

    private void SaveBoundsSoon()
    {
        boundsTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        boundsTimer.Stop();
        boundsTimer.Tick -= OnBoundsTimer;
        boundsTimer.Tick += OnBoundsTimer;
        boundsTimer.Start();
    }

    private void OnBoundsTimer(object? sender, object e)
    {
        boundsTimer?.Stop();
        SaveBounds();
    }

    private void SaveBounds()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized }) return;
        var position = AppWindow.Position;
        var size = AppWindow.Size;
        var maximized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
        Settings.Set(SettingKey.WindowBounds, string.Create(CultureInfo.InvariantCulture, $"{position.X},{position.Y},{size.Width},{size.Height},{(maximized ? 1 : 0)}"));
    }

    private void RestoreBounds()
    {
        var parts = Settings.String(SettingKey.WindowBounds).Split(',');
        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        if (parts.Length >= 4 && parts.Take(4).All(part => int.TryParse(part, out _)))
        {
            var values = parts.Take(4).Select(int.Parse).ToArray();
            var width = Math.Clamp(values[2], 800, Math.Max(800, display.Width));
            var height = Math.Clamp(values[3], 560, Math.Max(560, display.Height));
            var x = Math.Clamp(values[0], display.X - width + 100, display.X + display.Width - 100);
            var y = Math.Clamp(values[1], display.Y, display.Y + display.Height - 100);
            AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
            if (parts.Length >= 5 && parts[4] == "1" && AppWindow.Presenter is OverlappedPresenter overlapped) overlapped.Maximize();
        }
        else
        {
            var scale = (double)display.Height / 1000;
            var width = Math.Min(display.Width - 80, (int)(1320 * Math.Max(1, scale)));
            var height = Math.Min(display.Height - 80, (int)(840 * Math.Max(1, scale)));
            AppWindow.MoveAndResize(new RectInt32(display.X + (display.Width - width) / 2, display.Y + (display.Height - height) / 2, width, height));
        }
    }
}

/// <summary>A thin vertical grip that resizes the column to its left, with the resize pointer.</summary>
public sealed class ResizeGrip : Grid
{
    public event Action<double>? Resized;
    public event Action? Finished;
    public Func<double> CurrentWidth { get; set; } = () => 0;
    private double startX;
    private double startWidth;
    private bool dragging;

    public ResizeGrip()
    {
        Width = 8;
        Background = new SolidColorBrush(Colors.Transparent);
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        this.Id("sidebar-resize");
        PointerPressed += (_, e) =>
        {
            dragging = CapturePointer(e.Pointer);
            startX = e.GetCurrentPoint(null).Position.X;
            startWidth = CurrentWidth();
            e.Handled = true;
        };
        PointerMoved += (_, e) =>
        {
            if (!dragging) return;
            Resized?.Invoke(startWidth + e.GetCurrentPoint(null).Position.X - startX);
        };
        PointerReleased += (_, e) =>
        {
            if (!dragging) return;
            dragging = false;
            ReleasePointerCapture(e.Pointer);
            Finished?.Invoke();
        };
    }
}
