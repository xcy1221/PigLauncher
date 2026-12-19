using System.IO;

namespace PCL;

public sealed record TransferFileNode(string Relative, string Name, bool IsDirectory, bool CanExpand, TransferData Category);

/// <summary>
/// 按实例保存已浏览的目录和选择。未展开的子树整体继承父项，只有展开后才允许单独选择其子项。
/// 目录名始终来自实际枚举，外部传入的相对路径只能用于查找已展示的节点。
/// </summary>
public sealed class TransferFileSelection
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private sealed record Level(string Identity, IReadOnlyList<TransferFileNode> Items);
    private readonly object _gate = new();
    private readonly string _id;
    private readonly string _instance;
    private readonly string _instanceIdentity;
    private readonly Dictionary<string, Level> _levels = new(Names);
    private readonly Dictionary<string, TransferFileNode> _nodes = new(Names);
    private readonly Dictionary<string, bool?> _states = new(Names);
    private TransferData _defaults;

    public string Root { get; }
    public bool Append { get; }
    public bool Independent => Names.Equals(Root, _instance);

    private TransferFileSelection(TransferSelection source, bool append)
    {
        TransferGuard.Name(source.Id);
        _id = source.Id;
        _instance = TransferGuard.Root(source.InstancePath);
        _instanceIdentity = TransferJournal.Identity(_instance);
        Root = LauncherMigration.LocalDirectory(TransferGuard.Root(source.RunningDirectory ??
            throw new InvalidDataException("请先选择实际存档和模组所在目录。")));
        Append = append;
        _defaults = source.Data & (append ? TransferData.Append : ~TransferData.Preferences);
        var top = ReadLevel("", default);
        _levels.Add("", top);
        foreach (var item in top.Items)
        {
            _nodes.Add(item.Relative, item);
            bool selected = item.Category == TransferData.None
                ? source.Extras.Contains(item.Name)
                : _defaults.HasFlag(item.Category);
            _states.Add(item.Relative, selected);
            if (item.Category != TransferData.Worlds) continue;

            // 只读取世界名，不枚举区块或其他世界内部文件。共享数据必须逐个世界明确选择。
            var worlds = Children(item.Relative);
            foreach (var world in worlds)
                _states[world.Relative] = selected && (source.Worlds?.Contains(world.Name) ?? Independent);
            _states[item.Relative] = Aggregate(worlds, selected && Independent && source.Worlds == null);
        }
    }

    public static TransferFileSelection Open(TransferSelection source, bool append) => new(source, append);

    private TransferFileSelection(TransferFileSelection original)
    {
        Root = original.Root;
        Append = original.Append;
        _instance = original._instance;
        _instanceIdentity = original._instanceIdentity;
        _id = original._id;
        _defaults = original._defaults;
        _levels = new(original._levels, Names);
        _nodes = new(original._nodes, Names);
        _states = new(original._states, Names);
    }

    public TransferFileSelection Clone()
    {
        lock (_gate) return new TransferFileSelection(this);
    }

    private TransferFileNode Node(string relative) =>
        !string.IsNullOrEmpty(relative) && _nodes.TryGetValue(relative.Replace('/', '\\'), out var item)
            ? item : throw new InvalidDataException("请从已读取的目录中选择文件或文件夹。");

    public IReadOnlyList<TransferFileNode> Children(string relative = "")
    {
        lock (_gate)
        {
            if (relative != "")
            {
                var parent = Node(relative);
                if (!parent.CanExpand) throw new InvalidDataException("此项只能整体迁移。");
                relative = parent.Relative;
            }
            if (_levels.TryGetValue(relative, out var cached)) return cached.Items;
        }

        // 磁盘读取不持锁。发布时使用当前的勾选状态，避免覆盖读取期间做出的修改。
        var level = ReadLevel(relative, default);
        lock (_gate)
        {
            if (_levels.TryGetValue(relative, out var cached)) return cached.Items;
            _levels.Add(relative, level);
            foreach (var item in level.Items)
            {
                _nodes.Add(item.Relative, item);
                _states.Add(item.Relative, _states[relative]);
            }
            return level.Items;
        }
    }

    // 树和迁移计划复用同一套过滤，整目录勾选也不能带入未展示的启动器配置。
    private bool Visible(FileSystemInfo entry, string parent)
    {
        var name = entry.Name;
        if (Names.Equals(name, "session.lock")) return false;
        if (Names.Equals(parent, "saves")) return entry is DirectoryInfo;
        if (parent.Length != 0) return !InstanceTransfer.LauncherMetadata(name);
        var category = InstanceTransfer.Category(name);
        if (Append) return entry is DirectoryInfo && TransferData.Append.HasFlag(category) && InstanceTransfer.Appendable(name);
        if (category == TransferData.None) return Independent && InstanceTransfer.Extra(name, _id);
        return category != TransferData.Worlds || entry is DirectoryInfo;
    }

    private Level ReadLevel(string relative, CancellationToken token)
    {
        var path = relative.Length == 0 ? Root : TransferGuard.Under(Root, relative);
        var identity = TransferJournal.Identity(path);
        bool worlds = Names.Equals(relative, "saves");
        var parentCategory = InstanceTransfer.Category(relative.Split('\\', 2)[0]);
        var entries = new List<TransferFileNode>();
        var seen = new HashSet<string>(Names);
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            var name = entry.Name;
            var directory = entry is DirectoryInfo;
            if (!Visible(entry, relative)) continue;
            var category = relative.Length == 0 ? InstanceTransfer.Category(name) : parentCategory;

            TransferGuard.Name(name);
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException($"迁移不跟随链接或目录联接  {entry.FullName}");
            if (!seen.Add(name)) throw new InvalidDataException($"存在仅大小写不同的同名项  {entry.FullName}");
            bool expandable = directory && !worlds && (!Append || relative.Length == 0);
            entries.Add(new TransferFileNode(Path.Combine(relative, name), name, directory, expandable, category));
        }
        if (TransferJournal.Identity(path) != identity) throw Changed();
        return new Level(identity, Array.AsReadOnly(entries.OrderByDescending(x => x.IsDirectory)
            .ThenBy(x => x.Name, Names).ToArray()));
    }

    public bool? State(string relative)
    {
        lock (_gate) return _states[Node(relative).Relative];
    }

    private bool? Aggregate(IEnumerable<TransferFileNode> items, bool fallback)
    {
        bool? previous = null;
        foreach (var item in items)
        {
            var value = _states[item.Relative];
            if (!value.HasValue || previous.HasValue && previous != value) return null;
            previous = value;
        }
        return previous ?? fallback;
    }

    private void SetSubtree(TransferFileNode node, bool selected)
    {
        _states[node.Relative] = selected;
        if (_levels.TryGetValue(node.Relative, out var level))
            foreach (var child in level.Items) SetSubtree(child, selected);
    }

    public void Set(string relative, bool selected)
    {
        lock (_gate)
        {
            var item = Node(relative);
            if (!Independent && selected && Names.Equals(item.Relative, "saves")) return;
            SetSubtree(item, selected);
            var parent = Path.GetDirectoryName(item.Relative);
            while (!string.IsNullOrEmpty(parent))
            {
                _states[parent] = Aggregate(_levels[parent].Items, selected);
                parent = Path.GetDirectoryName(parent);
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _defaults = TransferData.None;
            foreach (var item in _levels[""].Items) SetSubtree(item, false);
        }
    }

    public bool? CategoryState(TransferData category)
    {
        lock (_gate) return Aggregate(_levels[""].Items.Where(x => x.Category == category),
            category != TransferData.None && _defaults.HasFlag(category));
    }

    public void SetCategory(TransferData category, bool selected)
    {
        if (category is TransferData.None or TransferData.Preferences || !Enum.IsDefined(category) ||
            ((int)category & ((int)category - 1)) != 0 || Append && !TransferData.Append.HasFlag(category)) return;
        if (!Independent && selected && category == TransferData.Worlds) return;
        lock (_gate)
        {
            if (selected) _defaults |= category;
            else _defaults &= ~category;
            foreach (var item in _levels[""].Items)
                if (item.Category == category) SetSubtree(item, selected);
        }
    }

    public TransferData Data
    {
        get
        {
            lock (_gate)
            {
                var data = _defaults;
                foreach (var item in _levels[""].Items) data &= ~item.Category;
                foreach (var item in _levels[""].Items)
                    if (_states[item.Relative] != false) data |= item.Category;
                return data;
            }
        }
    }

    private static InvalidDataException Changed() => new("实例、运行目录或文件列表已变化，请重新读取后再预览。");

    // 预览使用独立副本。复核已展开的目录，新增文件不得绕过用户对同一目录的逐项选择。
    internal TransferFileSelection ForPlan(TransferSelection source, CancellationToken token)
    {
        var copy = Clone();
        if (source.RunningDirectory == null || source.ExistingTarget != Append || !Names.Equals(_id, source.Id) ||
            !Names.Equals(Root, TransferGuard.Root(source.RunningDirectory)) ||
            !Names.Equals(_instance, TransferGuard.Root(source.InstancePath)) ||
            TransferJournal.Identity(_instance) != _instanceIdentity) throw Changed();
        foreach (var (relative, expected) in copy._levels)
        {
            token.ThrowIfCancellationRequested();
            var current = copy.ReadLevel(relative, token);
            if (current.Identity != expected.Identity || !current.Items.SequenceEqual(expected.Items)) throw Changed();
        }
        return copy;
    }

    internal bool Includes(FileSystemInfo entry)
    {
        var relative = Path.GetRelativePath(Root, entry.FullName);
        if (_states.TryGetValue(relative, out var state)) return state != false;
        // 整体选择的未展开目录及完整世界直接沿用父级选择。已展开层内未知项须重新读取。
        var parent = Path.GetDirectoryName(relative)!;
        if (!Visible(entry, parent)) return false;
        if (_levels.ContainsKey(parent)) throw Changed();
        return true;
    }
}
