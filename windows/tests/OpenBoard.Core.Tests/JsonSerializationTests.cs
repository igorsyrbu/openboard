using System.Text.Json;
using OpenBoard.Core;
using Xunit;
using TaskStatus = OpenBoard.Core.TaskStatus;

namespace OpenBoard.Core.Tests;

public sealed class JsonSerializationTests
{
    [Fact]
    public void EnumConvertersRoundTripAllValues()
    {
        foreach (var value in Enum.GetValues<TaskStatus>())
            Assert.Equal(value, JsonSerializer.Deserialize<TaskStatus>(JsonSerializer.Serialize(value, Json.Options), Json.Options));

        foreach (var value in Enum.GetValues<Priority>())
            Assert.Equal(value, JsonSerializer.Deserialize<Priority>(JsonSerializer.Serialize(value, Json.Options), Json.Options));

        foreach (var value in Enum.GetValues<TaskKind>())
            Assert.Equal(value, JsonSerializer.Deserialize<TaskKind>(JsonSerializer.Serialize(value, Json.Options), Json.Options));

        foreach (var value in Enum.GetValues<ThemeMode>())
            Assert.Equal(value, JsonSerializer.Deserialize<ThemeMode>(JsonSerializer.Serialize(value, Json.Options), Json.Options));

        foreach (var value in Enum.GetValues<PinKind>())
            Assert.Equal(value, JsonSerializer.Deserialize<PinKind>(JsonSerializer.Serialize(value, Json.Options), Json.Options));

        foreach (var value in Enum.GetValues<LinkKind>())
            Assert.Equal(value, JsonSerializer.Deserialize<LinkKind>(JsonSerializer.Serialize(value, Json.Options), Json.Options));

        foreach (var value in Enum.GetValues<ImportMode>())
            Assert.Equal(value, JsonSerializer.Deserialize<ImportMode>(JsonSerializer.Serialize(value, Json.Options), Json.Options));

        foreach (var value in Enum.GetValues<AgentSession>())
            Assert.Equal(value, JsonSerializer.Deserialize<AgentSession>(JsonSerializer.Serialize(value, Json.Options), Json.Options));
    }

    [Fact]
    public void EnumConvertersRejectInvalidAndNonStringTokens()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<TaskStatus>("\"invalid\"", Json.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<TaskStatus>("123", Json.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Priority>("\"critical\"", Json.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Priority>("true", Json.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<TaskKind>("\"epic\"", Json.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ThemeMode>("\"sepia\"", Json.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<PinKind>("\"lane\"", Json.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<LinkKind>("\"parent\"", Json.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ImportMode>("\"append\"", Json.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<AgentSession>("42", Json.Options));

        // AgentSession maps empty string, unknown strings, and null to None (matching core).
        Assert.Equal(AgentSession.None, JsonSerializer.Deserialize<AgentSession>("\"\"", Json.Options));
        Assert.Equal(AgentSession.None, JsonSerializer.Deserialize<AgentSession>("\"unknown\"", Json.Options));
        Assert.Equal(AgentSession.None, JsonSerializer.Deserialize<AgentSession>("null", Json.Options));
        Assert.Equal("\"\"", JsonSerializer.Serialize(AgentSession.None, Json.Options));
    }

    [Fact]
    public void EnumConvertersRejectUndefinedValuesOnWrite()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize((TaskStatus)99, Json.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize((Priority)99, Json.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize((TaskKind)99, Json.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize((ThemeMode)99, Json.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize((PinKind)99, Json.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize((LinkKind)99, Json.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize((ImportMode)99, Json.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize((AgentSession)99, Json.Options));
    }

    [Fact]
    public void ProjectAndTaskDirectEqualityMatchJsonSemantics()
    {
        var projectA = new Project
        {
            Id = "p1",
            Name = "Alpha",
            Notes = "Notes",
            Key = "ALP",
            ThemeColors = new List<string> { "#112233", "#445566" },
            ThemeMode = ThemeMode.Dark,
            ThemeIntensity = 75,
            ThemeGrain = 10,
        };
        var projectB = Json.Copy(projectA);
        Assert.True(projectA.Same(projectB));
        Assert.False(projectA.Same(null));

        projectB.ThemeColors.Add("#778899");
        Assert.False(projectA.Same(projectB));

        var taskA = new TaskItem
        {
            Id = "t1",
            ProjectId = "p1",
            LaneId = "l1",
            Number = 7,
            Title = "Ship AOT",
            Notes = "Fast startup",
            Status = TaskStatus.Doing,
            Priority = Priority.High,
            DueDate = "2026-12-31",
            LabelIds = new List<string> { "lbl-1", "lbl-2" },
            Kind = TaskKind.Improvement,
            Agent = "claude",
            AgentSession = AgentSession.Working,
        };
        var taskB = Json.Copy(taskA);
        Assert.True(taskA.Same(taskB));
        Assert.False(taskA.Same(null));

        taskB.LabelIds[1] = "lbl-3";
        Assert.False(taskA.Same(taskB));
    }

    [Fact]
    public void SettingsSaveRecoversIfDirectoryRemoved()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ob-settings-test-{Guid.NewGuid():N}");
        var file = Path.Combine(dir, "settings.json");
        try
        {
            var settings = AppSettings.Load(file);
            settings.Set(SettingKey.SidebarWidth, 260);
            Assert.True(File.Exists(file));

            Directory.Delete(dir, recursive: true);
            Assert.False(Directory.Exists(dir));

            settings.Set(SettingKey.SidebarWidth, 280);
            settings.Set(SettingKey.ShowDueDate, false);
            settings.Set(SettingKey.LastProjectId, "proj-1");
            settings.UseBoardProject("proj-1");
            settings.Set(SettingKey.WorkLayout, WorkLayout.List);
            Assert.True(File.Exists(file));

            var reloaded = AppSettings.Load(file);
            Assert.Equal(280, reloaded.Double(SettingKey.SidebarWidth));
            Assert.False(reloaded.Bool(SettingKey.ShowDueDate));
            Assert.Equal("proj-1", reloaded.String(SettingKey.LastProjectId));
            reloaded.UseBoardProject("proj-1");
            Assert.Equal(WorkLayout.List, reloaded.Choice(SettingKey.WorkLayout, WorkLayout.Kanban));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
