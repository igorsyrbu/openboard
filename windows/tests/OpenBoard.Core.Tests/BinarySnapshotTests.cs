using System.Text.Json.Nodes;
using OpenBoard.Core;
using Xunit;
using TaskStatus = OpenBoard.Core.TaskStatus;

namespace OpenBoard.Core.Tests;

public sealed class BinarySnapshotTests
{
    [Fact]
    public void BinarySnapshotsMatchJsonCallsAndOmitNotesUnlessSelected()
    {
        using var store = ProjectStore.Open(ProjectStore.InMemory);
        var p1 = store.CreateProject("Alpha");
        var p2 = store.CreateProject("Beta");
        var p1Lanes = store.Lanes(p1.Id);
        var p2Lanes = store.Lanes(p2.Id);
        var label = store.CreateLabel(p1.Id, "Perf", "orange");
        var module = store.CreateModule(p1.Id, "Wire", "Binary encoding");
        var archivedMod = store.CreateModule(p1.Id, "OldMod", "Archived");
        // Mark OldMod archived via export/import (matching a store archived by macOS or the CLI).
        var doc = JsonNode.Parse(store.ExportJson())!.AsObject();
        var modNode = doc["modules"]!.AsArray().Single(m => m!["id"]!.GetValue<string>() == archivedMod.Id)!.AsObject();
        modNode["archived"] = true;
        store.ImportJson(doc.ToJsonString(), ImportMode.Replace);

        var t1 = store.CreateTask(p1Lanes[1].Id, "First item", false);
        t1 = store.UpdateTask(t1 with
        {
            Notes = "Detailed markdown body #1",
            Priority = Priority.Urgent,
            Kind = TaskKind.Bug,
            DueDate = "2026-12-31",
            ModuleId = module.Id,
        });
        t1 = store.SetTaskLabels(t1.Id, new[] { label.Id });
        t1 = store.ClaimTask(t1.Id, "claude");

        var t2 = store.CreateTask(p1Lanes[1].Id, "Second item", false);
        t2 = store.UpdateTask(t2 with { Notes = "Detailed markdown body #2" });
        store.CreateItemLink(t1.Id, LinkKind.Blocks, t2.Id, null);
        store.PinItem(PinKind.Task, t1.Id);
        store.PinItem(PinKind.Module, module.Id);

        var t3 = store.CreateTask(p2Lanes[1].Id, "Beta item", false);
        t3 = store.UpdateTask(t3 with { Notes = "Beta notes" });

        // Workspace snapshot with p1 active and t1 selected hydrates ONLY t1's notes.
        var ws = store.WorkspaceSnapshot(p1.Id, t1.Id);
        Assert.Equal(p1.Id, ws.ActiveProjectId);
        Assert.Equal(2, ws.Projects.Count);
        Assert.Equal(2, ws.Pins.Count);
        Assert.Equal(p1Lanes.Count, ws.Lanes.Count);
        Assert.Single(ws.Labels);
        Assert.Equal(2, ws.Modules.Count);
        Assert.False(ws.Modules.Single(m => m.Id == module.Id).Archived);
        Assert.True(ws.Modules.Single(m => m.Id == archivedMod.Id).Archived);
        Assert.Equal(2, ws.Tasks.Count);
        Assert.Single(ws.BlockedTaskIds);
        Assert.Contains(t2.Id, ws.BlockedTaskIds);

        var wsT1 = ws.Tasks.Single(t => t.Id == t1.Id);
        var wsT2 = ws.Tasks.Single(t => t.Id == t2.Id);
        Assert.True(wsT1.Same(t1));
        Assert.Equal("", wsT2.Notes);
        Assert.True((wsT2 with { Notes = t2.Notes }).Same(t2));

        // Home snapshot returns summary tasks across all active projects.
        var home = store.HomeSnapshot();
        Assert.Equal(3, home.Tasks.Count);
        Assert.All(home.Tasks, t => Assert.Equal("", t.Notes));
        Assert.Contains(t2.Id, home.BlockedTaskIds);

        // Search via binary FFI still matches notes text, but returns summary tasks without notes.
        var search = store.Search("Detailed", 20);
        Assert.Equal(2, search.Tasks.Count);
        Assert.All(search.Tasks, t => Assert.Equal("", t.Notes));

        // AllPins matches per-project Pins.
        var allPins = store.AllPins();
        Assert.Equal(store.Pins(p1.Id).Select(p => p.Id), allPins.Select(p => p.Id));
    }

    [Fact]
    public void BinarySnapshotsPreserveParentId()
    {
        using var store = ProjectStore.Open(ProjectStore.InMemory);
        var project = store.CreateProject("Hierarchy");
        var lane = store.Lanes(project.Id)[1];
        var parent = store.CreateTask(lane.Id, "Parent item", false);
        var child = store.CreateTask(lane.Id, "Child item", false, parent.Id);
        Assert.Equal(parent.Id, child.ParentId);

        var ws = store.WorkspaceSnapshot(project.Id);
        Assert.Null(ws.Tasks.Single(t => t.Id == parent.Id).ParentId);
        Assert.Equal(parent.Id, ws.Tasks.Single(t => t.Id == child.Id).ParentId);

        var ps = store.ProjectSnapshot(project.Id);
        Assert.Equal(parent.Id, ps.Tasks.Single(t => t.Id == child.Id).ParentId);

        var home = store.HomeSnapshot();
        Assert.Equal(parent.Id, home.Tasks.Single(t => t.Id == child.Id).ParentId);

        var search = store.Search("Child", 10);
        Assert.Equal(parent.Id, search.Tasks.Single(t => t.Id == child.Id).ParentId);
    }

    [Fact]
    public void DirectDataVersionDetectsExternalCommits()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ob-dv-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var reader = ProjectStore.Open(path);
            var v0 = reader.DataVersion();
            Assert.True(v0 >= 0);

            using (var writer = ProjectStore.Open(path))
            {
                writer.CreateProject("External");
            }

            var v1 = reader.DataVersion();
            Assert.NotEqual(v0, v1);
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                if (File.Exists(path + suffix)) File.Delete(path + suffix);
            }
        }
    }

    [Fact]
    public void AppModelHydratesLazilyAndPreservesNotesOnSummaryEdits()
    {
        using var store = ProjectStore.Open(ProjectStore.InMemory);
        var project = store.CreateProject("Alpha");
        var lane = store.Lanes(project.Id)[1];
        var created = store.CreateTask(lane.Id, "Original title", false);
        const string expectedNotes = "## Full Notes\nMust not be erased by summary mutations.";
        store.UpdateTask(created with { Notes = expectedNotes });

        var settings = AppSettings.InMemory();
        settings.Set(SettingKey.LastProjectId, project.Id);
        var model = new AppModel(store, ProjectStore.InMemory, settings);

        // Initial board load carries summary task without notes.
        var summary = Assert.Single(model.Tasks);
        Assert.Equal("", summary.Notes);

        // Mutating priority & title directly on the non-hydrated summary task preserves SQLite notes.
        model.SetPriority(Priority.High, summary);
        Assert.Equal(expectedNotes, store.Task(created.Id)?.Notes);

        // Reload back to summary state, then test RenameTask on non-hydrated summary task.
        model.ReloadTasks();
        var summaryAgain = Assert.Single(model.Tasks);
        Assert.Equal("", summaryAgain.Notes);
        model.RenameTask(summaryAgain, "Renamed title");
        var afterRename = store.Task(created.Id);
        Assert.NotNull(afterRename);
        Assert.Equal("Renamed title", afterRename.Title);
        Assert.Equal(expectedNotes, afterRename.Notes);

        // Selecting the task hydrates full notes into AppModel.SelectedTask and lane caches.
        model.ReloadTasks();
        Assert.Equal("", Assert.Single(model.Tasks).Notes);
        model.SelectedTaskId = created.Id;
        Assert.Equal(expectedNotes, model.SelectedTask?.Notes);
        Assert.Equal(expectedNotes, Assert.Single(model.VisibleTasks(lane)).Notes);

        // OpenInSheet hydrates full notes even on a fresh summary reload.
        model.SelectedTaskId = null;
        model.ReloadTasks();
        var unhydrated = Assert.Single(model.Tasks);
        Assert.Equal("", unhydrated.Notes);
        model.OpenInSheet(unhydrated);
        Assert.Equal(expectedNotes, model.TaskDraft?.Notes);

        // FindTaskById works across projects and for archived tasks.
        var p2 = store.CreateProject("Beta");
        var otherTask = store.CreateTask(store.Lanes(p2.Id)[1].Id, "Other project", false);
        Assert.Equal("Other project", model.FindTaskById(otherTask.Id)?.Title);
        Assert.Null(model.FindTaskById("nonexistent-id"));

        // Selecting a task while on Home and calling ReloadTasks or Reload preserves its hydrated notes.
        model.Destination = Destination.Home;
        model.SelectedTaskId = created.Id;
        Assert.Equal(expectedNotes, model.SelectedTask?.Notes);
        model.ReloadTasks();
        Assert.Equal(expectedNotes, model.SelectedTask?.Notes);
        Assert.Equal(expectedNotes, Assert.Single(model.TasksFor(project.Id)).Notes);
        model.Reload();
        Assert.Equal(expectedNotes, model.SelectedTask?.Notes);
        Assert.Equal(expectedNotes, Assert.Single(model.TasksFor(project.Id)).Notes);
    }

    [Fact]
    public void WireDecoderRejectsMalformedPayloadsWithCoreException()
    {
        // Empty buffer
        Assert.Throws<CoreException>(() => WireDecoder.DecodePins(ReadOnlySpan<byte>.Empty));

        // Unsupported wire version
        Assert.Throws<CoreException>(() => WireDecoder.DecodePins(new byte[] { 99, 0, 0, 0 }));

        // Wire error status propagates kind and message
        var err = Assert.Throws<CoreException>(() =>
            WireDecoder.DecodePins(new byte[] { 1, 1, 1, 4, (byte)'g', (byte)'o', (byte)'n', (byte)'e' }));
        Assert.Equal(CoreErrorKind.NotFound, err.Kind);
        Assert.Equal("gone", err.Message);

        // Unterminated 11-byte varint overflow
        var overflow = new byte[] { 1, 0, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x01 };
        Assert.Throws<CoreException>(() => WireDecoder.DecodePins(overflow));

        // Invalid wire ID tag (2 instead of 0 or 1)
        Assert.Throws<CoreException>(() => WireDecoder.DecodePins(new byte[] { 1, 0, 1, 2 }));

        // Out-of-range string table index (table len = 0, pin references table[0])
        Assert.Throws<CoreException>(() =>
            WireDecoder.DecodePins(new byte[] { 1, 0, 0, 1, 0, 0, 1, (byte)'a', 0, 0, 1, (byte)'b', 0 }));
    }
}
