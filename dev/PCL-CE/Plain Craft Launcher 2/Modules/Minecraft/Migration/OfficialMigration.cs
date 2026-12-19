using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PCL;

public sealed partial class LauncherMigration
{
    private void ReadOfficial(string root)
    {
        if (!Directory.Exists(Path.Combine(root, "versions"))) root = Path.Combine(root, ".minecraft");
        var path = new[] { "launcher_profiles_microsoft_store.json", "launcher_profiles.json" }
            .Select(name => Path.Combine(root, name)).FirstOrDefault(File.Exists);
        if (path == null) return;
        TryRead(path, () =>
        {
            var json = ReadJson(path);
            if (json?["profiles"] is not JsonObject profiles) throw new InvalidDataException();
            var folder = AddFolder(root, root, "官方启动器");
            if (folder == null) return;
            var selected = json["selectedProfile"]?.ToString();
            // 同一版本在 PL 中只有一份实例配置，优先所选档案，其次最近游玩。
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var aliases = new Dictionary<string, string?>();
            foreach (var pair in profiles.Where(p => p.Value is JsonObject)
                         .OrderByDescending(p => p.Key == selected)
                         .ThenByDescending(p => OfficialLastUsed(p.Value!)))
            {
                var profile = pair.Value!;
                var id = profile["lastVersionId"]?.ToString();
                if (string.IsNullOrEmpty(id) && profile["type"]?.ToString() is "latest-release" or "latest-snapshot")
                    id = profile["type"]!.ToString();
                if (id is "latest-release" or "latest-snapshot")
                {
                    // ModFolder 为缺少档案的目录生成的占位项并非用户选择。
                    if (pair.Key == "PCL" && profile["name"]?.ToString() == "PCL") continue;
                    if (!aliases.TryGetValue(id, out var match))
                        aliases[id] = match = OfficialLatest(folder, id);
                    id = match;
                }
                if (id == null || !folder.Instances.TryGetValue(id, out var options)) continue;
                if (seen.Contains(id))
                {
                    if (ForTransfer)
                        Warnings.Add($"{id} 有多个官方档案，已优先选择当前或最近游玩的档案，其他档案的数据不会自动合并。");
                    continue;
                }
                TryRead($"官方档案 {id}", () =>
                {
                    var game = profile["gameDir"]?.ToString();
                    var target = string.IsNullOrWhiteSpace(game) ? root : LocalDirectory(Path.GetFullPath(game, root));
                    if (target.Equals(root, StringComparison.OrdinalIgnoreCase)) options.Isolated = false;
                    else if (target.Equals(Path.Combine(root, "versions", id), StringComparison.OrdinalIgnoreCase))
                        options.Isolated = true;
                    else if (ForTransfer)
                    {
                        options.RunningDirectory = target;
                        Warnings.Add($"{id} 使用自定义运行目录，请核对  {target}");
                    }
                    else
                    {
                        Warnings.Add($"{id} 使用自定义运行目录，已跳过该档案。");
                        return;
                    }
                    seen.Add(id);
                    if (OfficialLastUsed(profile) is { } date) options.LastPlayed = date.UtcDateTime.ToString("O");
                    // 只取单独的堆上限数字，不转发命令行。
                    var heap = Regex.Match(profile["javaArgs"]?.ToString() ?? "", @"(?:^|\s)-Xmx([0-9]{1,5})([MmGg])(?:\s|$)");
                    if (heap.Success)
                        options.SetMemoryMiB(int.Parse(heap.Groups[1].Value) * (heap.Groups[2].Value is "G" or "g" ? 1024 : 1));
                    if (folder.SelectedInstance != null) return;
                    folder.SelectedInstance = id;
                    if (profile["resolution"] is JsonObject size && int.TryParse(size["width"]?.ToString(), out var w)
                        && int.TryParse(size["height"]?.ToString(), out var h) && w is > 0 and <= 9999 && h is > 0 and <= 9999)
                    {
                        Global.WindowMode = 3;
                        Global.Width = w;
                        Global.Height = h;
                    }
                });
            }
            if (seen.Count == 0) Warnings.Add("没有可匹配的档案，仅添加游戏目录。请检查版本隔离设置，以便访问原存档。");
        });
    }

    private static DateTimeOffset? OfficialLastUsed(JsonNode profile) =>
        DateTimeOffset.TryParse(profile["lastUsed"]?.ToString(), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var date) ? date : null;

    // 动态档案只解析到本机已有的原版，绝不根据文件夹修改时间选取版本。
    private string? OfficialLatest(GameFolder folder, string alias)
    {
        bool release = alias == "latest-release";
        const string version = @"(?:1|[2-9][0-9])\.[0-9]+(?:\.[0-9]+)?";
        string pattern = release ? $"^{version}$" :
            $"^(?:[0-9]{{2}}w[0-9]{{2}}[a-z]|{version}-(?:snapshot-|pre|rc)[0-9]+)$";
        var candidates = new List<(string Id, DateTimeOffset Released, string Jar, string Hash)>();
        foreach (var id in folder.Instances.Keys)
        {
            if (!Regex.IsMatch(id, pattern)) continue;
            string dir = Path.Combine(folder.Path, "versions", id);
            string json = Path.Combine(dir, id + ".json");
            string jar = Path.Combine(dir, id + ".jar");
            if (!File.Exists(jar) || File.Exists(Path.Combine(dir, "modpack.cfg"))) continue;
            TryRead(json, () =>
            {
                if (ReadJson(json) is not { } data || data["id"]?.ToString() != id ||
                    data["type"]?.ToString() != (release ? "release" : "snapshot") ||
                    data["mainClass"]?.ToString() != "net.minecraft.client.main.Main" ||
                    data.ContainsKey("inheritsFrom") || data.ContainsKey("jar") || data.ContainsKey("patches") ||
                    data["libraries"] is not JsonArray { Count: > 0 } libraries ||
                    libraries.Any(lib => lib is not JsonObject o || o["name"]?.ToString() is not { } name ||
                        Regex.IsMatch(name, "forge|fabricmc|quiltmc|optifine|liteloader|launchwrapper|modlauncher", RegexOptions.IgnoreCase)) ||
                    !DateTimeOffset.TryParse(data["releaseTime"]?.ToString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal, out var date) ||
                    data["downloads"] is not JsonObject downloads || downloads["client"] is not JsonObject client ||
                    client["sha1"]?.ToString() is not { Length: 40 } hash ||
                    client["url"]?.ToString() is not { } url ||
                    (url != $"https://piston-data.mojang.com/v1/objects/{hash}/client.jar" &&
                     url != $"https://launcher.mojang.com/v1/objects/{hash}/client.jar")) return;
                candidates.Add((id, date, jar, hash));
            });
        }

        var newest = candidates.OrderByDescending(c => c.Released).Take(2).ToArray();
        if (newest.Length == 1 || (newest.Length == 2 && newest[0].Released != newest[1].Released))
        {
            var match = newest[0];
            bool verified = false;
            TryRead(match.Jar, () =>
            {
                using var stream = File.OpenRead(match.Jar);
                verified = Convert.ToHexString(SHA1.HashData(stream)).Equals(match.Hash, StringComparison.OrdinalIgnoreCase);
            });
            if (verified) return match.Id;
        }
        Warnings.Add($"无法确认 {alias} 对应的本机最新原版，已跳过该档案。");
        return null;
    }
}
