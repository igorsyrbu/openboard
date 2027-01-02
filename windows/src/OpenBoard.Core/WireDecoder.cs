using System.Buffers.Binary;
using System.Text;

namespace OpenBoard.Core;

public sealed record WorkspaceSnapshot(
    List<Project> Projects,
    List<Pin> Pins,
    string? ActiveProjectId,
    List<Lane> Lanes,
    List<TaskLabel> Labels,
    List<Module> Modules,
    List<TaskItem> Tasks,
    List<string> BlockedTaskIds,
    long DataVersion);

public sealed record ProjectSnapshot(
    List<Lane> Lanes,
    List<TaskLabel> Labels,
    List<Module> Modules,
    List<TaskItem> Tasks,
    List<string> BlockedTaskIds,
    long DataVersion);

public sealed record HomeSnapshot(
    List<TaskItem> Tasks,
    List<string> BlockedTaskIds,
    long DataVersion);

internal static class WireDecoder
{
    private const byte ExpectedVersion = 1;
    private static readonly char[] Hex = "0123456789abcdef".ToCharArray();

    public static WorkspaceSnapshot DecodeWorkspace(ReadOnlySpan<byte> data)
    {
        var reader = new Reader(data);
        var table = ReadHeaderAndTable(ref reader);
        var dataVersion = reader.ReadSVarint();
        var activeProjectId = reader.ReadOptInterned(table);
        var projects = ReadProjects(ref reader, table);
        var pins = ReadPins(ref reader, table);
        var lanes = ReadLanes(ref reader, table);
        var labels = ReadLabels(ref reader, table);
        var modules = ReadModules(ref reader, table);
        var tasks = ReadTasks(ref reader, table);
        var blocked = ReadIdList(ref reader);
        return new WorkspaceSnapshot(projects, pins, activeProjectId, lanes, labels, modules, tasks, blocked, dataVersion);
    }

    public static ProjectSnapshot DecodeProject(ReadOnlySpan<byte> data)
    {
        var reader = new Reader(data);
        var table = ReadHeaderAndTable(ref reader);
        var dataVersion = reader.ReadSVarint();
        var lanes = ReadLanes(ref reader, table);
        var labels = ReadLabels(ref reader, table);
        var modules = ReadModules(ref reader, table);
        var tasks = ReadTasks(ref reader, table);
        var blocked = ReadIdList(ref reader);
        return new ProjectSnapshot(lanes, labels, modules, tasks, blocked, dataVersion);
    }

    public static HomeSnapshot DecodeHome(ReadOnlySpan<byte> data)
    {
        var reader = new Reader(data);
        var table = ReadHeaderAndTable(ref reader);
        var dataVersion = reader.ReadSVarint();
        var tasks = ReadTasks(ref reader, table);
        var blocked = ReadIdList(ref reader);
        return new HomeSnapshot(tasks, blocked, dataVersion);
    }

    public static List<Pin> DecodePins(ReadOnlySpan<byte> data)
    {
        var reader = new Reader(data);
        var table = ReadHeaderAndTable(ref reader);
        return ReadPins(ref reader, table);
    }

    public static SearchResults DecodeSearch(ReadOnlySpan<byte> data)
    {
        var reader = new Reader(data);
        var table = ReadHeaderAndTable(ref reader);
        var projects = ReadProjects(ref reader, table);
        var tasks = ReadTasks(ref reader, table);
        var modules = ReadModules(ref reader, table);
        return new SearchResults { Projects = projects, Tasks = tasks, Modules = modules };
    }

    private static string[] ReadHeaderAndTable(ref Reader r)
    {
        var version = r.ReadByte();
        if (version != ExpectedVersion)
        {
            throw new CoreException(CoreErrorKind.Storage, $"Unsupported snapshot wire version {version}.");
        }
        var status = r.ReadByte();
        if (status != 0)
        {
            var kindByte = r.ReadByte();
            var message = r.ReadString();
            var kind = kindByte switch
            {
                1 => CoreErrorKind.NotFound,
                2 => CoreErrorKind.InvalidInput,
                3 => CoreErrorKind.Import,
                4 => CoreErrorKind.BadCall,
                _ => CoreErrorKind.Storage,
            };
            throw new CoreException(kind, message);
        }
        var count = r.ReadCount();
        var table = count == 0 ? Array.Empty<string>() : new string[count];
        for (var i = 0; i < count; i++)
        {
            table[i] = r.ReadId();
        }
        return table;
    }

    private static List<Project> ReadProjects(ref Reader r, string[] table)
    {
        var count = r.ReadCount();
        var list = new List<Project>(count);
        if (count == 0) return list;
        var baseCreated = r.ReadSVarint();
        for (var i = 0; i < count; i++)
        {
            var flags = r.ReadByte();
            var themeModeRaw = flags & 0x03;
            if (themeModeRaw > (int)ThemeMode.Dark)
                throw new CoreException(CoreErrorKind.Storage, $"Invalid ThemeMode wire value {themeModeRaw}.");
            var id = r.ReadInterned(table);
            var name = r.ReadString();
            var key = r.ReadString();
            var color = r.ReadInterned(table);
            var sortOrder = r.ReadSVarint();
            var createdAt = unchecked(baseCreated + r.ReadSVarint());
            var notes = (flags & (1 << 3)) != 0 ? r.ReadString() : "";
            var icon = (flags & (1 << 4)) != 0 ? r.ReadString() : "";
            var themeColors = new List<string>();
            if ((flags & (1 << 5)) != 0)
            {
                var c = r.ReadCount();
                themeColors = new List<string>(c);
                for (var j = 0; j < c; j++) themeColors.Add(r.ReadString());
            }
            var themeIntensity = (flags & (1 << 6)) != 0 ? r.ReadSVarint() : 50L;
            var themeGrain = (flags & (1 << 7)) != 0 ? r.ReadSVarint() : 0L;
            list.Add(new Project
            {
                Id = id,
                Name = name,
                Notes = notes,
                Archived = (flags & (1 << 2)) != 0,
                SortOrder = sortOrder,
                CreatedAt = createdAt,
                Key = key,
                Icon = icon,
                Color = color,
                ThemeColors = themeColors,
                ThemeMode = (ThemeMode)themeModeRaw,
                ThemeIntensity = themeIntensity,
                ThemeGrain = themeGrain,
            });
        }
        return list;
    }

    private static List<Pin> ReadPins(ref Reader r, string[] table)
    {
        var count = r.ReadCount();
        var list = new List<Pin>(count);
        for (var i = 0; i < count; i++)
        {
            var kindRaw = r.ReadByte();
            if (kindRaw > (byte)PinKind.Module)
                throw new CoreException(CoreErrorKind.Storage, $"Invalid PinKind wire value {kindRaw}.");
            var id = r.ReadId();
            var projectId = r.ReadInterned(table);
            var itemId = r.ReadId();
            var sortOrder = r.ReadSVarint();
            list.Add(new Pin { Id = id, ProjectId = projectId, Kind = (PinKind)kindRaw, ItemId = itemId, SortOrder = sortOrder });
        }
        return list;
    }

    private static List<Lane> ReadLanes(ref Reader r, string[] table)
    {
        var count = r.ReadCount();
        var list = new List<Lane>(count);
        for (var i = 0; i < count; i++)
        {
            var statusRaw = r.ReadByte();
            if (statusRaw > (byte)TaskStatus.Done)
                throw new CoreException(CoreErrorKind.Storage, $"Invalid TaskStatus wire value {statusRaw}.");
            var id = r.ReadInterned(table);
            var projectId = r.ReadInterned(table);
            var name = r.ReadString();
            var sortOrder = r.ReadSVarint();
            list.Add(new Lane { Id = id, ProjectId = projectId, Name = name, Status = (TaskStatus)statusRaw, SortOrder = sortOrder });
        }
        return list;
    }

    private static List<TaskLabel> ReadLabels(ref Reader r, string[] table)
    {
        var count = r.ReadCount();
        var list = new List<TaskLabel>(count);
        for (var i = 0; i < count; i++)
        {
            var id = r.ReadInterned(table);
            var projectId = r.ReadInterned(table);
            var name = r.ReadString();
            var color = r.ReadInterned(table);
            var sortOrder = r.ReadSVarint();
            list.Add(new TaskLabel { Id = id, ProjectId = projectId, Name = name, Color = color, SortOrder = sortOrder });
        }
        return list;
    }

    private static List<Module> ReadModules(ref Reader r, string[] table)
    {
        var count = r.ReadCount();
        var list = new List<Module>(count);
        for (var i = 0; i < count; i++)
        {
            var flags = r.ReadByte();
            var id = r.ReadInterned(table);
            var projectId = r.ReadInterned(table);
            var name = r.ReadString();
            var description = (flags & 1) != 0 ? r.ReadString() : "";
            var archived = (flags & 2) != 0;
            var sortOrder = r.ReadSVarint();
            list.Add(new Module { Id = id, ProjectId = projectId, Name = name, Description = description, SortOrder = sortOrder, Archived = archived });
        }
        return list;
    }

    private static List<TaskItem> ReadTasks(ref Reader r, string[] table)
    {
        var count = r.ReadCount();
        var list = new List<TaskItem>(count);
        if (count == 0) return list;
        var baseCreated = r.ReadSVarint();
        for (var i = 0; i < count; i++)
        {
            var flags = r.ReadUInt16();
            var priorityRaw = (flags >> 2) & 0x07;
            if (priorityRaw > (int)Priority.Urgent)
                throw new CoreException(CoreErrorKind.Storage, $"Invalid Priority wire value {priorityRaw}.");
            var id = r.ReadId();
            var projectId = r.ReadInterned(table);
            var laneId = r.ReadInterned(table);
            var number = r.ReadSVarint();
            var sortOrder = r.ReadSVarint();
            var createdAt = unchecked(baseCreated + r.ReadSVarint());
            var title = r.ReadString();
            var notes = (flags & (1 << 9)) != 0 ? r.ReadString() : "";
            var dueDate = (flags & (1 << 10)) != 0 ? r.ReadString() : null;
            long? completedAt = (flags & (1 << 11)) != 0 ? unchecked(baseCreated + r.ReadSVarint()) : null;
            var moduleId = (flags & (1 << 12)) != 0 ? r.ReadInterned(table) : null;
            List<string> labelIds;
            if ((flags & (1 << 13)) != 0)
            {
                var lc = r.ReadCount();
                labelIds = new List<string>(lc);
                for (var j = 0; j < lc; j++) labelIds.Add(r.ReadInterned(table));
            }
            else
            {
                labelIds = new List<string>();
            }
            string? commitId = null;
            string? commitDate = null;
            string? cycleId = null;
            long? archivedAt = null;
            string? parentId = null;
            if ((flags & (1 << 14)) != 0)
            {
                var extra = r.ReadByte();
                if ((extra & 1) != 0) commitId = r.ReadString();
                if ((extra & 2) != 0) commitDate = r.ReadString();
                if ((extra & 4) != 0) cycleId = r.ReadInterned(table);
                if ((extra & 8) != 0) archivedAt = unchecked(baseCreated + r.ReadSVarint());
                if ((extra & 16) != 0) parentId = r.ReadInterned(table);
            }
            var agent = (flags & (1 << 15)) != 0 ? r.ReadInterned(table) : "";
            list.Add(new TaskItem
            {
                Id = id,
                ProjectId = projectId,
                LaneId = laneId,
                Number = number,
                Title = title,
                Notes = notes,
                Status = (TaskStatus)(flags & 0x03),
                Priority = (Priority)priorityRaw,
                DueDate = dueDate,
                SortOrder = sortOrder,
                CreatedAt = createdAt,
                CompletedAt = completedAt,
                CommitId = commitId,
                CommitDate = commitDate,
                LabelIds = labelIds,
                Kind = (TaskKind)((flags >> 5) & 0x03),
                CycleId = cycleId,
                ModuleId = moduleId,
                ArchivedAt = archivedAt,
                Agent = agent,
                AgentSession = (AgentSession)((flags >> 7) & 0x03),
                ParentId = parentId,
            });
        }
        return list;
    }

    private static List<string> ReadIdList(ref Reader r)
    {
        var count = r.ReadCount();
        var list = new List<string>(count);
        for (var i = 0; i < count; i++) list.Add(r.ReadId());
        return list;
    }

    private ref struct Reader
    {
        private readonly ReadOnlySpan<byte> span;
        private int pos;

        public Reader(ReadOnlySpan<byte> span)
        {
            this.span = span;
            pos = 0;
        }

        private void Ensure(int needed)
        {
            if (needed < 0 || pos > span.Length - needed)
                throw new CoreException(CoreErrorKind.Storage, "Snapshot wire buffer ended unexpectedly.");
        }

        public byte ReadByte()
        {
            Ensure(1);
            return span[pos++];
        }

        public ushort ReadUInt16()
        {
            Ensure(2);
            var v = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(pos, 2));
            pos += 2;
            return v;
        }

        public ulong ReadUVarint()
        {
            ulong result = 0;
            var shift = 0;
            while (true)
            {
                if (shift >= 64)
                    throw new CoreException(CoreErrorKind.Storage, "Snapshot wire varint overflowed 64 bits.");
                var b = ReadByte();
                if (shift == 63 && (b & 0xFE) != 0)
                    throw new CoreException(CoreErrorKind.Storage, "Snapshot wire varint overflowed 64 bits.");
                result |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
            }
        }

        public int ReadCount()
        {
            var raw = ReadUVarint();
            if (raw > (ulong)(span.Length - pos))
                throw new CoreException(CoreErrorKind.Storage, "Snapshot wire count exceeds remaining buffer size.");
            return (int)raw;
        }

        public long ReadSVarint()
        {
            var zz = ReadUVarint();
            return (long)((zz >> 1) ^ (ulong)-(long)(zz & 1));
        }

        public string ReadString()
        {
            var raw = ReadUVarint();
            if (raw == 0) return "";
            if (raw > (ulong)(span.Length - pos))
                throw new CoreException(CoreErrorKind.Storage, "Snapshot wire string length exceeds remaining buffer.");
            var len = (int)raw;
            var s = Encoding.UTF8.GetString(span.Slice(pos, len));
            pos += len;
            return s;
        }

        public string ReadId()
        {
            var tag = ReadByte();
            if (tag == 1)
            {
                Ensure(16);
                var bytes = span.Slice(pos, 16);
                pos += 16;
                Span<char> chars = stackalloc char[36];
                var c = 0;
                for (var i = 0; i < 16; i++)
                {
                    if (i is 4 or 6 or 8 or 10) chars[c++] = '-';
                    var b = bytes[i];
                    chars[c++] = Hex[b >> 4];
                    chars[c++] = Hex[b & 0x0F];
                }
                return new string(chars);
            }
            if (tag == 0) return ReadString();
            throw new CoreException(CoreErrorKind.Storage, $"Invalid wire ID tag {tag}.");
        }

        public string ReadInterned(string[] table)
        {
            var raw = ReadUVarint();
            if (raw >= (ulong)table.Length)
                throw new CoreException(CoreErrorKind.Storage, $"Snapshot wire string table index {raw} is out of range.");
            return table[(int)raw];
        }

        public string? ReadOptInterned(string[] table)
        {
            var raw = ReadUVarint();
            if (raw == 0) return null;
            var idx = raw - 1;
            if (idx >= (ulong)table.Length)
                throw new CoreException(CoreErrorKind.Storage, $"Snapshot wire optional string table index {idx} is out of range.");
            return table[(int)idx];
        }
    }
}
