using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Core.Tests;

public class DragProjectTests
{
    [Fact]
    public void MovingProjectPersistsOrderAndKeepsSelection()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var first = model.Projects.First();
        model.Destination = Destination.Project(first.Id);
        model.MoveProject(first.Id, model.Projects.Count - 1);
        Assert.Equal(first.Id, model.Destination.ProjectId);
        Assert.Equal(first.Id, temp.Store.Projects(false).Last().Id);
        model.MoveProject(first.Id, 0);
        Assert.Equal(first.Id, temp.Store.Projects(false).First().Id);
    }
}
