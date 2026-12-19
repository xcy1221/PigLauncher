using System.IO;
using System.Text;
using PCL;
using PCL.Core.App;
using PCL.Core.App.Configuration.Storage;
using Options = PCL.LauncherMigration.LaunchOptions;

internal static partial class Checks
{
    private static void TransferSettingsChecks()
    {
        string Base(string name) => Directory.CreateDirectory(Path.Combine(Root, "transfer-settings", name)).FullName;
        static string Version(string game, string id, string json = "{}")
        {
            var path = Directory.CreateDirectory(Path.Combine(game, "versions", id)).FullName;
            File.WriteAllText(Path.Combine(path, id + ".json"), json);
            return path;
        }

        static string Yaml(string version, string content)
        {
            string path = Path.Combine(Directory.CreateDirectory(Path.Combine(version, "PCL")).FullName, "config.v1.yml");
            File.WriteAllText(path, content);
            return path;
        }

        static void Invalid(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new Exception("Invalid migration was accepted");
        }

        Run("transfer-pl-readonly", () =>
        {
            string root = Base("pl");
            string app = Directory.CreateDirectory(Path.Combine(root, ".piglauncher")).FullName;
            string game = Path.Combine(root, ".minecraft");
            string version = Version(game, "雪松");
            File.WriteAllText(Path.Combine(app, "config.v1.yml"), """
                LaunchFolderSelect: $.minecraft\
                LaunchInstanceSelect: 雪松
                LaunchRamType: 1
                LaunchRamCustom: 28
                PigShowMascot: false
                PigHomeScene: Snow
                PigInstanceListGrouping: 2
                LaunchAdvanceRun: private
                """);
            var yaml = Yaml(version, """
                VersionArgumentIndieV2: false
                VersionRamType: 2
                VersionLaunchCount: 14
                PigLastPlayed: '2026-12-15T20:00:00.0000000Z'
                CustomInfo: '需要保留: #内容'
                VersionAdvanceRun: private
                VersionAdvanceJvm: private
                VersionArgumentJavaSelect: private
                VersionServerAuthServer: private
                """);
            var original = File.ReadAllBytes(yaml);
            var simple = LauncherMigration.Scan(app, "PL");
            Require(simple.Selected?.SelectedInstance == "雪松" && simple.GlobalPreview.Contains("猪咪外观") &&
                    simple.GlobalPreview.Contains("首页场景") && simple.GlobalPreview.Contains("实例分组"));
            var advanced = LauncherMigration.Scan(root, "PL", forTransfer: true);
            var settings = advanced.Selected!.Instances["雪松"];
            Require(settings is { MemoryMode: 2, Isolated: false, LastPlayed: not null, LaunchCount: 14 });
            var bytes = TransferSettings.Generate(settings, advanced.Global, true, InstancePreferences.All);
            Require(!Encoding.UTF8.GetString(bytes).Contains("private"));
            string copy = Version(Base("copy"), "新实例");
            var generated = new YamlFileProvider(Yaml(copy, Encoding.UTF8.GetString(bytes)));
            Require(generated.Get<int>("VersionRamType") == 1 && generated.Get<int>("VersionRamCustom") == 28 &&
                    generated.Get<bool>("VersionArgumentIndieV2") && generated.Get<string>("CustomInfo") == "需要保留: #内容");
            Require(TransferSettings.ReadInstance(copy) is { Isolated: true, LaunchCount: 14, MemoryTick: 28 });
            Require(TransferSettings.ExplicitlyIsolated(copy) && generated.Get<int>("VersionRamCustomInitial") == 0);
            Require(original.SequenceEqual(File.ReadAllBytes(yaml)) && !File.Exists(yaml + ".bak"));
            try { advanced.Apply([advanced.Selected], false, true, true); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Transfer-only preview unexpectedly applied in-place");
        });

        Run("transfer-pl-legacy-and-cache-only", () =>
        {
            string root = Base("legacy");
            string data = Directory.CreateDirectory(Path.Combine(root, "PCL")).FullName;
            string game = Path.Combine(root, ".minecraft");
            var folder = Version(game, "实例");
            File.WriteAllText(Path.Combine(data, "config.v1.yml"), "PigExpandedWindowDefaultApplied: true\nLaunchArgumentTitle: PL");
            File.WriteAllText(Path.Combine(data, "Setup.ini"), "LaunchArgumentTitle:PCL");
            Yaml(folder, "State: 9\nVersionLaunchCount: 12");
            File.WriteAllText(Path.Combine(folder, "PCL", "Setup.ini"), "VersionArgumentIndieV2:True\nVersionRamType:1\nVersionRamCustom:21");
            var old = LauncherMigration.Scan(root, "PL", forTransfer: true);
            Require(old.Global.Title == "PL" && old.Selected!.Instances["实例"] is { Isolated: true, LaunchCount: 12, MemoryTick: 21 });
            Require(!TransferSettings.ExplicitlyIsolated(folder));
            Require(LauncherMigration.Scan(root, "PCL", forTransfer: true).Global.Title == "PCL");
            Yaml(folder, "VersionArgumentIndieV2: false\nVersionRamType: 2");
            Require(TransferSettings.ReadInstance(folder) is { Isolated: false, MemoryMode: 2, MemoryTick: null });
            Require(LauncherMigration.Scan(root, "PCL", forTransfer: true).Selected!.Instances["实例"].Isolated == true);
        });

        Run("transfer-ambiguous-and-external-data", () =>
        {
            string root = Base("custom");
            string game = Path.Combine(root, ".minecraft");
            string version = Version(game, "A");
            Directory.CreateDirectory(Path.Combine(game, "saves", "旧世界"));
            Directory.CreateDirectory(Path.Combine(version, "saves", "独立世界"));
            Require(LauncherMigration.Scan(game, "Folder", forTransfer: true).Selected!.Instances["A"].Isolated == null);
            string outside = Directory.CreateDirectory(Path.Combine(root, "独立数据")).FullName;
            File.WriteAllText(Path.Combine(root, "hmcl.json"), """
                {"configurations":{"custom":{"gameDir":".minecraft","global":{"gameDirType":2,"gameDir":"独立数据"}}}}
                """);
            var hmcl = LauncherMigration.Scan(root, "HMCL", forTransfer: true);
            Require(hmcl.Selected!.Instances["A"].RunningDirectory == outside && hmcl.Warnings.Count > 0);
            File.WriteAllText(Path.Combine(game, "launcher_profiles.json"), """
                {"profiles":{"custom":{"lastVersionId":"A","gameDir":"../独立数据","javaArgs":"-Xmx4G"}}}
                """);
            var official = LauncherMigration.Scan(game, "Minecraft", forTransfer: true);
            var options = official.Selected!.Instances["A"];
            Require(options.RunningDirectory == outside && options.Isolated == null && options.MemoryTick == 17);
            var bytes = TransferSettings.Generate(options, null, true, InstancePreferences.All & ~InstancePreferences.Memory);
            Require(!Encoding.UTF8.GetString(bytes).Contains("独立数据"));
            Require(Encoding.UTF8.GetString(bytes).Contains("VersionRamType: 2"));
        });

        Run("transfer-copy-individual-preferences", () =>
        {
            string source = Base("choices-source"), target = Base("choices-target");
            var global = new Options { MemoryMode = 1, MemoryTick = 28, InitialTick = 5 };
            var items = new List<TransferSelection>();
            var choices = Enum.GetValues<InstancePreferences>()
                .Select(choice => (choice.ToString(), choice, TransferData.Preferences))
                .Append(("disabled", InstancePreferences.All, TransferData.None));
            foreach (var (id, choice, data) in choices)
            {
                var instance = Version(source, id);
                CreateFixtureFile(instance, id + ".jar", "client");
                CreateFixtureFile(instance, "PCL/Logo.png", "logo");
                Yaml(instance, """
                    VersionArgumentIndieV2: false
                    VersionRamType: 2
                    VersionArgumentTitle: title
                    VersionArgumentInfo: pack
                    CustomInfo: description
                    IsStar: true
                    VersionLaunchCount: 14
                    PigLastPlayed: '2026-12-15T20:00:00.0000000Z'
                    """);
                var item = new TransferSelection(source, id)
                {
                    Options = TransferSettings.ReadInstance(instance), Global = global, Data = data
                };
                Require(item.Preferences == InstancePreferences.All);
                item.Preferences = choice;
                items.Add(item);
            }
            var original = FileSnapshot(source);
            TransferJournal.Execute(InstanceTransfer.Prepare(target, items), null, default);
            foreach (var item in items)
            {
                string instance = Path.Combine(target, "versions", item.TargetId);
                var saved = TransferSettings.ReadInstance(instance);
                bool Keep(InstancePreferences key) => item.Id != "disabled" && item.Preferences.HasFlag(key);
                Require(saved.Isolated == true);
                Require(Keep(InstancePreferences.Memory)
                    ? saved is { MemoryMode: 1, MemoryTick: 28, InitialTick: 5 }
                    : saved is { MemoryMode: 2, MemoryTick: null, InitialTick: null });
                Require(saved.Title == (Keep(InstancePreferences.Title) ? "title" : null));
                Require(saved.TypeInfo == (Keep(InstancePreferences.TypeInfo) ? "pack" : null));
                Require(saved.Description == (Keep(InstancePreferences.Description) ? "description" : null));
                Require(saved.Starred == (Keep(InstancePreferences.Starred) ? true : (bool?)null));
                Require(saved.LaunchCount == (Keep(InstancePreferences.LaunchCount) ? 14 : (int?)null));
                Require(saved.LastPlayed == (Keep(InstancePreferences.LastPlayed) ? "2026-12-15T20:00:00.0000000Z" : null));
                string icon = Path.Combine(instance, "PCL", "Logo.png");
                Require(Keep(InstancePreferences.Icon) ? File.ReadAllText(icon) == "logo" : !File.Exists(icon));
            }
            VerifySnapshot(original);
            Require(FileSnapshot(source).Count == original.Count);
        });

        Run("transfer-skip-damaged-source-block-damaged-target", () =>
        {
            string game = Base("bad");
            var good = Version(game, "good");
            var bad = Version(game, "bad");
            var yaml = Yaml(bad, "IsStar: [");
            Require(LauncherMigration.Scan(game, "Folder").Folders.Count == 0);
            var copy = LauncherMigration.Scan(game, "Folder", forTransfer: true);
            Require(copy.Selected!.Instances.Keys.SequenceEqual(["good"]) && copy.Warnings.Any());
            Require(File.ReadAllText(yaml) == "IsStar: [" && !Directory.Exists(Path.Combine(good, "PCL")));
            foreach (string invalid in new[] { "VersionRamType: word", "IsStar: true\nIsStar: false", "A: &loop [*loop]" })
            {
                File.WriteAllText(yaml, invalid);
                Invalid(() => TransferSettings.ValidateTarget(game));
                Require(File.ReadAllText(yaml) == invalid);
            }
        });

        Run("transfer-recheck-before-mount", () =>
        {
            string game = Base("cycle");
            string first = Version(game, "a", """{"inheritsFrom":"b"}""");
            string second = Version(game, "b");
            var scan = LauncherMigration.Scan(game, "Folder");
            var before = States.Game.Folders;
            File.WriteAllText(Path.Combine(second, "b.json"), """{"inheritsFrom":"A"}""");
            Invalid(() => scan.Apply([scan.Selected!], false, false, true));
            Require(States.Game.Folders == before && !Directory.Exists(Path.Combine(first, "PCL")) &&
                !File.Exists(Path.Combine(game, "PCL.ini")));
        });

        Run("transfer-existing-config-requires-fresh-preview", () =>
        {
            string game = Base("preview");
            string version = Version(game, "existing");
            string config = Yaml(version, "VersionArgumentTitle: old");
            string manifest = Path.Combine(version, "existing.json");
            string backups = Path.Combine(Paths.Data, "Transfers", "SettingBackups");
            int BackupCount() => Directory.Exists(backups) ? Directory.GetDirectories(backups).Length : 0;
            var previous = BackupCount();
            var first = new Options { Title = "first" };
            var second = new Options { Title = "second" };
            string Apply(Options source, bool preview) =>
                TransferSettings.ApplyExisting(game, "existing", source, null, true, InstancePreferences.Existing, preview);

            Apply(first, true);
            var stamp = File.GetLastWriteTimeUtc(config);
            File.WriteAllText(config, "VersionArgumentTitle: new");
            File.SetLastWriteTimeUtc(config, stamp);
            Apply(second, true);
            Invalid(() => Apply(first, false));
            Invalid(() => Apply(first, false));
            Require(File.ReadAllText(config) == "VersionArgumentTitle: new" && BackupCount() == previous);

            second.Title = "changed";
            Invalid(() => Apply(second, false));
            Apply(second, true);
            File.WriteAllText(manifest, """{"id":"existing"}""");
            Invalid(() => Apply(second, false));
            Require(File.ReadAllText(config) == "VersionArgumentTitle: new" && BackupCount() == previous);
            Apply(first, true);
            Apply(first, false);
            Require(TransferSettings.ReadInstance(version).Title == "first");
        });

        Run("transfer-existing-config-only", () =>
        {
            string game = Base("existing");
            var version = Version(game, "old");
            var unrelated = Yaml(Version(game, "other"), "IsStar: true");
            var config = Yaml(version, """
                VersionRamType: 1
                VersionRamCustom: 17
                VersionArgumentIndieV2: false
                VersionAdvanceRun: 'preserve'
                VersionArgumentInfo: 'keep'
                IsStar: false
                """);
            byte[] original = File.ReadAllBytes(config);
            var options = new Options
            {
                MemoryMode = 1, MemoryTick = 33, InitialTick = 9, Isolated = true, Description = "new",
                Starred = true, TypeInfo = "change", Title = "标题"
            };
            string Apply(bool overwrite, bool preview) =>
                TransferSettings.ApplyExisting(game, "old", options, null, overwrite, InstancePreferences.Existing, preview);
            Require(Apply(false, true).Contains("保留") && original.SequenceEqual(File.ReadAllBytes(config)));
            Require(!File.Exists(config + ".bak"));
            _ = Config.Instance.CustomMemorySize[version + "\\"];
            Apply(false, false);
            var saved = TransferSettings.ReadInstance(version);
            Require(saved is { Isolated: false, MemoryTick: 17, InitialTick: null, Starred: false, Description: "new", Title: "标题" });
            Require(Directory.EnumerateFiles(Path.Combine(Paths.Data, "Transfers", "SettingBackups"), "config.v1.yml",
                SearchOption.AllDirectories).Any(file => File.ReadAllBytes(file).SequenceEqual(original)));
            Apply(true, false);
            Require(TransferSettings.ReadInstance(version) is { Isolated: false, MemoryTick: 33, Starred: true, TypeInfo: "keep" });
            Require(Config.Instance.CustomMemorySize[version + "\\"] == 33);
            options.MemoryTick = 5;
            options.InitialTick = null;
            Apply(true, false);
            Require(TransferSettings.ReadInstance(version) is { MemoryTick: 5, InitialTick: 0, Isolated: false });
            Require(new YamlFileProvider(config).Get<string>("VersionAdvanceRun") == "preserve");
            Require(File.ReadAllText(unrelated) == "IsStar: true" && !File.Exists(unrelated + ".bak"));
            Invalid(() => TransferSettings.ApplyExisting(game, "../other", options, null, true, InstancePreferences.Existing, false));
        });

        Run("transfer-existing-preferences-reset", () =>
        {
            string game = Base("reset");
            string version = Version(game, "existing");
            CreateFixtureFile(version, "PCL/Logo.png", "original-icon");
            CreateFixtureFile(version, "saves/world/level.dat", "world");
            var protectedFiles = FileSnapshot(game);
            string config = Yaml(version, """
                VersionArgumentIndieV2: false
                VersionArgumentInfo: keep
                VersionAdvanceRun: protected
                VersionRamType: 1
                VersionRamCustom: 33
                VersionRamCustomInitial: 8
                VersionArgumentTitle: target
                VersionArgumentTitleEmpty: true
                IsStar: true
                VersionLaunchCount: 51
                PigLastPlayed: '2026-12-15T20:00:00.0000000Z'
                """);
            var original = File.ReadAllBytes(config);
            var source = new Options
            {
                Title = "source", Description = "new", MemoryMode = 1, MemoryTick = 27,
                TypeInfo = "other", Isolated = true, Starred = true, LaunchCount = 42
            };
            string Apply(InstancePreferences keep, bool preview) =>
                TransferSettings.ApplyExisting(game, "existing", source, null, false, keep, preview);
            const InstancePreferences partial = InstancePreferences.Title | InstancePreferences.Description;
            Invalid(() => Apply(InstancePreferences.None, false));
            var summary = Apply(partial, true);
            Require(summary.Contains("恢复默认") && summary.Contains("内存") && summary.Contains("收藏") &&
                    summary.Contains("启动次数") && summary.Contains("上次游玩"));
            // 来源没有上次游玩时间。即使筛选后的来源值不变，改动勾选项也必须重新预览。
            Invalid(() => Apply(partial | InstancePreferences.LastPlayed, false));
            Require(original.SequenceEqual(File.ReadAllBytes(config)));
            Require(Config.Instance.CustomMemorySize[version + "\\"] == 33);
            Apply(partial, true);
            Apply(partial, false);
            var saved = new YamlFileProvider(config);
            Require(saved.Get<string>("VersionArgumentTitle") == "target" && saved.Get<bool>("VersionArgumentTitleEmpty") &&
                    saved.Get<string>("CustomInfo") == "new");
            Require(!saved.Exists("VersionRamType") && !saved.Exists("VersionRamCustom") &&
                    !saved.Exists("VersionRamCustomInitial") && !saved.Exists("IsStar") &&
                    !saved.Exists("VersionLaunchCount") && !saved.Exists("PigLastPlayed"));
            Require(Config.Instance.MemorySolution[version + "\\"] == 2 && Config.Instance.CustomMemorySize[version + "\\"] == 15 &&
                    Config.Instance.CustomInitialMemorySize[version + "\\"] == 0);
            Require(Directory.EnumerateFiles(Path.Combine(Paths.Data, "Transfers", "SettingBackups"), "config.v1.yml",
                SearchOption.AllDirectories).Any(file => File.ReadAllBytes(file).SequenceEqual(original)));
            Invalid(() => Apply(InstancePreferences.None, false));
            summary = Apply(InstancePreferences.None, true);
            Require(summary.Contains("恢复默认") && summary.Contains("窗口标题") && summary.Contains("实例描述"));
            Apply(InstancePreferences.None, false);
            saved = new YamlFileProvider(config);
            Require(!saved.Exists("VersionArgumentTitle") && !saved.Exists("VersionArgumentTitleEmpty") && !saved.Exists("CustomInfo"));
            Require(TransferSettings.ReadInstance(version) is { Isolated: false, TypeInfo: "keep" });
            Require(saved.Get<string>("VersionAdvanceRun") == "protected");
            VerifySnapshot(protectedFiles);
        });

        Run("transfer-existing-config-identity", () =>
        {
            string game = Base("identity");
            string instance = Version(game, "existing");
            string config = Yaml(instance, "VersionArgumentTitle: old");
            var source = new Options { Title = "new" };
            string Apply(bool preview) => TransferSettings.ApplyExisting(game, "existing", source, null, true, InstancePreferences.Existing, preview);
            Apply(true);
            File.Move(config, config + ".original");
            File.Copy(config + ".original", config);
            Invalid(() => Apply(false));
            Apply(true);
            Directory.Move(instance, Path.Combine(game, "saved"));
            Yaml(Version(game, "existing"), "VersionArgumentTitle: old");
            Invalid(() => Apply(false));
            Require(File.ReadAllText(config) == "VersionArgumentTitle: old");
        });

        Run("transfer-existing-config-atomic", () =>
        {
            string game = Base("atomic");
            string instance = Version(game, "existing");
            string config = Yaml(instance, "VersionArgumentTitle: old\nVersionRamType: 1\nVersionRamCustom: 17");
            var original = File.ReadAllBytes(config);
            File.WriteAllText(config + ".bak", "other-backup");
            var source = new Options { Title = "new", MemoryMode = 1, MemoryTick = 33, InitialTick = 5, Starred = true };
            string Apply(bool preview) => TransferSettings.ApplyExisting(game, "existing", source, null, true, InstancePreferences.Existing, preview);
            Require(Config.Instance.CustomMemorySize[instance + "\\"] == 17);
            Apply(true);
            using (var held = new FileStream(config, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                bool failed = false;
                try { Apply(false); }
                catch (IOException) { failed = true; }
                Require(failed && File.ReadAllBytes(config).SequenceEqual(original));
            }
            Require(!Directory.EnumerateFiles(instance, ".pl-settings-*").Any());
            Require(File.ReadAllText(config + ".bak") == "other-backup");
            Apply(true);
            Apply(false);
            Require(TransferSettings.ReadInstance(instance) is { Title: "new", MemoryTick: 33, InitialTick: 5, Starred: true });
            Require(File.ReadAllText(config + ".bak") == "other-backup" && Config.Instance.CustomMemorySize[instance + "\\"] == 33);
        });

        Run("transfer-existing-config-first-write", () =>
        {
            string game = Base("first-write");
            string clean = Version(game, "clean");
            string legacy = Version(game, "legacy");
            string json = Path.Combine(Directory.CreateDirectory(Path.Combine(legacy, "PCL")).FullName, "config.v1.json");
            const string content = """{"VersionArgumentIndieV2":false,"VersionAdvanceRun":"keep"}""";
            File.WriteAllText(json, content);
            var source = new Options { Title = "新标题", Isolated = true };
            string Apply(string id, bool preview) => TransferSettings.ApplyExisting(game, id, source, null, true, InstancePreferences.Existing, preview);
            Apply("clean", true);
            Require(!Directory.Exists(Path.Combine(clean, "PCL")));
            Apply("clean", false);
            Require(TransferSettings.ReadInstance(clean) is { Title: "新标题", Isolated: null });
            Apply("legacy", true);
            Require(!File.Exists(Path.ChangeExtension(json, ".yml")));
            Apply("legacy", false);
            Require(File.ReadAllText(json) == content && TransferSettings.ReadInstance(legacy) is { Title: "新标题", Isolated: false });
            Require(new YamlFileProvider(Path.ChangeExtension(json, ".yml")).Get<string>("VersionAdvanceRun") == "keep");
        });
    }
}
