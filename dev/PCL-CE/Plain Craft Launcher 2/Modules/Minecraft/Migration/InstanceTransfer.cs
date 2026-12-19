using System.IO;
using System.Text.Json;
using PCL.Core.App;

namespace PCL;

/// <summary>只建立文件清单。解析来源时不使用会回写设置的 McInstance。</summary>
public static class InstanceTransfer
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public static TransferSelection Select(LauncherMigration.GameFolder folder, string id, LauncherMigration.LaunchOptions global)
    {
        TransferGuard.Name(id);
        var options = folder.Instances[id];
        var root = TransferGuard.Root(folder.Path);
        var version = TransferGuard.Under(root, Path.Combine("versions", id));
        return new TransferSelection(root, id)
        {
            Global = global, Options = options, SourceFingerprint = TransferGuard.SourceFingerprint(version, id),
            RunningDirectory = options.RunningDirectory ?? (options.Isolated switch { true => version, false => root, _ => null }),
            ConfirmedData = options.Isolated == true && options.RunningDirectory == null
        };
    }

    public static string Unique(string target, string id, HashSet<string> used)
    {
        TransferGuard.Name(id);
        for (int index = 1; index < 10000; index++)
        {
            var name = index == 1 ? id : $"{id} ({index})";
            var path = TransferGuard.Under(target, name);
            if (!Directory.Exists(path) && !File.Exists(path) && used.Add(name)) return name;
        }
        throw new IOException($"重名过多，请指定新的名称  {id}");
    }

    public static TransferPlan Prepare(string target, List<TransferSelection> items, bool move = false,
        bool allowDownload = false, CancellationToken token = default, IProgress<string>? progress = null)
    {
        if (items.Count == 0) throw new InvalidOperationException("请先勾选实例。");
        var plan = new TransferPlan(target, items, move, allowDownload);
        var versions = TransferGuard.Under(plan.Target, "versions");
        if (File.Exists(target) || File.Exists(versions) ||
            Directory.Exists(plan.Target) && !Directory.Exists(versions) && Directory.EnumerateFileSystemEntries(target).Any(p => !Names.Equals(Path.GetFileName(p), ".piglauncher-transfer")))
            throw new IOException("目标须为已有游戏目录或空目录。");
        if (TransferGuard.Inside(Paths.Data, plan.Target) || TransferGuard.Inside(Paths.SharedData, plan.Target))
            throw new IOException("目标不能放在启动器配置目录内。");
        var used = new HashSet<string>(Names);
        var previousRefs = new HashSet<string>(Names);
        if (Directory.Exists(versions))
        {
            TransferSettings.ValidateTarget(plan.Target);
            foreach (var version in Directory.EnumerateDirectories(versions))
            {
                token.ThrowIfCancellationRequested();
                var manifest = TransferGuard.Under(version, Path.GetFileName(version) + ".json");
                if (!File.Exists(manifest)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllBytes(manifest),
                    new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                foreach (var key in new[] { "inheritsFrom", "jar" })
                    if (doc.RootElement.TryGetProperty(key, out var reference) && reference.ValueKind == JsonValueKind.String)
                        previousRefs.Add(reference.GetString()!);
            }
        }
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            TransferGuard.Name(item.Id);
            TransferGuard.Name(item.TargetId);
            TransferGuard.Separate(item.SourceRoot, plan.Target);
            TransferGuard.Separate(item.InstancePath, plan.Target);
            var fingerprint = TransferGuard.SourceFingerprint(item.InstancePath, item.Id);
            if (item.SourceFingerprint != null && item.SourceFingerprint != fingerprint)
                throw new IOException($"源配置或版本清单已更改，请重新扫描  {item.Id}");
            item.SourceFingerprint = fingerprint;
            if (!File.Exists(TransferGuard.Under(item.InstancePath, item.Id + ".json")))
                throw new FileNotFoundException($"未找到版本描述文件  {item.Id}");
            if (item.ExistingTarget)
            {
                if (move || !used.Add(item.TargetId)) throw new IOException("追加游戏数据需要独立的目标实例。");
                var destination = TransferGuard.Under(versions, item.TargetId);
                if (!File.Exists(TransferGuard.Under(destination, item.TargetId + ".json")) ||
                    !TransferSettings.ExplicitlyIsolated(destination))
                    throw new IOException("仅能向明确开启隔离的已有实例追加数据。");
                item.ExistingFingerprint = TransferJournal.ExistingFingerprint(plan.Target, item.TargetId);
            }
            else
            {
                var original = item.TargetId;
                item.TargetId = Unique(versions, item.TargetId, used);
                if (!Names.Equals(original, item.TargetId)) plan.Warn($"保留目标已有版本，{original} 改为 {item.TargetId}");
            }
        }

        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report($"分析 {item.Id} 的版本和依赖");
            var prefix = Path.Combine("versions", item.TargetId);
            item.CanArchive = false;
            if (!item.ExistingTarget)
            {
                TransferDependencies.Plan(plan, item, item.TargetId, token);
                var prefs = item.IncludedPreferences;
                var settings = TransferSettings.Generate(item.Options, item.Global, isolated: true, preferences: prefs);
                plan.AddBytes(settings, Path.Combine(prefix, "PCL", "config.v1.yml"));
                if (prefs.HasFlag(InstancePreferences.Icon))
                {
                    var logo = TransferGuard.Under(item.InstancePath, @"PCL\Logo.png");
                    if (File.Exists(logo)) plan.AddFile(logo, Path.Combine(prefix, "PCL", "Logo.png"));
                }
            }
            progress?.Report($"核对 {item.Id} 的游戏数据");
            AddData(plan, item, prefix, token);
            if (move && !item.CanArchive)
                plan.Warn($"{item.Id} 的数据不完全独立或有内容未迁移，保留来源。");
        }
        foreach (var file in plan.Files.Where(f => !f.Reuse && f.Relative.StartsWith("versions\\", StringComparison.OrdinalIgnoreCase)))
        {
            var parts = file.Relative.Split('\\');
            if (parts.Length == 3 && previousRefs.Contains(parts[1]) && !Directory.Exists(Path.Combine(versions, parts[1])))
                throw new IOException($"现有版本正引用缺失的 {parts[1]}，为避免影响其运行，请使用新目标或改名。");
        }
        if (!plan.Files.Any(f => !f.Reuse)) throw new IOException("没有选中可新增的文件。");
        if (plan.NeedsRepair && move) throw new IOException("有依赖需要补齐，无法移动。请改用复制或先修复来源。");
        if (plan.AddedSize + plan.Files.Count * 4096L + 16 * 1024 * 1024 > plan.Available)
            throw new IOException("目标磁盘空间不足，未写入任何文件。");
        return plan;
    }

    public static TransferData Category(string name) => name.ToLowerInvariant() switch
    {
        "mods" or "coremods" => TransferData.Mods,
        "config" or "defaultconfigs" or "configureddefaults" or "local" => TransferData.Config,
        "saves" => TransferData.Worlds,
        "resourcepacks" or "shaderpacks" or "texturepacks" => TransferData.Packs,
        "options.txt" or "optionsof.txt" or "optionsshaders.txt" or "servers.dat" or "hotbar.nbt" => TransferData.Game,
        "journeymap" or "xaero" or "xaeroworldmap" or "xaerowaypoints" or "voxelmap" or "schematics" => TransferData.Maps,
        "kubejs" or "scripts" or "crafttweaker" or "openloader" or "patchouli_books" or "datapacks" or
            "resources" or "resource_assorts" or "structures" or "packmenu" or "global_packs" => TransferData.Scripts,
        "screenshots" or "replay_recordings" or "replay_videos" => TransferData.Media,
        "backups" or "simplebackups" => TransferData.Backups,
        _ => TransferData.None
    };

    internal static bool Appendable(string name) => name.ToLowerInvariant() is
        "saves" or "screenshots" or "schematics" or "replay_recordings" or "resourcepacks" or "shaderpacks";

    internal static bool LauncherMetadata(string name) => name.ToLowerInvariant() is
        "pcl" or "pcl.ini" or ".piglauncher" or ".hmcl" or "hmclversion.cfg" or "modpack.cfg" or "usercache.json" or
        "launcher_profiles.json" or "launcher_accounts.json" or "launcher_profiles_microsoft_store.json" or
        "launcher_skins.json" or "usernamecache.json" or "accounts.json" or "authlib-injector.log" or "realms_persistence.json";

    public static bool Extra(string name, string id)
    {
        if (Category(name) != TransferData.None || name.StartsWith('.') || name.EndsWith("-natives", StringComparison.OrdinalIgnoreCase) ||
            Names.Equals(name, id + ".json") || Names.Equals(name, id + ".jar")) return false;
        return !LauncherMetadata(name) && name.ToLowerInvariant() is not ("libraries" or "assets" or "versions" or "logs" or
            "crash-reports" or "downloads" or "natives" or "runtime" or "cache" or "server-resource-packs") &&
            Path.GetExtension(name).ToLowerInvariant() is not (".bat" or ".ps1" or ".cmd" or ".lnk" or ".url" or ".dll" or ".exe" or ".log");
    }

    private static void AddData(TransferPlan plan, TransferSelection item, string prefix, CancellationToken token)
    {
        var files = item.FileSelection?.ForPlan(item, token);
        if (item.RunningDirectory == null)
        {
            if ((item.Data & ~TransferData.Preferences) != TransferData.None)
                throw new InvalidDataException($"无法判断 {item.Id} 的游戏数据位置，请明确选择运行目录。");
            return;
        }
        var data = TransferGuard.Root(item.RunningDirectory);
        var independent = Names.Equals(data, item.InstancePath);
        if (!item.ConfirmedData && (files != null || (item.Data & ~TransferData.Preferences) != TransferData.None))
            throw new InvalidDataException($"请先确认 {item.Id} 的共享或自定义数据来源。");
        TransferGuard.Separate(data, plan.Target);
        var existing = item.ExistingTarget;
        // 手工挑选了版本目录中的文件，不能证明共享或外部运行目录也已迁移。
        bool complete = !existing && independent && item.ConfirmedData && item.Options.Isolated == true &&
            item.Options.RunningDirectory == null && Names.Equals(Path.Combine(item.SourceRoot, "versions", item.Id), data);
        if (!Directory.Exists(data)) throw new DirectoryNotFoundException(data);
        if (!independent) plan.Warn($"{item.Id} 只复制所选的共享或外部数据，源目录保留。");
        foreach (var entry in new DirectoryInfo(data).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            var name = entry.Name;
            var category = Category(name);
            if (category == TransferData.None)
            {
                if (!Extra(name, item.Id)) continue;
                if (!independent || existing || files == null && !item.Extras.Contains(name)) { complete = false; continue; }
            }
            else if (files == null && !item.Data.HasFlag(category)) { complete = false; continue; }
            if (existing && !Appendable(name)) continue;
            if ((existing || category == TransferData.Worlds) && entry is not DirectoryInfo) { complete = false; continue; }
            if (files != null && !files.Includes(entry)) { complete = false; continue; }
            TransferGuard.PathSafe(entry.FullName);
            var relative = Path.Combine(prefix, name);
            if (entry is DirectoryInfo dir && (category == TransferData.Worlds || existing))
            {
                var used = new HashSet<string>(Names);
                foreach (var child in dir.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if (category == TransferData.Worlds && child is not DirectoryInfo) { complete = false; continue; }
                    if (files != null ? !files.Includes(child)
                        : category == TransferData.Worlds && item.Worlds != null && !item.Worlds.Contains(child.Name))
                    {
                        complete = false;
                        continue;
                    }
                    var newName = Unique(Path.Combine(plan.Target, relative), child.Name, used);
                    if (newName != child.Name) plan.Warn($"保留已有数据，{child.Name} 将另存为 {newName}");
                    // 世界和追加的数据包按完整单元复制，同名时整个单元另存。
                    Include(child, Path.Combine(relative, newName), whole: true);
                }
            }
            else Include(entry, relative);
        }
        item.CanArchive = complete;

        void Include(FileSystemInfo entry, string relative, bool whole = false)
        {
            token.ThrowIfCancellationRequested();
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"无法安全复制链接  {entry.FullName}");
            if (entry is DirectoryInfo directory)
            {
                TransferGuard.PathSafe(entry.FullName);
                foreach (var child in directory.EnumerateFileSystemInfos())
                {
                    if (files != null && !whole && !Names.Equals(child.Name, "session.lock") && !files.Includes(child))
                    {
                        complete = false;
                        continue;
                    }
                    Include(child, Path.Combine(relative, child.Name), whole);
                }
            }
            else
            {
                if (Names.Equals(entry.Name, "session.lock"))
                {
                    using var check = File.Open(entry.FullName, FileMode.Open, FileAccess.Read, FileShare.None);
                    return;
                }
                plan.AddFile(entry.FullName, relative);
            }
        }
    }
}
