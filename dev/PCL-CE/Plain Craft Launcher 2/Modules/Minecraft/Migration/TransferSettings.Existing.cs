using System.IO;
using System.Security.Cryptography;
using PCL.Core.App;
using PCL.Core.App.Configuration;
using PCL.Core.App.Configuration.Storage;
using Options = PCL.LauncherMigration.LaunchOptions;

namespace PCL;

public static partial class TransferSettings
{
    // 迁移时不能直接驱逐文件缓存。常规驱逐会写回旧值，覆盖外部修改或重建已移走的目录。
    internal static void WithReleasedInstance(string instancePath, Action operation)
    {
        if (!ConfigService.IsInitialized || ConfigService.GetProvider(ConfigSource.GameInstance)
            is not DynamicCacheConfigStorage store)
            throw new InvalidOperationException("无法安全释放实例配置，请稍后再试。");
        var path = TransferGuard.Root(instancePath);
        var identity = TransferJournal.Identity(path);
        var contexts = new HashSet<object> { path, path + "\\" };
        bool SameInstance(object context)
        {
            string other = Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.ToString()!));
            if (!other.Equals(path, StringComparison.OrdinalIgnoreCase) &&
                (!Directory.Exists(other) || TransferJournal.Identity(other) != identity)) return false;
            contexts.Add(context);
            return true;
        }

        if (ModWatcher.hasRunningMinecraft || ModInstanceList.McMcInstanceSelected is { } active &&
            SameInstance(active.PathInstance))
            throw new IOException("请先关闭正在运行的游戏，并切换到目标以外的实例。");

        store.WithReleasedCaches(SameInstance, () =>
        {
            if (TransferJournal.Identity(path) != identity)
                throw new InvalidDataException("实例目录已被替换，请重新预览。");
            foreach (var key in ConfigService.KeySet)
                if (ConfigService.TryGetConfigItemNoType(key, out var item) && item.Source == ConfigSource.GameInstance)
                    foreach (var context in contexts) item.InvalidateCachedValue(context);
            operation();
        });
    }

    /// <summary>仅迁移或重置已有实例支持的设置，保留目标运行目录、版本信息、图标、脚本和认证信息。</summary>
    public static string ApplyExisting(string targetRoot, string targetId, Options options, Options? global,
        bool overwrite, InstancePreferences preferences, bool preview)
    {
        if ((preferences & ~InstancePreferences.All) != 0)
            throw new InvalidDataException("无法识别实例设置选项。");
        var reset = InstancePreferences.Existing & ~preferences;
        var approved = options.ExistingSettingsStamp;
        if (!preview && reset != InstancePreferences.None && approved == null)
            throw new InvalidDataException("恢复默认设置前请先预览并确认。");
        string game = LauncherMigration.LocalDirectory(targetRoot);
        TransferGuard.Name(targetId);
        ValidateTarget(game);
        string path = TransferGuard.Under(game, Path.Combine("versions", targetId));
        if (!File.Exists(Path.Combine(path, targetId + ".json")))
            throw new InvalidDataException("请选择已安装的目标实例。");
        var selected = ForTarget(options, global, preferences);
        // 不替换已有实例的版本信息，尤其不能把来源的参数写入目标命令行。
        selected.TypeInfo = null;
        var stamp = Stamp();
        void CheckPreview()
        {
            if ((!preview && approved != null && (approved != stamp || options.ExistingSettingsStamp != approved)) ||
                Stamp() != stamp)
                throw new InvalidDataException("目标版本、配置或迁移选项已变化，请返回并重新预览。");
        }
        string result = "";
        void Apply() => result = LauncherMigration.ApplyExistingSettings(path, selected, reset, overwrite, preview, CheckPreview);
        if (preview) Apply();
        else TransferJournal.Locked(Apply);
        // 失败时保留旧凭据，重复点击确认也不能绕过检查。
        options.ExistingSettingsStamp = preview ? stamp : null;
        return result;

        string Stamp()
        {
            static string? Digest(string file)
            {
                TransferGuard.PathSafe(file);
                if (!File.Exists(file)) return null;
                using var stream = File.OpenRead(file);
                if (stream.Length > 8 * 1024 * 1024) throw new InvalidDataException("实例配置过大。");
                return TransferJournal.Identity(file) + "-" + Convert.ToHexString(SHA256.HashData(stream));
            }

            string config = Path.Combine(path, "PCL", "config.v1.yml");
            var settingsDirectory = Path.GetDirectoryName(config)!;
            var fingerprint = JsonSerializer.SerializeToUtf8Bytes(new
            {
                path, overwrite, preferences,
                Game = TransferJournal.Identity(game), Instance = TransferJournal.Identity(path),
                SettingsDirectory = Directory.Exists(settingsDirectory) ? TransferJournal.Identity(settingsDirectory) : null,
                selected.MemoryMode, selected.MemoryTick, selected.InitialTick, selected.Title, selected.Starred,
                selected.Description, selected.LaunchCount, selected.LastPlayed,
                Manifest = Digest(Path.Combine(path, targetId + ".json")),
                Yaml = Digest(config), Legacy = Digest(Path.ChangeExtension(config, ".json"))
            });
            return Convert.ToHexString(SHA256.HashData(fingerprint));
        }
    }
}

public sealed partial class LauncherMigration
{
    // 在独立副本上调用同一 YAML 提供方，不让常规保存队列接触目标。
    private sealed class StagedSettings(string path) : YamlFileProvider(path)
    {
        public void Save(Stream stream) => WriteToStream(stream);
    }

    internal static string ApplyExistingSettings(string path, LaunchOptions options, InstancePreferences reset,
        bool overwrite, bool preview, Action checkPreview)
    {
        var candidates = new LauncherMigration().Settings(options, path + "\\");
        var config = TransferGuard.Under(path, Path.Combine("PCL", "config.v1.yml"));
        var json = Path.ChangeExtension(config, ".json");
        PclSettings Current() => File.Exists(config) ? PclReadFile(config)
            : File.Exists(json) ? PclReadFile(json) : new PclSettings();

        static bool Matches(PclSettings values, Setting setting) => setting.Value switch
        {
            bool flag => values.Flag(setting.Key) == flag,
            int number => values.Number(setting.Key, int.MaxValue) == number,
            string text => values.GetValueOrDefault(setting.Key) == text,
            _ => false
        };

        // 预览只读取目标。只重置明确取消勾选的字段，勾选但来源缺失时仍保留目标原值。
        var inspected = Current();
        var removals = new List<(string Group, string Key)>();
        void Reset(InstancePreferences flag, string group, params string[] keys)
        {
            if (!reset.HasFlag(flag)) return;
            foreach (var key in keys)
                if (inspected.ContainsKey(key)) removals.Add((group, key));
        }
        Reset(InstancePreferences.Memory, "内存", Config.Instance.MemorySolutionConfig.Key,
            Config.Instance.CustomMemorySizeConfig.Key, Config.Instance.CustomInitialMemorySizeConfig.Key);
        // 空标题时，VersionArgumentTitleEmpty 还会影响是否跟随全局标题。
        Reset(InstancePreferences.Title, "窗口标题", Config.Instance.TitleConfig.Key, Config.Instance.UseGlobalTitleConfig.Key);
        Reset(InstancePreferences.Description, "实例描述", States.Instance.CustomInfoConfig.Key);
        Reset(InstancePreferences.Starred, "收藏", States.Instance.StarredConfig.Key);
        Reset(InstancePreferences.LaunchCount, "启动次数", States.Instance.LaunchCountConfig.Key);
        Reset(InstancePreferences.LastPlayed, "上次游玩", States.Instance.LastPlayedConfig.Key);

        var updates = new List<Setting>();
        var kept = new List<string>();
        foreach (var group in candidates.GroupBy(item => item.Group))
        {
            if (!overwrite && group.Any(s => inspected.ContainsKey(s.Key) && !Matches(inspected, s)))
                kept.Add(group.Key);
            else updates.AddRange(group.Where(s => !Matches(inspected, s)));
        }

        string Summary()
        {
            var lines = new List<string>();
            if (updates.Count != 0)
                lines.Add($"更新 {updates.Count} 项设置（{string.Join("、", updates.Select(s => s.Group).Distinct())}）");
            if (removals.Count != 0)
                lines.Add($"目标实例恢复默认（{string.Join("、", removals.Select(s => s.Group).Distinct())}）");
            if (lines.Count == 0) lines.Add("没有需要更新的设置");
            if (kept.Count != 0) lines.Add($"保留目标的{string.Join("、", kept)}");
            return string.Join("\n", lines);
        }

        checkPreview();
        if (preview || (updates.Count == 0 && removals.Count == 0)) return Summary();
        if (!ConfigService.IsInitialized) throw new InvalidOperationException("配置服务尚未准备就绪。");
        if (ModWatcher.hasRunningMinecraft || ModInstanceList.McMcInstanceSelected is { } active &&
            Path.TrimEndingDirectorySeparator(active.PathInstance).Equals(path, StringComparison.OrdinalIgnoreCase))
            throw new IOException("请先关闭正在运行的游戏，并切换到目标以外的实例。");

        var backup = TransferGuard.Under(Paths.Data, Path.Combine("Transfers", "SettingBackups",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"));
        Directory.CreateDirectory(backup);
        void Preserve(string file)
        {
            TransferGuard.PathSafe(file);
            if (!File.Exists(file)) return;
            if (new FileInfo(file).Length > 8 * 1024 * 1024) throw new InvalidDataException("实例配置备份过大。");
            var destination = TransferGuard.Under(backup, Path.GetFileName(file));
            using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var copy = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            source.CopyTo(copy);
            copy.Flush(true);
        }

        bool replacing = File.Exists(config);
        Preserve(config);
        Preserve(config + ".bak");
        if (!replacing) Preserve(json);
        checkPreview();
        var stage = TransferGuard.Under(path, $".pl-settings-{Guid.NewGuid():N}.yml");
        string? stageIdentity = null;
        try
        {
            string copyPath = TransferGuard.Under(backup, replacing ? "config.v1.yml" : "converted.yml");
            if (!replacing && File.Exists(json))
            {
                using var source = File.OpenRead(TransferGuard.Under(backup, "config.v1.json"));
                using var output = new FileStream(copyPath, FileMode.CreateNew, FileAccess.Write);
                JsonToYamlConverter.Convert(source, output);
            }
            var copy = new StagedSettings(copyPath);
            foreach (var removal in removals) copy.Remove(removal.Key);
            foreach (var change in updates)
                switch (change.Value)
                {
                    case int value: copy.Set(change.Key, value); break;
                    case bool value: copy.Set(change.Key, value); break;
                    case string value: copy.Set(change.Key, value); break;
                    default: throw new InvalidDataException("存在不支持的实例配置类型。");
                }

            byte[] expected;
            using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                stageIdentity = TransferJournal.Identity(stage);
                copy.Save(output);
                output.Flush(true);
                output.Position = 0;
                expected = SHA256.HashData(output);
            }
            TransferSettings.ValidateYaml(stage);
            var saved = PclReadFile(stage);
            var touched = updates.Select(item => item.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            touched.UnionWith(removals.Select(item => item.Key));
            if (removals.Any(item => saved.ContainsKey(item.Key)) ||
                !updates.All(item => Matches(saved, item)) ||
                inspected.Any(pair => !touched.Contains(pair.Key) && saved.GetValueOrDefault(pair.Key) != pair.Value) ||
                saved.Any(pair => !touched.Contains(pair.Key) && !inspected.ContainsKey(pair.Key)))
                throw new InvalidDataException("临时副本读回结果与迁移计划不一致，已停止写入。");

            void VerifyCopy(string file)
            {
                if (TransferJournal.Identity(file) != stageIdentity)
                    throw new InvalidDataException("迁移文件已被替换。");
                using var stream = File.OpenRead(file);
                if (!expected.SequenceEqual(SHA256.HashData(stream)))
                    throw new InvalidDataException("迁移文件内容已变化。");
            }
            TransferSettings.WithReleasedInstance(path, () =>
            {
                VerifyCopy(stage);
                checkPreview();
                // 只替换单个文件。失败时不尝试删除、覆盖或按键重写目标。
                if (replacing) File.Replace(stage, config, null);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(config)!);
                    TransferGuard.PathSafe(config);
                    File.Move(stage, config, overwrite: false);
                }
                VerifyCopy(config);
                stageIdentity = null;
            });
            return Summary() + $"\n配置备份目录  {backup}";
        }
        catch (InvalidDataException) { throw; }
        catch (Exception ex)
        {
            throw new IOException($"无法确认实例配置已保存。{ex.Message}\n原始备份  {backup}", ex);
        }
        finally
        {
            if (stageIdentity != null && File.Exists(stage) && TransferJournal.Identity(stage) == stageIdentity)
                File.Delete(stage);
        }
    }
}
