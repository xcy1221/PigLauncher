using System;
using System.IO;
using PCL.Core.App.Configuration.Storage;
using YamlDotNet.RepresentationModel;

namespace PCL.Core.App.Configuration;

public sealed partial class ConfigService
{
    /// <summary>旧本地和全局配置中的游戏目录候选，仅供预览和显式接入。</summary>
    public static string HistoricalFolders { get; private set; } = "";

    /// <summary>升级前选中的目录，可能使用 $ 表示启动器所在目录。</summary>
    public static string HistoricalSelectedFolder { get; private set; } = "";

    /// <summary>升级前选中的实例，不作为当前游戏目录的默认实例。</summary>
    public static string HistoricalSelectedInstance { get; private set; } = "";

    private static string ReadFolderHistory(YamlFileProvider local)
    {
        // 旧 PL 会自动选中全局目录。首次确认之前，先把旧状态与有效配置分开，
        // 避免初始化观察器或后台加载器先于用户选择写入旧目录。
        // 配置和 EXE 一起搬家时，$ 相对路径可能对应完全不同的游戏库，必须重新确认。
        var sameHome = string.Equals(local.ReadScalar("PigFolderHome"), Path.GetDirectoryName(Paths.Data),
            StringComparison.OrdinalIgnoreCase);
        if (!sameHome || !bool.TryParse(local.ReadScalar("PigFolderChoiceMade"), out var chosen) || !chosen)
        {
            local.Remove("PigFolderChoiceMade");
            local.Remove("PigHistoryReviewed");
            local.Archive("LaunchFolders", "PigPreviousLaunchFolders");
            local.Archive("LaunchFolderSelect", "PigPreviousLaunchFolderSelect");
            local.Archive("LaunchInstanceSelect", "PigPreviousLaunchInstanceSelect");
        }
        HistoricalSelectedFolder = local.ReadScalar("PigPreviousLaunchFolderSelect") ?? "";
        HistoricalSelectedInstance = local.ReadScalar("PigPreviousLaunchInstanceSelect") ?? "";
        return local.ReadScalar("PigPreviousLaunchFolders") ?? "";
    }

    // 日志服务会提前建立新目录。是否首次升级以配置文件为准，保留用户已有的资源。
    private static void TryUpgradeLocalData()
    {
        try
        {
            var legacy = new DirectoryInfo(Paths.LegacyData);
            if (File.Exists(LocalConfigPath) || File.Exists(Path.ChangeExtension(LocalConfigPath, ".json")) ||
                !legacy.Exists || legacy.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                !Path.Combine(legacy.Parent!.FullName, Paths.DataDirectoryName).Equals(Paths.Data, StringComparison.OrdinalIgnoreCase) ||
                File.GetAttributes(Paths.Data).HasFlag(FileAttributes.ReparsePoint)) return;

            // 原目录也可能属于 PCL / PCL CE。只读旧 YAML，不让配置提供方自动转换、恢复或保存源文件。
            var file = new FileInfo(Path.Combine(legacy.FullName, "config.v1.yml"));
            if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length > 2 * 1024 * 1024) return;
            var yaml = new YamlStream();
            using (var input = file.OpenText()) yaml.Load(input);
            if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode root ||
                !root.Children.TryGetValue("PigExpandedWindowDefaultApplied", out var marker) ||
                marker is not YamlScalarNode { Value: "true" }) return;

            // 即使与旧版 PL 共用过目录，也不自动启用命令、额外参数、脚本或自定义主页。
            var settings = new YamlMappingNode();
            foreach (var (key, value) in root.Children)
            {
                if (key is not YamlScalarNode { Value: { } name } || value is not YamlScalarNode scalar ||
                    !_Items.TryGetValue(name, out var item) || item.Source != ConfigSource.Local ||
                    name is "PigFolderChoiceMade" or "PigFolderHome" or "PigHistoryReviewed" or "LaunchAdvanceJvm" or "LaunchAdvanceGame" or "LaunchAdvanceRun" or "CustomVariables" ||
                    name.StartsWith("UiCustom", StringComparison.Ordinal)) continue;
                settings.Add(name, new YamlScalarNode(scalar.Value) { Style = scalar.Style });
            }

            var temp = Path.Combine(Paths.Data, Path.GetRandomFileName());
            try
            {
                using (var writer = new StreamWriter(File.Open(temp, FileMode.CreateNew, FileAccess.Write)))
                    new YamlStream(new YamlDocument(settings)).Save(writer, assignAnchors: false);
                File.Move(temp, LocalConfigPath, overwrite: false);
            }
            finally { File.Delete(temp); }

            Context.Info("已从旧版 PigLauncher 复制本地设置，保留源目录。");
            foreach (var name in new[] { "Logo.png", "hints.txt", "Pictures", "Musics" })
                CopyLegacyResource(Path.Combine(legacy.FullName, name), Path.Combine(Paths.Data, name),
                    name is "Pictures" or "Musics");
        }
        catch (Exception ex)
        {
            Context.Warn("旧版 PigLauncher 本地设置迁移未完成，源文件已保留。", ex);
        }
    }

    private static void CopyLegacyResource(string source, string target, bool folder)
    {
        try
        {
            if (folder)
            {
                var directory = new DirectoryInfo(source);
                if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                    Directory.CreateDirectory(target).Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
                foreach (var entry in directory.EnumerateFileSystemInfos())
                {
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    if (entry is DirectoryInfo || entry.Extension.ToLowerInvariant() is
                        ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".mp4" or ".wmv" or
                        ".avi" or ".mov" or ".webm" or ".mp3" or ".flac" or ".wav" or ".ogg" or ".m4a" or ".wma")
                        CopyLegacyResource(entry.FullName, Path.Combine(target, entry.Name), entry is DirectoryInfo);
                }
            }
            else if (File.Exists(source) && !File.Exists(target) &&
                     !File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint))
                File.Copy(source, target, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Context.Warn($"跳过无法复制的旧版资源 {source}", ex);
        }
    }
}
