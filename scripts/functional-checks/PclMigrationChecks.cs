using System.IO;
using System.Text.Json;
using PCL;
using PCL.Core.App;

internal static partial class Checks
{
    private static void PclMigrationChecks()
    {
        static string Instance(string game, string id)
        {
            var instance = Directory.CreateDirectory(Path.Combine(game, "versions", id)).FullName;
            File.WriteAllText(Path.Combine(instance, id + ".json"), "{}");
            return Directory.CreateDirectory(Path.Combine(instance, "PCL")).FullName;
        }

        Run("migration-pcl-ini", () =>
        {
            var root = Path.Combine(Root, "pcl-standard");
            var config = Directory.CreateDirectory(Path.Combine(root, "PCL")).FullName;
            var game = Path.Combine(root, ".minecraft");
            var instance = Instance(game, "整合包");
            var setup = Path.Combine(config, "Setup.ini");
            File.WriteAllText(setup, """
                LaunchFolderSelect:$.minecraft\
                LaunchRamType:1
                LaunchRamCustom:17
                LaunchArgumentWindowType:3
                LaunchArgumentWindowWidth:1280
                LaunchArgumentWindowHeight:720
                LaunchArgumentIndieV2:1
                LaunchArgumentTitle:游戏: {version}
                LaunchAdvanceRun:ignored
                """);
            File.WriteAllText(Path.Combine(game, "PCL.ini"), "Version:整合包");
            File.WriteAllText(Path.Combine(instance, "Setup.ini"), """
                VersionArgumentIndie:1
                VersionArgumentIndieV2:False
                VersionRamType:1
                VersionRamCustom:25
                VersionLaunchCount:52
                IsStar:True
                CustomInfo:存档: 一
                VersionAdvanceRun:ignored
                """);
            var other = Instance(Path.Combine(root, "旧游戏"), "old");
            File.WriteAllText(Path.Combine(other, "Setup.ini"), "VersionArgumentIndie:1\nIsStar:0");
            var plan = LauncherMigration.Scan(config, "PCL", includeShared: true);
            Require(plan.Folders.Count == 2 && plan.Selected?.SelectedInstance == "整合包");
            Require(plan.Global is { MemoryMode: 1, MemoryTick: 17, WindowMode: 3, Width: 1280, Height: 720,
                Isolation: 1, Title: "游戏: {version}", Priority: null, FileSource: null });
            Require(plan.Selected!.Instances["整合包"] is { Isolated: false, MemoryMode: 1, MemoryTick: 25,
                LaunchCount: 52, Starred: true, Description: "存档: 一", LastPlayed: null });
            Require(plan.Folders.Values.Single(f => f != plan.Selected).Instances["old"] is { Isolated: true, Starred: false });
            Require(!File.Exists(Path.Combine(config, "config.v1.yml")) && !File.Exists(Path.Combine(instance, "config.v1.yml")));
            Require(LauncherMigration.Scan(game, "PCL").Selected?.SelectedInstance == "整合包");
        });

        Run("migration-pcl-ce-yaml", () =>
        {
            var root = Path.Combine(Root, "pcl-ce");
            var config = Directory.CreateDirectory(Path.Combine(root, "PCL")).FullName;
            var game = Path.Combine(root, "库", "游戏");
            var instance = Instance(game, "fabric");
            Instance(game, "other");
            File.WriteAllText(Path.Combine(game, "PCL.ini"), "Version:other");
            File.WriteAllText(Path.Combine(instance, "config.v1.yml"), "IsStar: true");
            File.WriteAllText(Path.Combine(config, "Setup.ini"), "LaunchRamType:0");
            File.WriteAllText(Path.Combine(config, "config.v1.yml"), """
                LaunchFolders: '我的目录>库\游戏\|重复>库/游戏'
                LaunchFolderSelect: '$库\游戏\'
                LaunchInstanceSelect: fabric
                LaunchRamType: 1
                LaunchRamCustom: 23
                LaunchRamCustomInitial: 12
                Unrelated: [ignored, settings]
                LaunchArgumentWindowType: Maximized
                LaunchArgumentTitle: '标题: 测试'
                """);
            var plan = LauncherMigration.Scan(root, "PCL", includeShared: true);
            Require(plan.Folders.Count == 1 && plan.Selected is { Name: "我的目录", SelectedInstance: "fabric" });
            Require(plan.Global is { MemoryMode: 1, MemoryTick: 23, InitialTick: 12, WindowMode: 4, Title: "标题: 测试" });
            Require(plan.Selected!.Instances["fabric"].Starred == null);
            Require(File.ReadAllText(Path.Combine(instance, "config.v1.yml")) == "IsStar: true");
        });

        Run("migration-pcl-ce-shared", () =>
        {
            var shared = Directory.CreateDirectory(Path.Combine(Root, "pcl-global", "PCLCE")).FullName;
            var game = Path.Combine(Root, "pcl-global", "游戏");
            Instance(game, "实例");
            File.WriteAllText(Path.Combine(shared, "config.v1.json"), JsonSerializer.Serialize(new
            {
                LaunchFolders = $"外部目录>{game}\\",
                LaunchArgumentPriority = 2,
                LaunchArgumentVisible = 3,
                ToolDownloadSource = 0,
                ToolDownloadVersion = 2,
                LaunchArgumentTitle = "ignored"
            }));
            var plan = LauncherMigration.Scan(shared, "PCL");
            Require(plan.Folders.Count == 1 && plan.Selected?.Name == "外部目录");
            Require(plan.Global is { Priority: 2, Visibility: 3, FileSource: 0, VersionSource: 2, Title: null });
        });

        Run("migration-pcl-invalid-values", () =>
        {
            var root = Path.Combine(Root, "pcl-invalid");
            var config = Directory.CreateDirectory(Path.Combine(root, "PCL")).FullName;
            var game = Path.Combine(root, ".minecraft");
            var instance = Instance(game, "ok");
            File.WriteAllText(Path.Combine(game, "PCL.ini"), "Version:ok");
            File.WriteAllText(Path.Combine(instance, "Setup.ini"), "VersionRamType:-1\nVersionRamCustom:999999\nVersionLaunchCount:-5");
            File.WriteAllText(Path.Combine(config, "Setup.ini"), """
                LaunchFolders:错误|失效>不存在
                LaunchInstanceSelect:..\其他
                LaunchArgumentWindowType:90
                LaunchArgumentWindowWidth:-100
                LaunchArgumentVisible:1
                LaunchArgumentInfo:游戏" --invalid
                """);
            var plan = LauncherMigration.Scan(root, "PCL");
            Require(plan.Warnings.Count >= 2 && plan.Selected?.SelectedInstance == "ok");
            Require(plan.Global is { WindowMode: null, Width: null, Visibility: null, TypeInfo: null });
            Require(plan.Selected!.Instances["ok"] is { MemoryMode: null, MemoryTick: null, LaunchCount: null });
            File.WriteAllText(Path.Combine(config, "config.v1.yml"), "LaunchFolders: [");
            plan = LauncherMigration.Scan(root, "PCL");
            Require(plan.Warnings.Count > 0 && plan.Selected?.SelectedInstance == "ok");
        });

        Run("migration-pcl-beside-pl", () =>
        {
            var app = Path.Combine(Root, "app");
            Require(Paths.Data == Path.Combine(app, ".piglauncher") && !Directory.Exists(Path.Combine(app, "PCL")));
            var data = Directory.CreateDirectory(Path.Combine(app, "PCL"));
            File.WriteAllText(Path.Combine(data.FullName, "Setup.ini"), "LaunchArgumentTitle:同目录正式版");
            File.WriteAllText(Path.Combine(data.FullName, "config.v1.yml"), "PigExpandedWindowDefaultApplied: true\nLaunchArgumentTitle: 旧版 PL");
            Require(LauncherMigration.Scan(app, "PCL").Global.Title == "同目录正式版");
            Require(LauncherMigration.Scan(data.FullName, "PCL").Global.Title == "同目录正式版");
        });
    }
}
