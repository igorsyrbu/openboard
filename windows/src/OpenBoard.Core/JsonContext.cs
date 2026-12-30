using System.Text.Json.Serialization;

namespace OpenBoard.Core;

// Typed request payloads for source-generated System.Text.Json serialization (zero reflection, trim-safe).
internal readonly record struct IncludeArchivedReq(bool IncludeArchived);
internal readonly record struct NameReq(string Name);
internal readonly record struct KeyReq(string Key);
internal readonly record struct DraftReq(NewProject Draft);
internal readonly record struct IdReq(string Id);
internal readonly record struct IdNameReq(string Id, string Name);
internal readonly record struct ProjectReq(Project Project);
internal readonly record struct SaveProjectLabelsReq(Project Project, List<TaskLabel> Edits, List<string> Deleted);
internal readonly record struct MoveIndexReq(string Id, uint Index);
internal readonly record struct SetArchivedReq(string Id, bool Archived);
internal readonly record struct ProjectIdReq(string ProjectId);
internal readonly record struct OptProjectIdReq(string? ProjectId);
internal readonly record struct CreateLabelReq(string ProjectId, string Name, string Color);
internal readonly record struct LabelReq(TaskLabel Label);
internal readonly record struct SetTaskLabelsReq(string TaskId, List<string> LabelIds);
internal readonly record struct CreateLaneReq(string ProjectId, string Name, TaskStatus Status);
internal readonly record struct SetLaneStatusReq(string Id, TaskStatus Status);
internal readonly record struct DeleteLaneReq(string Id, string MoveTasksTo);
internal readonly record struct CreateTaskReq(string LaneId, string Title, bool AtTop, string? ParentId);
internal readonly record struct TaskReq(TaskItem Task);
internal readonly record struct SetRepositoryReq(string ProjectId, string? Path);
internal readonly record struct SetTaskCommitReq(TaskItem Task, string? CommitId);
internal readonly record struct CommitDetailsReq(string ProjectId, string Id);
internal readonly record struct UpdateTaskFromReq(TaskItem Base, TaskItem Task);
internal readonly record struct MoveTaskReq(string Id, string LaneId, uint Index);
internal readonly record struct SetTaskStatusReq(string Id, TaskStatus Status);
internal readonly record struct ClaimTaskReq(string Id, string Agent, string? Claim, bool Force);
internal readonly record struct ReleaseTaskReq(string Id, string? Agent, string? Claim);
internal readonly record struct SetAgentSessionReq(string Id, string Session, string? Agent, string? Claim);
internal readonly record struct TaskIdReq(string TaskId);
internal readonly record struct OutsideLinksReq(string TaskId, string? Connector);
internal readonly record struct OptTaskIdReq(string? TaskId);
internal readonly record struct RestoreChangeReq(string Change);
internal readonly record struct CreateItemLinkReq(string SourceItem, LinkKind Kind, string? TargetItem, string? TargetRef);
internal readonly record struct AddAttachmentReq(string TaskId, string SourcePath, string? Filename);
internal readonly record struct SearchReq(string Query, uint Limit);
internal readonly record struct CreateCycleReq(string ProjectId, string Name, string StartDate, string EndDate);
internal readonly record struct CycleReq(Cycle Cycle);
internal readonly record struct CreateModuleReq(string ProjectId, string Name, string Description);
internal readonly record struct ModuleReq(Module Module);
internal readonly record struct PinItemReq(PinKind Kind, string ItemId);
internal readonly record struct ImportJsonReq(string Json, ImportMode Mode);
internal readonly record struct CopyingReq(bool Copying);
internal readonly record struct ImportedFileReq(string ImportedFile);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(TaskStatus))]
[JsonSerializable(typeof(Priority))]
[JsonSerializable(typeof(TaskKind))]
[JsonSerializable(typeof(ThemeMode))]
[JsonSerializable(typeof(PinKind))]
[JsonSerializable(typeof(LinkKind))]
[JsonSerializable(typeof(ImportMode))]
[JsonSerializable(typeof(AgentSession))]
[JsonSerializable(typeof(Project))]
[JsonSerializable(typeof(List<Project>))]
[JsonSerializable(typeof(Pin))]
[JsonSerializable(typeof(List<Pin>))]
[JsonSerializable(typeof(List<OutsideLink>))]
[JsonSerializable(typeof(System.Text.Json.JsonElement))]
[JsonSerializable(typeof(ItemLink))]
[JsonSerializable(typeof(List<ItemLink>))]
[JsonSerializable(typeof(Attachment))]
[JsonSerializable(typeof(List<Attachment>))]
[JsonSerializable(typeof(Cycle))]
[JsonSerializable(typeof(List<Cycle>))]
[JsonSerializable(typeof(Module))]
[JsonSerializable(typeof(List<Module>))]
[JsonSerializable(typeof(TaskLabel))]
[JsonSerializable(typeof(List<TaskLabel>))]
[JsonSerializable(typeof(Lane))]
[JsonSerializable(typeof(List<Lane>))]
[JsonSerializable(typeof(CommitDetails))]
[JsonSerializable(typeof(TaskItem))]
[JsonSerializable(typeof(List<TaskItem>))]
[JsonSerializable(typeof(TaskChange))]
[JsonSerializable(typeof(List<TaskChange>))]
[JsonSerializable(typeof(NewProject))]
[JsonSerializable(typeof(SearchResults))]
[JsonSerializable(typeof(AttachmentCopies))]
[JsonSerializable(typeof(ImportSummary))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(IncludeArchivedReq))]
[JsonSerializable(typeof(NameReq))]
[JsonSerializable(typeof(KeyReq))]
[JsonSerializable(typeof(DraftReq))]
[JsonSerializable(typeof(IdReq))]
[JsonSerializable(typeof(IdNameReq))]
[JsonSerializable(typeof(ProjectReq))]
[JsonSerializable(typeof(SaveProjectLabelsReq))]
[JsonSerializable(typeof(MoveIndexReq))]
[JsonSerializable(typeof(SetArchivedReq))]
[JsonSerializable(typeof(ProjectIdReq))]
[JsonSerializable(typeof(OptProjectIdReq))]
[JsonSerializable(typeof(CreateLabelReq))]
[JsonSerializable(typeof(LabelReq))]
[JsonSerializable(typeof(SetTaskLabelsReq))]
[JsonSerializable(typeof(CreateLaneReq))]
[JsonSerializable(typeof(SetLaneStatusReq))]
[JsonSerializable(typeof(DeleteLaneReq))]
[JsonSerializable(typeof(CreateTaskReq))]
[JsonSerializable(typeof(TaskReq))]
[JsonSerializable(typeof(SetRepositoryReq))]
[JsonSerializable(typeof(SetTaskCommitReq))]
[JsonSerializable(typeof(CommitDetailsReq))]
[JsonSerializable(typeof(UpdateTaskFromReq))]
[JsonSerializable(typeof(MoveTaskReq))]
[JsonSerializable(typeof(SetTaskStatusReq))]
[JsonSerializable(typeof(ClaimTaskReq))]
[JsonSerializable(typeof(ReleaseTaskReq))]
[JsonSerializable(typeof(SetAgentSessionReq))]
[JsonSerializable(typeof(TaskIdReq))]
[JsonSerializable(typeof(OutsideLinksReq))]
[JsonSerializable(typeof(OptTaskIdReq))]
[JsonSerializable(typeof(RestoreChangeReq))]
[JsonSerializable(typeof(CreateItemLinkReq))]
[JsonSerializable(typeof(AddAttachmentReq))]
[JsonSerializable(typeof(SearchReq))]
[JsonSerializable(typeof(CreateCycleReq))]
[JsonSerializable(typeof(CycleReq))]
[JsonSerializable(typeof(CreateModuleReq))]
[JsonSerializable(typeof(ModuleReq))]
[JsonSerializable(typeof(PinItemReq))]
[JsonSerializable(typeof(ImportJsonReq))]
[JsonSerializable(typeof(CopyingReq))]
[JsonSerializable(typeof(ImportedFileReq))]
internal sealed partial class OpenBoardJsonContext : JsonSerializerContext
{
}
