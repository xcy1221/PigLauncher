using System.IO;
using PCL;
using PCL.Core.App;

internal static partial class Checks
{
    private sealed class TransferCallback(Action<string> report) : IProgress<string>
    {
        public void Report(string message) => report(message);
    }

    private static void TransferJournalChecks()
    {
        static (TransferPlan Plan, string Source, string Dest) Fixture(string label, bool move = false, bool existing = false)
        {
            var source = Path.Combine(Root, label, "A");
            var target = Path.Combine(Root, label, "B");
            var a = Directory.CreateDirectory(Path.Combine(source, "versions", "游戏")).FullName;
            var b = Path.Combine(target, "versions", "游戏");
            var original = Directory.CreateDirectory(Path.Combine(target, "versions", "保留")).FullName;
            File.WriteAllText(Path.Combine(original, "保留.json"), "{}");
            File.WriteAllText(Path.Combine(a, "游戏.json"), "{}");
            var world = Directory.CreateDirectory(Path.Combine(a, "saves", "世界")).FullName;
            File.WriteAllText(Path.Combine(world, "level.dat"), "original");
            var plan = new TransferPlan(target, [new TransferSelection(source, "游戏")
                { CanArchive = !existing, ExistingTarget = existing }], move);
            if (!existing)
            {
                plan.AddFile(Path.Combine(a, "游戏.json"), @"versions\游戏\游戏.json");
                plan.AddBytes([1, 2, 3], @"libraries\demo.jar");
            }
            else
            {
                Directory.CreateDirectory(Path.Combine(b, "PCL"));
                File.WriteAllText(Path.Combine(b, "游戏.json"), "{}");
                File.WriteAllText(Path.Combine(b, "PCL", "config.v1.yml"), "VersionArgumentIndieV2: true");
                plan.Selections[0].ExistingFingerprint = TransferJournal.ExistingFingerprint(target, "游戏");
            }
            plan.AddFile(Path.Combine(world, "level.dat"), @"versions\游戏\saves\世界\level.dat");
            return (plan, a, b);
        }

        static void Refuses(Action operation)
        {
            try { operation(); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Security.Cryptography.CryptographicException
                                             or OperationCanceledException or UnauthorizedAccessException) { return; }
            throw new Exception("Unsafe transfer accepted");
        }

        static string World(string version) => Path.Combine(version, "saves", "世界", "level.dat");
        static TransferRecord History(string label) => TransferJournal.History().Single(x => x.Summary.Contains(label));

        Run("transfer-archive-undo-keep-dependencies", () =>
        {
            var (plan, a, b) = Fixture("movecase", move: true);
            var id = TransferJournal.Execute(plan, null, default);
            Require(File.ReadAllText(World(b)) == "original" && File.Exists(World(a)) && History("movecase").CanArchive);
            TransferJournal.Archive(id);
            Require(!Directory.Exists(a) && File.Exists(World(b)) && !History("movecase").CanArchive);
            TransferJournal.Undo(id);
            Require(File.ReadAllText(World(a)) == "original" && !Directory.Exists(b));
            Require(File.ReadAllText(Path.Combine(plan.Target, "versions", "保留", "保留.json")) == "{}");
            Require(File.ReadAllBytes(Path.Combine(plan.Target, "libraries", "demo.jar")).SequenceEqual(new byte[] { 1, 2, 3 }));
            Require(!History("movecase").CanUndo);
        });
        Run("transfer-reject-cycle-before-publication", () =>
        {
            var (plan, a, b) = Fixture("cyclecase");
            // 独立构造提交计划，模拟改名后才出现的自引用，绕开预览端的拦截。
            plan = new TransferPlan(plan.Target, plan.Selections);
            plan.AddBytes(System.Text.Encoding.UTF8.GetBytes("""{"inheritsFrom":"游戏"}"""), @"versions\游戏\游戏.json");
            plan.AddFile(World(a), @"versions\游戏\saves\世界\level.dat");
            plan.AddBytes([1, 2, 3], @"libraries\demo.jar");
            Refuses(() => TransferJournal.Execute(plan, null, default));
            Require(!Directory.Exists(b) && File.Exists(World(a)) && !Directory.Exists(Path.Combine(plan.Target, "libraries")));
            Require(File.ReadAllText(Path.Combine(plan.Target, "versions", "保留", "保留.json")) == "{}");
        });
        Run("transfer-cancel-resume", () =>
        {
            var (plan, a, b) = Fixture("resumecase");
            using var cancel = new CancellationTokenSource();
            var interrupt = new TransferCallback(_ => cancel.Cancel());
            Refuses(() => TransferJournal.Execute(plan, interrupt, cancel.Token));
            var history = History("resumecase");
            Require(history.CanResume && !Directory.Exists(b) && File.ReadAllText(World(a)) == "original");
            TransferJournal.Resume(history.Id, null, default);
            Require(File.ReadAllText(World(b)) == "original");
            Refuses(() => TransferJournal.Resume(history.Id, null, default));
        });
        Run("transfer-batch-locked-source-resume-and-undo", () =>
        {
            var (plan, a, b) = Fixture("lockedbatch");
            var config = Directory.CreateDirectory(Path.Combine(a, "config")).FullName;
            var libraries = Directory.CreateDirectory(Path.Combine(plan.Target, "libraries")).FullName;
            var shared = Path.Combine(libraries, "shared.jar");
            File.WriteAllText(shared, "keep");
            plan.AddBytes("keep"u8.ToArray(), @"libraries\shared.jar");
            Require(plan.ReusedSize == 4);
            // 同一目录混合空文件、小文件和跨缓冲区的文件，内容各不相同。
            var expected = Enumerable.Range(0, 64).ToDictionary(i => $"{i}.txt",
                i => new string((char)('A' + i % 26), i == 63 ? 192 * 1024 : i * 37));
            foreach (var (name, content) in expected)
            {
                var file = Path.Combine(config, name);
                File.WriteAllText(file, content);
                plan.AddFile(file, Path.Combine(@"versions\游戏\config", name));
            }
            using (File.Open(Path.Combine(config, "31.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
                Refuses(() => TransferJournal.Execute(plan, null, default));
            var entry = History("lockedbatch");
            Require(entry.CanResume && !Directory.Exists(b) && !File.Exists(Path.Combine(libraries, "demo.jar")));
            // 失败返回时其他复制也应已释放文件，不能遗留尚在写入的临时文件。
            var working = Path.Combine(plan.Target, ".piglauncher-transfer", entry.Id);
            Require(!Directory.EnumerateFiles(working).Any());
            foreach (var file in Directory.EnumerateFiles(config))
            {
                using var check = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
            }
            TransferJournal.Resume(entry.Id, null, default);
            foreach (var (name, content) in expected)
                Require(File.ReadAllText(Path.Combine(b, "config", name)) == content);
            Require(File.ReadAllText(World(b)) == "original" && !History("lockedbatch").CanResume);
            TransferJournal.Undo(entry.Id);
            Require(!Directory.Exists(b) && File.ReadAllText(shared) == "keep");
            foreach (var (name, content) in expected)
                Require(File.ReadAllText(Path.Combine(config, name)) == content);
        });
        Run("transfer-batch-pause-cancel-resume", () =>
        {
            var (plan, a, b) = Fixture("pausebatch");
            for (int i = 0; i < 32; i++)
                plan.AddBytes([(byte)i], $@"versions\游戏\config\{i}.bin");
            using var cancel = new CancellationTokenSource();
            using var gate = new ManualResetEventSlim(true);
            var count = 0;
            var progress = new TransferCallback(message =>
            {
                if (!message.StartsWith("复制与校验 ")) return;
                var value = int.Parse(message.Split(' ')[1].Split('/')[0]);
                Require(value >= count && value <= plan.Files.Count);
                count = value;
                if (count == 0) return;
                gate.Reset();
                cancel.Cancel();
            });
            try
            {
                TransferJournal.Execute(plan, progress, cancel.Token, gate);
                throw new Exception("Cancellation lost before publication");
            }
            catch (OperationCanceledException ex) { Require(ex.CancellationToken == cancel.Token); }
            var entry = History("pausebatch");
            Require(count > 0 && entry.CanResume && !Directory.Exists(b) && File.ReadAllText(World(a)) == "original");
            Require(!Directory.EnumerateFiles(Path.Combine(plan.Target, ".piglauncher-transfer", entry.Id)).Any());
            var last = 0;
            gate.Set();
            TransferJournal.Resume(entry.Id, new TransferCallback(message =>
            {
                if (!message.StartsWith("复制与校验 ")) return;
                var value = int.Parse(message.Split(' ')[1].Split('/')[0]);
                Require(value >= last && value <= plan.Files.Count);
                last = value;
            }), default, gate);
            Require(last == plan.Files.Count && File.ReadAllText(World(b)) == "original");
            for (int i = 0; i < 32; i++)
                Require(File.ReadAllBytes(Path.Combine(b, "config", $"{i}.bin")).SequenceEqual(new byte[] { (byte)i }));
        });
        Run("transfer-same-stamp-stage-change-blocks-publication", () =>
        {
            var (plan, a, b) = Fixture("stagechange");
            var changed = false;
            var callback = new TransferCallback(message =>
            {
                if (!message.Contains("准备提交")) return;
                var id = History("stagechange").Id;
                var staged = World(Path.Combine(plan.Target, ".piglauncher-transfer", id, "stage", "versions", "游戏"));
                var stamp = File.GetLastWriteTimeUtc(staged);
                File.WriteAllText(staged, "abcdefgh");
                File.SetLastWriteTimeUtc(staged, stamp);
                changed = true;
            });
            Refuses(() => TransferJournal.Execute(plan, callback, default));
            var entry = History("stagechange");
            Require(changed && entry.CanResume && !Directory.Exists(b));
            Refuses(() => TransferJournal.Resume(entry.Id, null, default));
            Require(!Directory.Exists(b) && !Directory.Exists(Path.Combine(plan.Target, "libraries")));
            Require(File.ReadAllText(World(a)) == "original");
        });
        Run("transfer-new-content-protected", () =>
        {
            var (plan, a, b) = Fixture("targetmodifiedcase", true);
            var id = TransferJournal.Execute(plan, null, default);
            File.WriteAllText(World(b), "new save");
            Refuses(() => TransferJournal.Undo(id));
            Refuses(() => TransferJournal.Archive(id));
            Require(File.ReadAllText(World(b)) == "new save" && File.ReadAllText(World(a)) == "original");
        });
        Run("transfer-dependency-and-live-source-protected", () =>
        {
            var (plan, a, b) = Fixture("sourceprotectedcase", true);
            var id = TransferJournal.Execute(plan, null, default);
            var other = Directory.CreateDirectory(Path.Combine(plan.Selections[0].SourceRoot, "versions", "child")).FullName;
            File.WriteAllText(Path.Combine(other, "child.json"), """{"inheritsFrom":"游戏"}""");
            Refuses(() => TransferJournal.Archive(id));
            File.WriteAllText(Path.Combine(other, "child.json"), "{}");
            using (File.Open(World(a), FileMode.Open, FileAccess.Read, FileShare.None))
                Refuses(() => TransferJournal.Archive(id));
            File.WriteAllText(World(a), "new save");
            Refuses(() => TransferJournal.Archive(id));
            Require(File.ReadAllText(World(b)) == "original" && File.ReadAllText(World(a)) == "new save");
        });
        Run("transfer-reference-blocks-undo", () =>
        {
            var (plan, a, b) = Fixture("undoreferencecase");
            var id = TransferJournal.Execute(plan, null, default);
            File.WriteAllText(Path.Combine(plan.Target, "versions", "保留", "保留.json"), """{"jar":"游戏"}""");
            Refuses(() => TransferJournal.Undo(id));
            Require(File.Exists(World(a)) && File.Exists(World(b)));
        });
        Run("transfer-append-is-atomic", () =>
        {
            var (plan, a, b) = Fixture("appendcase", existing: true);
            var id = TransferJournal.Execute(plan, null, default);
            Require(File.ReadAllText(World(b)) == "original");
            TransferJournal.Undo(id);
            Require(!File.Exists(World(b)) && File.Exists(World(a)) && File.ReadAllText(Path.Combine(b, "游戏.json")) == "{}");
        });
        Run("transfer-append-never-merge-existing-world", () =>
        {
            var (plan, a, b) = Fixture("appendconflictcase", existing: true);
            var folder = Directory.CreateDirectory(Path.GetDirectoryName(World(b))!).FullName;
            File.WriteAllText(Path.Combine(folder, "sentinel"), "keep");
            Refuses(() => TransferJournal.Execute(plan, null, default));
            Require(File.ReadAllText(Path.Combine(folder, "sentinel")) == "keep" && !File.Exists(World(b)) && File.Exists(World(a)));
        });
        Run("transfer-veto-late-library-conflict", () =>
        {
            var (plan, a, b) = Fixture("lateconflictcase");
            var dependencies = Directory.CreateDirectory(Path.Combine(plan.Target, "libraries")).FullName;
            var existing = Path.Combine(dependencies, "demo.jar");
            File.WriteAllBytes(existing, [3, 2, 1]);
            Refuses(() => TransferJournal.Execute(plan, null, default));
            Require(File.ReadAllBytes(existing).SequenceEqual(new byte[] { 3, 2, 1 }) && File.Exists(World(a)) && !Directory.Exists(b));
        });
        Run("transfer-interrupted-publication", () =>
        {
            var (plan, a, b) = Fixture("interruptedcase");
            using var cancel = new CancellationTokenSource();
            var interrupt = new TransferCallback(message =>
            {
                if (message.Contains("准备提交")) cancel.Cancel();
            });
            Refuses(() => TransferJournal.Execute(plan, interrupt, cancel.Token));
            var entry = History("interruptedcase");
            var stage = Path.Combine(plan.Target, ".piglauncher-transfer", entry.Id, "stage");
            var pending = Path.Combine(stage, "versions", "游戏");
            Require(File.Exists(World(pending)) && !Directory.Exists(b));
            // 模拟共享依赖已提交、实例目录重命名成功但尚未写完成标记时断电。
            Directory.Move(Path.Combine(stage, "libraries"), Path.Combine(plan.Target, "libraries"));
            Directory.Move(pending, b);
            TransferJournal.Resume(entry.Id, null, default);
            Require(!History("interruptedcase").CanResume && File.ReadAllText(World(b)) == "original");
            TransferJournal.Undo(entry.Id);
            Require(File.Exists(World(a)) && !Directory.Exists(b));
        });
        Run("transfer-preview-invalidated", () =>
        {
            var (plan, a, b) = Fixture("changedcase");
            File.WriteAllText(World(a), "new version");
            Refuses(() => TransferJournal.Execute(plan, null, default));
            Require(!Directory.Exists(b) && File.ReadAllText(World(a)) == "new version");
        });
        Run("transfer-same-stamp-source-changed-before-resume", () =>
        {
            var (plan, a, b) = Fixture("sameclockcase");
            var stamp = File.GetLastWriteTimeUtc(World(a));
            using var cancel = new CancellationTokenSource();
            var interrupt = new TransferCallback(message =>
            {
                if (message.Contains("准备提交")) cancel.Cancel();
            });
            Refuses(() => TransferJournal.Execute(plan, interrupt, cancel.Token));
            var entry = History("sameclockcase");
            File.WriteAllText(World(a), "abcdefgh");
            File.SetLastWriteTimeUtc(World(a), stamp);
            Refuses(() => TransferJournal.Resume(entry.Id, null, default));
            Require(!Directory.Exists(b) && File.ReadAllText(World(a)) == "abcdefgh");
        });
        Run("transfer-late-world-conflict", () =>
        {
            var (plan, a, b) = Fixture("lateworldcase", existing: true);
            var callback = new TransferCallback(message =>
            {
                if (!message.Contains("提交已验证")) return;
                Directory.CreateDirectory(Path.GetDirectoryName(World(b))!);
                File.WriteAllText(World(b), "unrelated");
            });
            Refuses(() => TransferJournal.Execute(plan, callback, default));
            TransferJournal.Undo(History("lateworldcase").Id);
            Require(File.ReadAllText(World(a)) == "original" && File.ReadAllText(World(b)) == "unrelated");
        });
        Run("transfer-source-session-lock-and-archive-restoration", () =>
        {
            var (plan, a, b) = Fixture("sessioncase", move: true);
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(World(a))!, "session.lock"), "old");
            var id = TransferJournal.Execute(plan, null, default);
            Require(History("sessioncase").CanArchive);
            TransferJournal.Archive(id);
            Directory.CreateDirectory(Path.GetDirectoryName(World(a))!);
            File.WriteAllText(World(a), "new world");
            Refuses(() => TransferJournal.Undo(id));
            Require(File.ReadAllText(World(a)) == "new world" && File.ReadAllText(World(b)) == "original");
        });
        Run("transfer-replaced-target-identity", () =>
        {
            var (plan, a, b) = Fixture("identitycase");
            var id = TransferJournal.Execute(plan, null, default);
            Directory.Move(b, b + "-moved");
            Directory.CreateDirectory(Path.GetDirectoryName(World(b))!);
            File.WriteAllText(Path.Combine(b, "游戏.json"), "{}");
            File.Copy(World(a), World(b));
            Refuses(() => TransferJournal.Undo(id));
            Require(File.Exists(World(a)) && File.Exists(World(b)) && File.Exists(World(b + "-moved")));
        });
        Run("transfer-recheck-new-reference-at-commit", () =>
        {
            var (plan, a, b) = Fixture("laterdependencycase");
            var other = Path.Combine(plan.Target, "versions", "保留", "保留.json");
            var callback = new TransferCallback(message =>
            {
                if (message.Contains("提交已验证")) File.WriteAllText(other, """{"inheritsFrom":"游戏"}""");
            });
            Refuses(() => TransferJournal.Execute(plan, callback, default));
            Require(!Directory.Exists(b) && File.Exists(World(a)) && !File.Exists(Path.Combine(plan.Target, "libraries", "demo.jar")));
        });
        Run("transfer-undo-incomplete-batch", () =>
        {
            var (plan, a, b) = Fixture("batchconflictcase");
            var sibling = new TransferSelection(plan.Selections[0].SourceRoot, "B");
            plan.Selections.Add(sibling);
            plan.AddBytes("{}"u8.ToArray(), @"versions\B\B.json");
            var other = Path.Combine(plan.Target, "versions", "B");
            var callback = new TransferCallback(message =>
            {
                if (!message.Contains("提交已验证")) return;
                Directory.CreateDirectory(other);
                File.WriteAllText(Path.Combine(other, "B.json"), "{}");
            });
            Refuses(() => TransferJournal.Execute(plan, callback, default));
            Require(!Directory.Exists(b) && File.Exists(World(a)));
            TransferJournal.Undo(History("batchconflictcase").Id);
            Require(File.ReadAllText(Path.Combine(other, "B.json")) == "{}");
        });
        Run("transfer-preserve-dependent-source-batch", () =>
        {
            var (plan, a, b) = Fixture("batchdependentcase", move: true);
            var child = new TransferSelection(plan.Selections[0].SourceRoot, "child") { CanArchive = true };
            Directory.CreateDirectory(child.InstancePath);
            var path = Path.Combine(child.InstancePath, "child.json");
            File.WriteAllText(path, """{"inheritsFrom":"游戏"}""");
            plan.Selections.Add(child);
            plan.AddFile(path, @"versions\child\child.json");
            var id = TransferJournal.Execute(plan, null, default);
            Require(!History("batchdependentcase").CanArchive);
            Refuses(() => TransferJournal.Archive(id));
            Require(File.Exists(path) && File.Exists(World(a)) && File.Exists(World(b)));
        });
        Run("transfer-append-target-must-match-preview", () =>
        {
            var (plan, a, b) = Fixture("fingerprintcase", existing: true);
            var settings = Path.Combine(b, "PCL", "config.v1.yml");
            var manifest = Path.Combine(b, "游戏.json");
            File.WriteAllText(settings, "VersionArgumentIndieV2: false");
            Refuses(() => TransferJournal.Execute(plan, null, default));
            File.WriteAllText(settings, "VersionArgumentIndieV2: true\nCustomInfo: text");
            Refuses(() => TransferJournal.Execute(plan, null, default));
            File.WriteAllText(settings, "VersionArgumentIndieV2: true");
            File.WriteAllText(manifest, """{"id":"new"}""");
            Refuses(() => TransferJournal.Execute(plan, null, default));
            File.WriteAllText(manifest, "{}");
            Directory.Move(b, b + "-old");
            Directory.CreateDirectory(Path.Combine(b, "PCL"));
            File.WriteAllText(settings, "VersionArgumentIndieV2: true");
            File.WriteAllText(manifest, "{}");
            Refuses(() => TransferJournal.Execute(plan, null, default));
            Require(!File.Exists(World(b)) && File.Exists(World(a)));
        });
        Run("transfer-append-recheck-at-commit-and-resume", () =>
        {
            var (plan, a, b) = Fixture("fingerprintresumecase", existing: true);
            var settings = Path.Combine(b, "PCL", "config.v1.yml");
            var callback = new TransferCallback(message =>
            {
                if (message.Contains("提交已验证")) File.WriteAllText(settings, "VersionArgumentIndieV2: false");
            });
            Refuses(() => TransferJournal.Execute(plan, callback, default));
            var id = History("fingerprintresumecase").Id;
            Refuses(() => TransferJournal.Resume(id, null, default));
            Require(!File.Exists(World(b)) && File.Exists(World(a)));
        });
        Run("transfer-preserve-migrated-settings", () =>
        {
            var (plan, a, b) = Fixture("settingsguardcase", move: true);
            plan.AddBytes("VersionArgumentIndieV2: true"u8.ToArray(), @"versions\游戏\PCL\config.v1.yml");
            var id = TransferJournal.Execute(plan, null, default);
            var settings = Path.Combine(b, "PCL", "config.v1.yml");
            File.WriteAllText(settings, "VersionArgumentIndieV2: false");
            Refuses(() => TransferJournal.Archive(id));
            Refuses(() => TransferJournal.Undo(id));
            File.WriteAllText(settings, "VersionArgumentIndieV2: true");
            Directory.CreateDirectory(Path.Combine(b, "PCL", "nested"));
            File.WriteAllText(Path.Combine(b, "PCL", "nested", "JarInJar.bin"), "mine");
            Refuses(() => TransferJournal.Undo(id));
            Require(File.Exists(World(a)) && File.Exists(World(b)));
        });
        Run("transfer-restore-before-veto-replaced-target", () =>
        {
            var (plan, a, b) = Fixture("restoreveto", move: true);
            var id = TransferJournal.Execute(plan, null, default);
            TransferJournal.Archive(id);
            Directory.Move(plan.Target, plan.Target + "-moved");
            Directory.CreateDirectory(Path.GetDirectoryName(World(b))!);
            File.WriteAllText(World(b), "unrelated");
            Refuses(() => TransferJournal.Undo(id));
            Require(File.ReadAllText(World(a)) == "original" && File.ReadAllText(World(b)) == "unrelated");
        });
        Run("transfer-generated-manifest-binds-source", () =>
        {
            var (plan, a, b) = Fixture("generatedcase");
            var selected = plan.Selections[0];
            selected.SourceFingerprint = TransferGuard.SourceFingerprint(a, selected.Id);
            var generated = new TransferPlan(plan.Target, [selected]);
            generated.AddBytes("{}"u8.ToArray(), @"versions\游戏\游戏.json");
            var callback = new TransferCallback(message =>
            {
                if (message.Contains("提交已验证")) File.WriteAllText(Path.Combine(a, "游戏.json"), """{"id":"changed"}""");
            });
            Refuses(() => TransferJournal.Execute(generated, callback, default));
            var id = History("generatedcase").Id;
            Refuses(() => TransferJournal.Resume(id, null, default));
            Refuses(() => TransferJournal.Execute(generated, null, default));
            Require(!Directory.Exists(b) && File.Exists(World(a)));
        });
        Run("transfer-history-tamper", () =>
        {
            var (plan, a, b) = Fixture("tampercase", true);
            var id = TransferJournal.Execute(plan, null, default);
            var path = Path.Combine(Paths.Data, "Transfers", id + ".pltransfer");
            File.WriteAllText(path, """{"Id":"outside","Target":"elsewhere"}""");
            Refuses(() => TransferJournal.Archive(id));
            Refuses(() => TransferJournal.Undo(id));
            Require(File.Exists(World(a)) && File.Exists(World(b)) && !TransferJournal.History().Single(x => x.Id == id).CanUndo);
        });
    }
}
