using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using PCL;

internal static partial class Checks
{
    private static void TransferDependencyChecks()
    {
        static string Put(string root, string name, string data = "x")
        {
            var path = Path.Combine(root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, data);
            return path;
        }
        static string Folder(string id) => Directory.CreateDirectory(Path.Combine(Root, "dependencies", id)).FullName;
        static TransferPlan Scan(string source, string id, bool online = false, string? rename = null)
        {
            var selection = new TransferSelection(source, id) { TargetId = rename ?? id };
            var plan = new TransferPlan(source + "-target", [selection], false, online);
            TransferDependencies.Plan(plan, selection, selection.TargetId, CancellationToken.None);
            return plan;
        }
        static bool Has(TransferPlan plan, string relative) =>
            plan.Files.Any(f => f.Relative == relative.Replace('/', '\\'));

        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes("x"))).ToLowerInvariant();
        Run("transfer-inherited-rename-and-client", () =>
        {
            var source = Folder("parent");
            Put(source, "versions/vanilla/vanilla.json", """{"id":"vanilla","libraries":[{"name":"com.example:shared:1"}]}""");
            Put(source, "versions/vanilla/vanilla.jar");
            Put(source, "versions/vanilla/saves/World/level.dat");
            Put(source, "libraries/com/example/shared/1/shared-1.jar");
            var path = Put(source, "versions/modded/modded.json",
                """{"id":"modded","inheritsFrom":"vanilla","jar":"vanilla","mainClass":"modded"}""");
            var original = File.ReadAllText(path);
            var child = new TransferSelection(source, "modded") { TargetId = "新实例" };
            var parent = new TransferSelection(source, "vanilla") { TargetId = "基础版" };
            var plan = new TransferPlan(source + "-target", [child, parent]);
            TransferDependencies.Plan(plan, child, child.TargetId, CancellationToken.None);
            Require(!plan.NeedsRepair && Has(plan, "versions/基础版/基础版.jar") &&
                    Has(plan, "libraries/com/example/shared/1/shared-1.jar"));
            Require(!plan.Files.Any(f => f.Relative.Contains("level.dat")));
            var json = JsonNode.Parse(plan.Files.Single(f => f.Relative == @"versions\新实例\新实例.json").Bytes!)!;
            Require(json["id"]?.ToString() == "新实例" && json["inheritsFrom"]?.ToString() == "基础版" &&
                    json["jar"]?.ToString() == "基础版" && json["mainClass"]?.ToString() == "modded");
            Require(original == File.ReadAllText(path) && !Directory.Exists(plan.Target));
        });
        Run("transfer-standalone-version-folder", () =>
        {
            var root = Folder("standalone");
            var external = Folder("external");
            Put(external, "game.json", """{"id":"game","inheritsFrom":"vanilla","jar":"game","libraries":[{"name":"g:test:1","hint":"local"}]}""");
            Put(external, "game.jar");
            Put(external, "libraries/test-1.jar");
            Put(root, "versions/vanilla/vanilla.json", """{"id":"vanilla"}""");
            Put(root, "versions/vanilla/vanilla.jar");
            var item = new TransferSelection(root, "game") { InstancePath = external, TargetId = "new" };
            var plan = new TransferPlan(root + "-target", [item]);
            TransferDependencies.Plan(plan, item, item.TargetId, CancellationToken.None);
            Require(!plan.NeedsRepair && Has(plan, "versions/new/new.jar") &&
                    Has(plan, "versions/new/libraries/test-1.jar") && Has(plan, "versions/vanilla/vanilla.jar"));
            Require(JsonNode.Parse(plan.Files.Single(f => f.Relative == @"versions\new\new.json").Bytes!)!["jar"]!.ToString() == "new");
        });
        Run("transfer-hmcl-patches-natives", () =>
        {
            var source = Folder("patches");
            Put(source, "versions/game/game.json", """
                {"id":"game","patches":[
                   {"id":"fabric","priority":10,"libraries":[{"name":"g:a:1","natives":{"windows":"natives-windows"},
                     "downloads":{"classifiers":{"natives-windows":{"path":"g/a/1/a-1-windows.jar"}}}}]},
                   {"id":"game","priority":0,"inheritsFrom":"absent","libraries":[
                     {"name":"g:osx:1","rules":[{"action":"allow","os":{"name":"osx"}}]},
                     {"name":"g:local:2","hint":"local"}]}]}
                """);
            Put(source, "versions/game/game.jar");
            Put(source, "versions/game/libraries/local-2.jar");
            Put(source, "libraries/g/a/1/a-1-windows.jar");
            var plan = Scan(source, "game", rename: "A");
            Require(!plan.NeedsRepair && Has(plan, "versions/A/A.jar") && Has(plan, "versions/A/libraries/local-2.jar"));
            Require(Has(plan, "libraries/g/a/1/a-1-windows.jar") && !plan.Files.Any(f => f.Relative.Contains("osx")));
            var json = JsonNode.Parse(plan.Files.Single(f => f.Relative == @"versions\A\A.json").Bytes!)!;
            Require(json["patches"]?.AsArray().Count == 2 && json["patches"]![1]!["id"]!.ToString() == "game");
        });
        Run("transfer-neoforge-installer-products", () =>
        {
            var source = Folder("neoforge");
            Put(source, "versions/test/test.json", """
                {"id":"test","arguments":{"jvm":["${library_directory}/org/example/module.jar"],
                   "game":["--fml.neoForgeVersion","21.1.257","--fml.mcVersion","1.21.1",
                     "--fml.neoFormVersion","20240808.144430"]}}
                """);
            Put(source, "versions/test/test.jar");
            Put(source, "libraries/org/example/module.jar");
            const string core = "libraries/net/neoforged/neoforge/21.1.257/neoforge-21.1.257";
            const string extra = "libraries/net/minecraft/client/1.21.1-20240808.144430/client-1.21.1-20240808.144430-extra.jar";
            Put(source, core + "-client.jar");
            Put(source, core + "-universal.jar");
            Put(source, core + "-installer.jar");
            Require(Scan(source, "test").NeedsRepair);
            Put(source, extra);
            var plan = Scan(source, "test");
            Require(!plan.NeedsRepair && Has(plan, core + "-client.jar") && Has(plan, core + "-universal.jar") &&
                    Has(plan, "libraries/org/example/module.jar") && Has(plan, extra) && !Has(plan, core + "-installer.jar"));
        });
        Run("transfer-assets-verified-reuse-and-download", () =>
        {
            var source = Folder("assets");
            Put(source, "versions/demo/demo.json", """{"id":"demo","assets":"5"}""");
            Put(source, "versions/demo/demo.jar");
            var asset = "assets/objects/" + hash[..2] + "/" + hash;
            Put(source, "assets/indexes/5.json", """{"objects":{"item":{"hash":"%","size":1},"duplicate":{"hash":"%","size":1}}}""".Replace("%", hash));
            Put(source, asset, "y");
            Require(Scan(source, "demo").NeedsRepair);
            var online = Scan(source, "demo", true);
            Require(!online.NeedsRepair && online.Files.Single(f => f.Url != null).Sha1 == hash);
            Put(source + "-target", asset);
            var plan = Scan(source, "demo");
            Require(!plan.NeedsRepair && plan.Files.Count(f => f.Reuse) == 1 && Has(plan, asset));
            Require(plan.Files.Single(f => f.Reuse).Source == Path.GetFullPath(Path.Combine(plan.Target, asset)));
            var local = Put(source, asset);
            Require(Scan(source, "demo").Files.Single(f => f.Reuse).Source == Path.GetFullPath(local));
            Put(plan.Target, asset, "z");
            try { Scan(source, "demo"); }
            catch (IOException) { return; }
            throw new Exception("Same-size conflicting asset accepted");
        });
        Run("transfer-legacy-virtual-assets", () =>
        {
            var source = Folder("legacy");
            Put(source, "versions/demo/demo.json", """{"id":"demo","assets":"legacy"}""");
            Put(source, "versions/demo/demo.jar");
            var index = """{"virtual":true,"objects":{"a/b.ogg":{"hash":"%","size":1}}}""".Replace("%", hash);
            Put(source, "assets/indexes/legacy.json", index);
            Put(source, "assets/objects/" + hash[..2] + "/" + hash);
            Require(Has(Scan(source, "demo"), "assets/virtual/legacy/a/b.ogg"));
            Put(source, "assets/indexes/legacy.json", index.Replace("virtual", "map_to_resources"));
            Require(Has(Scan(source, "demo"), "versions/demo/resources/a/b.ogg"));
        });
        Run("transfer-reject-missing-parent-before-rename", () =>
        {
            var source = Folder("dangling");
            Put(source, "versions/game/game.json", """{"inheritsFrom":"missing"}""");
            try { Scan(source, "game", rename: "missing"); }
            catch (FileNotFoundException) { Require(!Directory.Exists(source + "-target")); return; }
            throw new Exception("Missing parent led to a self reference");
        });
        Run("transfer-reject-recursion-and-traversal", () =>
        {
            var source = Folder("unsafe");
            foreach (var manifest in new[]
            {
                """{"inheritsFrom":"game"}""",
                """{"jar":"../outside"}""",
                """{"libraries":[{"name":"g:a:1","downloads":{"artifact":{"path":"../outside.jar"}}}]}"""
            })
            {
                Put(source, "versions/game/game.json", manifest);
                try { Scan(source, "game"); }
                catch (InvalidDataException) { continue; }
                throw new Exception("Invalid dependency path accepted");
            }
            Put(source, "versions/game/game.json", """{"downloads":{"client":{"sha1":"%","size":1,"url":"https://example.org/x"}}}""".Replace("%", hash));
            var plan = Scan(source, "game", true);
            Require(plan.NeedsRepair && plan.Files.All(f => f.Url == null));
        });
    }
}
