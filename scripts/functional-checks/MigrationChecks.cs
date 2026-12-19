using System.IO;
using PCL;
using PCL.Core.App;

internal static partial class Checks
{
    private static string MigrationGame => Path.Combine(Root, "migration-apply", ".minecraft");
    private static string MigrationVersion => Path.Combine(MigrationGame, "versions", "Fabric") + "\\";

    private static void MigrationChecks()
    {
        Run("migration-official-selected", () =>
        {
            string root = Path.Combine(Root, "official");
            Directory.CreateDirectory(Path.Combine(root, "versions", "1.21"));
            File.WriteAllText(Path.Combine(root, "versions", "1.21", "1.21.json"), "{}");
            File.WriteAllText(Path.Combine(root, "launcher_profiles_microsoft_store.json"), """
                {"selectedProfile":"current","profiles":{
                    "ignored":{"lastVersionId":"1.21","javaArgs":"-Xmx2G"},
                    "current":{"lastVersionId":"1.21","lastUsed":"2025-07-21T12:56:00Z",
                    "javaArgs":"-Xmx4096M -Duser.language=en","resolution":{"width":1280,"height":720}}}}
                """);
            var plan = LauncherMigration.Scan(root, "Minecraft");
            Require(plan.Selected?.SelectedInstance == "1.21" && plan.Global is { Width: 1280, Height: 720, WindowMode: 3 });
            Require(plan.Selected!.Instances["1.21"] is { MemoryMode: 1, MemoryTick: 17, Isolated: false, LastPlayed: not null });
        });
        Run("migration-bad-target-and-unsupported-path", () =>
        {
            string root = Path.Combine(Root, "migration-bad");
            var data = Directory.CreateDirectory(Path.Combine(root, "PCL")).FullName;
            File.WriteAllText(Path.Combine(data, "Setup.ini"), @"LaunchFolders:UNC>\\invalid\fixture|escape>..\..\outside");
            var config = Directory.CreateDirectory(Path.Combine(root, ".minecraft", "versions", "bad", "PCL")).FullName;
            File.WriteAllText(Path.Combine(config, "config.v1.yml"), "key: [");
            var plan = LauncherMigration.Scan(root, "PCL");
            Require(plan.Folders.Count == 0 && plan.Warnings.Count >= 3);
        });
        Run("migration-merge-overwrite-reapply", () =>
        {
            var data = Directory.CreateDirectory(Path.Combine(Root, "migration-apply", "PCL")).FullName;
            var ini = Path.Combine(data, "Setup.ini");
            File.WriteAllText(ini, """
                LaunchFolderSelect:$.minecraft\
                LaunchInstanceSelect:Fabric
                LaunchArgumentWindowType:3
                LaunchArgumentWindowWidth:1280
                LaunchArgumentWindowHeight:720
                LaunchAdvanceRun:ignored
                LaunchAdvanceJvm:ignored
                LaunchArgumentJavaSelect:ignored
                Profile:ignored
                SystemHttpProxyCustomPassword:ignored
                """);
            Directory.CreateDirectory(Path.Combine(MigrationVersion, "PCL"));
            File.WriteAllText(Path.Combine(MigrationVersion, "Fabric.json"), "{}");
            File.WriteAllText(Path.Combine(MigrationVersion, "PCL", "Setup.ini"), """
                VersionArgumentIndieV2:False
                VersionRamType:1
                VersionRamCustom:17
                VersionAdvanceRun:ignored
                IsStar:True
                VersionLaunchCount:7
                """);
            var old = Directory.CreateDirectory(Path.Combine(Root, "keep")).FullName;
            States.Game.Folders = "原目录>" + old + "\\";
            Config.Launch.GameWindowWidth = 1600;
            var plan = LauncherMigration.Scan(Path.GetDirectoryName(data)!, "PCL");
            Require(plan.Folders.Count == 1 && plan.Selected != null && plan.Warnings.Count == 0);
            Require(!File.Exists(Path.Combine(MigrationVersion, "PCL", "config.v1.yml")));
            var one = plan.Apply([plan.Selected!], true, false, true);
            Require(one.Added == 1 && one.Kept == 1 && one.Active == MigrationGame + "\\");
            Require(Config.Launch.GameWindowWidth == 1600 && Config.Launch.GameWindowHeight == 480);
            Require(!Config.Instance.IndieV2Config.IsDefault(MigrationVersion) && !Config.Instance.IndieV2[MigrationVersion]);
            var two = plan.Apply([plan.Selected!], true, true, true);
            Require(two.Added == 0 && two.Updated == 3 && two.Kept == 0);
            var three = plan.Apply([plan.Selected!], true, true, true);
            Require(three.Added == 0 && three.Updated == 0);
            Require(File.ReadAllText(ini).Contains("LaunchAdvanceRun:ignored"));
            CheckMigratedSettings();
        });
    }

    private static void MigrationReopen() => Run("migration-persisted-after-restart", CheckMigratedSettings);

    private static void CheckMigratedSettings()
    {
        Require(States.Game.Folders.StartsWith("原目录>") && States.Game.Folders.Split('|').Length == 2);
        Require(States.Game.SelectedInstance == "Fabric" && States.Game.SelectedFolder == MigrationGame + "\\");
        Require(Config.Launch.GameWindowWidth == 1280 && Config.Launch.GameWindowHeight == 720 &&
            Config.Launch.GameWindowMode == GameWindowSizeMode.Custom);
        Require(States.Instance.Starred[MigrationVersion] && States.Instance.LaunchCount[MigrationVersion] == 7);
        Require(!Config.Instance.IndieV2Config.IsDefault(MigrationVersion) && !Config.Instance.IndieV2[MigrationVersion]);
        Require(Config.Instance.MemorySolution[MigrationVersion] == 1 && Config.Instance.CustomMemorySize[MigrationVersion] == 17);
        Require(Config.Launch.PreLaunchCommand == "" && Config.Instance.PreLaunchCommand[MigrationVersion] == "" &&
            Config.Launch.SelectedJava == "" && Config.Launch.JvmArgs != "ignored" && Config.System.Profiles != "ignored" &&
            Config.Network.HttpProxy.CustomPassword == "");
    }
}
