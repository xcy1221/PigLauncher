using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using PCL.Core.App;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace PCL;

public sealed partial class LauncherMigration
{
    // 正式版将这些值保存在注册表，CE 使用 AppData 下的共享 JSON。
    private static readonly string[] PclSharedKeys =
    [
        "LaunchFolders", "LaunchArgumentVisible", "LaunchArgumentPriority",
        "ToolDownloadSource", "ToolDownloadVersion"
    ];

    private PclSettings? _pigSettings;

    internal void ReadPcl(string root, bool pigLauncher = false)
    {
        var directory = new DirectoryInfo(root);
        if (directory.Parent is not null &&
            (directory.Name.Equals("PCL", StringComparison.OrdinalIgnoreCase) && PclLocalFile(root) is not null ||
             pigLauncher && directory.Name.Equals(Paths.DataDirectoryName, StringComparison.OrdinalIgnoreCase)))
            root = LocalDirectory(directory.Parent.FullName);

        var local = pigLauncher ? PigLocalFile(root) : PclLocalFile(Path.Combine(root, "PCL"));
        var settings = new PclSettings();
        if (local is not null)
        {
            TryRead(local, () => settings = PclReadFile(local));
            if (pigLauncher)
            {
                _pigSettings = new PclSettings();
                foreach (string key in new[] { "PigShowMascot", "PigUseIllustrations", "PigRotateMascot", "PigReverseRotation",
                             "PigRotationSpeed", "PigMascotSize", "PigCameraTilt", "PigHomeScene", "PigInstanceListGrouping" })
                    if (settings.TryGetValue(key, out var value)) _pigSettings.Add(key, value);
            }
            if (IncludeShared && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PIGLAUNCHER_TEST_ROOT")))
            {
                if (pigLauncher)
                {
                    // 已本地化的目录列表不应再次混入当前用户的旧全局目录。
                    if (settings.Flag("PigFolderChoiceMade") != true)
                        PclReadShared(settings, Paths.SharedData);
                }
                else if (local.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
                    TryRead("PCL", () =>
                    {
                        using var key = Registry.CurrentUser.OpenSubKey(@"Software\PCL");
                        foreach (var name in PclSharedKeys)
                            if (key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is { } value)
                                settings.TryAdd(name, value.ToString()!);
                    });
                else
                {
                    var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                    if (!string.IsNullOrEmpty(roaming))
                        PclReadShared(settings, Path.Combine(roaming, "PCLCE"), Path.Combine(roaming, ".PCLCE"));
                }
            }
        }
        else if (pigLauncher && directory.Name.Equals("PigLauncher", StringComparison.OrdinalIgnoreCase))
            PclReadShared(settings, root);
        else if (!pigLauncher && (directory.Name.Equals("PCLCE", StringComparison.OrdinalIgnoreCase) ||
                 directory.Name.Equals(".PCLCE", StringComparison.OrdinalIgnoreCase)))
            PclReadShared(settings, root);

        settings.PclApply(Global, instance: false);
        foreach (var entry in (settings.GetValueOrDefault("LaunchFolders") ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = entry.IndexOf('>');
            if (separator >= 0 && separator < entry.Length - 1)
                AddFolder(root, PclPath(root, entry[(separator + 1)..]), entry[..separator]);
            else
                Warnings.Add("已跳过格式无效的 PCL 游戏目录记录。");
        }
        if (settings.Text("LaunchFolderSelect", 32767) is { } selected)
            Selected = AddFolder(root, PclPath(root, selected));

        // PCL 不一定保存启动器所在目录和同级的游戏目录。
        if (Directory.Exists(Path.Combine(root, "versions"))) AddFolder(root, root);
        if (Directory.Exists(Path.Combine(root, ".minecraft", "versions"))) AddFolder(root, ".minecraft");
        if (local is not null)
            TryRead(root, () =>
            {
                foreach (var child in Directory.EnumerateDirectories(root))
                    if (Directory.Exists(Path.Combine(child, "versions"))) AddFolder(root, child);
            });

        Selected ??= Folders.Values.FirstOrDefault(f => f.Instances.Count > 0);
        foreach (var folder in Folders.Values)
        {
            if (folder == Selected)
                folder.SelectedInstance = settings.Text("LaunchInstanceSelect") ?? settings.Text("LaunchVersionSelect");
            if (folder.SelectedInstance is null || !folder.Instances.ContainsKey(folder.SelectedInstance))
            {
                folder.SelectedInstance = null;
                var file = Path.Combine(folder.Path, "PCL.ini");
                if (File.Exists(file))
                    TryRead(file, () =>
                    {
                        var name = PclReadFile(file).Text("Version");
                        if (name is not null && folder.Instances.ContainsKey(name)) folder.SelectedInstance = name;
                    });
            }
            foreach (var (name, options) in folder.Instances)
            {
                string instance = Path.Combine(folder.Path, "versions", name);
                if (ForTransfer || pigLauncher)
                {
                    bool preferIni = local?.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) == true;
                    TryRead(instance, () =>
                    {
                        ReadPclInstance(instance, options, preferIni);
                        if (ForTransfer) TransferSettings.ResolveRunningDirectory(options, instance, folder.Path);
                    });
                }
                else
                {
                    // 直接挂载时 CE 配置原地生效，无需再写回。正式版独立读取 Setup.ini。
                    var ini = Path.Combine(instance, "PCL", "Setup.ini");
                    if (File.Exists(ini)) TryRead(ini, () => PclReadFile(ini).PclApply(options, instance: true));
                }
            }
        }
    }

    private string? PigLocalFile(string root)
    {
        var directory = Path.Combine(root, Paths.DataDirectoryName);
        foreach (string name in new[] { "config.v1.yml", "config.v1.json" })
            if (File.Exists(Path.Combine(directory, name))) return Path.Combine(directory, name);
        var legacy = Path.Combine(root, "PCL", "config.v1.yml");
        bool recognized = false;
        if (File.Exists(legacy))
            TryRead(legacy, () => recognized = PclReadFile(legacy).Flag("PigExpandedWindowDefaultApplied") == true);
        return recognized ? legacy : null;
    }

    // 正式版与 CE 的实例文件经常并存，CE 甚至可能只写过列表缓存。保留明确的 false，
    // 仅用另一份配置补缺，不把一个文件的内存模式与另一个文件的内存刻度拼在一起。
    internal static void ReadPclInstance(string path, LaunchOptions options, bool preferIni = false)
    {
        string directory = Path.Combine(path, "PCL");
        string ini = Path.Combine(directory, "Setup.ini");
        string ce = Path.Combine(directory, "config.v1.yml");
        if (!File.Exists(ce)) ce = Path.Combine(directory, "config.v1.json");
        foreach (string file in preferIni ? new[] { ini, ce } : new[] { ce, ini })
        {
            if (!File.Exists(file)) continue;
            var other = new LaunchOptions();
            PclReadFile(file).PclApply(other, instance: true);
            if (options.MemoryMode == null && other.MemoryMode != null)
            {
                options.MemoryMode = other.MemoryMode;
                options.MemoryTick = other.MemoryTick;
                options.InitialTick = other.InitialTick;
            }
            options.Isolated ??= other.Isolated;
            options.Title ??= other.Title;
            options.TypeInfo ??= other.TypeInfo;
            options.Description ??= other.Description;
            options.Starred ??= other.Starred;
            options.LaunchCount ??= other.LaunchCount;
            options.LastPlayed ??= other.LastPlayed;
        }
    }

    private string? PclLocalFile(string directory)
    {
        var yaml = Path.Combine(directory, "config.v1.yml");
        var ini = Path.Combine(directory, "Setup.ini");
        // 旧版 PL 可能在同目录的 PCL 下写过 YAML，优先识别正式版原有的 Setup.ini。
        if (File.Exists(ini))
        {
            if (Path.GetFullPath(directory).Equals(Paths.LegacyData, StringComparison.OrdinalIgnoreCase)) return ini;
            bool oldPl = false;
            if (File.Exists(yaml)) TryRead(yaml, () => oldPl = PclReadFile(yaml).Flag("PigExpandedWindowDefaultApplied") == true);
            if (oldPl) return ini;
        }
        return new[] { yaml, Path.Combine(directory, "config.v1.json"), ini }.FirstOrDefault(File.Exists);
    }

    private static string PclPath(string root, string value) =>
        value.StartsWith('$') ? Path.Join(root, value[1..]) : value;

    private void PclReadShared(PclSettings settings, params string[] directories)
    {
        var path = directories.SelectMany(dir => new[] { Path.Combine(dir, "config.v1.json"), Path.Combine(dir, "config.json") })
            .FirstOrDefault(File.Exists);
        if (path is null) return;
        TryRead(path, () =>
        {
            var shared = ReadJson(path);
            foreach (var key in PclSharedKeys)
                if (shared?[key] is JsonValue value) settings.TryAdd(key, value.ToString());
        });
    }

    // 只提取平铺标量。配置存储提供方可能自动转换文件或更新缓存，不用于只读预览。
    private static PclSettings PclReadFile(string file)
    {
        var result = new PclSettings();
        if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            if (ReadJson(file) is { } json)
                foreach (var (key, value) in json)
                    if (value is JsonValue scalar) result[key] = scalar.ToString();
            return result;
        }
        using var text = new StringReader(ReadText(file));
        if (file.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
        {
            var parser = new Parser(text);
            parser.Consume<StreamStart>();
            if (parser.TryConsume<StreamEnd>(out _)) return result;
            parser.Consume<DocumentStart>();
            parser.Consume<MappingStart>();
            while (!parser.TryConsume<MappingEnd>(out _))
            {
                var key = parser.Consume<Scalar>().Value;
                if (parser.TryConsume<Scalar>(out var scalar)) result[key] = scalar.Value;
                else parser.SkipThisAndNestedEvents();
            }
            parser.Consume<DocumentEnd>();
            parser.Consume<StreamEnd>();
        }
        else
        {
            while (text.ReadLine() is { } line)
            {
                var colon = line.IndexOf(':');
                if (colon > 0) result[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }
        }
        return result;
    }

    private sealed class PclSettings() : Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        public string? Text(string key, int limit = 512) =>
            TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) && value.Length <= limit &&
            !value.Any(char.IsControl) ? value : null;

        public int? Number(string key, int max, int min = 0) =>
            int.TryParse(Text(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) &&
            value >= min && value <= max ? value : null;

        public bool? Flag(string key) => bool.TryParse(Text(key), out var value) ? value :
            Number(key, 1) switch { 1 => true, 0 => false, _ => null };

        private int? EnumId<T>(string key) where T : struct, Enum =>
            Enum.TryParse<T>(Text(key), true, out var value) && Enum.IsDefined(value) ? Convert.ToInt32(value) : null;

        public void PclApply(LaunchOptions options, bool instance)
        {
            var prefix = instance ? "Version" : "Launch";
            options.MemoryMode = Number(prefix + "RamType", instance ? 2 : 1);
            // PCL 与 PL 的分段内存滑块刻度相同。正式版可能省略仍为默认值的刻度。
            options.MemoryTick = Number(prefix + "RamCustom", 153);
            if (options.MemoryMode == 1 && !ContainsKey(prefix + "RamCustom")) options.MemoryTick = 15;
            options.InitialTick = Number(prefix + "RamCustomInitial", 153);
            options.Title = Text(prefix + "ArgumentTitle");
            // 版本信息将直接替换到游戏参数中，禁止嵌套变量、引号和独立参数。
            if (Text(prefix + "ArgumentInfo") is { } info && info.IndexOfAny(['"', '“', '”', '$']) < 0 &&
                !info.EndsWith('\\') && !info.StartsWith('-') && !info.StartsWith('@'))
                options.TypeInfo = info;
            if (instance)
            {
                options.Isolated = Flag("VersionArgumentIndieV2") ??
                    (Number("VersionArgumentIndie", 2) switch { 1 => true, 2 => false, _ => (bool?)null });
                options.Starred = Flag("IsStar");
                options.Description = Text("CustomInfo");
                options.LaunchCount = Number("VersionLaunchCount", int.MaxValue - 1);
                if (DateTime.TryParseExact(Text("PigLastPlayed"), "O", CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out var lastPlayed))
                    options.LastPlayed = lastPlayed.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
                return;
            }
            options.Isolation = Number("LaunchArgumentIndieV2", 4);
            options.Width = Number("LaunchArgumentWindowWidth", 9999, 1);
            options.Height = Number("LaunchArgumentWindowHeight", 9999, 1);
            options.WindowMode = EnumId<GameWindowSizeMode>("LaunchArgumentWindowType");
            var visibility = EnumId<LauncherVisibility>("LaunchArgumentVisible");
            options.Visibility = visibility == (int)LauncherVisibility.ObsoleteCaseDoNotUse ? null : visibility;
            options.Priority = EnumId<GameProcessPriority>("LaunchArgumentPriority");
            options.FileSource = Number("ToolDownloadSource", 2);
            options.VersionSource = Number("ToolDownloadVersion", 2);
        }
    }
}
