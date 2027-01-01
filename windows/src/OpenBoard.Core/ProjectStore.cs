using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace OpenBoard.Core;

public enum CoreErrorKind { Storage, NotFound, InvalidInput, Import, BadCall }

public sealed class CoreException : Exception
{
    public CoreException(CoreErrorKind kind, string message) : base(message) => Kind = kind;

    public CoreErrorKind Kind { get; }

    public string UserMessage => Kind == CoreErrorKind.NotFound ? L10n.Get("Error_NotFound") : Message;
}

public sealed class ProjectStore : IDisposable
{
    public const string InMemory = ":memory:";

    private readonly Native.StoreHandle handle;

    private ProjectStore(Native.StoreHandle handle) => this.handle = handle;

    public static ProjectStore Open(string path) => new(Native.Open(path));

    public static string DefaultPath() => Native.DefaultStorePath();

    public string CheckProjectKey(string key) =>
        Call("check_project_key", new KeyReq(key), OpenBoardJsonContext.Default.KeyReq, OpenBoardJsonContext.Default.String);

    public static string AgentGuide() => Native.Guide();

    public JsonElement Hub(string operation, System.Text.Json.Nodes.JsonObject? args = null)
    {
        var json = args is null ? null : WriteJsonObject(args);
        return Native.Call(handle, "hub_" + operation, json, utf8 => ParseAnswer("hub_" + operation, utf8, OpenBoardJsonContext.Default.JsonElement, expectValue: true));
    }

    public void Dispose() => handle.Dispose();


    public List<Project> Projects(bool includeArchived) =>
        Call("projects", new IncludeArchivedReq(includeArchived), OpenBoardJsonContext.Default.IncludeArchivedReq, OpenBoardJsonContext.Default.ListProject);
    public Project CreateProject(string name) =>
        Call("create_project", new NameReq(name), OpenBoardJsonContext.Default.NameReq, OpenBoardJsonContext.Default.Project);
    public Project CreateProjectFrom(NewProject draft) =>
        Call("create_project_from", new DraftReq(draft), OpenBoardJsonContext.Default.DraftReq, OpenBoardJsonContext.Default.Project);
    public string SuggestProjectKey(string name) =>
        Call("suggest_project_key", new NameReq(name), OpenBoardJsonContext.Default.NameReq, OpenBoardJsonContext.Default.String);
    public Project RenameProject(string id, string name) =>
        Call("rename_project", new IdNameReq(id, name), OpenBoardJsonContext.Default.IdNameReq, OpenBoardJsonContext.Default.Project);
    public Project UpdateProject(Project project) =>
        Call("update_project", new ProjectReq(project), OpenBoardJsonContext.Default.ProjectReq, OpenBoardJsonContext.Default.Project);
    public Project SaveProjectLabels(Project project, IEnumerable<TaskLabel> edits, IEnumerable<string> deleted) =>
        Call("save_project_labels", new SaveProjectLabelsReq(project, edits.ToList(), deleted.ToList()), OpenBoardJsonContext.Default.SaveProjectLabelsReq, OpenBoardJsonContext.Default.Project);
    public List<Project> MoveProject(string id, int index) =>
        Call("move_project", new MoveIndexReq(id, Index(index)), OpenBoardJsonContext.Default.MoveIndexReq, OpenBoardJsonContext.Default.ListProject);
    public Project SetProjectArchived(string id, bool archived) =>
        Call("set_project_archived", new SetArchivedReq(id, archived), OpenBoardJsonContext.Default.SetArchivedReq, OpenBoardJsonContext.Default.Project);
    public void DeleteProject(string id) =>
        Run("delete_project", new IdReq(id), OpenBoardJsonContext.Default.IdReq);


    public List<TaskLabel> Labels(string projectId) =>
        Call("labels", new ProjectIdReq(projectId), OpenBoardJsonContext.Default.ProjectIdReq, OpenBoardJsonContext.Default.ListTaskLabel);
    public TaskLabel CreateLabel(string projectId, string name, string color) =>
        Call("create_label", new CreateLabelReq(projectId, name, color), OpenBoardJsonContext.Default.CreateLabelReq, OpenBoardJsonContext.Default.TaskLabel);
    public TaskLabel UpdateLabel(TaskLabel label) =>
        Call("update_label", new LabelReq(label), OpenBoardJsonContext.Default.LabelReq, OpenBoardJsonContext.Default.TaskLabel);
    public void DeleteLabel(string id) =>
        Run("delete_label", new IdReq(id), OpenBoardJsonContext.Default.IdReq);
    public TaskItem SetTaskLabels(string taskId, IEnumerable<string> labelIds) =>
        Call("set_task_labels", new SetTaskLabelsReq(taskId, labelIds.ToList()), OpenBoardJsonContext.Default.SetTaskLabelsReq, OpenBoardJsonContext.Default.TaskItem);


    public List<Lane> Lanes(string projectId) =>
        Call("lanes", new ProjectIdReq(projectId), OpenBoardJsonContext.Default.ProjectIdReq, OpenBoardJsonContext.Default.ListLane);
    public Lane CreateLane(string projectId, string name, TaskStatus status) =>
        Call("create_lane", new CreateLaneReq(projectId, name, status), OpenBoardJsonContext.Default.CreateLaneReq, OpenBoardJsonContext.Default.Lane);
    public Lane RenameLane(string id, string name) =>
        Call("rename_lane", new IdNameReq(id, name), OpenBoardJsonContext.Default.IdNameReq, OpenBoardJsonContext.Default.Lane);
    public Lane SetLaneStatus(string id, TaskStatus status) =>
        Call("set_lane_status", new SetLaneStatusReq(id, status), OpenBoardJsonContext.Default.SetLaneStatusReq, OpenBoardJsonContext.Default.Lane);
    public List<Lane> MoveLane(string id, int index) =>
        Call("move_lane", new MoveIndexReq(id, Index(index)), OpenBoardJsonContext.Default.MoveIndexReq, OpenBoardJsonContext.Default.ListLane);
    public void DeleteLane(string id, string moveTasksTo) =>
        Run("delete_lane", new DeleteLaneReq(id, moveTasksTo), OpenBoardJsonContext.Default.DeleteLaneReq);


    public List<TaskItem> Tasks(string projectId) =>
        Call("tasks", new ProjectIdReq(projectId), OpenBoardJsonContext.Default.ProjectIdReq, OpenBoardJsonContext.Default.ListTaskItem);
    public TaskItem CreateTask(string laneId, string title, bool atTop, string? parentId = null) =>
        Call("create_task", new CreateTaskReq(laneId, title, atTop, parentId), OpenBoardJsonContext.Default.CreateTaskReq, OpenBoardJsonContext.Default.TaskItem);
    public TaskItem UpdateTask(TaskItem task) =>
        Call("update_task_preserving_commit", new TaskReq(task), OpenBoardJsonContext.Default.TaskReq, OpenBoardJsonContext.Default.TaskItem);
    public string Repository(string projectId) =>
        Call("project_repository", new ProjectIdReq(projectId), OpenBoardJsonContext.Default.ProjectIdReq, OpenBoardJsonContext.Default.String);
    public void SetRepository(string projectId, string? path) =>
        Run("set_project_repository", new SetRepositoryReq(projectId, path), OpenBoardJsonContext.Default.SetRepositoryReq);
    public TaskItem SetCommit(TaskItem task, string? id) =>
        Call("set_task_commit", new SetTaskCommitReq(task, id), OpenBoardJsonContext.Default.SetTaskCommitReq, OpenBoardJsonContext.Default.TaskItem);
    public CommitDetails CommitDetails(string projectId, string id) =>
        Call("commit_details", new CommitDetailsReq(projectId, id), OpenBoardJsonContext.Default.CommitDetailsReq, OpenBoardJsonContext.Default.CommitDetails);
    public TaskItem UpdateTaskFrom(TaskItem baseTask, TaskItem edited) =>
        Call("update_task_from", new UpdateTaskFromReq(baseTask, edited), OpenBoardJsonContext.Default.UpdateTaskFromReq, OpenBoardJsonContext.Default.TaskItem);
    public TaskItem MoveTask(string id, string laneId, int index) =>
        Call("move_task", new MoveTaskReq(id, laneId, Index(index)), OpenBoardJsonContext.Default.MoveTaskReq, OpenBoardJsonContext.Default.TaskItem);
    public TaskItem SetTaskStatus(string id, TaskStatus status) =>
        Call("set_task_status", new SetTaskStatusReq(id, status), OpenBoardJsonContext.Default.SetTaskStatusReq, OpenBoardJsonContext.Default.TaskItem);
    public void DeleteTask(string id) =>
        Run("delete_task", new IdReq(id), OpenBoardJsonContext.Default.IdReq);
    public TaskItem ArchiveTask(string id) =>
        Call("archive_task", new IdReq(id), OpenBoardJsonContext.Default.IdReq, OpenBoardJsonContext.Default.TaskItem);
    public TaskItem RestoreTask(string id) =>
        Call("restore_task", new IdReq(id), OpenBoardJsonContext.Default.IdReq, OpenBoardJsonContext.Default.TaskItem);
    public TaskItem ClaimTask(string id, string agent, bool force = false, string? claim = null) =>
        Call("claim_task", new ClaimTaskReq(id, agent, claim, force), OpenBoardJsonContext.Default.ClaimTaskReq, OpenBoardJsonContext.Default.TaskItem);
    public TaskItem ReleaseTask(string id, string? agent = null, string? claim = null) =>
        Call("release_task", new ReleaseTaskReq(id, agent, claim), OpenBoardJsonContext.Default.ReleaseTaskReq, OpenBoardJsonContext.Default.TaskItem);
    public TaskItem SetAgentSession(string id, AgentSession session, string? agent = null, string? claim = null) =>
        Call("set_agent_session",
            new SetAgentSessionReq(id, session == AgentSession.None ? "" : session.ToString().ToLowerInvariant(), agent, claim),
            OpenBoardJsonContext.Default.SetAgentSessionReq, OpenBoardJsonContext.Default.TaskItem);
    public List<TaskItem> ArchivedTasks(string projectId) =>
        Call("archived_tasks", new ProjectIdReq(projectId), OpenBoardJsonContext.Default.ProjectIdReq, OpenBoardJsonContext.Default.ListTaskItem);
    public List<TaskChange> TaskHistory(string taskId) =>
        Call("task_history", new TaskIdReq(taskId), OpenBoardJsonContext.Default.TaskIdReq, OpenBoardJsonContext.Default.ListTaskChange);
    public void RestoreChange(string change) =>
        Run("restore_change", new RestoreChangeReq(change), OpenBoardJsonContext.Default.RestoreChangeReq);
    public List<TaskItem> Subtasks(string taskId) =>
        Call("subtasks", new TaskIdReq(taskId), OpenBoardJsonContext.Default.TaskIdReq, OpenBoardJsonContext.Default.ListTaskItem);

    public List<OutsideLink> OutsideLinks(string taskId) =>
        Call("outside_links", new OutsideLinksReq(taskId, null), OpenBoardJsonContext.Default.OutsideLinksReq, OpenBoardJsonContext.Default.ListOutsideLink);

    public List<ItemLink> ItemLinks(string? taskId = null) =>
        Call("item_links", new OptTaskIdReq(taskId), OpenBoardJsonContext.Default.OptTaskIdReq, OpenBoardJsonContext.Default.ListItemLink);
    public ItemLink CreateItemLink(string sourceItem, LinkKind kind, string? targetItem, string? targetRef) =>
        Call("create_item_link", new CreateItemLinkReq(sourceItem, kind, targetItem, targetRef), OpenBoardJsonContext.Default.CreateItemLinkReq, OpenBoardJsonContext.Default.ItemLink);
    public void DeleteItemLink(string id) =>
        Run("delete_item_link", new IdReq(id), OpenBoardJsonContext.Default.IdReq);
    public List<string> BlockedTaskIds(string? projectId = null) =>
        Call("blocked_task_ids", new OptProjectIdReq(projectId), OpenBoardJsonContext.Default.OptProjectIdReq, OpenBoardJsonContext.Default.ListString);

    public List<Attachment> Attachments(string taskId) =>
        Call("attachments", new TaskIdReq(taskId), OpenBoardJsonContext.Default.TaskIdReq, OpenBoardJsonContext.Default.ListAttachment);
    public Attachment AddAttachment(string taskId, string sourcePath, string? filename = null) =>
        Call("add_attachment", new AddAttachmentReq(taskId, sourcePath, filename), OpenBoardJsonContext.Default.AddAttachmentReq, OpenBoardJsonContext.Default.Attachment);
    public void RemoveAttachment(string id) =>
        Run("remove_attachment", new IdReq(id), OpenBoardJsonContext.Default.IdReq);
    public string AttachmentPath(string id) =>
        NoteImages.NormalizeDisplayPath(Call("attachment_path", new IdReq(id), OpenBoardJsonContext.Default.IdReq, OpenBoardJsonContext.Default.String));


    public SearchResults Search(string query, int limit) =>
        Call("search", new SearchReq(query, Index(limit)), OpenBoardJsonContext.Default.SearchReq, OpenBoardJsonContext.Default.SearchResults);
    public List<TaskItem> SearchTasks(string query, int limit) =>
        Call("search_tasks", new SearchReq(query, Index(limit)), OpenBoardJsonContext.Default.SearchReq, OpenBoardJsonContext.Default.ListTaskItem);


    public List<Cycle> Cycles(string projectId) =>
        Call("cycles", new ProjectIdReq(projectId), OpenBoardJsonContext.Default.ProjectIdReq, OpenBoardJsonContext.Default.ListCycle);
    public Cycle CreateCycle(string projectId, string name, string startDate, string endDate) =>
        Call("create_cycle", new CreateCycleReq(projectId, name, startDate, endDate), OpenBoardJsonContext.Default.CreateCycleReq, OpenBoardJsonContext.Default.Cycle);
    public Cycle UpdateCycle(Cycle cycle) =>
        Call("update_cycle", new CycleReq(cycle), OpenBoardJsonContext.Default.CycleReq, OpenBoardJsonContext.Default.Cycle);
    public void DeleteCycle(string id) =>
        Run("delete_cycle", new IdReq(id), OpenBoardJsonContext.Default.IdReq);


    public List<Module> Modules(string projectId) =>
        Call("modules", new ProjectIdReq(projectId), OpenBoardJsonContext.Default.ProjectIdReq, OpenBoardJsonContext.Default.ListModule);
    public Module CreateModule(string projectId, string name, string description) =>
        Call("create_module", new CreateModuleReq(projectId, name, description), OpenBoardJsonContext.Default.CreateModuleReq, OpenBoardJsonContext.Default.Module);
    public Module UpdateModule(Module module) =>
        Call("update_module", new ModuleReq(module), OpenBoardJsonContext.Default.ModuleReq, OpenBoardJsonContext.Default.Module);
    public Module SetModuleArchived(string id, bool archived) =>
        Call("set_module_archived", new SetArchivedReq(id, archived), OpenBoardJsonContext.Default.SetArchivedReq, OpenBoardJsonContext.Default.Module);
    public void DeleteModule(string id) =>
        Run("delete_module", new IdReq(id), OpenBoardJsonContext.Default.IdReq);


    public List<Pin> Pins(string projectId) =>
        Call("pins", new ProjectIdReq(projectId), OpenBoardJsonContext.Default.ProjectIdReq, OpenBoardJsonContext.Default.ListPin);
    public Pin PinItem(PinKind kind, string itemId) =>
        Call("pin_item", new PinItemReq(kind, itemId), OpenBoardJsonContext.Default.PinItemReq, OpenBoardJsonContext.Default.Pin);
    public void UnpinItem(PinKind kind, string itemId) =>
        Run("unpin_item", new PinItemReq(kind, itemId), OpenBoardJsonContext.Default.PinItemReq);
    public List<Pin> MovePin(string id, int index) =>
        Call("move_pin", new MoveIndexReq(id, Index(index)), OpenBoardJsonContext.Default.MoveIndexReq, OpenBoardJsonContext.Default.ListPin);


    public long DataVersion() =>
        CallNoArgs("data_version", OpenBoardJsonContext.Default.Int64);
    public string ExportJson() =>
        CallNoArgs("export_json", OpenBoardJsonContext.Default.String);
    public string ExportProjectJson(string projectId) =>
        Call("export_project_json", new ProjectIdReq(projectId), OpenBoardJsonContext.Default.ProjectIdReq, OpenBoardJsonContext.Default.String);
    public ImportSummary ImportJson(string json, ImportMode mode) =>
        Call("import_json", new ImportJsonReq(json, mode), OpenBoardJsonContext.Default.ImportJsonReq, OpenBoardJsonContext.Default.ImportSummary);
    public AttachmentCopies BackUpAttachments(bool copying) =>
        Call("back_up_attachments", new CopyingReq(copying), OpenBoardJsonContext.Default.CopyingReq, OpenBoardJsonContext.Default.AttachmentCopies);
    public AttachmentCopies RestoreAttachments(string importedFile) =>
        Call("restore_attachments", new ImportedFileReq(importedFile), OpenBoardJsonContext.Default.ImportedFileReq, OpenBoardJsonContext.Default.AttachmentCopies);


    private static uint Index(int value) => (uint)Math.Max(0, value);

    // Write JsonObject with Utf8JsonWriter so ConnectorPanel hub calls never invoke reflection under NativeAOT.
    private static string WriteJsonObject(System.Text.Json.Nodes.JsonObject obj)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteNode(writer, obj);
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteNode(Utf8JsonWriter writer, System.Text.Json.Nodes.JsonNode? node)
    {
        switch (node)
        {
            case null:
                writer.WriteNullValue();
                break;
            case System.Text.Json.Nodes.JsonObject obj:
                writer.WriteStartObject();
                foreach (var (key, value) in obj)
                {
                    writer.WritePropertyName(key);
                    WriteNode(writer, value);
                }
                writer.WriteEndObject();
                break;
            case System.Text.Json.Nodes.JsonArray arr:
                writer.WriteStartArray();
                foreach (var item in arr) WriteNode(writer, item);
                writer.WriteEndArray();
                break;
            case System.Text.Json.Nodes.JsonValue val:
                if (val.TryGetValue<string>(out var s)) writer.WriteStringValue(s);
                else if (val.TryGetValue<bool>(out var b)) writer.WriteBooleanValue(b);
                else if (val.TryGetValue<long>(out var l)) writer.WriteNumberValue(l);
                else if (val.TryGetValue<int>(out var i)) writer.WriteNumberValue(i);
                else if (val.TryGetValue<double>(out var d)) writer.WriteNumberValue(d);
                else if (val.TryGetValue<JsonElement>(out var el)) el.WriteTo(writer);
                else writer.WriteNullValue();
                break;
        }
    }

    private void Run<TReq>(string method, TReq arguments, JsonTypeInfo<TReq> reqInfo)
    {
        var json = JsonSerializer.Serialize(arguments, reqInfo);
        Native.Call(handle, method, json, utf8 => ParseAnswer<object>(method, utf8, resInfo: null, expectValue: false));
    }

    private TRes Call<TReq, TRes>(string method, TReq arguments, JsonTypeInfo<TReq> reqInfo, JsonTypeInfo<TRes> resInfo)
    {
        var json = JsonSerializer.Serialize(arguments, reqInfo);
        return Native.Call(handle, method, json, utf8 => ParseAnswer(method, utf8, resInfo, expectValue: true))!;
    }

    private TRes CallNoArgs<TRes>(string method, JsonTypeInfo<TRes> resInfo) =>
        Native.Call(handle, method, null, utf8 => ParseAnswer(method, utf8, resInfo, expectValue: true))!;

    private static T? ParseAnswer<T>(string method, ReadOnlySpan<byte> utf8, JsonTypeInfo<T>? resInfo, bool expectValue)
    {
        var reader = new Utf8JsonReader(utf8);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            throw new CoreException(CoreErrorKind.Storage, $"The store answered {method} with something other than an object.");
        }
        var hasOk = false;
        T? value = default;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName) continue;
            if (reader.ValueTextEquals("error"u8))
            {
                if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                {
                    throw new CoreException(CoreErrorKind.Storage, "The store reported an error.");
                }
                string? kindText = null;
                string? message = null;
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    if (reader.TokenType != JsonTokenType.PropertyName) continue;
                    if (reader.ValueTextEquals("kind"u8))
                    {
                        reader.Read();
                        kindText = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                    }
                    else if (reader.ValueTextEquals("message"u8))
                    {
                        reader.Read();
                        message = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                    }
                    else
                    {
                        reader.Skip();
                    }
                }
                var kind = kindText switch
                {
                    "not_found" => CoreErrorKind.NotFound,
                    "invalid_input" => CoreErrorKind.InvalidInput,
                    "import" => CoreErrorKind.Import,
                    "bad_call" => CoreErrorKind.BadCall,
                    _ => CoreErrorKind.Storage,
                };
                throw new CoreException(kind, message ?? "The store reported an error.");
            }
            if (reader.ValueTextEquals("ok"u8))
            {
                if (!reader.Read()) break;
                hasOk = true;
                if (resInfo is not null && reader.TokenType != JsonTokenType.Null)
                {
                    value = JsonSerializer.Deserialize(ref reader, resInfo);
                }
                else
                {
                    reader.Skip();
                }
            }
            else
            {
                reader.Read();
                reader.Skip();
            }
        }
        if (expectValue && (!hasOk || value is null))
        {
            throw new CoreException(CoreErrorKind.Storage, $"The store answered {method} with nothing.");
        }
        return value;
    }
}
