using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using PCL;

internal static partial class Checks
{
    // 只在独立测试目录合成文件。计时不含造数据和事后逐文件验收，不设硬件相关的通过阈值。
    private static void TransferBenchmark() => Run("transfer-benchmark", () =>
    {
        var source = TransferGuard.Under(Root, "benchmark-source");
        var target = TransferGuard.Under(Root, "benchmark-target");
        if (Directory.Exists(source) || Directory.Exists(target)) throw new IOException("Use a fresh benchmark directory");
        var version = Path.Combine(source, "versions", "Pack");
        var random = new Random(1218);
        var objects = new Dictionary<string, object>();
        var asset = new byte[16 * 1024];
        for (int i = 0; i < 1024; i++)
        {
            random.NextBytes(asset);
            var hash = Convert.ToHexString(SHA1.HashData(asset)).ToLowerInvariant();
            objects.Add($"sound/{i}", new { hash, size = asset.Length });
            var folder = Directory.CreateDirectory(Path.Combine(source, "assets", "objects", hash[..2]));
            File.WriteAllBytes(Path.Combine(folder.FullName, hash), asset);
        }
        CreateFixtureFile(source, "assets/indexes/demo.json", JsonSerializer.Serialize(new { objects }));
        CreateFixtureFile(version, "Pack.json", """{"id":"Pack","assets":"demo"}""");
        CreateFixtureFile(version, "Pack.jar", "test");
        for (int i = 0; i < 512; i++)
            CreateFixtureFile(version, $"config/group-{i % 16}/{i}.toml", $"value = {i}");
        var mods = Directory.CreateDirectory(Path.Combine(version, "mods"));
        var mod = new byte[4 * 1024 * 1024];
        for (int i = 0; i < 24; i++)
        {
            random.NextBytes(mod);
            File.WriteAllBytes(Path.Combine(mods.FullName, $"{i}.jar"), mod);
        }
        var originals = FileSnapshot(source);
        foreach (var scenario in new[] { "fresh", "reuse" })
        {
            var selected = new TransferSelection(source, "Pack") { RunningDirectory = version, ConfirmedData = true };
            var watch = Stopwatch.StartNew();
            var plan = InstanceTransfer.Prepare(target, [selected]);
            var preview = watch.ElapsedMilliseconds;
            var reused = plan.Files.Count(f => f.Reuse);
            Require(!plan.NeedsRepair && plan.Files.Count == 1564 && reused == (scenario == "fresh" ? 0 : 1025));
            long prepared = 0, verified = 0;
            var progress = new TransferCallback(message =>
            {
                if (message.Contains("准备提交")) prepared = watch.ElapsedMilliseconds;
                if (message.StartsWith("提交已验证")) verified = watch.ElapsedMilliseconds;
            });
            watch.Restart();
            TransferJournal.Execute(plan, progress, default);
            watch.Stop();
            Record("transfer-timing-" + scenario, "info",
                $"files={plan.Files.Count} reused={reused} previewMs={preview} prepareMs={prepared} " +
                $"verifyMs={verified - prepared} commitMs={watch.ElapsedMilliseconds - verified} executeMs={watch.ElapsedMilliseconds}");
            VerifySnapshot(originals);
            foreach (var file in plan.Files)
            {
                var path = Path.Combine(target, file.Relative);
                Require(file.Source != null ? FileDigest(path) == originals[file.Source] :
                    file.Bytes != null && File.ReadAllBytes(path).SequenceEqual(file.Bytes));
            }
        }
    });
}
