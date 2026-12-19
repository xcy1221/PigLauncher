using System.IO;
using PCL.Core.App.Configuration;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace PCL;

public static partial class TransferSettings
{
    /// <summary>
    /// 挂载前检查所有实例。列表刷新会读取未选中的实例，甚至不含版本清单的子目录。
    /// </summary>
    public static void ValidateTarget(string root, string? staging = null)
    {
        string game = LauncherMigration.LocalDirectory(root);
        string versions = Path.Combine(game, "versions");
        TransferGuard.PathSafe(versions);
        TransferGuard.PathSafe(Path.Combine(game, "PCL.ini"));
        TransferGuard.PathSafe(Path.Combine(game, "launcher_profiles.json"));
        var parents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void ReadVersions(string directory)
        {
            if (!Directory.Exists(directory)) return;
            foreach (var version in new DirectoryInfo(directory).EnumerateDirectories())
            {
                string? parent = ValidateInstance(version);
                if (!string.IsNullOrWhiteSpace(parent) && !parents.TryAdd(version.Name, parent))
                    throw new InvalidDataException($"待提交实例与目标重名  {version.Name}");
            }
        }
        ReadVersions(versions);
        // 提交或断点恢复时，必须按发布后的实际名称合并检查两个目录中的继承链。
        if (staging != null) ReadVersions(TransferGuard.Under(staging, "versions"));

        // 原有加载器会递归合并父版本。避免引入大小写别名、自引用和更长的继承环。
        foreach (var id in parents.Keys)
        {
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string current = id;
            while (parents.TryGetValue(current, out var parent))
            {
                if (!visited.Add(current) || visited.Count > 64)
                    throw new InvalidDataException($"实例 {id} 的父版本存在循环或继承层级过深。");
                current = parent;
            }
        }
    }

    internal static string? ValidateInstance(DirectoryInfo version)
    {
        try
        {
            TransferGuard.PathSafe(version.FullName);
            string config = Path.Combine(version.FullName, "PCL", "config.v1.yml");
            TransferGuard.PathSafe(config);
            TransferGuard.PathSafe(config + ".bak");
            if (File.Exists(config)) ValidateYaml(config);
            else
            {
                string legacy = Path.ChangeExtension(config, ".json");
                TransferGuard.PathSafe(legacy);
                if (LauncherMigration.ReadJson(legacy) is { } json)
                    foreach (var (name, value) in json)
                    {
                        if (value is not JsonValue) throw new InvalidDataException("旧版实例设置应为简单键值对。");
                        ValidateScalar(name, value.ToString());
                    }
            }
            string path = Path.Combine(version.FullName, version.Name + ".json");
            if (!File.Exists(path))
            {
                string[] candidates = Directory.EnumerateFiles(version.FullName, "*.json").Take(2).ToArray();
                if (candidates.Length != 1) return null;
                path = candidates[0];
            }
            string? parent = LauncherMigration.ReadJson(path)?["inheritsFrom"]?.GetValue<string>();
            if (!string.IsNullOrEmpty(parent)) TransferGuard.Name(parent);
            return parent;
        }
        catch (Exception ex) when (LauncherMigration.IsReadError(ex))
        {
            throw new InvalidDataException($"实例 {version.Name} 配置损坏、无法读取或经过目录链接。", ex);
        }
    }

    // 实例配置由简单键值组成。逐个验证事件，禁止别名、锚点和复杂对象，避免循环引用。
    internal static void ValidateYaml(string file)
    {
        using var text = new StringReader(LauncherMigration.ReadText(file));
        var parser = new Parser(text);
        parser.Consume<StreamStart>();
        if (parser.TryConsume<StreamEnd>(out _)) return;
        parser.Consume<DocumentStart>();
        parser.Consume<MappingStart>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (!parser.TryConsume<MappingEnd>(out _))
        {
            var key = parser.Consume<Scalar>();
            var value = parser.Consume<Scalar>();
            if (!key.Anchor.IsEmpty || !value.Anchor.IsEmpty || !key.Tag.IsEmpty || !value.Tag.IsEmpty ||
                !seen.Add(key.Value))
                throw new InvalidDataException("实例配置含重复设置或特殊标记。");
            ValidateScalar(key.Value, value.Value);
        }
        parser.Consume<DocumentEnd>();
        parser.Consume<StreamEnd>();
    }

    private static void ValidateScalar(string key, string value)
    {
        if (!ConfigService.IsInitialized || !ConfigService.TryGetConfigItemNoType(key, out var item) ||
            item.Source != ConfigSource.GameInstance) return;
        if (item.Type == typeof(int) && !int.TryParse(value, out _) ||
            item.Type == typeof(bool) && value is not ("0" or "1") && !bool.TryParse(value, out _))
            throw new InvalidDataException($"实例配置中的 {key} 格式不正确。");
    }
}
