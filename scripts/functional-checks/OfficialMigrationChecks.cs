using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using PCL;

internal static partial class Checks
{
    private static void OfficialMigrationChecks()
    {
        static string Version(string root, string id, string time, string type = "release",
            string library = "com.mojang:authlib:1", string? parent = null)
        {
            string path = Directory.CreateDirectory(Path.Combine(root, "versions", id)).FullName;
            string jar = Path.Combine(path, id + ".jar");
            byte[] content = "sample version"u8.ToArray();
            File.WriteAllBytes(jar, content);
            var sha1 = Convert.ToHexStringLower(SHA1.HashData(content));
            var manifest = new Dictionary<string, object>
            {
                ["id"] = id, ["type"] = type, ["releaseTime"] = time,
                ["mainClass"] = "net.minecraft.client.main.Main",
                ["libraries"] = new[] { new { name = library } },
                ["downloads"] = new { client = new { sha1, url = $"https://piston-data.mojang.com/v1/objects/{sha1}/client.jar" } }
            };
            if (parent != null) manifest["inheritsFrom"] = parent;
            File.WriteAllText(Path.Combine(path, id + ".json"), JsonSerializer.Serialize(manifest));
            return jar;
        }

        Run("migration-official-local-latest", () =>
        {
            string root = Path.Combine(Root, "official-dynamic");
            Version(root, "1.21", "2024-06-13T08:00:00Z");
            Version(root, "1.21.4", "2024-12-03T08:00:00Z");
            Version(root, "24w31a", "2024-07-31T08:00:00Z", "snapshot");
            Version(root, "26.1-snapshot-1", "2025-12-16T08:00:00Z", "snapshot");
            Version(root, "1.21.5", "2025-03-25T08:00:00Z", parent: "1.21.4");
            Version(root, "1.21.6", "2025-06-17T08:00:00Z", library: "net.fabricmc:fabric-loader:1");
            Version(root, "26.1-Forge", "2026-03-24T08:00:00Z");
            File.WriteAllText(Path.Combine(root, "launcher_profiles.json"), """
                {"selectedProfile":"stable","profiles":{
                  "preview":{"type":"latest-snapshot","javaArgs":"-Xmx2G"},
                  "stable":{"lastVersionId":"latest-release","javaArgs":"-Xmx4G"}}}
                """);
            var plan = LauncherMigration.Scan(root, "Minecraft");
            Require(plan.Selected?.SelectedInstance == "1.21.4");
            var versions = plan.Selected!.Instances;
            Require(versions["1.21.4"] is { Isolated: false, MemoryTick: 17 });
            Require(versions["26.1-snapshot-1"] is { Isolated: false, MemoryTick: 13 });
            Require(versions.Values.Count(o => o.Isolated != null) == 2);
        });

        Run("migration-official-ambiguous-or-changed", () =>
        {
            string root = Path.Combine(Root, "official-ambiguous");
            Version(root, "1.21.1", "2024-08-08T08:00:00Z");
            Version(root, "1.21.2", "2024-08-08T08:00:00Z");
            File.AppendAllText(Version(root, "24w31a", "2024-07-31T08:00:00Z", "snapshot"), "changed");
            File.WriteAllText(Path.Combine(root, "launcher_profiles.json"), """
                {"profiles":{"release":{"lastVersionId":"latest-release"},"test":{"lastVersionId":"latest-snapshot"}}}
                """);
            var plan = LauncherMigration.Scan(root, "Minecraft");
            Require(plan.Selected?.SelectedInstance == null && plan.Warnings.Count >= 2);
            Require(plan.Folders.Values.Single().Instances.Values.All(o => o.Isolated == null));
        });

        Run("migration-official-profile-recovery", () =>
        {
            string root = Path.Combine(Root, "official-recovery");
            Version(root, "1.21", "2024-06-13T08:00:00Z");
            Version(root, "1.21.4", "2024-12-03T08:00:00Z");
            File.WriteAllText(Path.Combine(root, "launcher_profiles.json"), """
                {"selectedProfile":"bad","profiles":{
                  "bad":{"lastVersionId":"1.21","gameDir":"bad\u0000path"},
                  "custom":{"lastVersionId":"1.21.4","gameDir":"other"},
                  "PCL":{"name":"PCL","lastVersionId":"latest-release"},
                  "ok":{"lastVersionId":"1.21","gameDir":"versions/1.21","javaArgs":"-Xmx8G"}}}
                """);
            var plan = LauncherMigration.Scan(root, "Minecraft");
            Require(plan.Warnings.Count >= 2 && plan.Selected?.SelectedInstance == "1.21");
            Require(plan.Selected!.Instances["1.21"] is { Isolated: true, MemoryTick: 25 });
            Require(plan.Selected.Instances["1.21.4"].Isolated == null);
        });
    }
}
