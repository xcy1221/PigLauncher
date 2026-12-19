using System.Globalization;
using System.IO;

namespace PCL;

public sealed partial class LauncherMigration
{
    // HMCL 3.16 起将目录、选择和游戏预设拆开存储。新配置存在时，避免重新导入已废弃的旧配置。
    internal void ReadHmcl(string root)
    {
        string config = Path.Combine(root, ".hmcl", "config");
        string launcherFile = Path.Combine(config, "launcher-settings.json");
        string presetsFile = Path.Combine(config, "game-settings.json");
        List<string> directoryFiles = [Path.Combine(config, "game-directories.json"), Path.Combine(config, "user-game-directories.json")];
        var presets = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var profiles = new Dictionary<GameFolder, JsonObject?>();
        JsonObject? defaultPreset = null;
        bool modern = directoryFiles.Any(File.Exists) || File.Exists(launcherFile) || File.Exists(presetsFile);
        if (modern)
        {
            // 相对路径保存在工作目录，绝对路径一般在用户级配置。本地记录的同名 ID 优先。
            if (IncludeShared && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PIGLAUNCHER_TEST_ROOT")))
            {
                string? home = Environment.GetEnvironmentVariable("HMCL_USER_HOME");
                if (string.IsNullOrWhiteSpace(home))
                {
                    string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                    if (!string.IsNullOrEmpty(roaming)) home = Path.Combine(roaming, ".hmcl");
                }
                if (!string.IsNullOrWhiteSpace(home))
                    TryRead("HMCL", () => directoryFiles.Add(Path.Combine(
                        LocalDirectory(Path.GetFullPath(home, root)), "config", "user-game-directories.json")));
            }
            JsonObject? launcher = HmclJson(launcherFile);
            if (HmclJson(presetsFile)?["presets"] is JsonArray items)
                foreach (var preset in items.OfType<JsonObject>())
                    if (HmclValue(preset["id"]) is { Length: > 0 } presetId)
                        presets.TryAdd(presetId, preset);
            defaultPreset = HmclPreset(presets, launcher?["defaultGameSettingsPreset"]) ?? presets.Values.FirstOrDefault();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in directoryFiles.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (HmclJson(file)?["directories"] is not JsonArray directories) continue;
                foreach (var entry in directories.OfType<JsonObject>())
                {
                    var id = HmclValue(entry["id"]);
                    if (id != null && !seen.Add(id)) continue;
                    var folder = AddFolder(root, HmclValue(entry["path"]), HmclName(entry["name"]));
                    if (folder == null) continue;
                    profiles[folder] = HmclPreset(presets, entry["legacyGameSettings"]);
                    if (id == null) continue;
                    if (id == HmclValue(launcher?["selectedGameDirectory"])) Selected = folder;
                    if (launcher?["selectedInstance"] is JsonObject selected)
                        folder.SelectedInstance = HmclValue(selected[id]);
                }
            }
        }
        else
        {
            string[] oldFiles = [Path.Combine(root, ".hmcl", "settings.json"), Path.Combine(root, ".hmcl", "hmcl.json"),
                Path.Combine(root, "hmcl.json"), Path.Combine(root, ".hmcl.json")];
            if (oldFiles.FirstOrDefault(File.Exists) is { } file && HmclJson(file) is { } settings &&
                settings["configurations"] is JsonObject configurations)
            {
                foreach (var (name, value) in configurations)
                {
                    if (value is not JsonObject profile) continue;
                    var folder = AddFolder(root, HmclValue(profile["gameDir"]), name);
                    if (folder == null) continue;
                    if (name == HmclValue(settings["last"])) Selected = folder;
                    else if (profiles.ContainsKey(folder)) continue;
                    profiles[folder] = profile["global"] as JsonObject;
                    folder.SelectedInstance = HmclValue(profile["selectedMinecraftVersion"]);
                }
            }
        }

        // 单独选中 .minecraft 时仍可使用实例内部的 HMCL 配置。
        if (profiles.Count == 0)
        {
            string path = Directory.Exists(Path.Combine(root, "versions")) ? root : Path.Combine(root, ".minecraft");
            if (Directory.Exists(Path.Combine(path, "versions")) && AddFolder(root, path) is { } folder)
                profiles.Add(folder, null);
        }
        Selected ??= profiles.Keys.FirstOrDefault(folder => folder.Instances.Count > 0) ?? profiles.Keys.FirstOrDefault();
        if (!modern && Selected != null) defaultPreset = profiles.GetValueOrDefault(Selected);
        if (defaultPreset != null) HmclGlobal(defaultPreset);
        HmclInstances(root, modern, profiles, presets, defaultPreset);
    }

    private void HmclInstances(string root, bool modern, Dictionary<GameFolder, JsonObject?> profiles,
        Dictionary<string, JsonObject> presets, JsonObject? defaultPreset)
    {
        foreach (var (folder, profile) in profiles)
        foreach (var (id, options) in folder.Instances)
        {
            string instance = Path.Combine(folder.Path, "versions", id);
            string current = Path.Combine(instance, ".hmcl", "config", "instance-game-settings.json");
            string legacy = Path.Combine(instance, "hmclversion.cfg");
            bool modpack = File.Exists(Path.Combine(instance, "modpack.cfg"));
            if (modpack) options.Isolated = true;
            bool useCurrent = File.Exists(current) || (modern && !File.Exists(legacy));
            string source = useCurrent ? current : legacy;
            TryRead(source, () =>
            {
                var local = ReadJson(source);
                if (useCurrent)
                {
                    var parent = HmclPreset(presets, local?["parent"]) ?? defaultPreset;
                    if (parent != defaultPreset || HmclOverrides(local, "autoMemory") ||
                        HmclOverrides(local, "maxMemory") || HmclOverrides(local, "minMemory"))
                        HmclMemory(options, parent, local);
                    else if (parent != null && local != null) options.MemoryMode = 2;
                    // defaultIsolationType 仅管新安装。已有实例由 runningDirectory 的覆盖状态决定。
                    bool own = HmclOverrides(local, "runningDirectory");
                    if (!modpack && (own || parent != null))
                        options.Isolated = HmclIsolation(root, folder, instance, (own ? local : parent)?["runningDirectory"], own, options);
                }
                else
                {
                    bool inherit = local == null || HmclBoolean(local["usesGlobal"]) == true;
                    var effective = inherit ? profile : local;
                    if (effective == null) return;
                    if (effective != defaultPreset) HmclMemory(options, effective);
                    else if (local != null) options.MemoryMode = 2;
                    if (modpack) return;
                    options.Isolated = HmclValue(effective["gameDirType"])?.ToUpperInvariant() switch
                    {
                        "0" or "ROOT_FOLDER" => false,
                        "1" or "VERSION_FOLDER" => true,
                        "2" or "CUSTOM" => HmclIsolation(root, folder, instance, effective["gameDir"], null, options),
                        _ when modern && inherit => HmclIsolation(root, folder, instance, effective["runningDirectory"],
                            HmclValue(effective["defaultIsolationType"]) == "ALWAYS", options),
                        _ => null
                    };
                }
            });
        }
    }

    private JsonObject? HmclJson(string path)
    {
        JsonObject? result = null;
        TryRead(path, () => result = ReadJson(path));
        return result;
    }

    private static string? HmclValue(JsonNode? node) => node is JsonValue ? node.ToString() : null;
    private static bool? HmclBoolean(JsonNode? node) => bool.TryParse(HmclValue(node), out var flag) ? flag : null;

    private static JsonObject? HmclPreset(Dictionary<string, JsonObject> presets, JsonNode? key) =>
        HmclValue(key) is { } id ? presets.GetValueOrDefault(id) : null;

    private static string? HmclName(JsonNode? node) => node is JsonObject names
        ? HmclValue(names["zh-CN"]) ?? HmclValue(names["zh"]) ?? HmclValue(names[""]) ??
          names.Select(pair => HmclValue(pair.Value)).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
        : HmclValue(node);

    private static bool HmclOverrides(JsonObject? local, string key) =>
        local?["overrideProperties"] is JsonArray keys && keys.Any(node => HmclValue(node) == key);

    private bool? HmclIsolation(string root, GameFolder folder, string instance, JsonNode? node, bool? whenEmpty, LaunchOptions options)
    {
        string? path = HmclValue(node);
        if (!string.IsNullOrWhiteSpace(path))
        {
            string resolved = LocalDirectory(Path.GetFullPath(path, root));
            if (resolved.Equals(instance, StringComparison.OrdinalIgnoreCase)) return true;
            if (resolved.Equals(Path.TrimEndingDirectorySeparator(folder.Path), StringComparison.OrdinalIgnoreCase)) return false;
            if (ForTransfer)
            {
                options.RunningDirectory = resolved;
                Warnings.Add($"实例 {Path.GetFileName(instance)} 使用自定义运行目录，请核对  {resolved}");
                return null;
            }
        }
        else if (whenEmpty != null) return whenEmpty;
        Warnings.Add($"实例 {Path.GetFileName(instance)} 使用自定义运行目录，已跳过隔离设置。");
        return null;
    }

    private static void HmclMemory(LaunchOptions options, JsonObject? preset, JsonObject? local = null)
    {
        JsonNode? Value(string key) => HmclOverrides(local, key) ? local?[key] : preset?[key];
        bool? auto = HmclBoolean(Value("autoMemory"));
        if (auto == true) options.MemoryMode = 0;
        else if (auto == false && int.TryParse(HmclValue(Value("maxMemory")), out int max) && max > 0)
        {
            int? min = int.TryParse(HmclValue(Value("minMemory")), out int value) && value > 0 ? value : null;
            options.SetMemoryMiB(max, min);
        }
    }

    private void HmclGlobal(JsonObject preset)
    {
        HmclMemory(Global, preset);
        Global.Isolation = HmclValue(preset["defaultIsolationType"] ?? preset["gameDirType"])?.ToUpperInvariant() switch
        {
            "ALWAYS" or "1" or "VERSION_FOLDER" => 4,
            "MODDED" => 1,
            "NEVER" or "0" or "ROOT_FOLDER" => 0,
            _ => null
        };
        Global.Visibility = HmclValue(preset["launcherVisibility"])?.ToUpperInvariant() switch
        {
            "0" or "CLOSE" => 0,
            "1" or "HIDE" => 2,
            "2" or "KEEP" => 5,
            "3" or "HIDE_AND_REOPEN" => 3,
            _ => null
        };
        Global.Priority = HmclValue(preset["processPriority"])?.ToUpperInvariant() switch
        {
            "1" or "BELOW_NORMAL" => 2,
            "2" or "NORMAL" => 1,
            "3" or "ABOVE_NORMAL" => 0,
            "4" or "HIGH" => 3,
            _ => null // PL 无 LOW 档。
        };
        static int? Size(JsonNode? node) =>
            double.TryParse(HmclValue(node), NumberStyles.Float, CultureInfo.InvariantCulture, out double size) &&
            size is >= 1 and <= 9999 ? (int)Math.Round(size, MidpointRounding.AwayFromZero) : null;
        if (Size(preset["width"]) is { } width && Size(preset["height"]) is { } height)
        {
            Global.Width = width;
            Global.Height = height;
        }
        Global.WindowMode = HmclValue(preset["windowType"])?.ToUpperInvariant() switch
        {
            "FULLSCREEN" => 0,
            "MAXIMIZED" => 4,
            null when HmclBoolean(preset["fullscreen"]) == true => 0,
            "WINDOWED" or null when Global.Width != null => 3,
            "WINDOWED" => 1,
            _ => null
        };
    }
}
