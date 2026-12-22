using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Core.Tests;

public class RevertTests
{
    [Fact]
    public void EveryEntryThatOffersRevertCanBeReverted()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var web = model.Projects[0];
        model.Destination = Destination.Project(web.Id);
        var id = model.Tasks.First(task => task.LabelIds.Count == 1).Id;
        TaskItem Task() => temp.Store.Tasks(web.Id).First(task => task.Id == id);
        var store = temp.Store;

        store.UpdateTask(Task() with { Title = "New title" });
        store.UpdateTask(Task() with { Notes = "New notes" });
        store.UpdateTask(Task() with { Kind = TaskKind.Bug, Priority = Priority.High, DueDate = "2026-12-31" });
        store.UpdateTask(Task() with { ModuleId = store.Modules(web.Id).First(module => module.Id != Task().ModuleId).Id });
        store.SetTaskLabels(id, Array.Empty<string>());
        store.MoveTask(id, store.Lanes(web.Id).First(lane => lane.Id != Task().LaneId).Id, 0);
        store.CreateItemLink(id, LinkKind.Evidence, null, "https://example.com");
        store.ClaimTask(id, "claude");
        store.ReleaseTask(id);
        store.ArchiveTask(id);
        store.RestoreTask(id);

        var history = store.TaskHistory(id);
        foreach (var field in new[] { "title", "notes", "type", "priority", "due date", "module", "labels", "status", "archived", "restored" })
            Assert.Contains(history, change => change.Field == field && change.CanRestore);
        foreach (var change in history.Where(change => change.CanRestore)) store.RestoreChange($"t{change.Seq}");
        foreach (var field in new[] { "created", "agent", "links", "outside link", "number", "commit date" })
            Assert.False(new TaskChange { Seq = 1, Field = field }.CanRestore);
        foreach (var change in history.Where(change => !change.CanRestore))
            Assert.Throws<CoreException>(() => store.RestoreChange($"t{change.Seq}"));
    }
}
