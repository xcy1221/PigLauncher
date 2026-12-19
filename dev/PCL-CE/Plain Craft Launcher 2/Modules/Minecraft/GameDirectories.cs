using System.IO;
using PCL.Core.App;
using PCL.Core.App.Configuration;

namespace PCL;

/// <summary>仅本地列表中的目录可进入会写缓存的加载器。历史发现不使用游戏或实例配置提供方。</summary>
internal static class GameDirectories
{
    private static readonly StringComparer PathsEqual = StringComparer.OrdinalIgnoreCase;
    internal static string DefaultPath { get; private set; } = "";
    internal static bool OfferHistory { get; private set; }

    // 本机目录使用绝对路径；随启动器移动的目录只在落盘时用 $ 表示启动器根目录。
    internal static string Store(string path) =>
        path.StartsWith(ModBase.exePath, StringComparison.OrdinalIgnoreCase)
            ? "$" + path[ModBase.exePath.Length..] : path;

    internal static string Expand(string path) =>
        path.StartsWith('$') ? ModBase.exePath + path[1..] : path;

    private static string Map(string list, Func<string, string> pathMap)
    {
        var entries = new List<string>();
        foreach (var item in list.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = item.Split('>', 2);
            if (pair.Length == 2 && pair[0].Length > 0 && pair[1].Length > 0)
                entries.Add(pair[0] + ">" + pathMap(pair[1]));
        }
        return string.Join('|', entries);
    }

    internal static string Folders
    {
        get => Map(States.Game.Folders, Expand);
        set
        {
            States.Game.FolderHome = Path.GetDirectoryName(Paths.Data)!;
            States.Game.Folders = Map(value, Store);
        }
    }

    private static bool Safe(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.StartsWith('\\') ||
                path.StartsWith('/') || new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Network)
                return false;
            if (Environment.GetEnvironmentVariable("PIGLAUNCHER_TEST_ROOT") is { Length: > 0 } sandbox &&
                !TransferGuard.Inside(sandbox, path)) return false;
            var root = TransferGuard.Root(path);
            if (!PathsEqual.Equals(root + "\\", path)) return false;
            TransferGuard.Under(root, "versions");
            TransferGuard.Under(root, "PCL.ini");
            TransferGuard.Under(root, "launcher_profiles.json");
            return true;
        }
        catch (Exception ex) when (LauncherMigration.IsReadError(ex)) { return false; }
    }

    internal static bool Allowed(string? path)
    {
        if (string.IsNullOrEmpty(path) || !States.Game.FolderChoiceMade) return false;
        return Folders.Split('|', StringSplitOptions.RemoveEmptyEntries)
            .Any(row => PathsEqual.Equals(row[(row.IndexOf('>') + 1)..], path)) && Safe(path);
    }

    internal static bool ValidInstance(string root, string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        try
        {
            TransferGuard.Name(name);
            TransferGuard.Under(root, Path.Combine("versions", name, "PCL", "config.v1.yml"));
            return true;
        }
        catch (Exception ex) when (LauncherMigration.IsReadError(ex)) { return false; }
    }

    // 先登记一个独立的可写目录，再启动异步加载器。已存在但未经确认的目录即便与 EXE
    // 相邻也不接入，不调用可能创建测试文件的权限检查，更不初始化其中的版本隔离配置。
    internal static void Prepare()
    {
        OfferHistory = !States.Game.HistoryReviewed;
        var known = States.Game.FolderChoiceMade ? Folders : "";
        var entries = known.Split('|', StringSplitOptions.RemoveEmptyEntries).ToList();
        var authorized = entries.Select(e => e[(e.IndexOf('>') + 1)..]).ToHashSet(PathsEqual);
        for (int i = 0; i < 100; i++)
        {
            string name = i switch { 0 => ".minecraft", 1 => ".minecraft-PL", _ => $".minecraft-PL-{i}" };
            var path = Path.Combine(ModBase.exePath, name) + "\\";
            if (!Safe(path)) continue;
            if (!authorized.Contains(path))
            {
                if (Directory.Exists(path) || File.Exists(path.TrimEnd('\\'))) continue;
                entries.Insert(0, name + ">" + path);
            }
            Directory.CreateDirectory(Path.Combine(path, "versions"));
            DefaultPath = path;
            break;
        }
        if (DefaultPath.Length == 0)
            throw new IOException("无法建立独立游戏目录，请把启动器放在可写入的本地文件夹。");

        Folders = string.Join('|', entries);
        States.Game.FolderChoiceMade = true;
        var selected = Expand(States.Game.SelectedFolder);
        if (!Allowed(selected) || !Directory.Exists(selected)) selected = DefaultPath;
        ModFolder.mcFolderSelected = selected;
        States.Game.SelectedFolder = Store(selected);
    }

    internal sealed record Candidate(string Name, string Location);

    internal static List<Candidate> FindHistory()
    {
        var result = new List<Candidate>();
        var seen = new HashSet<string>(PathsEqual);
        void Add(string raw, string? name = null)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            var path = Expand(raw).Replace('/', '\\').TrimEnd('\\') + "\\";
            if (!seen.Add(path) || !Safe(path) || Allowed(path) || !Directory.Exists(Path.Combine(path, "versions"))) return;
            var dir = new DirectoryInfo(path);
            var title = string.IsNullOrWhiteSpace(name) || PathsEqual.Equals(name, ".minecraft")
                ? (PathsEqual.Equals(dir.Name, ".minecraft") ? dir.Parent?.Name : dir.Name) : name;
            result.Add(new Candidate(string.IsNullOrWhiteSpace(title) ? dir.Name : title, path));
        }

        Add(ConfigService.HistoricalSelectedFolder);
        foreach (var row in ConfigService.HistoricalFolders.Split('|', StringSplitOptions.RemoveEmptyEntries))
            if (row.Split('>', 2) is [var name, var value]) Add(value, name);
        Add(ModBase.exePath);
        Add(Path.Combine(ModBase.exePath, ".minecraft"));
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PIGLAUNCHER_TEST_ROOT")))
            Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft"), "官方启动器");
        try
        {
            foreach (var child in Directory.EnumerateDirectories(ModBase.exePath)) Add(child);
        }
        catch (Exception ex) when (LauncherMigration.IsReadError(ex))
        {
            ModBase.Log("[Minecraft] 部分相邻目录无法读取，已跳过。");
        }
        return result;
    }
}
