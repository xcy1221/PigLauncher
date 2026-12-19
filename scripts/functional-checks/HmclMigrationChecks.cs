using System.IO;
using PCL;

internal static partial class Checks
{
    private static void HmclMigrationChecks()
    {
        static string Instance(string game, string id)
        {
            string path = Directory.CreateDirectory(Path.Combine(game, "versions", id)).FullName;
            File.WriteAllText(Path.Combine(path, id + ".json"), "{}");
            return path;
        }

        static void Current(string path, string contents)
        {
            string config = Directory.CreateDirectory(Path.Combine(path, ".hmcl", "config")).FullName;
            File.WriteAllText(Path.Combine(config, "instance-game-settings.json"), contents);
        }

        Run("migration-hmcl-legacy", () =>
        {
            string root = Path.Combine(Root, "hmcl-legacy");
            Instance(Path.Combine(root, ".minecraft"), "other");
            string game = Path.Combine(root, "games", "modded");
            string local = Instance(game, "fabric");
            string shared = Instance(game, "vanilla");
            File.WriteAllText(Path.Combine(root, "hmcl.json"), """
                {"last":"模组","configurations":{
                  "Default":{"gameDir":".minecraft","selectedMinecraftVersion":"other","global":{"gameDirType":0,"autoMemory":true}},
                  "模组":{"gameDir":"games/modded","selectedMinecraftVersion":"fabric",
                    "global":{"gameDirType":1,"autoMemory":false,"maxMemory":4096,"minMemory":2048,
                              "width":1280,"height":720,"fullscreen":false,"launcherVisibility":2,"processPriority":3}}
                }}
                """);
            File.WriteAllText(Path.Combine(local, "hmclversion.cfg"),
                """{"usesGlobal":false,"gameDirType":"ROOT_FOLDER","autoMemory":false,"maxMemory":8192}""");
            File.WriteAllText(Path.Combine(shared, "hmclversion.cfg"),
                """{"usesGlobal":true,"gameDirType":0,"autoMemory":true}""");
            var plan = LauncherMigration.Scan(root, "HMCL");
            Require(plan.Folders.Count == 2 && plan.Selected?.SelectedInstance == "fabric");
            Require(plan.Global is { MemoryMode: 1, MemoryTick: 17, InitialTick: 13, Isolation: 4 });
            Require(plan.Global is { WindowMode: 3, Width: 1280, Height: 720, Visibility: 5, Priority: 0 });
            Require(plan.Selected!.Instances["fabric"] is { Isolated: false, MemoryMode: 1, MemoryTick: 25 });
            Require(plan.Selected.Instances["vanilla"] is { MemoryMode: 2, Isolated: true });
            Require(plan.Folders.Values.Single(f => f != plan.Selected).Instances["other"] is { Isolated: false, MemoryMode: 0 });
            var previous = PCL.Core.App.States.Game.Folders;
            try
            {
                plan.Apply(plan.Folders.Values.ToArray(), false, false, true);
                Require(ModBase.ReadIni(Path.Combine(root, ".minecraft", "PCL.ini"), "Version") == "other");
                Require(!PCL.Core.App.Config.Instance.IndieV2[local + "\\"] &&
                    PCL.Core.App.Config.Instance.IndieV2[shared + "\\"]);
            }
            finally { PCL.Core.App.States.Game.Folders = previous; }
        });

        Run("migration-hmcl-presets", () =>
        {
            string root = Path.Combine(Root, "hmcl-presets");
            string config = Directory.CreateDirectory(Path.Combine(root, ".hmcl", "config")).FullName;
            string game = Path.Combine(root, ".minecraft");
            File.WriteAllText(Path.Combine(root, "hmcl.json"), """{"configurations":{"old":{"gameDir":"old"}}}""");
            Instance(Path.Combine(root, "old"), "outdated");
            File.WriteAllText(Path.Combine(config, "game-directories.json"), """
                {"directories":[{"id":"dir","path":".minecraft","name":{"zh-CN":"游戏库","en":"Games"}}]}
                """);
            File.WriteAllText(Path.Combine(config, "launcher-settings.json"), """
                {"selectedGameDirectory":"dir","selectedInstance":{"dir":"Pack"},"defaultGameSettingsPreset":"standard"}
                """);
            File.WriteAllText(Path.Combine(config, "game-settings.json"), """
                {"presets":[
                  {"id":"heavy","autoMemory":false,"maxMemory":8192,"minMemory":2048},
                  {"id":"standard","autoMemory":true,"width":1279.5,"height":720.0,"windowType":"MAXIMIZED",
                   "launcherVisibility":"HIDE","processPriority":"HIGH","defaultIsolationType":"MODDED"}]}
                """);
            string pack = Instance(game, "Pack");
            Current(pack, """
                {"parent":"heavy","overrideProperties":["runningDirectory","maxMemory"],
                 "maxMemory":4096,"autoMemory":true,"runningDirectory":""}
                """);
            File.WriteAllText(Path.Combine(pack, "hmclversion.cfg"), """{"usesGlobal":false,"gameDirType":0}""");
            Current(Instance(game, "Default"), """{"overrideProperties":[],"runningDirectory":"ignored"}""");
            File.WriteAllText(Path.Combine(Instance(game, "Modpack"), "modpack.cfg"), "{}");
            var plan = LauncherMigration.Scan(root, "HMCL");
            Require(plan.Folders.Count == 1 && plan.Selected is { SelectedInstance: "Pack", Name: "游戏库" });
            Require(plan.Global is { MemoryMode: 0, WindowMode: 4, Width: 1280, Height: 720, Visibility: 2, Priority: 3, Isolation: 1 });
            Require(plan.Selected!.Instances["Pack"] is { MemoryMode: 1, MemoryTick: 17, InitialTick: 13, Isolated: true });
            Require(plan.Selected.Instances["Default"] is { MemoryMode: 2, Isolated: false });
            Require(plan.Selected.Instances["Modpack"].Isolated == true);
        });

        Run("migration-hmcl-standalone", () =>
        {
            string game = Path.Combine(Root, "hmcl-standalone", ".minecraft");
            File.WriteAllText(Path.Combine(Instance(game, "Bad"), "hmclversion.cfg"), "{");
            File.WriteAllText(Path.Combine(Instance(game, "Custom"), "hmclversion.cfg"),
                """{"gameDirType":2,"gameDir":"another-save-directory"}""");
            Current(Instance(game, "Good"), """{"overrideProperties":["runningDirectory"],"runningDirectory":""}""");
            var plan = LauncherMigration.Scan(game, "HMCL");
            Require(plan.Warnings.Count >= 2 && plan.Folders.Count == 1);
            Require(plan.Selected!.Instances["Good"].Isolated == true);
            Require(plan.Selected.Instances["Custom"].Isolated == null);
        });
    }
}
