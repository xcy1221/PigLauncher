using System.Globalization;
using System.IO;
using System.Text;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;
using Options = PCL.LauncherMigration.LaunchOptions;

namespace PCL;

/// <summary>跨目录迁移只解析源文件，不调用可能初始化隔离设置或回写缓存的 McInstance。</summary>
public static partial class TransferSettings
{
    /// <summary>向已有实例追加数据需由目标 PL 明确开启隔离，不能依赖来源判定规则。</summary>
    public static bool ExplicitlyIsolated(string instancePath)
    {
        var version = new DirectoryInfo(LauncherMigration.LocalDirectory(instancePath));
        if (!version.Exists) return false;
        ValidateInstance(version);
        return LauncherMigration.ReadExplicitIsolation(version.FullName);
    }

    public static Options ReadInstance(string instancePath)
    {
        var version = new DirectoryInfo(LauncherMigration.LocalDirectory(instancePath));
        if (!version.Exists) throw new DirectoryNotFoundException(instancePath);
        ValidateInstance(version);
        var options = new Options();
        LauncherMigration.ReadPclInstance(version.FullName, options);
        LauncherMigration.ReadLocalHmcl(version, options);
        return options;
    }

    // 仅凭根目录存在 mods 或 saves，不能断定它们属于某一实例。
    internal static void ResolveRunningDirectory(Options options, string instance, string? root)
    {
        if (options.Isolated != null || options.RunningDirectory != null) return;
        static bool HasData(string directory)
        {
            string mods = Path.Combine(directory, "mods"), saves = Path.Combine(directory, "saves");
            TransferGuard.PathSafe(mods);
            TransferGuard.PathSafe(saves);
            return (Directory.Exists(mods) && Directory.EnumerateFiles(mods).Any()) ||
                   (Directory.Exists(saves) && Directory.EnumerateDirectories(saves).Any());
        }

        if (HasData(instance) && (root == null || !HasData(root))) options.Isolated = true;
    }

    internal static Options ForTarget(Options options, Options? global, InstancePreferences preferences)
    {
        static string? Text(string? value) =>
            !string.IsNullOrWhiteSpace(value) && value.Length <= 512 && !value.Any(char.IsControl) ? value : null;
        var result = new Options();
        if (preferences.HasFlag(InstancePreferences.Title)) result.Title = Text(options.Title);
        if (preferences.HasFlag(InstancePreferences.Description)) result.Description = Text(options.Description);
        if (preferences.HasFlag(InstancePreferences.Starred)) result.Starred = options.Starred;
        if (preferences.HasFlag(InstancePreferences.LaunchCount) && options.LaunchCount is >= 0 and < int.MaxValue)
            result.LaunchCount = options.LaunchCount;
        // 跟随来源全局的实例在目标上可固定为来源的有效值。不改目标启动器的全局设置。
        var memory = preferences.HasFlag(InstancePreferences.Memory)
            ? options.MemoryMode is null or 2 ? global : options
            : null;
        if (memory is { MemoryMode: 1, MemoryTick: >= 0 and <= 153 })
        {
            int max = memory.MemoryTick.Value;
            result.MemoryMode = 1;
            result.MemoryTick = max;
            result.InitialTick = Math.Clamp(memory.InitialTick ?? 0, 0, max);
        }
        else if (memory?.MemoryMode == 0) result.MemoryMode = 0;

        if (preferences.HasFlag(InstancePreferences.TypeInfo) && options.TypeInfo is { } type &&
            type.All(c => char.IsLetterOrDigit(c) || " ._-".Contains(c)) &&
            !type.TrimStart().StartsWith('-')) result.TypeInfo = Text(type);
        if (preferences.HasFlag(InstancePreferences.LastPlayed) &&
            DateTime.TryParseExact(options.LastPlayed, "O", CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var lastPlayed))
            result.LastPlayed = lastPlayed.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        return result;
    }

    /// <summary>生成新实例配置。显式记录隔离，避免目标的全局默认值改变存档位置。</summary>
    public static byte[] Generate(Options options, Options? global, bool isolated, InstancePreferences preferences)
    {
        var node = new YamlMappingNode();
        void Number(string key, int value) => node.Add(key, value.ToString(CultureInfo.InvariantCulture));
        void Flag(string key, bool value) => node.Add(key, value ? "true" : "false");
        void Text(string key, string? value)
        {
            if (value != null) node.Add(key, new YamlScalarNode(value) { Style = ScalarStyle.DoubleQuoted });
        }

        var target = ForTarget(options, global, preferences);
        Flag("VersionArgumentIndieV2", isolated);
        Number("VersionRamType", target.MemoryMode ?? 2);
        if (target.MemoryTick is { } max) Number("VersionRamCustom", max);
        if (target.InitialTick is { } min) Number("VersionRamCustomInitial", min);
        Text("VersionArgumentTitle", target.Title);
        Text("VersionArgumentInfo", target.TypeInfo);
        Text("CustomInfo", target.Description);
        if (target.Starred is { } star) Flag("IsStar", star);
        if (target.LaunchCount is { } count) Number("VersionLaunchCount", count);
        Text("PigLastPlayed", target.LastPlayed);

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        new YamlStream(new YamlDocument(node)).Save(writer, assignAnchors: false);
        return Encoding.UTF8.GetBytes(writer.ToString());
    }
}

public sealed partial class LauncherMigration
{
    internal static bool ReadExplicitIsolation(string instancePath)
    {
        string config = Path.Combine(instancePath, "PCL", "config.v1.yml");
        if (!File.Exists(config)) config = Path.ChangeExtension(config, ".json");
        if (!File.Exists(config)) return false;
        var values = PclReadFile(config);
        if (values.ContainsKey("VersionArgumentIndieV2"))
            return values.Keys.Contains("VersionArgumentIndieV2", StringComparer.Ordinal) &&
                   values.Flag("VersionArgumentIndieV2") == true;
        return values.Keys.Contains("VersionArgumentIndie", StringComparer.Ordinal) &&
               values.Number("VersionArgumentIndie", 2) == 1;
    }

    private void ReadStandaloneFolder(string root)
    {
        string path = Directory.Exists(Path.Combine(root, "versions")) ? root : Path.Combine(root, ".minecraft");
        if (AddFolder(root, path) is not { } folder) return;
        Selected = folder;
        string ini = Path.Combine(folder.Path, "PCL.ini");
        if (File.Exists(ini)) TryRead(ini, () => folder.SelectedInstance = PclReadFile(ini).Text("Version"));
        foreach (var (id, options) in folder.Instances)
        {
            var version = new DirectoryInfo(Path.Combine(folder.Path, "versions", id));
            TryRead(version.FullName, () =>
            {
                ReadPclInstance(version.FullName, options);
                ReadLocalHmcl(version, options, this);
            });
        }
    }

    // 裸目录只能确认实例自身的 HMCL 设置。缺少启动器的父预设时，不随意套用本机预设。
    internal static void ReadLocalHmcl(DirectoryInfo version, Options options, LauncherMigration? scan = null)
    {
        var game = version.Parent?.Name.Equals("versions", StringComparison.OrdinalIgnoreCase) == true
            ? version.Parent.Parent : null;
        if (game != null &&
            (File.Exists(Path.Combine(version.FullName, "hmclversion.cfg")) ||
             File.Exists(Path.Combine(version.FullName, ".hmcl", "config", "instance-game-settings.json")) ||
             File.Exists(Path.Combine(version.FullName, "modpack.cfg"))))
        {
            var folder = new GameFolder(game.FullName, game.Name);
            var hmcl = new Options();
            folder.Instances.Add(version.Name, hmcl);
            var reader = scan ?? new LauncherMigration { ForTransfer = true };
            var root = game.Name.Equals(".minecraft", StringComparison.OrdinalIgnoreCase) ? game.Parent?.FullName : null;
            reader.HmclInstances(root ?? game.FullName, false, new() { [folder] = null }, new(), null);
            if (options.Isolated == null)
            {
                options.Isolated = hmcl.Isolated;
                options.RunningDirectory = hmcl.RunningDirectory;
            }
            else if (hmcl.RunningDirectory != null || hmcl.Isolated != null && options.Isolated != hmcl.Isolated)
            {
                // 目录中留有两套互相冲突的明确记录，必须由用户确认。
                options.Isolated = null;
                scan?.Warnings.Add($"{version.Name} 的 PCL 与 HMCL 运行目录不一致，请手动选择。");
                return;
            }
            if (options.MemoryMode == null && hmcl.MemoryMode != null)
            {
                options.MemoryMode = hmcl.MemoryMode;
                options.MemoryTick = hmcl.MemoryTick;
                options.InitialTick = hmcl.InitialTick;
            }
        }

        if (scan is null || scan.ForTransfer)
            TransferSettings.ResolveRunningDirectory(options, version.FullName, game?.FullName);
    }
}
