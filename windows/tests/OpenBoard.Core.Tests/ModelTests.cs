using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Core.Tests;

public class ModelTests
{
    [Theory]
    [InlineData("a", 1, 3)]
    [InlineData("b", 0, 1)]
    [InlineData("a", 0, 1)]
    [InlineData("x", 1, 2)]
    [InlineData("new", 2, 4)]
    public void SwimlaneSlotsRespectOtherRows(string id, int slot, int expected)
    {
        Assert.Equal(expected, AppModel.SwimlaneIndex(["first", "a", "x", "b", "last"], ["a", "b"], id, slot));
    }

    [Fact]
    public void ArchivedModuleKeepsItsTasksAndRestoresItsPin()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var task = model.Tasks.First(item => item.ModuleId is not null);
        model.Open(task);
        var module = model.ModuleOf(task)!;
        if (!model.IsPinned(PinKind.Module, module.Id, module.ProjectId)) model.PinItem(PinKind.Module, module.Id);
        model.ModuleFilter = module.Id;
        model.SetModuleArchived(module, true);
        Assert.Null(model.ModuleFilter);
        Assert.True(model.Modules.Single(m => m.Id == module.Id).Archived);
        Assert.Equal(module.Id, model.Tasks.Single(t => t.Id == task.Id).ModuleId);
        Assert.DoesNotContain(model.PinnedItems(module.ProjectId), p => p.Pin.ItemId == module.Id);
        model.SetModuleArchived(module, false);
        Assert.Contains(model.PinnedItems(module.ProjectId), p => p.Pin.ItemId == module.Id);
    }

    [Fact]
    public void AddsSubtasksOnlyWhenTheirParentExists()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var parent = model.Tasks.First();
        Assert.True(model.AddSubtask(parent, "  Write copy  "));
        var child = Assert.Single(model.SubtasksOf(parent));
        Assert.Equal("Write copy", child.Title);
        Assert.Equal(parent.Id, model.ParentOf(child)?.Id);
        var count = temp.Store.Tasks(parent.ProjectId).Count;
        Assert.False(model.AddSubtask(parent with { Id = "missing" }, "Orphan"));
        Assert.Equal(count, temp.Store.Tasks(parent.ProjectId).Count);
    }

    [Fact]
    public void OpensTheLastProjectOnLaunch()
    {
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var read = temp.Store.Projects(false)[1];
        settings.Set(SettingKey.LastProjectId, read.Id);
        Assert.Equal(read.Id, temp.Model(settings).Destination.ProjectId);
        settings.Set(SettingKey.LaunchPage, LaunchPage.Home);
        Assert.True(temp.Model(settings).Destination.IsHome);
    }

    [Fact]
    public void HomeLoadsEveryProjectsTasks()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Home;
        Assert.Equal(18, model.Tasks.Count);
        Assert.Empty(model.Lanes);
    }

    [Fact]
    public void OnlyOnePresentationIsOpen()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.IsSearching = true;
        model.BeginNewTask();
        Assert.False(model.IsSearching);
        Assert.NotNull(model.TaskDraft);
        model.IsManagingProjects = true;
        Assert.Null(model.TaskDraft);
        Assert.Equal(Presentation.ManageProjects, model.OpenPresentation);
        model.CloseAll();
        Assert.Null(model.OpenPresentation);
    }

    [Fact]
    public void FiltersNarrowTheBoard()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var web = model.Projects[0];
        model.Destination = Destination.Project(web.Id);
        var todo = model.BoardLanes.First(lane => lane.Status == TaskStatus.Todo);
        Assert.Equal(3, model.VisibleTasks(todo).Count);
        model.PriorityFilter = new() { Priority.Urgent };
        Assert.Single(model.VisibleTasks(todo));
        Assert.True(model.HasActiveFilters);
        model.ClearFilters();
        model.KindFilter = new() { TaskKind.Improvement };
        Assert.Equal("Compress hero images", model.VisibleTasks(todo).Single().Title);
        var bug = model.Labels.First(label => label.Name == "Bug");
        model.ShowWorkItems(label: bug);
        Assert.Single(model.VisibleTasks(todo));
        model.Destination = Destination.Home;
        Assert.False(model.HasActiveFilters);
    }

    [Fact]
    public void CreatesAndEditsWorkItemsFromDrafts()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        model.BeginNewTask();
        var draft = model.TaskDraft!;
        Assert.Equal(TaskStatus.Todo, model.Lanes.First(lane => lane.Id == draft.LaneId).Status);
        draft.Title = "Add a sitemap";
        draft.Priority = Priority.High;
        draft.LabelIds = new() { model.Labels[0].Id };
        Assert.True(model.Create(draft));
        var task = model.Tasks.Single(item => item.Title == "Add a sitemap");
        Assert.Equal(Priority.High, task.Priority);
        Assert.Single(task.LabelIds);

        var edit = TaskDraft.Editing(task);
        edit.Title = "  Add a sitemap.xml ";
        edit.LaneId = model.BoardLanes.First(lane => lane.Status == TaskStatus.Done).Id;
        Assert.True(model.Apply(edit));
        task = model.Tasks.Single(item => item.Id == task.Id);
        Assert.Equal("Add a sitemap.xml", task.Title);
        Assert.Equal(TaskStatus.Done, task.Status);
        edit.Title = " ";
        Assert.False(model.Apply(edit));
    }

    [Fact]
    public void LaneTaskRoutingOpensInlineOrFullSheetWithContext()
    {
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var model = temp.Model(settings);
        var web = model.Projects[0];
        model.Destination = Destination.Project(web.Id);
        var backlog = model.Lanes.First(lane => lane.Status == TaskStatus.Backlog);
        var todo = model.Lanes.First(lane => lane.Status == TaskStatus.Todo);
        var review = model.Lanes.First(lane => lane.Name == "Review");
        var done = model.Lanes.First(lane => lane.Status == TaskStatus.Done);
        var launch = model.Modules.First(module => module.Name == "Launch");

        model.BeginTaskFromLane(todo, openDetails: false);
        Assert.Equal(todo.Id, model.AddingTaskInLaneId);
        Assert.Null(model.TaskDraft);

        model.ModuleFilter = launch.Id;
        model.PriorityFilter = new() { Priority.Urgent };
        model.LabelFilter = new() { model.Labels[0].Id };
        model.BeginTaskFromLane(review, openDetails: true);
        Assert.Null(model.AddingTaskInLaneId);
        var firstDraft = model.TaskDraft!;
        Assert.Equal(web.Id, firstDraft.ProjectId);
        Assert.Equal(review.Id, firstDraft.LaneId);
        Assert.Equal(launch.Id, firstDraft.ModuleId);
        Assert.Equal(Priority.None, firstDraft.Priority);
        Assert.Empty(firstDraft.LabelIds);
        Assert.Equal(TaskKind.Task, firstDraft.Kind);

        model.BeginTaskFromLane(review, openDetails: true);
        Assert.Same(firstDraft, model.TaskDraft);

        var countBeforeCancel = model.Tasks.Count;
        model.TaskDraft = null;
        Assert.Equal(countBeforeCancel, model.Tasks.Count);

        model.ModuleFilter = "missing-module-id";
        model.BeginTaskFromLane(backlog, openDetails: true);
        Assert.Equal(backlog.Id, model.TaskDraft!.LaneId);
        Assert.Null(model.TaskDraft.ModuleId);

        model.ModuleFilter = null;
        model.BeginTaskFromLane(done, openDetails: true);
        var doneDraft = model.TaskDraft!;
        Assert.Equal(done.Id, doneDraft.LaneId);
        Assert.Null(doneDraft.ModuleId);
        doneDraft.Title = "Created at bottom";
        Assert.True(model.Create(doneDraft));
        Assert.Equal(countBeforeCancel + 1, model.Tasks.Count);
        Assert.Equal("Created at bottom", model.TasksIn(done)[^1].Title);

        settings.Set(SettingKey.NewTaskPosition, NewTaskPosition.Top);
        model.TaskDraft = null;
        model.BeginTaskFromLane(done, openDetails: true);
        var topDraft = model.TaskDraft!;
        topDraft.Title = "Created at top";
        Assert.True(model.Create(topDraft));
        Assert.Equal("Created at top", model.TasksIn(done)[0].Title);

        var staleLane = todo with { Id = "deleted-lane-id" };
        model.BeginNewTask(staleLane);
        Assert.Equal(todo.Id, model.TaskDraft!.LaneId);
    }

    [Fact]
    public void NewTasksGoWhereTheSettingSays()
    {
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var model = temp.Model(settings);
        model.Destination = Destination.Project(model.Projects[0].Id);
        var todo = model.BoardLanes.First(lane => lane.Status == TaskStatus.Todo);
        model.AddTask("Last", todo);
        Assert.Equal("Last", model.TasksIn(todo)[^1].Title);
        settings.Set(SettingKey.NewTaskPosition, NewTaskPosition.Top);
        model.AddTask("First", todo);
        Assert.Equal("First", model.TasksIn(todo)[0].Title);
    }

    [Fact]
    public void MovesTasksBetweenLanes()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var task = model.Tasks.First(item => item.Title == "Compress hero images");
        Assert.True(model.CanMoveTask(task, 1));
        model.MoveTaskByLanes(task, 1);
        Assert.Equal(TaskStatus.Doing, model.Tasks.First(item => item.Id == task.Id).Status);
        var review = model.Lanes.First(lane => lane.Name == "Review");
        model.MoveTask(task.Id, review, 0);
        Assert.Equal(review.Id, model.TasksIn(review)[0].LaneId);
        Assert.Equal(task.Id, model.TasksIn(review)[0].Id);
    }

    [Fact]
    public void LocalTaskPatchesMatchStoreAfterReload()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var todo = model.BoardLanes.First(lane => lane.Status == TaskStatus.Todo);
        var done = model.BoardLanes.First(lane => lane.Status == TaskStatus.Done);
        var bug = model.Labels.First(label => label.Name == "Bug");

        Assert.True(model.AddTask("Blocker", todo));
        Assert.True(model.AddTask("Dependent", todo));
        var blocker = model.TasksIn(todo).Single(t => t.Title == "Blocker");
        var dependent = model.TasksIn(todo).Single(t => t.Title == "Dependent");
        Assert.True(model.CreateItemLink(blocker.Id, LinkKind.Blocks, dependent.Id, null));
        Assert.True(model.IsBlocked(dependent.Id));

        model.ToggleLabel(bug, dependent);
        Assert.Contains(bug.Id, model.Tasks.Single(t => t.Id == dependent.Id).LabelIds);

        model.MoveTask(blocker.Id, done, 0);
        Assert.False(model.IsBlocked(dependent.Id));
        var beforeReloadOrder = model.TasksIn(done).Select(t => t.Id).ToList();
        model.ReloadTasks();
        Assert.Equal(beforeReloadOrder, model.TasksIn(done).Select(t => t.Id).ToList());
    }

    [Fact]
    public void DeletingALaneMovesItsTasksLeft()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var review = model.Lanes.First(lane => lane.Name == "Review");
        var receiving = model.LaneReceivingTasks(review)!;
        Assert.Equal(TaskStatus.Doing, receiving.Status);
        model.DeleteLane(review);
        Assert.DoesNotContain(model.Lanes, lane => lane.Id == review.Id);
        Assert.Contains(model.TasksIn(receiving), task => task.Title == "Contact page copy");
    }

    [Fact]
    public void ArchiveRestoreAndDelete()
    {
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var model = temp.Model(settings);
        var web = model.Projects[0];
        model.Destination = Destination.Project(web.Id);
        var contact = model.Tasks.First(task => task.Title == "Contact page copy");
        model.SelectedTaskId = contact.Id;
        model.ArchiveTask(contact);
        Assert.Null(model.SelectedTaskId);
        Assert.Single(model.ArchivedTasks(web.Id));
        Assert.False(model.IsPinned(PinKind.Task, contact.Id, web.Id));
        model.RestoreTask(contact);
        Assert.Contains(model.Tasks, task => task.Id == contact.Id);

        model.RequestDelete(contact);
        Assert.Equal(contact.Id, model.TaskPendingDeletion?.Id);
        settings.Set(SettingKey.ConfirmDeletes, false);
        model.RequestDelete(contact);
        Assert.DoesNotContain(model.Tasks, task => task.Id == contact.Id);
    }

    [Fact]
    public void NewProjectDraftSavesOnlyOnCreate()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.BeginNewProject();
        Assert.NotNull(model.ProjectDraft);
        model.EditDraft(draft => draft with { Name = "Garden" });
        Assert.Equal("GAR", model.DraftKey);
        Assert.Equal(3, temp.Store.Projects(false).Count);
        model.CancelNewProject();
        Assert.Null(model.ProjectDraft);

        model.BeginNewProject();
        model.EditDraft(draft => draft with { Name = "Garden", Key = "gdn", ThemeColors = new() { "#46A758" } });
        model.DraftKeyEdited = true;
        Assert.True(model.CreateDraftProject());
        Assert.Null(model.ProjectDraft);
        var garden = model.SelectedProject!;
        Assert.Equal("GDN", garden.Key);
        Assert.Equal(new[] { "#46A758" }, garden.ThemeColors);
        Assert.Equal(ProjectTab.Overview, model.ProjectTab);
    }

    [Fact]
    public void PinsResolveToTheirItems()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var web = model.Projects[0];
        var items = model.PinnedItems(web.Id);
        Assert.Equal("Contact page copy", items[0].Task?.Title);
        Assert.Equal("Launch", items[1].Module?.Name);
        model.MovePin(items[1].Pin.Id, 0);
        Assert.Equal("Launch", model.PinnedItems(web.Id)[0].Module?.Name);
    }

    [Fact]
    public void PicksUpOutsideChanges()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        Assert.False(model.PollOutsideChanges());
        using (var agent = ProjectStore.Open(temp.Path))
        {
            agent.CreateTask(model.Lanes[1].Id, "Written by an agent", false);
        }
        model.IsDragging = true;
        Assert.False(model.PollOutsideChanges());
        model.IsDragging = false;
        Assert.True(model.PollOutsideChanges());
        Assert.Contains(model.Tasks, task => task.Title == "Written by an agent");
    }

    [Fact]
    public void ErrorsShowAsMessages()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var web = model.Projects[0];
        Assert.False(model.UpdateProject(web with { Key = "READ" }));
        Assert.False(string.IsNullOrEmpty(model.ErrorMessage));
    }

    [Fact]
    public void PaletteCommandsMatchWordPrefixes()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        Assert.Contains(PaletteCommand.Matching(model, "new work"), command => command.Id == "new-task");
        Assert.Contains(PaletteCommand.Matching(model, "swi read"), command => command.Title == "Switch to Reading List");
        Assert.Empty(PaletteCommand.Matching(model, "ork"));
        model.SelectedTaskId = model.Tasks[0].Id;
        var done = PaletteCommand.Available(model).Single(command => command.Id == "task-done");
        done.Run(model);
        Assert.Equal(TaskStatus.Done, model.Tasks.First(task => task.Id == model.SelectedTaskId || task.Title == "Dark mode for the blog").Status);
        PaletteCommand.Available(model).Single(command => command.Id == "tab-Modules").Run(model);
        Assert.Equal(ProjectTab.Modules, model.ProjectTab);
    }

    [Fact]
    public void SwitchingProjectsKeepsBoardLayoutAndBacklogColumn()
    {
        using var temp = new TempStore(seeded: true);
        var settingsPath = Path.Combine(temp.Folder, "settings.json");
        var settings = AppSettings.Load(settingsPath);
        var model = temp.Model(settings);
        var school = model.Projects[0];
        var main = model.Projects[1];

        model.Destination = Destination.Project(school.Id);
        Assert.Equal(school.Id, model.Settings.BoardProjectId);
        model.Settings.Set(SettingKey.WorkLayout, WorkLayout.List);
        model.Settings.Set(SettingKey.ShowBacklogColumn, false);

        model.Destination = Destination.Project(main.Id);
        Assert.Equal(main.Id, model.Settings.BoardProjectId);
        Assert.Equal(WorkLayout.Kanban, model.Settings.Choice(SettingKey.WorkLayout, WorkLayout.List));
        Assert.True(model.Settings.Bool(SettingKey.ShowBacklogColumn));
        model.Settings.Set(SettingKey.WorkLayout, WorkLayout.Kanban);
        model.Settings.Set(SettingKey.ShowBacklogColumn, true);

        model.Destination = Destination.Project(school.Id);
        Assert.Equal(WorkLayout.List, model.Settings.Choice(SettingKey.WorkLayout, WorkLayout.Kanban));
        Assert.False(model.Settings.Bool(SettingKey.ShowBacklogColumn));

        PaletteCommand.Available(model).Single(command => command.Id == "layout-kanban").Run(model);
        Assert.Equal(WorkLayout.Kanban, model.Settings.Choice(SettingKey.WorkLayout, WorkLayout.List));
        model.Destination = Destination.Project(main.Id);
        Assert.Equal(WorkLayout.Kanban, model.Settings.Choice(SettingKey.WorkLayout, WorkLayout.List));
        model.Destination = Destination.Project(school.Id);
        Assert.Equal(WorkLayout.Kanban, model.Settings.Choice(SettingKey.WorkLayout, WorkLayout.List));

        var reloaded = AppSettings.Load(settingsPath);
        var again = temp.Model(reloaded);
        again.Destination = Destination.Project(school.Id);
        Assert.Equal(WorkLayout.Kanban, again.Settings.Choice(SettingKey.WorkLayout, WorkLayout.List));
        Assert.False(again.Settings.Bool(SettingKey.ShowBacklogColumn));
        again.Destination = Destination.Project(main.Id);
        Assert.Equal(WorkLayout.Kanban, again.Settings.Choice(SettingKey.WorkLayout, WorkLayout.List));
        Assert.True(again.Settings.Bool(SettingKey.ShowBacklogColumn));
    }

    [Fact]
    public void BackupsKeepTheNewestFourteen()
    {
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var model = temp.Model(settings);
        var start = new DateTime(2026, 1, 1, 9, 0, 0);
        try
        {
            for (var day = 0; day < 16; day++)
            {
                Day.Now = () => start.AddDays(day);
                Assert.True(Backups.RunIfDue(model));
                Assert.False(Backups.RunIfDue(model));
            }
            var files = Directory.GetFiles(Backups.Folder(temp.Path), "*.json");
            Assert.Equal(Backups.Kept, files.Length);
            Assert.Contains(files, file => file.EndsWith("OpenBoard 2026-01-16T09-00-00.json"));
            settings.Set(SettingKey.AutomaticBackups, false);
            Day.Now = () => start.AddDays(40);
            Assert.False(Backups.RunIfDue(model));
        }
        finally
        {
            Day.Now = () => DateTime.Now;
        }
    }

    [Fact]
    public async Task BackgroundBackupWritesFileAndRespectsSchedule()
    {
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var now = new DateTime(2026, 2, 1, 10, 0, 0);
        try
        {
            Day.Now = () => now;
            string? error = null;
            Assert.True(await Backups.RunIfDueAsync(temp.Path, settings, msg => error = msg));
            Assert.Null(error);
            Assert.Single(Directory.GetFiles(Backups.Folder(temp.Path), "*.json"));
            Assert.False(await Backups.RunIfDueAsync(temp.Path, settings, msg => error = msg));
        }
        finally
        {
            Day.Now = () => DateTime.Now;
        }
    }

    [Fact]
    public void SaveAndApplyKeepOutsideEditsToUnchangedFields()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var web = model.Projects[0];
        model.Destination = Destination.Project(web.Id);
        var task = model.Tasks[0];
        var otherLane = model.Lanes.First(lane => lane.Id != task.LaneId);
        var extraLabel = model.Labels.First(label => !task.LabelIds.Contains(label.Id));

        // Open sheet before an agent updates priority, labels, and lane directly in SQLite.
        model.OpenInSheet(task);
        var draft = model.TaskDraft!;
        draft.Title = "Updated in sheet";

        using (var agent = ProjectStore.Open(temp.Path))
        {
            agent.UpdateTask(task with { Priority = Priority.Urgent });
            agent.SetTaskLabels(task.Id, task.LabelIds.Append(extraLabel.Id));
            agent.MoveTask(task.Id, otherLane.Id, 0);
        }

        Assert.True(model.Apply(draft));
        var afterSheet = model.Tasks.First(item => item.Id == task.Id);
        Assert.Equal("Updated in sheet", afterSheet.Title);
        Assert.Equal(Priority.Urgent, afterSheet.Priority);
        Assert.Contains(extraLabel.Id, afterSheet.LabelIds);
        Assert.Equal(otherLane.Id, afterSheet.LaneId);

        // Stale RenameTask also preserves a concurrent priority change from outside.
        using (var agent = ProjectStore.Open(temp.Path))
        {
            agent.UpdateTask(afterSheet with { Priority = Priority.Low });
        }

        model.RenameTask(afterSheet, "Renamed on board");
        var afterRename = model.Tasks.First(item => item.Id == task.Id);
        Assert.Equal("Renamed on board", afterRename.Title);
        Assert.Equal(Priority.Low, afterRename.Priority);
    }

    [Fact]
    public void RestoreChangeRevertsAHistoryEntry()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var web = model.Projects[0];
        model.Destination = Destination.Project(web.Id);
        var task = model.Tasks[0];

        model.SetPriority(Priority.High, task);
        var afterHigh = model.Tasks.First(item => item.Id == task.Id);
        model.SetPriority(Priority.Urgent, afterHigh);
        Assert.Equal(Priority.Urgent, model.Tasks.First(item => item.Id == task.Id).Priority);

        var history = model.History(model.Tasks.First(item => item.Id == task.Id));
        var highEntry = history.First(change => change.Field == "priority" && change.NewValue == "High");
        Assert.True(highEntry.CanRestore);
        Assert.False((highEntry with { Field = "agent" }).CanRestore);
        Assert.False((highEntry with { Field = "links" }).CanRestore);

        model.RestoreChange(highEntry);
        Assert.Equal(Priority.High, model.Tasks.First(item => item.Id == task.Id).Priority);

        // Restoring the "created" entry is ignored cleanly without error.
        var created = history.First(change => change.Field == "created");
        model.RestoreChange(created);
        Assert.Equal(Priority.High, model.Tasks.First(item => item.Id == task.Id).Priority);
        Assert.Null(model.ErrorMessage);
    }

    [Fact]
    public void OnboardingClassifiesFreshVsExistingAndRoutesFlows()
    {
        var fresh = new Onboarding.LaunchProfile(StoreExistedBeforeOpen: false, SettingsExistedBeforeLoad: false, IsSeededTest: false);
        var existingStore = new Onboarding.LaunchProfile(StoreExistedBeforeOpen: true, SettingsExistedBeforeLoad: false, IsSeededTest: false);
        var existingSettings = new Onboarding.LaunchProfile(StoreExistedBeforeOpen: false, SettingsExistedBeforeLoad: true, IsSeededTest: false);
        var seeded = new Onboarding.LaunchProfile(StoreExistedBeforeOpen: false, SettingsExistedBeforeLoad: false, IsSeededTest: true);

        // Fresh empty profile shows welcome; cancel returns to welcome without persisting completion.
        using (var temp = new TempStore(seeded: false))
        {
            var settings = AppSettings.InMemory();
            var model = new AppModel(temp.Store, temp.Path, settings, fresh, supportsDefaultGrain: true);
            Assert.True(model.IsShowingWelcome);
            Assert.Equal(0, settings.Double(SettingKey.OnboardingVersion));

            model.StartProjectFromWelcome();
            Assert.False(model.IsShowingWelcome);
            Assert.NotNull(model.ProjectDraft);
            Assert.Equal(Onboarding.DefaultProjectGrain, model.ProjectDraft!.ThemeGrain);

            model.CancelNewProject();
            Assert.True(model.IsShowingWelcome);
            Assert.Null(model.ProjectDraft);
            Assert.Empty(temp.Store.Projects(true));
            Assert.Equal(0, settings.Double(SettingKey.OnboardingVersion));

            // Create from welcome lands directly on the Board and persists onboarding completion.
            model.StartProjectFromWelcome();
            model.DraftKeyEdited = true;
            model.EditDraft(draft => draft with { Name = "First Space", Key = "1" });
            Assert.NotNull(model.DraftKeyError);
            model.EditDraft(draft => draft with { Key = "A!" });
            Assert.NotNull(model.DraftKeyError);
            model.EditDraft(draft => draft with { Key = "SPACE" });
            Assert.Null(model.DraftKeyError);
            Assert.True(model.CreateDraftProject());
            Assert.False(model.IsShowingWelcome);
            Assert.Equal(ProjectTab.WorkItems, model.ProjectTab);
            Assert.Equal(Onboarding.CurrentVersion, settings.Double(SettingKey.OnboardingVersion));
            Assert.Equal(Onboarding.DefaultProjectGrain, model.SelectedProject!.ThemeGrain);
            Assert.Equal("SPACE", model.SelectedProject.Key);
            Assert.True(model.ShowFirstTaskAction);
            Assert.Empty(model.Tasks);
            temp.Store.CreateTask(model.Lanes[1].Id, "First task", false);
            model.ReloadTasks();
            Assert.False(model.ShowFirstTaskAction);
        }

        // Low-end system disables default grain on new project drafts.
        using (var temp = new TempStore(seeded: false))
        {
            var settings = AppSettings.InMemory();
            var model = new AppModel(temp.Store, temp.Path, settings, fresh, supportsDefaultGrain: false);
            model.StartProjectFromWelcome();
            Assert.Equal(0, model.ProjectDraft!.ThemeGrain);
            model.CancelNewProject();
            model.SkipWelcome();
            Assert.False(model.IsShowingWelcome);
            Assert.True(model.Destination.IsHome);
            Assert.Equal(Onboarding.CurrentVersion, settings.Double(SettingKey.OnboardingVersion));

            // Relaunch after skip does not show welcome again.
            var relaunched = new AppModel(temp.Store, temp.Path, settings, fresh, supportsDefaultGrain: false);
            Assert.False(relaunched.IsShowingWelcome);
        }

        // Existing store, existing settings, seeded tests, and archived-only stores never show welcome.
        using (var temp = new TempStore(seeded: false))
        {
            Assert.False(new AppModel(temp.Store, temp.Path, AppSettings.InMemory(), existingStore).IsShowingWelcome);
            Assert.False(new AppModel(temp.Store, temp.Path, AppSettings.InMemory(), existingSettings).IsShowingWelcome);
            Assert.False(new AppModel(temp.Store, temp.Path, AppSettings.InMemory(), seeded).IsShowingWelcome);

            var archived = temp.Store.CreateProject("Old Project");
            temp.Store.SetProjectArchived(archived.Id, true);
            Assert.False(new AppModel(temp.Store, temp.Path, AppSettings.InMemory(), fresh).IsShowingWelcome);
        }

        // Import failure keeps welcome recoverable; valid import completes onboarding and opens Board.
        string validExport;
        using (var src = new TempStore(seeded: true)) validExport = src.Store.ExportJson();
        using (var temp = new TempStore(seeded: false))
        {
            var settings = AppSettings.InMemory();
            var model = new AppModel(temp.Store, temp.Path, settings, fresh);
            Assert.True(model.IsShowingWelcome);
            Assert.Null(model.ImportJson("{not valid json", ImportMode.Merge));
            Assert.True(model.IsShowingWelcome);
            Assert.Equal(0, settings.Double(SettingKey.OnboardingVersion));

            var summary = model.ImportJson(validExport, ImportMode.Merge);
            Assert.NotNull(summary);
            Assert.False(model.IsShowingWelcome);
            Assert.Equal(ProjectTab.WorkItems, model.ProjectTab);
            Assert.Equal(Onboarding.CurrentVersion, settings.Double(SettingKey.OnboardingVersion));
        }
    }
}
