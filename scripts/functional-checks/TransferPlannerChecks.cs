using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using PCL;

internal static partial class Checks
{
    private static string FileDigest(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static Dictionary<string,string> FileSnapshot(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToDictionary(x => x, FileDigest);

    private static void VerifySnapshot(Dictionary<string,string> files)
    {
        foreach (var (file, hash) in files)
            if (!File.Exists(file) || FileDigest(file) != hash) throw new IOException($"Original file changed {file}");
    }

    private static void CreateFixtureFile(string root, string path, string content)
    {
        var file = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var output = new StreamWriter(File.Open(file, FileMode.CreateNew, FileAccess.Write));
        output.Write(content);
    }

    // 仅接受隔离目录下预先筛选的副本。不得用日常游戏目录作为运行根目录。
    private static void TransferSampleChecks()
    {
        Run("real-fabric-and-caa-migration", () =>
        {
            var root = TransferGuard.Under(Root, @"source\.minecraft");
            var dest = TransferGuard.Under(Root, @"result\.minecraft");
            const string fabric = "1.21.4-Fabric 0.16.9";
            const string caa = "CreateAndAvaritia";
            if (Directory.Exists(dest)) throw new IOException("Sample target must be fresh");
            CreateFixtureFile(dest, $"versions/{fabric}/{fabric}.json", JsonSerializer.Serialize(new { id = fabric }));
            CreateFixtureFile(dest, $"versions/{fabric}/saves/不应改动/level.dat", "existing-world");
            CreateFixtureFile(dest, "saves/共享/level.dat", "existing-shared");
            CreateFixtureFile(dest, "libraries/other/test.jar", "existing-library");
            var before = FileSnapshot(root);
            var existing = FileSnapshot(dest);
            Console.WriteLine($"Checking {before.Count} source and {existing.Count} existing target files");
            var scan = LauncherMigration.Scan(root, "Folder", forTransfer: true);
            var folder = scan.Selected ?? throw new Exception(string.Join("\n", scan.Warnings));
            var selections = new[] { fabric, caa }.Select(id => InstanceTransfer.Select(folder, id, scan.Global)).ToList();
            Require(selections.All(x => x.ConfirmedData && x.RunningDirectory == x.InstancePath));
            var plan = InstanceTransfer.Prepare(dest, selections);
            Console.WriteLine($"{plan.Files.Count} files, {plan.AddedSize} bytes, warnings: {string.Join("\n", plan.Warnings)}");
            Require(!plan.NeedsRepair && plan.DownloadSize == 0 && selections[0].TargetId == fabric + " (2)");
            VerifySnapshot(existing);
            var record = TransferJournal.Execute(plan, new SampleProgress(), CancellationToken.None);
            Require(TransferJournal.History().Any(r => r.Id == record && r.CanUndo));
            VerifySnapshot(before);
            Require(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Count() == before.Count);
            VerifySnapshot(existing);
            TransferSettings.ValidateTarget(dest);
            foreach (var file in plan.Files)
            {
                var path = Path.Combine(dest, file.Relative);
                Require(File.Exists(path));
                if (file.Source != null) Require(FileDigest(path) == before[file.Source]);
                else Require(file.Bytes != null && File.ReadAllBytes(path).SequenceEqual(file.Bytes));
            }
            var scan2 = LauncherMigration.Scan(dest, "Folder", forTransfer: true);
            foreach (var instance in selections)
            {
                var name = instance.TargetId;
                var path = Path.Combine(dest, "versions", name);
                Require(scan2.Selected!.Instances[name].Isolated == true);
                Require(Directory.GetFiles(Path.Combine(path, "mods")).Length == (name == caa ? 63 : 6));
                var result = File.ReadAllText(Path.Combine(path, name + ".json"));
                Require(!string.IsNullOrWhiteSpace(result));
            }
            var repeat = InstanceTransfer.Prepare(dest, [InstanceTransfer.Select(folder, fabric, scan.Global)]);
            Require(repeat.ReusedSize > 0 && repeat.Selections.Single().TargetId == fabric + " (3)");
            Console.WriteLine($"Repeat preview reuses {repeat.ReusedSize} bytes. Verified all originals and all transferred files.");
        });
    }

    private static void TransferResultChecks()
    {
        Run("real-migrated-instance-check", () =>
        {
            var result = TransferGuard.Under(Root, @"result\.minecraft");
            ModFolder.mcFolderSelected = result + "\\";
            foreach (var id in new[] { "1.21.4-Fabric 0.16.9 (2)", "CreateAndAvaritia" })
            {
                var instance = new McInstance(id);
                Require(TransferGuard.Inside(result, instance.PathInstance));
                if (!instance.Check()) throw new IOException(instance.Desc);
                Require(instance.PathIndie == instance.PathInstance);
                Console.WriteLine($"{id} / {instance.Info.VanillaName}, isolated");
            }
        });
    }

    private sealed class SampleProgress : IProgress<string>
    {
        private long _last;
        public void Report(string value)
        {
            if (Environment.TickCount64 - _last < 7000) return;
            _last = Environment.TickCount64;
            Console.WriteLine(value.Split('\n')[0]);
        }
    }

    private static void TransferPlannerChecks()
    {
        TransferFileSelectionChecks();

        Run("transfer-shared-opt-in-and-whole-world", () =>
        {
            var source = Path.Combine(Root, "data-source");
            var target = Path.Combine(Root, "data-target");
            CreateFixtureFile(source, "versions/legacy/legacy.json", """{"id":"legacy"}""");
            CreateFixtureFile(source, "saves/World/level.dat", "selected");
            CreateFixtureFile(source, "saves/World/region/r.0.mca", "region");
            CreateFixtureFile(source, "saves/Other/level.dat", "skip");
            CreateFixtureFile(source, "mods/root.jar", "shared");
            CreateFixtureFile(target, "versions/target/target.json", """{"id":"target"}""");
            CreateFixtureFile(target, "versions/target/PCL/config.v1.yml", "VersionArgumentIndieV2: true");
            CreateFixtureFile(target, "versions/target/saves/World/level.dat", "original");
            var originals = FileSnapshot(source);
            var existing = FileSnapshot(target);
            var s = new TransferSelection(source, "legacy")
            {
                TargetId = "target", RunningDirectory = source, ExistingTarget = true, Data = TransferData.Worlds,
                Worlds = ["World"]
            };
            try { InstanceTransfer.Prepare(target, [s]); throw new Exception("Shared folder not confirmed"); }
            catch (InvalidDataException) { }
            s.ConfirmedData = true;
            var plan = InstanceTransfer.Prepare(target, [s]);
            Require(plan.Files.Count == 2);
            var id = TransferJournal.Execute(plan, null, CancellationToken.None);
            Require(File.ReadAllText(Path.Combine(target, "versions/target/saves/World (2)/level.dat")) == "selected");
            Require(!Directory.Exists(Path.Combine(target, "versions/target/saves/Other")));
            VerifySnapshot(existing);
            TransferJournal.Undo(id);
            Require(!Directory.Exists(Path.Combine(target, "versions/target/saves/World (2)")));
            VerifySnapshot(existing);
            VerifySnapshot(originals);
        });

        Run("transfer-no-archive-for-manual-shared-override", () =>
        {
            var source = Path.Combine(Root, "override-source");
            var target = Path.Combine(Root, "override-target");
            CreateFixtureFile(source, "versions/demo/demo.json", """{"id":"demo"}""");
            CreateFixtureFile(source, "versions/demo/demo.jar", "client");
            CreateFixtureFile(source, "saves/history/level.dat", "keep");
            var before = FileSnapshot(source);
            var item = new TransferSelection(source, "demo")
            {
                RunningDirectory = Path.Combine(source, "versions", "demo"),
                Options = new LauncherMigration.LaunchOptions { Isolated = false },
                ConfirmedData = true
            };
            var plan = InstanceTransfer.Prepare(target, [item], move: true);
            Require(!item.CanArchive && !plan.NeedsRepair);
            var id = TransferJournal.Execute(plan, null, default);
            Require(!TransferJournal.History().Single(r => r.Id == id).CanArchive);
            VerifySnapshot(before);
        });

        Run("transfer-existing-dependency-mismatch", () =>
        {
            var root = Path.Combine(Root, "same-lib");
            var source = Path.Combine(root, "source");
            var target = Path.Combine(root, "target");
            CreateFixtureFile(source, "versions/demo/demo.json", """{"id":"demo","libraries":[{"name":"test:lib:1"}]}""");
            CreateFixtureFile(source, "versions/demo/demo.jar", "client");
            CreateFixtureFile(source, "libraries/test/lib/1/lib-1.jar", "new");
            CreateFixtureFile(target, "libraries/test/lib/1/lib-1.jar", "old");
            CreateFixtureFile(target, "versions/original/original.json", "{}");
            var before = FileSnapshot(root);
            try
            {
                InstanceTransfer.Prepare(target, [new TransferSelection(source, "demo") { Data = TransferData.None }]);
                throw new Exception("Conflicting library was accepted");
            }
            catch (IOException) { }
            VerifySnapshot(before);
            Require(FileSnapshot(root).Count == before.Count);
        });
    }
}
