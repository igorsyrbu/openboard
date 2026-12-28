using System.Diagnostics;
using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Core.Tests;

public class ClaudeSessionTests
{
    private const string Command = @"C:\Program Files\OpenBoard\bin\openboard.exe";

    private static string PromptOf(string link)
    {
        var query = link[(link.IndexOf("?q=", StringComparison.Ordinal) + 3)..];
        var end = query.IndexOf("&folder=", StringComparison.Ordinal);
        return Uri.UnescapeDataString(end < 0 ? query : query[..end]);
    }

    [Fact]
    public void LinkCarriesThePromptAndTheFolder()
    {
        Assert.Equal("claude://code/new?q=Fix%20it%20%26%20ship", ClaudeSession.Link("Fix it & ship"));
        Assert.Equal("claude://code/new?q=Fix%20it", ClaudeSession.Link("Fix it", "  "));
        Assert.Equal("claude://code/new?q=Fix%20it&folder=D%3A%5Cprojects%5Cmy%20app",
            ClaudeSession.Link("Fix it", @"D:\projects\my app"));
    }

    [Fact]
    public void PromptNamesTheItemAndTheCommandToReadClaimAndFinishIt()
    {
        var prompt = ClaudeSession.Prompt("WEB-12", "Fix the header", Command);
        var lines = prompt.Split('\n');
        Assert.Equal("Work on OpenBoard work item WEB-12: Fix the header", lines[0]);
        Assert.Contains($"\"{Command}\" show WEB-12", lines);
        Assert.Contains(lines, line => line.Contains("claim WEB-12 --agent claude"));
        Assert.Contains(lines, line => line.Contains("edit WEB-12 --append-notes"));
        Assert.Contains(lines, line => line.Contains("done WEB-12"));
        Assert.DoesNotContain("--store", prompt);
        Assert.DoesNotContain("mcp add", prompt);

        Assert.Equal("Work on OpenBoard work item WEB-12", ClaudeSession.Prompt("WEB-12", "", Command).Split('\n')[0]);
    }

    [Fact]
    public void PromptNamesAStoreThatIsNotTheDefaultOne()
    {
        var prompt = ClaudeSession.Prompt("WEB-12", "Fix the header", Command, @"C:\Temp\try\OpenBoard.sqlite");
        Assert.Contains($"\"{Command}\" --store \"C:\\Temp\\try\\OpenBoard.sqlite\" show WEB-12", prompt.Split('\n'));
        Assert.EndsWith("Keep --store on every call.", prompt);
    }

    [Fact]
    public void ShortTitleIsKeptWholeAndOnOneLine()
    {
        var link = ClaudeSession.For("WEB-12", "  Fix the\r\nheader  ", Command, @"D:\projects\web");
        Assert.StartsWith("Work on OpenBoard work item WEB-12: Fix the header\n", PromptOf(link));
        Assert.EndsWith("&folder=D%3A%5Cprojects%5Cweb", link);
    }

    [Theory]
    [InlineData("漢")]
    [InlineData("😀")]
    [InlineData("word ")]
    public void LongTitleGivesWayToTheLinkLimitButTheInstructionsStay(string piece)
    {
        var title = string.Concat(Enumerable.Repeat(piece, 600));
        var link = ClaudeSession.For("WEB-12", title, Command, @"D:\projects\web");
        Assert.True(link.Length <= ClaudeSession.MaxLinkLength, $"{link.Length} characters");
        var prompt = PromptOf(link);
        var heading = prompt.Split('\n')[0];
        Assert.StartsWith("Work on OpenBoard work item WEB-12: " + piece.Trim(), heading);
        Assert.EndsWith("…", heading);
        Assert.DoesNotContain('\uFFFD', prompt);
        Assert.Contains("done WEB-12", prompt);
        Assert.EndsWith("&folder=D%3A%5Cprojects%5Cweb", link);
    }

    [Fact]
    public void ModelBuildsTheLinkForTheProjectsLinkedWorkingTree()
    {
        using var temp = new TempStore();
        var project = temp.Store.CreateProject("Web");
        var lane = temp.Store.Lanes(project.Id).First(lane => lane.Status == TaskStatus.Todo);
        var task = temp.Store.CreateTask(lane.Id, "Fix the header", false);
        var model = temp.Model();
        var identifier = model.Identifier(task);

        var unlinked = model.ClaudeSessionLink(task, Command);
        Assert.NotNull(unlinked);
        Assert.DoesNotContain("&folder=", unlinked);
        // A store in the temp folder isn't the default one, so the session is told where to write.
        Assert.Contains($"\"{Command}\" --store \"{temp.Path}\" show {identifier}", PromptOf(unlinked).Split('\n'));

        // Linking takes a real working tree, as the core's own Git tests make one.
        var tree = Directory.CreateDirectory(Path.Combine(temp.Folder, "tree")).FullName;
        using (var git = Process.Start(new ProcessStartInfo("git")
        {
            ArgumentList = { "init", "--quiet" }, WorkingDirectory = tree, UseShellExecute = false,
        })!)
        {
            git.WaitForExit();
            Assert.Equal(0, git.ExitCode);
        }
        temp.Store.SetRepository(project.Id, tree);
        var linked = model.ClaudeSessionLink(task, Command);
        Assert.NotNull(linked);
        Assert.EndsWith("&folder=" + Uri.EscapeDataString(temp.Store.Repository(project.Id)), linked);
        Assert.StartsWith($"Work on OpenBoard work item {identifier}: Fix the header\n", PromptOf(linked));
    }

    [Fact]
    public void OnlyAnItemNoAgentHoldsCanBeStarted()
    {
        using var temp = new TempStore();
        var project = temp.Store.CreateProject("Web");
        var lane = temp.Store.Lanes(project.Id).First(lane => lane.Status == TaskStatus.Todo);
        var task = temp.Store.CreateTask(lane.Id, "Fix the header", false);
        var model = temp.Model();
        model.Destination = Destination.Project(project.Id);
        model.SelectedTaskId = task.Id;
        var asked = new List<string>();
        model.ClaudeSessionRequested += item => asked.Add(item.Id);

        Assert.True(model.CanStartInClaude(task));
        Assert.Contains(PaletteCommand.Available(model), command => command.Id == "task-claude");
        model.StartInClaude(task);
        Assert.Equal(new[] { task.Id }, asked);

        var claimed = temp.Store.ClaimTask(task.Id, "codex");
        model.Reload();
        Assert.False(model.CanStartInClaude(claimed));
        Assert.DoesNotContain(PaletteCommand.Available(model), command => command.Id == "task-claude");
        model.StartInClaude(claimed);
        Assert.Single(asked);

        // Handed back, it can be started again.
        var released = temp.Store.ReleaseTask(task.Id);
        Assert.True(model.CanStartInClaude(released));
    }
}
