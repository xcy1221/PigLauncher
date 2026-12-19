using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PCL;

public static partial class TransferJournal
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileId
    {
        public ulong Volume;
        public Guid Index;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share,
        IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out FileId info, uint size);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder name, uint length, uint flags);

    private static SafeFileHandle OpenMetadata(string path)
    {
        TransferGuard.PathSafe(path);
        return CreateFileW(@"\\?\" + Path.GetFullPath(path), 0, FileShare.ReadWrite | FileShare.Delete,
            IntPtr.Zero, FileMode.Open, 0x02000000 /* FILE_FLAG_BACKUP_SEMANTICS */, IntPtr.Zero);
    }

    // 盘符映射和 Windows 短文件名可能通过字符串比较。用卷 GUID 及磁盘上的真实路径再核验。
    private static string PhysicalDirectory(string path)
    {
        var dir = new DirectoryInfo(path);
        var tail = new Stack<string>();
        while (!dir.Exists)
        {
            tail.Push(dir.Name);
            dir = dir.Parent ?? throw new DirectoryNotFoundException(path);
        }
        using var handle = OpenMetadata(dir.FullName);
        var name = new StringBuilder(32768);
        var size = GetFinalPathNameByHandleW(handle, name, (uint)name.Capacity, 1 /* VOLUME_NAME_GUID */);
        if (size == 0 || size >= name.Capacity) throw new IOException($"无法验证磁盘路径 {path}");
        var prefix = name.ToString().TrimEnd('\\') + "\\";
        return tail.Count == 0 ? prefix : prefix + string.Join('\\', tail) + "\\";
    }

    private static void EnsureSeparate(string root, string targetPhysical)
    {
        var source = PhysicalDirectory(root);
        if (source.StartsWith(targetPhysical, StringComparison.OrdinalIgnoreCase) ||
            targetPhysical.StartsWith(source, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("来源与目标指向同一物理目录或相互嵌套，已停止操作。");
    }

    // 不依据目录名或用户可复制的同名文件来判断所有权。只操作迁移时记录过的同卷同一对象。
    internal static string Identity(string path)
    {
        using var handle = OpenMetadata(path);
        if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, 18 /* FileIdInfo */, out var info,
                (uint)Marshal.SizeOf<FileId>()) || info.Index == Guid.Empty)
            throw new IOException($"无法验证本地文件标识，已停止操作 {path}");
        return $"{info.Volume:x}-{info.Index:N}";
    }

    private static IEnumerable<string> Tree(string path)
    {
        TransferGuard.PathSafe(path);
        if (File.Exists(path)) { yield return path; yield break; }
        var pending = new Stack<string>();
        pending.Push(path);
        while (pending.TryPop(out var dir))
        {
            foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException($"迁移不跟随链接 {entry.FullName}");
                TransferGuard.Name(entry.Name);
                if (entry is DirectoryInfo) pending.Push(entry.FullName);
                else yield return entry.FullName;
            }
        }
    }

    private static void VerifyUnit(Job job, Unit unit, string path, bool published, CancellationToken token)
    {
        if (Identity(path) != unit.Identity) throw new IOException($"迁入内容已被替换 {path}");
        var prefix = unit.Relative + "\\";
        var version = unit.Relative.Count(c => c == '\\') == 1;
        var expected = job.Files.Where(f => Names.Equals(f.Relative, unit.Relative) ||
                                             f.Relative.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(f => f.Relative, Names);
        foreach (var file in Tree(path))
        {
            token.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(path, file);
            var key = relative == "." ? unit.Relative : prefix + relative;
            var included = expected.Remove(key, out var entry);
            if (published && !included && version && relative is @"PCL\config.v1.yml.bak" or @"PCL\JarInJar.bin")
            {
                using var check = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
                continue;
            }
            if (!included || Digest(file, token, published ? FileShare.None : FileShare.Read) != entry!.Hash)
                throw new IOException($"迁入内容有变化，已保留 {file}");
        }
        if (expected.Count > 0) throw new IOException($"有缺失文件，已停止操作 {expected.Keys.First()}");
    }

    private static string SourceFingerprint(Job job, VersionInfo version, string path, CancellationToken token)
    {
        if (Identity(path) != version.Identity) throw new IOException($"源版本已被替换 {path}");
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var sourceFiles = job.Files.Select(f => f.Source).OfType<string>().ToHashSet(Names);
        foreach (var file in Tree(path).OrderBy(x => x, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(path, file);
            var top = relative.Split('\\')[0];
            if (!sourceFiles.Contains(file) && !Names.Equals(relative, version.Id + ".json") &&
                !(Names.Equals(top, "saves") && Names.Equals(Path.GetFileName(file), "session.lock")) &&
                top is not ("PCL" or ".hmcl" or "hmclversion.cfg" or "logs" or "crash-reports" or ".fabric" or
                            "downloads" or "usercache.json" or "realms_persistence.json" or "command_history.txt") &&
                !Names.Equals(top, version.Id + "-natives"))
                throw new IOException($"源版本中仍有未迁移文件 {relative}");
            var hash = Digest(file, token, FileShare.None);
            digest.AppendData(Encoding.UTF8.GetBytes(relative + "\0" + hash));
        }
        return Convert.ToHexString(digest.GetHashAndReset());
    }

    // 只有其他版本清单能完整读取、且未引用待归档版本时才允许从 versions 移出。
    private static void CheckReferences(string root, IEnumerable<string> removing, bool checkBatch = false)
    {
        var ids = removing.ToHashSet(Names);
        if (ids.Count == 0) return;
        var versions = TransferGuard.Under(root, "versions");
        if (!Directory.Exists(versions)) return;
        foreach (var directory in new DirectoryInfo(versions).EnumerateDirectories())
        {
            TransferGuard.PathSafe(directory.FullName);
            if (ids.Contains(directory.Name) && !checkBatch) continue;
            // 禁止在一组归档中先移走仍供另一源版本使用的父版本。
            var own = ids.Remove(directory.Name);
            var manifest = TransferGuard.Under(directory.FullName, directory.Name + ".json");
            if (!File.Exists(manifest)) throw new IOException($"其他实例的依赖无法确认 {directory.Name}");
            CheckJson(manifest);
            foreach (var settings in new[] { "hmclversion.cfg", @".hmcl\config\instance-game-settings.json" })
            {
                var path = TransferGuard.Under(directory.FullName, settings);
                if (File.Exists(path)) CheckJson(path);
            }
            if (own) ids.Add(directory.Name);
        }
        foreach (var profile in new[] { "launcher_profiles.json", "launcher_profiles_microsoft_store.json" })
        {
            var path = TransferGuard.Under(root, profile);
            if (File.Exists(path)) CheckJson(path);
        }

        void CheckJson(string path)
        {
            using var input = File.OpenRead(path);
            if (input.Length > 32 * 1024 * 1024) throw new IOException($"无法确认版本引用 {path}");
            using var doc = JsonDocument.Parse(input, new JsonDocumentOptions
                { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (doc.RootElement.ValueKind != JsonValueKind.Object || References(doc.RootElement))
                throw new IOException($"其他实例或档案可能依赖该版本，已保留原目录 {path}");
        }

        bool References(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.Array) return node.EnumerateArray().Any(References);
            if (node.ValueKind == JsonValueKind.Object) return node.EnumerateObject().Any(p => References(p.Value));
            if (node.ValueKind != JsonValueKind.String) return false;
            var value = node.GetString()!.Replace('/', '\\');
            return ids.Contains(value) || (value.Contains('\\') &&
                ids.Any(id => (value + "\\").Contains(@"versions\" + id + "\\", StringComparison.OrdinalIgnoreCase)));
        }
    }

    private static void PrepareArchive(Job job, CancellationToken token)
    {
        foreach (var group in job.Versions.GroupBy(v => v.Root, Names))
            CheckReferences(group.Key, group.Select(v => v.Id), checkBatch: true);
        var seen = new HashSet<string>(Names);
        foreach (var version in job.Versions)
        {
            var dir = Folder(version.Root, version.Id);
            if (!seen.Add(Identity(dir))) throw new IOException("无法归档重复选择的源目录。");
            version.RootIdentity = Identity(version.Root);
            version.Identity = Identity(dir);
            version.Snapshot = SourceFingerprint(job, version, dir, token);
        }
    }

    // 文件系统没有跨多个目录的原子重命名。如某一步被占用，按反向顺序恢复本次移动。
    // 只回退身份仍匹配且原位置未被占用的对象。断电或恢复失败时由已落盘的阶段继续。
    private static void MoveBatch(IEnumerable<(string From, string To, string Expected)> moves)
    {
        var moved = new Stack<(string From, string To, string Expected)>();
        try
        {
            foreach (var step in moves)
            {
                if (Identity(step.From) != step.Expected)
                    throw new IOException($"目录或文件已被替换 {step.From}");
                Relocate(step.From, step.To);
                moved.Push(step);
            }
        }
        catch (Exception failure)
        {
            var incomplete = false;
            while (moved.TryPop(out var step))
            {
                try
                {
                    if (Exists(step.From) || Identity(step.To) != step.Expected) incomplete = true;
                    else Relocate(step.To, step.From);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    incomplete = true;
                }
            }
            if (incomplete) throw new IOException("目录变更中断，已保留文件。请在迁移记录中检查并继续恢复。", failure);
            throw;
        }
    }

    private static string ArchivePath(Job job, VersionInfo v) =>
        TransferGuard.Under(Working(v.Root, job), Path.Combine("archived", v.Id));

    public static void Archive(string id) => Locked(() =>
    {
        var job = Load(id);
        if (!job.Move || job.NoArchive != null || job.Phase is not (Phase.Copied or Phase.Archiving))
            throw new IOException("此迁移不能归档源实例。");
        CheckPlan(job);
        foreach (var unit in job.Units) VerifyUnit(job, unit, TransferGuard.Under(job.Target, unit.Relative), true, default);
        foreach (var item in job.Files.Where(f => f.Reuse || !f.Relative.StartsWith(@"versions\", StringComparison.Ordinal)))
            RequireDigest(item, TransferGuard.Under(job.Target, item.Relative), default);
        foreach (var version in job.Versions)
            TransferGuard.ReleaseInstance(Folder(version.Root, version.Id));
        foreach (var group in job.Versions.GroupBy(v => v.Root, Names))
            CheckReferences(group.Key, group.Select(v => v.Id), checkBatch: true);
        foreach (var version in job.Versions)
        {
            if (Identity(version.Root) != version.RootIdentity) throw new IOException($"源游戏目录已被替换 {version.Root}");
            var source = Folder(version.Root, version.Id);
            var archive = ArchivePath(job, version);
            if (job.Phase == Phase.Archiving && !Exists(source) && Identity(archive) == version.Identity) continue;
            if (Exists(archive) || version.Snapshot != SourceFingerprint(job, version, source, default))
                throw new IOException($"源实例内容有变化，无法归档 {version.Id}");
        }
        Save(job, Phase.Archiving);
        MoveBatch(job.Versions.Where(v => Exists(Folder(v.Root, v.Id)))
            .Select(v => (Folder(v.Root, v.Id), ArchivePath(job, v), v.Identity!)));
        Save(job, Phase.Archived);
    });

    public static void Undo(string id) => Locked(() =>
    {
        var job = Load(id);
        if (job.Phase == Phase.Undone) return;
        var restoring = job.Phase is Phase.Archived or Phase.Archiving;

        // 先还原已经归档的源目录。原位置有新实例时停下，绝不合并或覆盖。
        if (restoring)
        {
            foreach (var version in job.Versions)
            {
                if (Identity(TransferGuard.Root(version.Root)) != version.RootIdentity)
                    throw new IOException($"源目录已被替换，请手动检查归档 {ArchivePath(job, version)}");
                var archive = ArchivePath(job, version);
                var source = Folder(version.Root, version.Id);
                if (Exists(archive) ? Exists(source) || Identity(archive) != version.Identity : Identity(source) != version.Identity)
                    throw new IOException($"源实例原位置被占用或归档被替换 {source}");
            }
            MoveBatch(job.Versions.Where(v => Exists(ArchivePath(job, v)))
                .Select(v => (ArchivePath(job, v), Folder(v.Root, v.Id), v.Identity!)));
            // 此时旧版本已恢复，即使目标因有新存档而无法撤销，也保留两份。
            job.NoArchive = "已还原源实例。";
            Save(job, Phase.Copied);
        }

        try { CheckPlan(job); }
        catch (Exception ex) when (restoring && ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new IOException("已恢复源实例。目标目录不可用或有变化，未撤销目标内容。", ex);
        }
        if (job.Phase == Phase.Publishing)
            job.Units.RemoveAll(unit => Exists(TransferGuard.Under(Stage(job), unit.Relative)));

        string Backup(Unit unit) => TransferGuard.Under(Working(job.Target, job), Path.Combine("undone", unit.Relative));
        var pending = new List<Unit>();
        foreach (var unit in job.Units)
        {
            var dest = TransferGuard.Under(job.Target, unit.Relative);
            var backup = Backup(unit);
            if (job.Phase == Phase.Undoing && !Exists(dest) && Identity(backup) == unit.Identity) continue;
            if (Exists(backup) || Identity(dest) != unit.Identity) throw new IOException($"目标发生变化 {dest}");
            pending.Add(unit);
        }
        foreach (var version in pending.Select(u => u.Relative.Split('\\')[1]).Distinct(Names))
            TransferGuard.ReleaseInstance(Folder(job.Target, version));
        CheckReferences(job.Target, job.Units.Where(u => u.Relative.Count(c => c == '\\') == 1)
            .Select(u => u.Relative.Split('\\')[1]));
        foreach (var unit in pending)
            VerifyUnit(job, unit, TransferGuard.Under(job.Target, unit.Relative), true, default);
        Save(job, Phase.Undoing);
        MoveBatch(pending.AsEnumerable().Reverse()
            .Select(unit => (TransferGuard.Under(job.Target, unit.Relative), Backup(unit), unit.Identity)));
        // 不清理共享依赖；它们可能已被其他版本使用。
        Save(job, Phase.Undone);
    });
}
