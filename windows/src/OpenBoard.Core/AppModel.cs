using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace OpenBoard.Core;

// The app's state and actions, free of any UI so it can be tested anywhere. A port of the macOS app's
// AppModel (AppModel.swift, AppModel+Projects.swift, AppModel+Tasks.swift, Pins.swift). Views read the
// properties and call the methods; property changes are announced through INotifyPropertyChanged, and
// `Reloaded` fires after the loaded data changes.

/// Where the content area is: Home, or a project's page.
public sealed record Destination(string? ProjectId)
{
    public static readonly Destination Home = new((string?)null);
    public static Destination Project(string id) => new(id);
    public bool IsHome => ProjectId is null;
}

public enum ProjectTab { Overview, WorkItems, Modules, Labels }

public static class ProjectTabs
{
    public static readonly ProjectTab[] All = { ProjectTab.Overview, ProjectTab.WorkItems, ProjectTab.Modules, ProjectTab.Labels };

    public static string Title(this ProjectTab tab) => tab switch
    {
        ProjectTab.Overview => "Overview",
        ProjectTab.WorkItems => "Board",
        ProjectTab.Modules => "Modules",
        _ => "Labels",
    };

    /// <summary>Segoe Fluent Icons glyph.</summary>
    public static string Glyph(this ProjectTab tab) => tab switch
    {
        ProjectTab.Overview => "",
        ProjectTab.WorkItems => "",
        ProjectTab.Modules => "",
        _ => "",
    };
}

/// <summary>
/// What the work item sheet edits: a new work item before it exists, or an existing one opened from the
/// task panel (<see cref="EditingTaskId"/>).
/// </summary>
public sealed record TaskDraft
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string ProjectId { get; set; } = "";
    public string LaneId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Notes { get; set; } = "";
    public TaskKind Kind { get; set; } = TaskKind.Task;
    public Priority Priority { get; set; } = Priority.None;
    public HashSet<string> LabelIds { get; set; } = new();
    public string? DueDate { get; set; }
    public string? ModuleId { get; set; }
    /// <summary>The work item being edited; null for a new one.</summary>
    public string? EditingTaskId { get; set; }

    public static TaskDraft Editing(TaskItem task) => new()
    {
        ProjectId = task.ProjectId, LaneId = task.LaneId, Title = task.Title, Notes = task.Notes, Kind = task.Kind,
        Priority = task.Priority, LabelIds = task.LabelIds.ToHashSet(), DueDate = task.DueDate, ModuleId = task.ModuleId,
        EditingTaskId = task.Id,
    };
}

/// <summary>A pin with the item it points at, for the sidebar's Pinned section.</summary>
public sealed record PinnedItem(Pin Pin, TaskItem? Task, Module? Module);

/// <summary>Things that open over the window. Only one is open at a time.</summary>
public enum Presentation
{
    Search, NewTask, ThemeEditor, IconEditor, ManageProjects, Archive, ProjectSettings,
    ProjectDeletion, LaneRename, LaneDeletion, TaskDeletion, ModuleEditor, NewModule, ProjectList,
}

/// <summary>
/// The sidebar's pager, which slides from one project's page to another. The app's is animated; tests
/// and the default use <see cref="InstantPager"/>, which lands at once.
/// </summary>
public interface IPager
{
    /// <summary>Slides to a project's page (or <see cref="AppModel.DraftId"/>) and lands on it.</summary>
    void Show(string id, AppModel model);
    /// <summary>Lands a slide that's under way at once.</summary>
    void FinishPending(AppModel model);
    /// <summary>Keeps the pages on <paramref name="id"/> while the model changes under them.</summary>
    void Hold(string? id);
    string? CurrentId(AppModel model);
}

public sealed class InstantPager : IPager
{
    private string? anchor;
    public void Show(string id, AppModel model)
    {
        anchor = null;
        model.LandPager(id);
    }
    public void FinishPending(AppModel model) { }
    public void Hold(string? id) => anchor = id;
    public string? CurrentId(AppModel model) => anchor ?? (model.ProjectDraft is not null ? AppModel.DraftId : model.SpaceId);
}

public sealed class AppModel : INotifyPropertyChanged
{
    /// <summary>The page after the last project: the New Project form.</summary>
    public const string DraftId = "new-project";

    public ProjectStore Store { get; }
    public string StorePath { get; }
    public AppSettings Settings { get; }
    public IPager Pager { get; set; } = new InstantPager();

    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>After projects, lanes, labels, modules, tasks, or pins were loaded again.</summary>
    public event Action? Reloaded;

    public IReadOnlyList<Project> Projects { get; private set; } = Array.Empty<Project>();
    /// <summary>Lanes of the selected project, backlog first.</summary>
    public IReadOnlyList<Lane> Lanes { get; private set; } = Array.Empty<Lane>();
    public IReadOnlyList<TaskLabel> Labels { get; private set; } = Array.Empty<TaskLabel>();
    public IReadOnlyList<Module> Modules { get; private set; } = Array.Empty<Module>();
    /// <summary>Tasks of the selected project, or of every active project on Home.</summary>
    public IReadOnlyList<TaskItem> Tasks { get; private set; } = Array.Empty<TaskItem>();
    private Dictionary<string, List<TaskItem>> tasksByLane = new();
    private Dictionary<string, List<Pin>> pinsByProject = new();
    /// <summary>The project the sidebar showed last, kept while Home is open.</summary>
    private string? lastSpaceId;
    private long seenDataVersion;

    public AppModel(ProjectStore store, string storePath, AppSettings settings)
    {
        Store = store;
        StorePath = storePath;
        Settings = settings;
        Projects = Attempt(() => store.Projects(false)) ?? new List<Project>();
        var last = settings.String(SettingKey.LastProjectId);
        lastSpaceId = last.Length > 0 ? last : null;
        if (settings.Choice(SettingKey.LaunchPage, LaunchPage.LastProject) == LaunchPage.LastProject
            && lastSpaceId is { } id && Projects.Any(project => project.Id == id))
        {
            destination = Destination.Project(id);
        }
        Reload();
        seenDataVersion = Attempt(() => store.DataVersion());
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    // MARK: Navigation

    private Destination destination = Destination.Home;
    public Destination Destination
    {
        get => destination;
        set
        {
            if (!Set(ref destination, value)) return;
            SelectedTaskId = null;
            AddingTaskInLaneId = null;
            ClearFilters();
            if (value.ProjectId is { } id)
            {
                Settings.Set(SettingKey.LastProjectId, id);
                lastSpaceId = id;
            }
            ReloadTasks();
        }
    }

    private ProjectTab projectTab = ProjectTab.WorkItems;
    public ProjectTab ProjectTab
    {
        get => projectTab;
        set
        {
            if (!Set(ref projectTab, value)) return;
            SelectedTaskId = null;
            AddingTaskInLaneId = null;
        }
    }

    private string? selectedTaskId;
    public string? SelectedTaskId
    {
        get => selectedTaskId;
        set
        {
            if (!Set(ref selectedTaskId, value)) return;
            if (RenamingTaskId is not null && RenamingTaskId != value) RenamingTaskId = null;
            Changed(nameof(SelectedTask));
            Changed(nameof(ShowsInspector));
        }
    }

    private string? renamingTaskId;
    /// <summary>The task whose title is being edited in place on its card or row.</summary>
    public string? RenamingTaskId { get => renamingTaskId; set => Set(ref renamingTaskId, value); }

    private string? addingTaskInLaneId;
    public string? AddingTaskInLaneId { get => addingTaskInLaneId; set => Set(ref addingTaskInLaneId, value); }

    private bool isDragging;
    /// <summary>A card is being dragged; outside changes wait until it lands.</summary>
    public bool IsDragging { get => isDragging; set => Set(ref isDragging, value); }

    private bool isSidebarVisible = true;
    public bool IsSidebarVisible { get => isSidebarVisible; set => Set(ref isSidebarVisible, value); }

    public void ToggleSidebar() => IsSidebarVisible = !IsSidebarVisible;

    /// <summary>The page frame setting (Ctrl+Alt+F).</summary>
    public bool ShowsPageFrame
    {
        get => Settings.Bool(SettingKey.PageFrame);
        set
        {
            Settings.Set(SettingKey.PageFrame, value);
            Changed(nameof(ShowsPageFrame));
        }
    }

    public Project? SelectedProject => destination.ProjectId is { } id ? Projects.FirstOrDefault(project => project.Id == id) : null;

    /// <summary>The project whose page the sidebar shows. Home keeps the last one.</summary>
    public string? SpaceId
    {
        get
        {
            if (destination.ProjectId is { } id) return id;
            if (lastSpaceId is { } last && Projects.Any(project => project.Id == last)) return last;
            return Projects.FirstOrDefault()?.Id;
        }
    }

    public Project? SpaceProject => SpaceId is { } id ? ProjectWithId(id) : null;

    /// <summary>The task panel shows beside the page while a work item is selected on the Board tab.</summary>
    public bool ShowsInspector => !destination.IsHome && projectTab == ProjectTab.WorkItems && SelectedTask is not null;

    public TaskItem? SelectedTask => selectedTaskId is null ? null : Tasks.FirstOrDefault(task => task.Id == selectedTaskId);

    public Lane? BacklogLane => Lanes.FirstOrDefault(lane => lane.Status == TaskStatus.Backlog);

    public List<Lane> BoardLanes => Lanes.Where(lane => lane.Status != TaskStatus.Backlog).ToList();

    public IReadOnlyList<TaskItem> TasksIn(Lane lane) =>
        tasksByLane.TryGetValue(lane.Id, out var tasks) ? tasks : Array.Empty<TaskItem>();

    /// <summary>The lane's tasks that pass the filters; Done lanes also hide tasks finished before the cutoff.</summary>
    public List<TaskItem> VisibleTasks(Lane lane, long? doneCutoff = null) =>
        TasksIn(lane).Where(task =>
        {
            if (!MatchesFilters(task)) return false;
            if (lane.Status != TaskStatus.Done || doneCutoff is not { } cutoff || task.CompletedAt is not { } completed) return true;
            return completed >= cutoff;
        }).ToList();

    public Project? ProjectOf(TaskItem task) => Projects.FirstOrDefault(project => project.Id == task.ProjectId);

    public Project? ProjectWithId(string id) => id == DraftId ? ProjectDraft : Projects.FirstOrDefault(project => project.Id == id);

    public string Identifier(TaskItem task) => $"{ProjectOf(task)?.Key ?? ""}-{task.Number}";

    public IReadOnlyList<Lane> LanesFor(string projectId) =>
        projectId == SelectedProject?.Id ? Lanes : Attempt(() => Store.Lanes(projectId)) ?? new List<Lane>();

    public IReadOnlyList<TaskLabel> LabelsFor(string projectId) =>
        projectId == SelectedProject?.Id ? Labels : Attempt(() => Store.Labels(projectId)) ?? new List<TaskLabel>();

    public IReadOnlyList<TaskItem> TasksFor(string projectId) =>
        projectId == SelectedProject?.Id ? Tasks : Attempt(() => Store.Tasks(projectId)) ?? new List<TaskItem>();

    public IReadOnlyList<Module> ModulesFor(string projectId) =>
        projectId == SelectedProject?.Id ? Modules : Attempt(() => Store.Modules(projectId)) ?? new List<Module>();

    public List<TaskLabel> LabelsOf(TaskItem task)
    {
        var available = LabelsFor(task.ProjectId);
        return task.LabelIds.Select(id => available.FirstOrDefault(label => label.Id == id)).OfType<TaskLabel>().ToList();
    }

    public Module? ModuleOf(TaskItem task) =>
        task.ModuleId is { } id ? ModulesFor(task.ProjectId).FirstOrDefault(module => module.Id == id) : null;

    public List<TaskItem> TasksWithLabel(TaskLabel label) => Tasks.Where(task => task.LabelIds.Contains(label.Id)).ToList();

    public List<TaskItem> TasksInModule(Module module) => Tasks.Where(task => task.ModuleId == module.Id).ToList();

    public List<TaskChange> History(TaskItem task)
    {
        try { return Store.TaskHistory(task.Id); }
        catch (CoreException) { return new List<TaskChange>(); }
    }

    // MARK: Pins

    public IReadOnlyList<Pin> PinsFor(string projectId) =>
        pinsByProject.TryGetValue(projectId, out var pins) ? pins : Array.Empty<Pin>();

    public void PinItem(PinKind kind, string itemId)
    {
        Attempt(() => Store.PinItem(kind, itemId));
        ReloadPins();
    }

    public void Unpin(PinKind kind, string itemId)
    {
        Attempt(() => Store.UnpinItem(kind, itemId));
        ReloadPins();
    }

    public void MovePin(string pinId, int index)
    {
        Attempt(() => Store.MovePin(pinId, Math.Max(0, index)));
        ReloadPins();
    }

    public bool IsPinned(PinKind kind, string itemId, string projectId) =>
        PinsFor(projectId).Any(pin => pin.Kind == kind && pin.ItemId == itemId);

    /// <summary>The project's pins with their items, in sidebar order. Pins whose item is gone are skipped.</summary>
    public List<PinnedItem> PinnedItems(string projectId)
    {
        var pins = PinsFor(projectId);
        if (pins.Count == 0) return new List<PinnedItem>();
        var tasks = pins.Any(pin => pin.Kind == PinKind.Task) ? TasksFor(projectId) : Array.Empty<TaskItem>();
        var modules = ModulesFor(projectId);
        var items = new List<PinnedItem>();
        foreach (var pin in pins)
        {
            if (pin.Kind == PinKind.Task && tasks.FirstOrDefault(task => task.Id == pin.ItemId) is { } task) items.Add(new PinnedItem(pin, task, null));
            if (pin.Kind == PinKind.Module && modules.FirstOrDefault(module => module.Id == pin.ItemId) is { } module) items.Add(new PinnedItem(pin, null, module));
        }
        return items;
    }

    /// <summary>Deleting a task or module drops its pin in the store, so this runs after every reload.</summary>
    public void ReloadPins()
    {
        var loaded = new Dictionary<string, List<Pin>>();
        foreach (var project in Projects)
        {
            List<Pin> pins;
            try { pins = Store.Pins(project.Id); }
            catch (CoreException) { pins = new List<Pin>(); }
            if (pins.Count > 0) loaded[project.Id] = pins;
        }
        pinsByProject = loaded;
        Reloaded?.Invoke();
    }

    // MARK: Loading

    public void Reload()
    {
        Projects = Attempt(() => Store.Projects(false)) ?? new List<Project>();
        Changed(nameof(Projects));
        ReloadPins();
        if (destination.ProjectId is { } id && Projects.All(project => project.Id != id))
        {
            Destination = Destination.Home;
        }
        ReloadTasks();
    }

    public void ReloadTasks()
    {
        if (destination.ProjectId is { } id)
        {
            Lanes = Attempt(() => Store.Lanes(id)) ?? new List<Lane>();
            Labels = Attempt(() => Store.Labels(id)) ?? new List<TaskLabel>();
            Modules = Attempt(() => Store.Modules(id)) ?? new List<Module>();
            Tasks = Attempt(() => Store.Tasks(id)) ?? new List<TaskItem>();
        }
        else
        {
            Lanes = Array.Empty<Lane>();
            Labels = Array.Empty<TaskLabel>();
            Modules = Array.Empty<Module>();
            Tasks = Projects.SelectMany(project => Attempt(() => Store.Tasks(project.Id)) ?? new List<TaskItem>()).ToList();
        }
        LabelFilter = LabelFilter.Where(id => Labels.Any(label => label.Id == id)).ToHashSet();
        if (ModuleFilter is { } module && Modules.All(item => item.Id != module)) ModuleFilter = null;
        tasksByLane = Tasks.GroupBy(task => task.LaneId).ToDictionary(group => group.Key, group => group.ToList());
        if (selectedTaskId is { } selected && Tasks.All(task => task.Id != selected)) SelectedTaskId = null;
        Changed(nameof(Tasks));
        Changed(nameof(SelectedTask));
        Changed(nameof(ShowsInspector));
        Reloaded?.Invoke();
    }

    /// <summary>
    /// The <c>openboard</c> command and agents write to the same store. The app calls this once a second:
    /// if another connection committed since the last look, reload, unless a card is being dragged, a
    /// title edited, or a project being set up; those pick the change up on the next tick.
    /// Returns whether it reloaded.
    /// </summary>
    public bool PollOutsideChanges()
    {
        long version;
        try { version = Store.DataVersion(); }
        catch (CoreException) { return false; }
        if (version == seenDataVersion) return false;
        if (IsDragging || RenamingTaskId is not null || ProjectDraft is not null) return false;
        seenDataVersion = version;
        Reload();
        return true;
    }

    /// <summary>Opens a task from anywhere (Home, search): its project's board, with the task in the panel.</summary>
    public void Open(TaskItem task)
    {
        Destination = Destination.Project(task.ProjectId);
        ProjectTab = ProjectTab.WorkItems;
        ClearFilters();
        SelectedTaskId = task.Id;
    }

    // MARK: Filters

    private HashSet<Priority> priorityFilter = new();
    public HashSet<Priority> PriorityFilter { get => priorityFilter; set { priorityFilter = value; FiltersChanged(); } }
    private HashSet<string> labelFilter = new();
    public HashSet<string> LabelFilter { get => labelFilter; set { labelFilter = value; FiltersChanged(); } }
    private HashSet<TaskKind> kindFilter = new();
    public HashSet<TaskKind> KindFilter { get => kindFilter; set { kindFilter = value; FiltersChanged(); } }
    private string? moduleFilter;
    public string? ModuleFilter { get => moduleFilter; set { moduleFilter = value; FiltersChanged(); } }

    private void FiltersChanged()
    {
        Changed(nameof(HasActiveFilters));
        Changed("Filters");
    }

    public bool HasActiveFilters => PriorityFilter.Count > 0 || LabelFilter.Count > 0 || KindFilter.Count > 0 || ModuleFilter is not null;

    public void ClearFilters()
    {
        priorityFilter = new();
        labelFilter = new();
        kindFilter = new();
        moduleFilter = null;
        FiltersChanged();
    }

    public bool MatchesFilters(TaskItem task)
    {
        if (PriorityFilter.Count > 0 && !PriorityFilter.Contains(task.Priority)) return false;
        if (LabelFilter.Count > 0 && !task.LabelIds.Any(LabelFilter.Contains)) return false;
        if (KindFilter.Count > 0 && !KindFilter.Contains(task.Kind)) return false;
        if (ModuleFilter is { } module && task.ModuleId != module) return false;
        return true;
    }

    /// <summary>Shows the work items of one module or label.</summary>
    public void ShowWorkItems(Module? module = null, TaskLabel? label = null)
    {
        ClearFilters();
        ModuleFilter = module?.Id;
        if (label is not null) LabelFilter = new HashSet<string> { label.Id };
        ProjectTab = ProjectTab.WorkItems;
    }

    // MARK: Search

    /// <summary>Projects, work items, and modules across every active project. See search.rs.</summary>
    public SearchResults SearchAll(string query) => Attempt(() => Store.Search(query, 40)) ?? new SearchResults();

    // MARK: Local updates

    /// <summary>Shows a changed project (a theme preview) without saving it.</summary>
    public void ReplaceLocally(Project project)
    {
        var list = Projects.ToList();
        var index = list.FindIndex(item => item.Id == project.Id);
        if (index < 0) return;
        list[index] = project;
        Projects = list;
        Changed(nameof(Projects));
    }

    private void ReplaceLocally(TaskItem task, int index)
    {
        var list = Tasks.ToList();
        list[index] = task;
        Tasks = list;
        tasksByLane = Tasks.GroupBy(item => item.LaneId).ToDictionary(group => group.Key, group => group.ToList());
        Changed(nameof(Tasks));
        Changed(nameof(SelectedTask));
        Reloaded?.Invoke();
    }

    // MARK: One thing open at a time

    private bool isSearching;
    public bool IsSearching
    {
        get => isSearching;
        set
        {
            if (!Set(ref isSearching, value)) return;
            if (value) Opened(Presentation.Search); else SearchQuery = "";
        }
    }

    private string searchQuery = "";
    public string SearchQuery { get => searchQuery; set => Set(ref searchQuery, value); }

    private TaskDraft? taskDraft;
    public TaskDraft? TaskDraft
    {
        get => taskDraft;
        set { if (Set(ref taskDraft, value) && value is not null) Opened(Presentation.NewTask); }
    }

    private Project? projectDraft;
    /// <summary>The project being set up on the sidebar's New Project page. Saved only by Create.</summary>
    public Project? ProjectDraft { get => projectDraft; set => Set(ref projectDraft, value); }

    /// <summary>Whether the key on the New Project page was typed rather than suggested from the name.</summary>
    public bool DraftKeyEdited { get; set; }

    private string? themeEditorProjectId;
    public string? ThemeEditorProjectId
    {
        get => themeEditorProjectId;
        set { if (Set(ref themeEditorProjectId, value) && value is not null) Opened(Presentation.ThemeEditor); }
    }

    private string? renamingProjectId;
    public string? RenamingProjectId { get => renamingProjectId; set => Set(ref renamingProjectId, value); }

    private string? iconEditorProjectId;
    public string? IconEditorProjectId
    {
        get => iconEditorProjectId;
        set { if (Set(ref iconEditorProjectId, value) && value is not null) Opened(Presentation.IconEditor); }
    }

    private bool isManagingProjects;
    public bool IsManagingProjects
    {
        get => isManagingProjects;
        set { if (Set(ref isManagingProjects, value) && value) Opened(Presentation.ManageProjects); }
    }

    private bool isShowingProjectList;
    public bool IsShowingProjectList
    {
        get => isShowingProjectList;
        set { if (Set(ref isShowingProjectList, value) && value) Opened(Presentation.ProjectList); }
    }

    private string? archiveProjectId;
    public string? ArchiveProjectId
    {
        get => archiveProjectId;
        set { if (Set(ref archiveProjectId, value) && value is not null) Opened(Presentation.Archive); }
    }

    private Project? projectBeingEdited;
    public Project? ProjectBeingEdited
    {
        get => projectBeingEdited;
        set { if (Set(ref projectBeingEdited, value) && value is not null) Opened(Presentation.ProjectSettings); }
    }

    private Project? projectPendingDeletion;
    public Project? ProjectPendingDeletion
    {
        get => projectPendingDeletion;
        set { if (Set(ref projectPendingDeletion, value) && value is not null) Opened(Presentation.ProjectDeletion); }
    }

    private Lane? laneBeingRenamed;
    public Lane? LaneBeingRenamed
    {
        get => laneBeingRenamed;
        set { if (Set(ref laneBeingRenamed, value) && value is not null) Opened(Presentation.LaneRename); }
    }

    private Lane? lanePendingDeletion;
    public Lane? LanePendingDeletion
    {
        get => lanePendingDeletion;
        set { if (Set(ref lanePendingDeletion, value) && value is not null) Opened(Presentation.LaneDeletion); }
    }

    private TaskItem? taskPendingDeletion;
    public TaskItem? TaskPendingDeletion
    {
        get => taskPendingDeletion;
        set { if (Set(ref taskPendingDeletion, value) && value is not null) Opened(Presentation.TaskDeletion); }
    }

    private Module? moduleBeingEdited;
    public Module? ModuleBeingEdited
    {
        get => moduleBeingEdited;
        set { if (Set(ref moduleBeingEdited, value) && value is not null) Opened(Presentation.ModuleEditor); }
    }

    private bool isCreatingModule;
    public bool IsCreatingModule
    {
        get => isCreatingModule;
        set { if (Set(ref isCreatingModule, value) && value) Opened(Presentation.NewModule); }
    }

    private string? errorMessage;
    public string? ErrorMessage { get => errorMessage; set => Set(ref errorMessage, value); }

    /// <summary>What is open over the window, if anything.</summary>
    public Presentation? OpenPresentation =>
        IsSearching ? Presentation.Search
        : TaskDraft is not null ? Presentation.NewTask
        : ThemeEditorProjectId is not null ? Presentation.ThemeEditor
        : IconEditorProjectId is not null ? Presentation.IconEditor
        : IsManagingProjects ? Presentation.ManageProjects
        : ArchiveProjectId is not null ? Presentation.Archive
        : ProjectBeingEdited is not null ? Presentation.ProjectSettings
        : ProjectPendingDeletion is not null ? Presentation.ProjectDeletion
        : LaneBeingRenamed is not null ? Presentation.LaneRename
        : LanePendingDeletion is not null ? Presentation.LaneDeletion
        : TaskPendingDeletion is not null ? Presentation.TaskDeletion
        : ModuleBeingEdited is not null ? Presentation.ModuleEditor
        : IsCreatingModule ? Presentation.NewModule
        : IsShowingProjectList ? Presentation.ProjectList
        : null;

    private bool isClosingPresentations;

    /// <summary>
    /// Closes everything open over the window except <paramref name="kept"/>, which just opened. (An
    /// error isn't closed: it reports something that already happened.)
    /// </summary>
    private void Opened(Presentation kept)
    {
        if (isClosingPresentations) return;
        isClosingPresentations = true;
        try
        {
            if (kept != Presentation.Search) IsSearching = false;
            if (kept != Presentation.NewTask) TaskDraft = null;
            if (kept != Presentation.ThemeEditor) ThemeEditorProjectId = null;
            if (kept != Presentation.IconEditor) IconEditorProjectId = null;
            if (kept != Presentation.ManageProjects) IsManagingProjects = false;
            if (kept != Presentation.Archive) ArchiveProjectId = null;
            if (kept != Presentation.ProjectSettings) ProjectBeingEdited = null;
            if (kept != Presentation.ProjectDeletion) ProjectPendingDeletion = null;
            if (kept != Presentation.LaneRename) LaneBeingRenamed = null;
            if (kept != Presentation.LaneDeletion) LanePendingDeletion = null;
            if (kept != Presentation.TaskDeletion) TaskPendingDeletion = null;
            if (kept != Presentation.ModuleEditor) ModuleBeingEdited = null;
            if (kept != Presentation.NewModule) IsCreatingModule = false;
            if (kept != Presentation.ProjectList) IsShowingProjectList = false;
        }
        finally
        {
            isClosingPresentations = false;
        }
        Changed(nameof(OpenPresentation));
    }

    /// <summary>Closes whatever is open over the window (Escape).</summary>
    public void CloseAll()
    {
        IsSearching = false;
        TaskDraft = null;
        ThemeEditorProjectId = null;
        IconEditorProjectId = null;
        IsManagingProjects = false;
        ArchiveProjectId = null;
        ProjectBeingEdited = null;
        ProjectPendingDeletion = null;
        LaneBeingRenamed = null;
        LanePendingDeletion = null;
        TaskPendingDeletion = null;
        ModuleBeingEdited = null;
        IsCreatingModule = false;
        IsShowingProjectList = false;
        Changed(nameof(OpenPresentation));
    }

    /// <summary>
    /// Runs a store call. A failure is shown to the user (<see cref="ErrorMessage"/>) and returns
    /// default, so callers only handle success.
    /// </summary>
    public T? Attempt<T>(Func<T> operation)
    {
        try
        {
            return operation();
        }
        catch (CoreException error)
        {
            ErrorMessage = error.UserMessage;
            return default;
        }
    }

    public bool Attempt(Action operation)
    {
        try
        {
            operation();
            return true;
        }
        catch (CoreException error)
        {
            ErrorMessage = error.UserMessage;
            return false;
        }
    }

    // MARK: Projects

    /// <summary>Slides the sidebar to the New Project page (Ctrl+Shift+N, the + button).</summary>
    public void BeginNewProject()
    {
        IsSidebarVisible = true;
        if (ProjectDraft is not null)
        {
            Pager.Show(DraftId, this);
            return;
        }
        Pager.FinishPending(this);
        Pager.Hold(Pager.CurrentId(this));
        StartProjectDraft();
        Pager.Show(DraftId, this);
    }

    private void StartProjectDraft()
    {
        ProjectDraft = new Project
        {
            Id = DraftId, Icon = "folder", Color = Palette.Tokens[Projects.Count % Palette.Tokens.Length],
            ThemeMode = ThemeMode.Auto, ThemeIntensity = 50,
        };
        DraftKeyEdited = false;
    }

    /// <summary>Called when a slide comes to rest on a page: opens that project, or the New Project form.</summary>
    public void LandPager(string id)
    {
        if (id == DraftId)
        {
            if (ProjectDraft is null) StartProjectDraft();
            return;
        }
        if (ProjectDraft is not null)
        {
            ProjectDraft = null;
            if (ThemeEditorProjectId == DraftId) ThemeEditorProjectId = null;
        }
        if (destination.ProjectId != id) Destination = Destination.Project(id);
    }

    /// <summary>Changes the draft (name, key, icon, theme) from the New Project form.</summary>
    public void EditDraft(Func<Project, Project> change)
    {
        if (ProjectDraft is { } draft) ProjectDraft = change(draft);
    }

    /// <summary>The key the New Project page will use: the typed one, or a free one made from the name.</summary>
    public string DraftKey
    {
        get
        {
            if (ProjectDraft is not { } draft) return "";
            if (DraftKeyEdited) return draft.Key.ToUpperInvariant();
            try { return Store.SuggestProjectKey(draft.Name); }
            catch (CoreException) { return ""; }
        }
    }

    public bool CreateDraftProject()
    {
        if (ProjectDraft is not { } draft) return false;
        var draftProject = new NewProject
        {
            Name = draft.Name, Key = DraftKeyEdited ? draft.Key : "", Icon = draft.Icon, Color = draft.Color,
            ThemeColors = draft.ThemeColors.ToList(), ThemeMode = draft.ThemeMode,
            ThemeIntensity = draft.ThemeIntensity, ThemeGrain = draft.ThemeGrain,
        };
        if (Attempt(() => Store.CreateProjectFrom(draftProject)) is not { } project) return false;
        ThemeEditorProjectId = null;
        Pager.FinishPending(this);
        Pager.Hold(null);
        ProjectDraft = null;
        Reload();
        Destination = Destination.Project(project.Id);
        ProjectTab = ProjectTab.Overview;
        return true;
    }

    /// <summary>Slides back to the project the sidebar showed before; the form closes without saving.</summary>
    public void CancelNewProject()
    {
        if (ProjectDraft is null) return;
        ThemeEditorProjectId = null;
        if (SpaceId is { } back) Pager.Show(back, this);
        else ProjectDraft = null;
    }

    public void RenameProject(Project project, string name)
    {
        Attempt(() => Store.RenameProject(project.Id, name));
        RenamingProjectId = null;
        Reload();
    }

    /// <summary>Returns false and shows the error when the store refuses, for example a key in use.</summary>
    public bool UpdateProject(Project project)
    {
        var saved = Attempt(() => Store.UpdateProject(project)) is not null;
        Reload();
        return saved;
    }

    /// <summary>Opens the theme editor, sliding to the project first if it isn't showing.</summary>
    public void EditTheme(Project project)
    {
        BringForward(project);
        ThemeEditorProjectId = project.Id;
    }

    /// <summary>Shows theme edits right away without saving them.</summary>
    public void PreviewTheme(Project project)
    {
        if (project.Id == DraftId && ProjectDraft is { } draft)
        {
            var themed = draft with
            {
                ThemeColors = project.ThemeColors.ToList(), ThemeMode = project.ThemeMode,
                ThemeIntensity = project.ThemeIntensity, ThemeGrain = project.ThemeGrain,
            };
            if (!themed.Same(draft)) ProjectDraft = themed;
            return;
        }
        ReplaceLocally(project);
    }

    /// <summary>Saves the previewed theme of a project.</summary>
    public void SaveTheme(string projectId)
    {
        if (projectId == DraftId || ProjectWithId(projectId) is not { } project) return;
        UpdateProject(project);
    }

    public void MoveProject(string projectId, int index)
    {
        if (Attempt(() => Store.MoveProject(projectId, Math.Max(0, index))) is not { } moved) return;
        Projects = moved;
        Changed(nameof(Projects));
        Reloaded?.Invoke();
    }

    /// <summary>Every project, archived ones last, for Manage Projects.</summary>
    public List<Project> AllProjects() => Attempt(() => Store.Projects(true)) ?? new List<Project>();

    public void RestoreProject(Project project)
    {
        Attempt(() => Store.SetProjectArchived(project.Id, false));
        Reload();
    }

    /// <summary>Slides the sidebar to the project if it isn't showing, for actions that open beside its page.</summary>
    public void BringForward(Project project)
    {
        IsSidebarVisible = true;
        if (ProjectDraft is not null || SpaceId != project.Id || destination.ProjectId != project.Id)
        {
            Pager.Show(project.Id, this);
        }
    }

    public void BeginRename(Project project)
    {
        BringForward(project);
        RenamingProjectId = project.Id;
    }

    public void ChangeIcon(Project project)
    {
        BringForward(project);
        IconEditorProjectId = project.Id;
    }

    public void NewModule(Project project)
    {
        BringForward(project);
        Destination = Destination.Project(project.Id);
        IsCreatingModule = true;
    }

    public void ShowProjectList()
    {
        IsSidebarVisible = true;
        IsShowingProjectList = true;
    }

    public string? ExportProjectJson(Project project) => Attempt(() => Store.ExportProjectJson(project.Id));

    public void ArchiveProject(Project project)
    {
        Attempt(() => Store.SetProjectArchived(project.Id, true));
        Reload();
    }

    public void DeleteProject(Project project)
    {
        Attempt(() => Store.DeleteProject(project.Id));
        Reload();
    }

    // MARK: Labels

    public void CreateLabel(string name, string color, Project project)
    {
        Attempt(() => Store.CreateLabel(project.Id, name, color));
        ReloadTasks();
    }

    public void UpdateLabel(TaskLabel label)
    {
        Attempt(() => Store.UpdateLabel(label));
        ReloadTasks();
    }

    public void DeleteLabel(TaskLabel label)
    {
        Attempt(() => Store.DeleteLabel(label.Id));
        ReloadTasks();
    }

    public void ToggleLabel(TaskLabel label, TaskItem task)
    {
        var ids = task.LabelIds.ToHashSet();
        if (!ids.Remove(label.Id)) ids.Add(label.Id);
        Attempt(() => Store.SetTaskLabels(task.Id, ids));
        ReloadTasks();
    }

    // MARK: Modules

    public bool SaveModule(Module module, bool isNew)
    {
        var saved = isNew
            ? Attempt(() => Store.CreateModule(module.ProjectId, module.Name, module.Description)) is not null
            : Attempt(() => Store.UpdateModule(module)) is not null;
        ReloadTasks();
        return saved;
    }

    public void DeleteModule(Module module)
    {
        Attempt(() => Store.DeleteModule(module.Id));
        ReloadTasks();
        ReloadPins();
    }

    // MARK: Lanes

    public void CreateLane(string name)
    {
        if (SelectedProject is not { } project) return;
        if (Attempt(() => Store.CreateLane(project.Id, name, TaskStatus.Doing)) is null) return;
        ReloadTasks();
    }

    public void RenameLane(Lane lane, string name)
    {
        Attempt(() => Store.RenameLane(lane.Id, name));
        ReloadTasks();
    }

    public void SetLaneStatus(TaskStatus status, Lane lane)
    {
        Attempt(() => Store.SetLaneStatus(lane.Id, status));
        ReloadTasks();
    }

    public bool CanMoveLane(Lane lane, int offset)
    {
        var board = BoardLanes;
        var index = board.FindIndex(item => item.Id == lane.Id);
        return index >= 0 && index + offset >= 0 && index + offset < board.Count;
    }

    public void MoveLane(Lane lane, int offset)
    {
        if (!CanMoveLane(lane, offset)) return;
        var index = BoardLanes.FindIndex(item => item.Id == lane.Id);
        Attempt(() => Store.MoveLane(lane.Id, index + offset));
        ReloadTasks();
    }

    /// <summary>Where a deleted lane's tasks go: the lane to its left, else its right, else the backlog.</summary>
    public Lane? LaneReceivingTasks(Lane lane)
    {
        var board = BoardLanes;
        var index = board.FindIndex(item => item.Id == lane.Id);
        if (index < 0) return null;
        if (index > 0) return board[index - 1];
        if (index + 1 < board.Count) return board[index + 1];
        return BacklogLane;
    }

    public void DeleteLane(Lane lane)
    {
        if (LaneReceivingTasks(lane) is not { } target) return;
        Attempt(() => Store.DeleteLane(lane.Id, target.Id));
        ReloadTasks();
    }

    // MARK: Tasks

    public bool NewTasksGoOnTop => Settings.Choice(SettingKey.NewTaskPosition, NewTaskPosition.Bottom) == NewTaskPosition.Top;

    /// <summary>
    /// Opens the New work item sheet for <paramref name="lane"/>, or the first To Do lane of the project
    /// on screen (from Home, the one whose page the sidebar shows).
    /// </summary>
    public void BeginNewTask(Lane? lane = null)
    {
        var projectId = lane?.ProjectId ?? SelectedProject?.Id ?? SpaceProject?.Id ?? Projects.FirstOrDefault()?.Id;
        if (projectId is null)
        {
            BeginNewProject();
            return;
        }
        var projectLanes = LanesFor(projectId);
        var target = lane ?? projectLanes.FirstOrDefault(item => item.Status == TaskStatus.Todo) ?? projectLanes.FirstOrDefault();
        if (target is null) return;
        var draft = new TaskDraft { ProjectId = projectId, LaneId = target.Id };
        if (projectId == SelectedProject?.Id) draft.ModuleId = ModuleFilter;
        TaskDraft = draft;
    }

    /// <summary>Creates the task described by the draft. Returns false and shows the error when refused.</summary>
    public bool Create(TaskDraft draft)
    {
        if (Attempt(() => Store.CreateTask(draft.LaneId, draft.Title, NewTasksGoOnTop)) is not { } task) return false;
        var edited = task with
        {
            Notes = draft.Notes, Kind = draft.Kind, Priority = draft.Priority, DueDate = draft.DueDate, ModuleId = draft.ModuleId,
        };
        Attempt(() => Store.UpdateTask(edited));
        if (draft.LabelIds.Count > 0) Attempt(() => Store.SetTaskLabels(task.Id, draft.LabelIds));
        ReloadTasks();
        return true;
    }

    /// <summary>Opens a work item in the large sheet, the one New work item uses.</summary>
    public void OpenInSheet(TaskItem task) => TaskDraft = TaskDraft.Editing(task);

    /// <summary>Saves the sheet's edits to the work item it opened. Returns false for an empty title.</summary>
    public bool Apply(TaskDraft draft)
    {
        if (draft.EditingTaskId is not { } id || Tasks.FirstOrDefault(item => item.Id == id) is not { } task) return false;
        var title = draft.Title.Trim();
        if (title.Length == 0) return false;
        Save(task with
        {
            Title = title, Notes = draft.Notes, Kind = draft.Kind, Priority = draft.Priority, DueDate = draft.DueDate,
            ModuleId = draft.ModuleId,
        });
        if (!task.LabelIds.ToHashSet().SetEquals(draft.LabelIds)) Attempt(() => Store.SetTaskLabels(id, draft.LabelIds));
        if (draft.LaneId != task.LaneId && LanesFor(task.ProjectId).FirstOrDefault(lane => lane.Id == draft.LaneId) is { } target)
        {
            MoveTask(id, target, 0);
        }
        ReloadTasks();
        return true;
    }

    public bool AddTask(string title, Lane lane)
    {
        if (Attempt(() => Store.CreateTask(lane.Id, title, NewTasksGoOnTop)) is not { } task) return false;
        if (ModuleFilter is { } module) Attempt(() => Store.UpdateTask(task with { ModuleId = module }));
        ReloadTasks();
        return true;
    }

    /// <summary><paramref name="index"/> counts the lane's tasks without the moved one.</summary>
    public void MoveTask(string taskId, Lane lane, int index)
    {
        Attempt(() => Store.MoveTask(taskId, lane.Id, Math.Max(index, 0)));
        ReloadTasks();
    }

    public bool CanMoveTask(TaskItem task, int offset)
    {
        var order = LanesFor(task.ProjectId).ToList();
        var index = order.FindIndex(lane => lane.Id == task.LaneId);
        return index >= 0 && index + offset >= 0 && index + offset < order.Count;
    }

    public void MoveTaskByLanes(TaskItem task, int offset)
    {
        var order = LanesFor(task.ProjectId).ToList();
        var index = order.FindIndex(lane => lane.Id == task.LaneId);
        if (index < 0 || index + offset < 0 || index + offset >= order.Count) return;
        MoveTask(task.Id, order[index + offset], 0);
    }

    public void SetTaskStatus(TaskStatus status, TaskItem task)
    {
        Attempt(() => Store.SetTaskStatus(task.Id, status));
        ReloadTasks();
    }

    public void SetPriority(Priority priority, TaskItem task) => Save(task with { Priority = priority });

    /// <summary>Saves a title edited in place. An empty title keeps the old one.</summary>
    public void RenameTask(TaskItem task, string title)
    {
        RenamingTaskId = null;
        var trimmed = title.Trim();
        if (trimmed.Length == 0 || trimmed == task.Title) return;
        Save(task with { Title = trimmed });
    }

    /// <summary>Selects the task, or starts renaming it when it is already selected (like a file name).</summary>
    public void ClickTitle(TaskItem task)
    {
        if (SelectedTaskId == task.Id) RenamingTaskId = task.Id;
        else SelectedTaskId = task.Id;
    }

    /// <summary>Saves edits from the task panel without reloading, so nothing reorders while someone types.</summary>
    public void Save(TaskItem task)
    {
        var list = Tasks.ToList();
        var index = list.FindIndex(item => item.Id == task.Id);
        if (index < 0 || list[index].Same(task) || task.Title.Trim().Length == 0) return;
        if (Attempt(() => Store.UpdateTask(task)) is not { } saved) return;
        ReplaceLocally(saved, index);
    }

    /// <summary>Deletes at once, or asks first when "Ask before deleting work items" is on.</summary>
    public void RequestDelete(TaskItem task)
    {
        if (Settings.Bool(SettingKey.ConfirmDeletes)) TaskPendingDeletion = task;
        else DeleteTask(task);
    }

    /// <summary>Hides the task from the board; it waits in the project's archive until restored.</summary>
    public void ArchiveTask(TaskItem task)
    {
        if (SelectedTaskId == task.Id) SelectedTaskId = null;
        Attempt(() => Store.ArchiveTask(task.Id));
        ReloadTasks();
        ReloadPins();
    }

    public void RestoreTask(TaskItem task)
    {
        Attempt(() => Store.RestoreTask(task.Id));
        ReloadTasks();
    }

    public List<TaskItem> ArchivedTasks(string projectId) => Attempt(() => Store.ArchivedTasks(projectId)) ?? new List<TaskItem>();

    public void DeleteTask(TaskItem task)
    {
        Attempt(() => Store.DeleteTask(task.Id));
        TaskPendingDeletion = null;
        ReloadTasks();
        ReloadPins();
    }

    // MARK: Export and import

    public string? ExportJson() => Attempt(() => Store.ExportJson());

    public ImportSummary? ImportJson(string json, ImportMode mode)
    {
        var summary = Attempt(() => Store.ImportJson(json, mode));
        Reload();
        return summary;
    }
}
