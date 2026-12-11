using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenBoard.Core;


public enum TaskStatus { Backlog, Todo, Doing, Done }

public enum Priority { None, Low, Medium, High, Urgent }

public enum TaskKind { Task, Bug, Feature, Improvement }

public enum ThemeMode { Auto, Light, Dark }

public enum PinKind { Task, Cycle, Module }

public enum LinkKind { Blocks, Relates, Evidence }

public enum ImportMode { Replace, Merge }

public sealed record Project
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Notes { get; set; } = "";
    public bool Archived { get; set; }
    public long SortOrder { get; set; }
    public long CreatedAt { get; set; }
    public string Key { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Color { get; set; } = "";
    public List<string> ThemeColors { get; set; } = new();
    public ThemeMode ThemeMode { get; set; }
    public long ThemeIntensity { get; set; } = 50;
    public long ThemeGrain { get; set; }
    public string RepoPath { get; set; } = "";

    public bool Same(Project? other) => other is not null && Json.Same(this, other);
}

public sealed record Pin
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public PinKind Kind { get; set; }
    public string ItemId { get; set; } = "";
    public long SortOrder { get; set; }
}

public sealed record ItemLink
{
    public string Id { get; set; } = "";
    public string SourceItem { get; set; } = "";
    public LinkKind Kind { get; set; }
    public string? TargetItem { get; set; }
    public string? TargetRef { get; set; }
    public long CreatedAt { get; set; }
}

public sealed record Cycle
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Name { get; set; } = "";
    public string StartDate { get; set; } = "";
    public string EndDate { get; set; } = "";
    public long SortOrder { get; set; }
}

public sealed record Module
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public long SortOrder { get; set; }
}

public sealed record TaskLabel
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Color { get; set; } = "";
    public long SortOrder { get; set; }
}

public sealed record Lane
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Name { get; set; } = "";
    public TaskStatus Status { get; set; }
    public long SortOrder { get; set; }
}

public sealed record TaskItem
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string LaneId { get; set; } = "";
    public long Number { get; set; }
    public string Title { get; set; } = "";
    public string Notes { get; set; } = "";
    public TaskStatus Status { get; set; }
    public Priority Priority { get; set; }
    public string? DueDate { get; set; }
    public long SortOrder { get; set; }
    public long CreatedAt { get; set; }
    public long? CompletedAt { get; set; }
    public List<string> LabelIds { get; set; } = new();
    public TaskKind Kind { get; set; }
    public string? CycleId { get; set; }
    public string? ModuleId { get; set; }
    public long? ArchivedAt { get; set; }
    public string? ParentId { get; set; }
    public string? CommitHash { get; set; }
    public long? CommitAt { get; set; }

    public bool Same(TaskItem? other) => other is not null && Json.Same(this, other);
}

public sealed record CommitInfo
{
    public string Hash { get; set; } = "";
    public string ShortHash { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";
    public string Author { get; set; } = "";
    public long CommittedAt { get; set; }
}

public sealed record TaskChange
{
    public string TaskId { get; set; } = "";
    public long At { get; set; }
    public string Field { get; set; } = "";
    public string OldValue { get; set; } = "";
    public string NewValue { get; set; } = "";
    public string Actor { get; set; } = "";
}

public sealed record NewProject
{
    public string Name { get; set; } = "";
    public string Key { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Color { get; set; } = "";
    public List<string> ThemeColors { get; set; } = new();
    public ThemeMode ThemeMode { get; set; }
    public long ThemeIntensity { get; set; } = 50;
    public long ThemeGrain { get; set; }
}

public sealed record SearchResults
{
    public List<Project> Projects { get; set; } = new();
    public List<TaskItem> Tasks { get; set; } = new();
    public List<Module> Modules { get; set; } = new();
}

public sealed record ImportSummary
{
    public uint Projects { get; set; }
    public uint Tasks { get; set; }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options)
        ?? throw new CoreException(CoreErrorKind.Storage, "The store answered with nothing.");

    public static bool Same<T>(T a, T b) => Write(a) == Write(b);

    public static T Copy<T>(T value) => Read<T>(Write(value));
}
