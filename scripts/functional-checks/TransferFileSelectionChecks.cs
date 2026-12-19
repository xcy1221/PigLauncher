using System.IO;
using PCL;

internal static partial class Checks
{
    private static void TransferFileSelectionChecks()
    {
        static TransferSelection Instance(string root, string id)
        {
            var item = new TransferSelection(root, id)
            {
                Options = new LauncherMigration.LaunchOptions { Isolated = true },
                ConfirmedData = true
            };
            item.RunningDirectory = item.InstancePath;
            CreateFixtureFile(item.InstancePath, id + ".json", "{}");
            CreateFixtureFile(item.InstancePath, id + ".jar", "client");
            return item;
        }

        static void Apply(TransferSelection item, TransferFileSelection files)
        {
            item.FileSelection = files;
            item.Data = (item.Data & TransferData.Preferences) | files.Data;
        }

        static void Reject(Action attempt)
        {
            try { attempt(); }
            catch (Exception ex) when (ex is InvalidDataException or IOException) { return; }
            throw new Exception("Unsafe file selection was accepted");
        }

        static void Unchanged(string root, Dictionary<string, string> snapshot)
        {
            VerifySnapshot(snapshot);
            Require(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Count() == snapshot.Count);
        }

        Run("transfer-file-tree-two-instances", () =>
        {
            var source = Path.Combine(Root, "tree-source");
            var target = Path.Combine(Root, "tree-target");
            var a = Instance(source, "A");
            var b = Instance(source, "B");
            foreach (var item in new[] { a, b })
            {
                CreateFixtureFile(item.InstancePath, "mods/a.jar", item.Id + "-a");
                CreateFixtureFile(item.InstancePath, "mods/b.jar", item.Id + "-b");
            }
            CreateFixtureFile(a.InstancePath, "config/machines/parts/main.toml", "selected directory");
            CreateFixtureFile(a.InstancePath, "config/other.toml", "skip sibling");
            CreateFixtureFile(a.InstancePath, "补充/说明.txt", "selected extra");
            CreateFixtureFile(a.InstancePath, "补充/其他.txt", "skip extra");
            var original = FileSnapshot(source);
            var first = TransferFileSelection.Open(a, false);
            Require(first.Children().Any(n => n.Name == "mods" && n.Category == TransferData.Mods && n.CanExpand));
            first.Children("mods");
            first.Set(@"mods\b.jar", false);
            Require(first.State("mods") == null && first.CategoryState(TransferData.Mods) == null);
            var draft = first.Clone();
            draft.SetCategory(TransferData.Mods, true);
            Require(draft.State("mods") == true && first.State(@"mods\b.jar") == false);
            first.SetCategory(TransferData.Config, false);
            first.Children("config");
            first.Set(@"config\machines", true);
            Require(first.State("config") == null && first.State(@"config\other.toml") == false);
            Require(first.State("补充") == false);
            first.Children("补充");
            first.Set(@"补充\说明.txt", true);
            Apply(a, first);

            var second = TransferFileSelection.Open(b, false);
            second.Children();
            second.Children("mods");
            second.Clear();
            Require(second.State("mods") == false && second.Data == TransferData.None);
            second.Set(@"mods\b.jar", true);
            Apply(b, second);

            var plan = InstanceTransfer.Prepare(target, [a, b], move: true);
            Require(!Directory.Exists(target) && !a.CanArchive && !b.CanArchive);
            string[] expected =
            [
                @"A\A.json", @"A\A.jar", @"A\PCL\config.v1.yml", @"A\mods\a.jar",
                @"A\config\machines\parts\main.toml", @"A\补充\说明.txt",
                @"B\B.json", @"B\B.jar", @"B\PCL\config.v1.yml", @"B\mods\b.jar"
            ];
            Require(plan.Files.Select(f => f.Relative).ToHashSet().SetEquals(expected.Select(p => Path.Combine("versions", p))));
            var record = TransferJournal.Execute(plan, null, default);
            Require(!TransferJournal.History().Single(r => r.Id == record).CanArchive);
            var versions = Path.Combine(target, "versions");
            Require(FileSnapshot(versions).Keys.Select(p => Path.GetRelativePath(versions, p)).ToHashSet().SetEquals(expected));
            foreach (var file in plan.Files.Where(f => f.Source != null))
                Require(FileDigest(Path.Combine(target, file.Relative)) == original[file.Source!]);
            Unchanged(source, original);
        });

        Run("transfer-file-tree-shared-append", () =>
        {
            var source = Path.Combine(Root, "tree-shared");
            var target = Path.Combine(Root, "tree-existing");
            var item = Instance(source, "legacy");
            item.Options.Isolated = false;
            item.RunningDirectory = source;
            item.ConfirmedData = false;
            item.ExistingTarget = true;
            item.TargetId = "existing";
            item.Data = TransferData.Worlds;
            CreateFixtureFile(source, "saves/海岛/level.dat", "copy");
            CreateFixtureFile(source, "saves/海岛/region/r.0.mca", "region");
            CreateFixtureFile(source, "saves/其他/level.dat", "skip");
            CreateFixtureFile(source, "resourcepacks/pack/pack.mcmeta", "pack");
            CreateFixtureFile(source, "mods/not-appendable.jar", "skip");
            CreateFixtureFile(source, "extra.txt", "skip");
            var existing = Instance(target, item.TargetId).InstancePath;
            CreateFixtureFile(existing, "PCL/config.v1.yml", "VersionArgumentIndieV2: true");
            CreateFixtureFile(existing, "saves/海岛/level.dat", "original");
            var before = FileSnapshot(source);
            var priorTarget = FileSnapshot(target);
            var files = TransferFileSelection.Open(item, true);
            Require(!files.Children().Any(n => n.Name is "extra.txt" or "mods" or "versions"));
            Require(!files.Children("resourcepacks").Single().CanExpand);
            var worlds = files.Children("saves");
            Require(worlds.Count == 2 && worlds.All(n => n.IsDirectory && !n.CanExpand && files.State(n.Relative) == false));
            // 共享根目录不能通过目录或分类全选所有世界。
            files.SetCategory(TransferData.Worlds, true);
            files.Set("saves", true);
            Require(worlds.All(n => files.State(n.Relative) == false));
            Reject(() => files.Set(@"saves\海岛\level.dat", true));
            files.Set(@"saves\海岛", true);
            Apply(item, files);
            Reject(() => InstanceTransfer.Prepare(target, [item]));
            Unchanged(target, priorTarget);
            item.ConfirmedData = true;
            var plan = InstanceTransfer.Prepare(target, [item]);
            Require(plan.Files.Count == 2);
            var record = TransferJournal.Execute(plan, null, default);
            Require(File.ReadAllText(Path.Combine(existing, "saves/海岛 (2)/level.dat")) == "copy");
            Require(File.ReadAllText(Path.Combine(existing, "saves/海岛 (2)/region/r.0.mca")) == "region");
            VerifySnapshot(priorTarget);
            TransferJournal.Undo(record);
            Require(!Directory.Exists(Path.Combine(existing, "saves/海岛 (2)")));
            VerifySnapshot(priorTarget);
            item.ExistingTarget = false;
            Reject(() => InstanceTransfer.Prepare(target, [item]));
            Unchanged(source, before);
        });

        Run("transfer-file-tree-invalid-selection", () =>
        {
            var source = Path.Combine(Root, "tree-invalid");
            var target = Path.Combine(Root, "tree-blocked");
            var item = Instance(source, "one");
            var other = Instance(source, "two");
            CreateFixtureFile(item.InstancePath, "mods/a.jar", "selected");
            CreateFixtureFile(other.InstancePath, "mods/a.jar", "wrong version");
            CreateFixtureFile(item.InstancePath, "PCL/config.v1.yml", "VersionArgumentIndieV2: true");
            CreateFixtureFile(item.InstancePath, "accounts.json", "{}");
            CreateFixtureFile(item.InstancePath, "logs/debug.log", "excluded");
            var before = FileSnapshot(source);
            var files = TransferFileSelection.Open(item, false);
            Require(!files.Children().Any(n => n.Name is "PCL" or "logs" or "accounts.json" or "one.json" or "one.jar"));
            files.Children("mods");
            foreach (var path in new[] { @"..\two\mods\a.jar", Path.Combine(other.InstancePath, "mods/a.jar"),
                         @"PCL\config.v1.yml", "accounts.json", "one.json" })
                Reject(() => files.Set(path, true));
            Apply(item, files);
            item.RunningDirectory = other.InstancePath;
            Reject(() => InstanceTransfer.Prepare(target, [item]));
            Apply(other, files);
            Reject(() => InstanceTransfer.Prepare(target, [other]));
            Require(!Directory.Exists(target));
            Unchanged(source, before);
        });
    }
}
