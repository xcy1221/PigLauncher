using System.IO;
using PCL.Core.App;
using PCL.Core.App.Configuration;

namespace PCL;

public sealed partial class LauncherMigration
{
    // 类型化的白名单是扫描结果到配置服务的唯一入口。即便源文件含有登录信息、脚本或
    // 可执行路径，也不允许按任意键名写回。保留显式设置的默认值（如关闭版本隔离）。
    private sealed record Setting(string Group, string Key, object Value, Func<bool> Exists, Func<bool> Matches, Action Write);

    private List<Setting> Settings(LaunchOptions o, string? path)
    {
        List<Setting> items = [];
        void Add<T>(string group, ConfigItem<T> key, T value) => items.Add(new Setting(group, key.Key, value!,
            () => !key.IsDefault(path),
            () => EqualityComparer<T>.Default.Equals(key.GetValue(path), value),
            () => key.SetValue(value, path, forceNewValue: true)));

        bool global = path == null;
        var memory = o.MemoryTick is >= 0 and <= 153 ? o.MemoryTick : null;
        if (o.MemoryMode is 0 or 2 || (o.MemoryMode == 1 && memory != null))
            Add("内存", global ? Config.Launch.MemoryAllocationModeConfig : Config.Instance.MemorySolutionConfig, o.MemoryMode.Value);
        if (memory is { } max)
        {
            Add("内存", global ? Config.Launch.CustomMemorySizeConfig : Config.Instance.CustomMemorySizeConfig, max);
            // 手动内存的初始刻度未保存时使用默认 0，避免保留目标此前的独立初始值。
            if (o.MemoryMode == 1 || o.InitialTick is >= 0 and <= 153)
                Add("内存", global ? Config.Launch.CustomInitialMemorySizeConfig : Config.Instance.CustomInitialMemorySizeConfig,
                    Math.Clamp(o.InitialTick ?? 0, 0, max));
        }
        if (o.Title is { Length: > 0 } title)
            Add("窗口标题", global ? Config.Launch.TitleConfig : Config.Instance.TitleConfig, title);
        if (o.TypeInfo is { Length: > 0 } type && type.All(c => char.IsLetterOrDigit(c) || " ._-".Contains(c)))
            Add("版本信息", global ? Config.Launch.TypeInfoConfig : Config.Instance.TypeInfoConfig, type);
        if (global)
        {
            if (_pigSettings != null)
            {
                var pig = Config.Preference.Pig;
                if (_pigSettings.Flag("PigShowMascot") is { } mascot) Add("猪咪外观", pig.EnabledConfig, mascot);
                if (_pigSettings.Flag("PigUseIllustrations") is { } illustrations) Add("猪咪外观", pig.UseIllustrationsConfig, illustrations);
                if (_pigSettings.Flag("PigRotateMascot") is { } rotate) Add("猪咪外观", pig.RotateConfig, rotate);
                if (_pigSettings.Flag("PigReverseRotation") is { } reverse) Add("猪咪外观", pig.ReverseConfig, reverse);
                if (_pigSettings.Number("PigRotationSpeed", 120) is { } speed) Add("猪咪外观", pig.SpeedConfig, speed);
                if (_pigSettings.Number("PigMascotSize", 140, 60) is { } size) Add("猪咪外观", pig.SizeConfig, size);
                if (_pigSettings.Number("PigCameraTilt", 35) is { } tilt) Add("猪咪外观", pig.TiltConfig, tilt);
                if (_pigSettings.GetValueOrDefault("PigHomeScene") is { } scene && PigArtwork.SceneOptions.Any(s => s.Key == scene))
                    Add("首页场景", pig.HomeSceneConfig, scene);
                if (_pigSettings.Number("PigInstanceListGrouping", 3) is { } grouping)
                    Add("实例分组", Config.Preference.InstanceListGroupingConfig, grouping);
            }
            if (o.Isolation is { } isolation) Add("版本隔离", Config.Launch.IndieSolutionV2Config, isolation);
            if (o.Visibility is { } visibility) Add("启动后行为", Config.Launch.LauncherVisibilityConfig, (LauncherVisibility)visibility);
            if (o.Priority is { } priority) Add("进程优先级", Config.Launch.ProcessPriorityConfig, (GameProcessPriority)priority);
            if (o.WindowMode is { } mode) Add("窗口", Config.Launch.GameWindowModeConfig, (GameWindowSizeMode)mode);
            if (o.Width is { } width) Add("窗口", Config.Launch.GameWindowWidthConfig, width);
            if (o.Height is { } height) Add("窗口", Config.Launch.GameWindowHeightConfig, height);
            if (o.FileSource is { } files) Add("文件下载源", Config.Download.FileSourceConfig, files);
            if (o.VersionSource is { } versions) Add("版本列表源", Config.Download.VersionListSourceConfig, versions);
        }
        else
        {
            if (o.Isolated is { } isolated) Add("版本隔离", Config.Instance.IndieV2Config, isolated);
            if (o.Starred is { } star) Add("收藏", States.Instance.StarredConfig, star);
            if (o.Description is { } info) Add("描述", States.Instance.CustomInfoConfig, info);
            if (o.LaunchCount is { } count) Add("启动次数", States.Instance.LaunchCountConfig, count);
            if (o.LastPlayed is { } date) Add("上次游玩", States.Instance.LastPlayedConfig, date);
        }
        return items;
    }

    public string GlobalPreview => string.Join("、", Settings(Global, null).Select(x => x.Group).Distinct());

    public record Result(int Added, int Updated, int Kept, string? Active);

    // 简单迁移沿用游戏目录。确认后、配置提供方首次访问前留存该批次可被更新的本地文件。
    private void BackupBeforeApply(IReadOnlyList<GameFolder> folders, bool global)
    {
        var backup = TransferGuard.Under(Paths.Data, Path.Combine("Transfers", "SettingBackups",
            $"mount-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"));
        var sources = new List<string>();
        void Preserve(string path)
        {
            TransferGuard.PathSafe(path);
            if (!File.Exists(path)) return;
            var name = $"{sources.Count:D5}-{Path.GetFileName(path)}";
            Directory.CreateDirectory(backup);
            using var input = File.OpenRead(path);
            if (input.Length > 16 * 1024 * 1024) throw new InvalidDataException($"配置文件过大，未应用迁移  {path}");
            using var output = new FileStream(TransferGuard.Under(backup, name), FileMode.CreateNew, FileAccess.Write);
            input.CopyTo(output);
            output.Flush(true);
            sources.Add(name + "\t" + path);
        }
        if (global || folders.Count != 0) Preserve(ConfigService.LocalConfigPath);
        foreach (var folder in folders)
        {
            Preserve(TransferGuard.Under(folder.Path, "PCL.ini"));
            foreach (var id in folder.Instances.Keys)
            {
                TransferGuard.Name(id);
                var version = TransferGuard.Under(folder.Path, Path.Combine("versions", id));
                // 原地接入后加载器也可能写入隔离状态，未导入额外设置的版本同样留存备份。
                var file = TransferGuard.Under(version, @"PCL\config.v1.yml");
                Preserve(file);
                Preserve(file + ".bak");
                if (!File.Exists(file)) Preserve(Path.ChangeExtension(file, ".json"));
            }
        }
        if (sources.Count != 0)
        {
            using var index = new StreamWriter(File.Open(TransferGuard.Under(backup, "paths.tsv"), FileMode.CreateNew, FileAccess.Write));
            foreach (var entry in sources) index.WriteLine(entry);
        }
    }

    public Result Apply(IReadOnlyList<GameFolder> folders, bool global, bool overwrite, bool switchFolder)
    {
        if (ForTransfer) throw new InvalidOperationException("跨目录预览不能用于原地挂载。");
        // 在读取可能写回的配置提供方前复查所有待挂载目录，任意一个失败都不给已有配置排队写入。
        foreach (var folder in folders)
        {
            if (Folders.GetValueOrDefault(folder.Path) != folder || !Directory.Exists(Path.Combine(folder.Path, "versions")))
                throw new DirectoryNotFoundException();
            TransferSettings.ValidateTarget(folder.Path);
            ModBase.CheckPermissionWithException(folder.Path);
        }
        BackupBeforeApply(folders, global);
        var entries = GameDirectories.Folders.Split('|', StringSplitOptions.RemoveEmptyEntries).ToList();
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var parts = entry.Split('>', 2);
            if (parts.Length == 2) known.TryAdd(parts[1], parts[1]);
        }
        int added = 0, updated = 0, kept = 0;
        var changes = new List<Action>();
        void Plan(LaunchOptions options, string? instance)
        {
            foreach (var group in Settings(options, instance).GroupBy(x => x.Group))
            {
                // 将模式和参数视为一组，避免拼出来源中不存在的内存或窗口组合。
                var conflicts = group.Any(x => x.Exists() && !x.Matches());
                if (conflicts && !overwrite) { kept++; continue; }
                changes.AddRange(group.Where(x => !x.Exists() || !x.Matches()).Select(x => x.Write));
            }
        }
        var active = switchFolder ? folders.FirstOrDefault(f => f == Selected) ?? folders.FirstOrDefault() : null;
        if (global) Plan(Global, null);
        foreach (var folder in folders)
        {
            if (known.TryAdd(folder.Path, folder.Path))
            {
                entries.Add(folder.Name + ">" + folder.Path);
                added++;
            }
            if (folder != active && folder.SelectedInstance is { } saved && folder.Instances.ContainsKey(saved))
            {
                var ini = Path.Combine(known[folder.Path], "PCL.ini");
                var current = ModBase.ReadIni(ini, "Version");
                if (current != saved)
                {
                    if (overwrite || !folder.Instances.ContainsKey(current))
                        changes.Add(() => ModBase.WriteIni(ini, "Version", saved));
                    else kept++;
                }
            }
            foreach (var (id, options) in folder.Instances)
            {
                var instance = Path.Combine(known[folder.Path], "versions", id) + "\\";
                if (File.Exists(Path.Combine(instance, id + ".json"))) Plan(options, instance);
            }
        }
        foreach (var change in changes)
        {
            change();
            updated++;
        }
        if (added > 0) GameDirectories.Folders = string.Join('|', entries);

        if (folders.Count > 0) States.Game.FolderChoiceMade = true;
        if (active == null) return new Result(added, updated, kept, null);
        var path = known[active.Path];
        // SelectedInstance 的观察者会写当前游戏目录的 PCL.ini，必须先切目录。
        States.Game.SelectedFolder = path.StartsWith(ModBase.exePath, StringComparison.Ordinal)
            ? "$" + path[ModBase.exePath.Length..] : path;
        if (active.SelectedInstance is { } selection && active.Instances.ContainsKey(selection))
            States.Game.SelectedInstance = selection;
        return new Result(added, updated, kept, path);
    }
}
