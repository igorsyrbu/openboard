using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace OpenBoard.Core;


[JsonConverter(typeof(TaskStatusConverter))]
public enum TaskStatus { Backlog, Todo, Doing, Done }

[JsonConverter(typeof(PriorityConverter))]
public enum Priority { None, Low, Medium, High, Urgent }

[JsonConverter(typeof(TaskKindConverter))]
public enum TaskKind { Task, Bug, Feature, Improvement }

[JsonConverter(typeof(ThemeModeConverter))]
public enum ThemeMode { Auto, Light, Dark }

[JsonConverter(typeof(PinKindConverter))]
public enum PinKind { Task, Cycle, Module }

[JsonConverter(typeof(LinkKindConverter))]
public enum LinkKind { Blocks, Relates, Evidence }

[JsonConverter(typeof(ImportModeConverter))]
public enum ImportMode { Replace, Merge }

/// Where an agent is with a work item. Working and blocked hold it; the core writes `None` as "".
[JsonConverter(typeof(AgentSessionConverter))]
public enum AgentSession { None, Working, Blocked, Idle }

public sealed class TaskStatusConverter : JsonConverter<TaskStatus>
{
    public override TaskStatus Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException($"Expected string for {nameof(TaskStatus)}.");
        return reader.ValueTextEquals("backlog"u8) ? TaskStatus.Backlog
            : reader.ValueTextEquals("todo"u8) ? TaskStatus.Todo
            : reader.ValueTextEquals("doing"u8) ? TaskStatus.Doing
            : reader.ValueTextEquals("done"u8) ? TaskStatus.Done
            : throw new JsonException($"Unknown TaskStatus '{reader.GetString()}'.");
    }

    public override void Write(Utf8JsonWriter writer, TaskStatus value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value switch
        {
            TaskStatus.Backlog => "backlog"u8,
            TaskStatus.Todo => "todo"u8,
            TaskStatus.Doing => "doing"u8,
            TaskStatus.Done => "done"u8,
            _ => throw new JsonException($"Unknown TaskStatus '{value}'."),
        });
}

public sealed class PriorityConverter : JsonConverter<Priority>
{
    public override Priority Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException($"Expected string for {nameof(Priority)}.");
        return reader.ValueTextEquals("none"u8) ? Priority.None
            : reader.ValueTextEquals("low"u8) ? Priority.Low
            : reader.ValueTextEquals("medium"u8) ? Priority.Medium
            : reader.ValueTextEquals("high"u8) ? Priority.High
            : reader.ValueTextEquals("urgent"u8) ? Priority.Urgent
            : throw new JsonException($"Unknown Priority '{reader.GetString()}'.");
    }

    public override void Write(Utf8JsonWriter writer, Priority value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value switch
        {
            Priority.None => "none"u8,
            Priority.Low => "low"u8,
            Priority.Medium => "medium"u8,
            Priority.High => "high"u8,
            Priority.Urgent => "urgent"u8,
            _ => throw new JsonException($"Unknown Priority '{value}'."),
        });
}

public sealed class TaskKindConverter : JsonConverter<TaskKind>
{
    public override TaskKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException($"Expected string for {nameof(TaskKind)}.");
        return reader.ValueTextEquals("task"u8) ? TaskKind.Task
            : reader.ValueTextEquals("bug"u8) ? TaskKind.Bug
            : reader.ValueTextEquals("feature"u8) ? TaskKind.Feature
            : reader.ValueTextEquals("improvement"u8) ? TaskKind.Improvement
            : throw new JsonException($"Unknown TaskKind '{reader.GetString()}'.");
    }

    public override void Write(Utf8JsonWriter writer, TaskKind value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value switch
        {
            TaskKind.Task => "task"u8,
            TaskKind.Bug => "bug"u8,
            TaskKind.Feature => "feature"u8,
            TaskKind.Improvement => "improvement"u8,
            _ => throw new JsonException($"Unknown TaskKind '{value}'."),
        });
}

public sealed class ThemeModeConverter : JsonConverter<ThemeMode>
{
    public override ThemeMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException($"Expected string for {nameof(ThemeMode)}.");
        return reader.ValueTextEquals("auto"u8) ? ThemeMode.Auto
            : reader.ValueTextEquals("light"u8) ? ThemeMode.Light
            : reader.ValueTextEquals("dark"u8) ? ThemeMode.Dark
            : throw new JsonException($"Unknown ThemeMode '{reader.GetString()}'.");
    }

    public override void Write(Utf8JsonWriter writer, ThemeMode value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value switch
        {
            ThemeMode.Auto => "auto"u8,
            ThemeMode.Light => "light"u8,
            ThemeMode.Dark => "dark"u8,
            _ => throw new JsonException($"Unknown ThemeMode '{value}'."),
        });
}

public sealed class PinKindConverter : JsonConverter<PinKind>
{
    public override PinKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException($"Expected string for {nameof(PinKind)}.");
        return reader.ValueTextEquals("task"u8) ? PinKind.Task
            : reader.ValueTextEquals("cycle"u8) ? PinKind.Cycle
            : reader.ValueTextEquals("module"u8) ? PinKind.Module
            : throw new JsonException($"Unknown PinKind '{reader.GetString()}'.");
    }

    public override void Write(Utf8JsonWriter writer, PinKind value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value switch
        {
            PinKind.Task => "task"u8,
            PinKind.Cycle => "cycle"u8,
            PinKind.Module => "module"u8,
            _ => throw new JsonException($"Unknown PinKind '{value}'."),
        });
}

public sealed class LinkKindConverter : JsonConverter<LinkKind>
{
    public override LinkKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException($"Expected string for {nameof(LinkKind)}.");
        return reader.ValueTextEquals("blocks"u8) ? LinkKind.Blocks
            : reader.ValueTextEquals("relates"u8) ? LinkKind.Relates
            : reader.ValueTextEquals("evidence"u8) ? LinkKind.Evidence
            : throw new JsonException($"Unknown LinkKind '{reader.GetString()}'.");
    }

    public override void Write(Utf8JsonWriter writer, LinkKind value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value switch
        {
            LinkKind.Blocks => "blocks"u8,
            LinkKind.Relates => "relates"u8,
            LinkKind.Evidence => "evidence"u8,
            _ => throw new JsonException($"Unknown LinkKind '{value}'."),
        });
}

public sealed class ImportModeConverter : JsonConverter<ImportMode>
{
    public override ImportMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException($"Expected string for {nameof(ImportMode)}.");
        return reader.ValueTextEquals("replace"u8) ? ImportMode.Replace
            : reader.ValueTextEquals("merge"u8) ? ImportMode.Merge
            : throw new JsonException($"Unknown ImportMode '{reader.GetString()}'.");
    }

    public override void Write(Utf8JsonWriter writer, ImportMode value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value switch
        {
            ImportMode.Replace => "replace"u8,
            ImportMode.Merge => "merge"u8,
            _ => throw new JsonException($"Unknown ImportMode '{value}'."),
        });
}

public sealed class AgentSessionConverter : JsonConverter<AgentSession>
{
    public override AgentSession Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return AgentSession.None;
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException($"Expected string for {nameof(AgentSession)}.");
        return reader.ValueTextEquals("working"u8) ? AgentSession.Working
            : reader.ValueTextEquals("blocked"u8) ? AgentSession.Blocked
            : reader.ValueTextEquals("idle"u8) ? AgentSession.Idle
            : AgentSession.None;
    }

    public override void Write(Utf8JsonWriter writer, AgentSession value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value switch
        {
            AgentSession.None => ""u8,
            AgentSession.Working => "working"u8,
            AgentSession.Blocked => "blocked"u8,
            AgentSession.Idle => "idle"u8,
            _ => throw new JsonException($"Unknown AgentSession '{value}'."),
        });
}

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

    public bool Same(Project? other) =>
        other is not null
        && Id == other.Id
        && Name == other.Name
        && Notes == other.Notes
        && Archived == other.Archived
        && SortOrder == other.SortOrder
        && CreatedAt == other.CreatedAt
        && Key == other.Key
        && Icon == other.Icon
        && Color == other.Color
        && ThemeMode == other.ThemeMode
        && ThemeIntensity == other.ThemeIntensity
        && ThemeGrain == other.ThemeGrain
        && (ThemeColors is null ? other.ThemeColors is null : other.ThemeColors is not null && ThemeColors.SequenceEqual(other.ThemeColors));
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

/// A link a connector made from a work item to one outside, like a GitHub issue.
public sealed record OutsideLink
{
    public string Id { get; set; } = "";
    public string TaskId { get; set; } = "";
    public string Connector { get; set; } = "";
    public string OutsideId { get; set; } = "";
    public string Url { get; set; } = "";

    /// The address to open, only when it's a web one: a connector could save anything here.
    public Uri? WebAddress =>
        Uri.TryCreate(Url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri : null;
}

public sealed record Attachment
{
    public string Id { get; set; } = "";
    public string TaskId { get; set; } = "";
    public string Filename { get; set; } = "";
    public string StorageKey { get; set; } = "";
    public string MimeType { get; set; } = "application/octet-stream";
    public long SizeBytes { get; set; }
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
    public bool Archived { get; set; }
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

public sealed record CommitDetails(string Id, string Repository, string Text, string? GithubUrl);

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
    public string? CommitId { get; set; }
    public string? CommitDate { get; set; }
    public List<string> LabelIds { get; set; } = new();
    public TaskKind Kind { get; set; }
    public string? CycleId { get; set; }
    public string? ModuleId { get; set; }
    public long? ArchivedAt { get; set; }
    /// The agent that holds the work item or held it last, like "claude". Only the claim and
    /// release calls change it and `AgentSession`; saving a task leaves them alone.
    public string Agent { get; set; } = "";
    [JsonConverter(typeof(AgentSessionConverter))]
    public AgentSession AgentSession { get; set; }
    public string? ParentId { get; set; }

    public bool Same(TaskItem? other) =>
        other is not null
        && Id == other.Id
        && ProjectId == other.ProjectId
        && LaneId == other.LaneId
        && Number == other.Number
        && Title == other.Title
        && Notes == other.Notes
        && Status == other.Status
        && Priority == other.Priority
        && DueDate == other.DueDate
        && SortOrder == other.SortOrder
        && CreatedAt == other.CreatedAt
        && CompletedAt == other.CompletedAt
        && CommitId == other.CommitId
        && CommitDate == other.CommitDate
        && Kind == other.Kind
        && CycleId == other.CycleId
        && ModuleId == other.ModuleId
        && ArchivedAt == other.ArchivedAt
        && Agent == other.Agent
        && AgentSession == other.AgentSession
        && ParentId == other.ParentId
        && (LabelIds is null ? other.LabelIds is null : other.LabelIds is not null && LabelIds.SequenceEqual(other.LabelIds));
}

public sealed record TaskChange
{
    public long Seq { get; set; }

    /// Whether the core can set this entry's value back. The rest (creation, claims, links, a new number) only tell what happened.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanRestore => Seq > 0 && Outcome != "refused" && Field is "title" or "notes" or "type" or "priority" or "status" or "labels" or "due date"
        or "module" or "cycle" or "parent" or "commit ID" or "archived" or "restored" or "deleted";

    public string TaskId { get; set; } = "";
    public long At { get; set; }
    public string Field { get; set; } = "";
    public string OldValue { get; set; } = "";
    public string NewValue { get; set; } = "";
    public string Actor { get; set; } = "";
    /// What became of a change from another device: "applied", or "older" and "refused", which weren't written. Empty for one made here.
    public string Outcome { get; set; } = "";

    /// The outcome in words, as the other apps say it; null for a change made here.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? OutcomeText => Outcome switch
    {
        "applied" => "Synced",
        "older" => "Not applied: a newer edit won",
        "refused" => "Refused",
        "renumbered" => "Renumbered",
        _ => null,
    };

    /// The entries a revert would do something for: not the newest of its field, whose value is the one there now.
    public static HashSet<long> Revertible(IEnumerable<TaskChange> history)
    {
        var current = new HashSet<string>();
        var result = new HashSet<long>();
        foreach (var change in history.OrderByDescending(change => change.Seq))
        {
            // Archiving and restoring are the two ends of one thing.
            var written = change.Outcome is not ("older" or "refused" or "discarded");
            var isCurrent = written && current.Add(change.Field == "restored" ? "archived" : change.Field);
            if (change.CanRestore && (!isCurrent || change.Field == "deleted")) result.Add(change.Seq);
        }
        return result;
    }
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

/// What backing up or restoring attachment files did; Missing are files found nowhere.
public sealed record AttachmentCopies
{
    public uint Copied { get; set; }
    public uint Missing { get; set; }
}

public sealed record ImportSummary
{
    public uint Projects { get; set; }
    public uint Tasks { get; set; }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = OpenBoardJsonContext.Default.Options;

    internal static JsonTypeInfo<T> TypeInfo<T>() =>
        (JsonTypeInfo<T>)(OpenBoardJsonContext.Default.GetTypeInfo(typeof(T))
            ?? throw new CoreException(CoreErrorKind.Storage, $"No source-generated JSON metadata for {typeof(T).Name}."));

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, TypeInfo<T>());

    public static T Read<T>(string json) => JsonSerializer.Deserialize(json, TypeInfo<T>())
        ?? throw new CoreException(CoreErrorKind.Storage, L10n.Get("Common_EmptyStoreAnswer"));

    public static bool Same<T>(T a, T b) => Write(a) == Write(b);

    public static T Copy<T>(T value) => Read<T>(Write(value));
}
