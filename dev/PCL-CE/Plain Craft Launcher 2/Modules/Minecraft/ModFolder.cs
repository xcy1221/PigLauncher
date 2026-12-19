using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using PCL.Core.App;
using PCL.Core.App.Localization;
using PCL.Core.Utils;

namespace PCL;

public static class ModFolder
{
    /// <summary>
    ///     当前的 Minecraft 文件夹路径，以"\"结尾。
    /// </summary>
    public static string mcFolderSelected;

    /// <summary>
    ///     当前的 Minecraft 文件夹列表。
    /// </summary>
    public static List<McFolder> mcFolderList = new();

    public class McFolder // 必须是 Class，否则不是引用类型，在 ForEach 中不会得到刷新
    {
        public enum Types
        {
            Original,
            RenamedOriginal,
            Custom
        }

        /// <summary>
        ///     文件夹路径。
        ///     以 \ 结尾，例如 "D:\Game\MC\.minecraft\"。
        /// </summary>
        public string Location;

        public string Name;
        public Types type;

        public override bool Equals(object obj)
        {
            if (obj is not McFolder)
                return false;
            var folder = (McFolder)obj;
            return (Name ?? "") == (folder.Name ?? "") && (Location ?? "") == (folder.Location ?? "") &&
                   type == folder.type;
        }

        public override string ToString()
        {
            return Location;
        }
    }

    /// <summary>
    ///     加载 Minecraft 文件夹列表。
    /// </summary>
    public static ModLoader.LoaderTask<int, int> mcFolderListLoader = new("Minecraft Folder List",
        _ => McFolderListLoadSub(), priority: ThreadPriority.AboveNormal);

    private static void McFolderListLoadSub()
    {
        try
        {
            // 候选目录只在首次提示中显示，不进入检查权限、初始化配置或加载实例的路径。
            var cacheMcFolderList = new List<McFolder>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in GameDirectories.Folders.Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = item.Split('>', 2);
                if (parts.Length != 2 || !seen.Add(parts[1])) continue;
                var path = parts[1];
                if (!GameDirectories.Allowed(path) || !Directory.Exists(path)) continue;
                var type = McFolder.Types.Custom;
                if (path.Equals(GameDirectories.DefaultPath, StringComparison.OrdinalIgnoreCase))
                    type = parts[0] == new DirectoryInfo(path).Name
                        ? McFolder.Types.Original : McFolder.Types.RenamedOriginal;
                cacheMcFolderList.Add(new McFolder { Name = parts[0], Location = path, type = type });
            }
            // 可移动盘离线时保留本地记录。没有可用目录时只建立安全的本地默认目录。
            if (cacheMcFolderList.Count == 0)
            {
                GameDirectories.Prepare();
                cacheMcFolderList.Add(new McFolder { Name = new DirectoryInfo(GameDirectories.DefaultPath).Name,
                    Location = GameDirectories.DefaultPath, type = McFolder.Types.Original });
            }
            ModBase.Log($"[Minecraft] 本地游戏目录 {cacheMcFolderList.Count} 个");
            foreach (var folder in cacheMcFolderList) McFolderLauncherProfilesJsonCreate(folder.Location);
            if (Config.Debug.AddRandomDelay)
                Thread.Sleep(RandomUtils.NextInt(200, 2000));

            // 回设
            mcFolderList = cacheMcFolderList;
        }

        catch (Exception ex)
        {
            ModBase.Log(
                ex,
                Lang.Text("Select.Folder.Error.Load"),
                ModBase.LogLevel.Feedback,
                userSummary: Lang.Text("Select.Folder.Error.Load"));
        }
    }

    /// <summary>
    ///     为 Minecraft 文件夹创建 launcher_profiles.json 文件。
    /// </summary>
    public static void McFolderLauncherProfilesJsonCreate(string folder)
    {
        try
        {
            if (!GameDirectories.Allowed(folder) || File.Exists(Path.Combine(folder, "launcher_profiles.json")))
                return;
            var now = DateTime.Now;
            var resultJson = @"{
    ""profiles"":  {
        ""PCL"": {
            ""icon"": ""Grass"",
            ""name"": ""PCL"",
            ""lastVersionId"": ""latest-release"",
            ""type"": ""latest-release"",
            ""lastUsed"": """ + now.ToString("yyyy'-'MM'-'dd", CultureInfo.InvariantCulture) + "T" +
                             now.ToString("HH':'mm':'ss", CultureInfo.InvariantCulture) + @".0000Z""
        }
    },
    ""selectedProfile"": ""PCL"",
    ""clientToken"": ""23323323323323323323323323323333""
}";
            ModBase.WriteFile(Path.Combine(folder, "launcher_profiles.json"), resultJson, encoding: Encoding.GetEncoding("GB18030"));
            ModBase.Log("[Minecraft] 已创建 launcher_profiles.json：" + folder);
        }
        catch (Exception ex)
        {
            ModBase.Log(
                ex,
                "创建 launcher_profiles.json 失败（" + folder + "）",
                ModBase.LogLevel.Feedback,
                userSummary: Lang.Text("Minecraft.Folder.Error.OperationFailed"));
        }
    }
}
