using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using PCL.Core.Utils;

namespace PCL;

/// <summary>
/// 根据来源版本清单建立只读文件计划。这里不能构造 McInstance，它会使用当前游戏目录并可能回写缓存。
/// </summary>
public static class TransferDependencies
{
    public static void Plan(TransferPlan plan, TransferSelection selection, string newId, CancellationToken token)
    {
        var resolver = new Resolver(plan, selection, Name(newId), token);
        var version = resolver.Resolve(Name(selection.Id));
        resolver.Libraries(version);
        resolver.Assets(version);
        resolver.ReportMissing();
    }

    private static string Name(string name)
    {
        TransferGuard.Name(name);
        return name;
    }

    private static string Relative(string value) =>
        string.Join(Path.DirectorySeparatorChar, value.Split('/', '\\').Select(Name));

    private static JsonObject ReadManifest(string file)
    {
        using var stream = File.OpenRead(file);
        if (stream.Length > 32 * 1024 * 1024) throw new InvalidDataException($"清单过大 {file}");
        return JsonNode.Parse(stream, documentOptions: new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            AllowDuplicateProperties = false,
            CommentHandling = JsonCommentHandling.Skip
        }) as JsonObject ?? throw new InvalidDataException($"清单格式错误 {file}");
    }

    private sealed class Resolver(TransferPlan plan, TransferSelection selected, string newId, CancellationToken token)
    {
        private readonly Dictionary<string, JsonObject> _versions = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _resolving = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _missing = [];

        private string DestinationId(string id)
        {
            if (id.Equals(selected.Id, StringComparison.OrdinalIgnoreCase)) return newId;
            var match = plan.Selections.FirstOrDefault(other =>
                Path.TrimEndingDirectorySeparator(other.SourceRoot).Equals(Path.TrimEndingDirectorySeparator(selected.SourceRoot),
                    StringComparison.OrdinalIgnoreCase) && id.Equals(other.Id, StringComparison.OrdinalIgnoreCase));
            return string.IsNullOrWhiteSpace(match?.TargetId) ? id : Name(match.TargetId);
        }

        // 与 McInstance.JsonObject 的 HMCL 合并规则一致。只用合并结果分析依赖，原始分支保持不变。
        private static JsonObject Effective(JsonObject raw)
        {
            if (raw["patches"] is not JsonArray patches || raw.ContainsKey("time")) return raw;
            JsonObject merged = [];
            foreach (var patch in patches.OfType<JsonObject>().Where(p => p["id"] != null)
                         .OrderBy(p => int.TryParse(p["priority"]?.ToString(), out int priority) ? priority : 0))
                merged.Merge(patch);
            if (merged.Count == 0) throw new InvalidDataException("HMCL 版本分支为空。");
            merged.Remove("inheritsFrom");
            merged.Remove("jar");
            return merged;
        }

        public JsonObject Resolve(string id)
        {
            token.ThrowIfCancellationRequested();
            if (_versions.TryGetValue(id, out var found)) return found;
            if (_resolving.Count >= 32 || !_resolving.Add(id))
                throw new InvalidDataException($"版本 {id} 存在循环或过深的继承关系。");

            var destination = DestinationId(id);
            var main = id.Equals(selected.Id, StringComparison.OrdinalIgnoreCase);
            var folder = main ? selected.InstancePath : TransferGuard.Under(selected.SourceRoot, Path.Combine("versions", id));
            var output = Path.Combine("versions", destination);
            var source = TransferGuard.Under(folder, id + ".json");
            var target = Path.Combine(output, destination + ".json");
            if (!File.Exists(source))
            {
                // 缺失的父版本可能在改名后指向自身或目标中无关的同名版本，不能作为普通缺失资源跳过。
                throw new FileNotFoundException(main ? "缺少实例清单" : $"缺少所引用的版本清单  {id}，请先修复来源。", source);
            }
            var raw = ReadManifest(source);
            var effective = Effective(raw);
            string? parent = effective["inheritsFrom"]?.ToString();
            if (!string.IsNullOrEmpty(parent))
            {
                var combined = Resolve(Name(parent)).DeepClone().AsObject();
                combined.Merge(effective);
                effective = combined;
            }
            var jar = effective["jar"]?.ToString();
            if (!string.IsNullOrWhiteSpace(jar) && !jar.Equals(id, StringComparison.OrdinalIgnoreCase))
                Resolve(Name(jar));

            // 输出副本中的改名不能干扰后续子版本依据来源 ID 解析继承关系。
            if (ReferenceEquals(raw, effective)) raw = raw.DeepClone().AsObject();
            bool renamed = !destination.Equals(id, StringComparison.Ordinal);
            bool changed = renamed;
            if (renamed) raw["id"] = destination;
            foreach (var key in new[] { "inheritsFrom", "jar" })
            {
                if (raw[key]?.ToString() is not { Length: > 0 } reference) continue;
                var mapped = DestinationId(Name(reference));
                if (mapped == reference) continue;
                raw[key] = mapped;
                changed = true;
            }
            if (changed) plan.AddBytes(JsonSerializer.SerializeToUtf8Bytes(raw), target);
            else plan.AddFile(source, target);

            // 普通继承使用父版本 JAR。新 Forge 自行加载本版本 JAR，不能只追溯到最上层。
            var client = effective["downloads"]?["client"];
            var ownJar = TransferGuard.Under(folder, id + ".jar");
            bool needsOwnJar = !string.IsNullOrWhiteSpace(jar)
                ? jar.Equals(id, StringComparison.OrdinalIgnoreCase)
                : string.IsNullOrEmpty(parent) || ModernForge(effective);
            if (needsOwnJar || File.Exists(ownJar))
                Add(ownJar, Path.Combine(output, destination + ".jar"), needsOwnJar ? client : null);
            _resolving.Remove(id);
            _versions.Add(id, effective);
            return effective;
        }

        private static bool Trusted(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            uri is { Scheme: "https", UserInfo: "", IsDefaultPort: true } &&
            uri.Host is "piston-data.mojang.com" or "piston-meta.mojang.com" or "launcher.mojang.com" or
                "launchermeta.mojang.com" or "libraries.minecraft.net" or "resources.download.minecraft.net";

        private static bool IsSha1(string? hash) => hash?.Length == 40 && hash.All(Uri.IsHexDigit);

        private static FileInfo? Match(string path, string? hash, long size)
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length == 0 || size > 0 && file.Length != size) return null;
            if (string.IsNullOrEmpty(hash)) return file;
            using var input = file.OpenRead();
            return Convert.ToHexString(SHA1.HashData(input)).Equals(hash, StringComparison.OrdinalIgnoreCase) ? file : null;
        }

        private void Add(string source, string relative, JsonNode? metadata,
            string? fallbackUrl = null, string? alternative = null)
        {
            token.ThrowIfCancellationRequested();
            var hash = metadata?["sha1"]?.ToString() ?? metadata?["hash"]?.ToString();
            if (!string.IsNullOrWhiteSpace(hash) && !IsSha1(hash))
                throw new InvalidDataException($"文件清单中的 SHA-1 格式错误 {relative}");
            long.TryParse(metadata?["size"]?.ToString(), out long size);
            var local = Match(source, hash, size);
            if (local == null && alternative != null) local = Match(alternative, hash, size);
            if (local != null) plan.AddMatchedFile(local, relative, IsSha1(hash) ? hash : null);
            else
            {
                // 丢失的来源文件只能借用能被清单指纹确认的目标文件。
                var target = TransferGuard.Under(plan.Target, relative);
                if (IsSha1(hash) && Match(target, hash, size) is { } existing)
                {
                    plan.AddMatchedFile(existing, relative, hash);
                    return;
                }
                if (File.Exists(target))
                    throw new IOException($"目标依赖无法验证，请先检查 {relative}");
                var url = metadata?["url"]?.ToString();
                if (!Trusted(url)) url = fallbackUrl;
                if (plan.AllowDownload && Trusted(url) && IsSha1(hash) && size > 0)
                    plan.AddDownload(url!, hash!, size, relative);
                else _missing.Add(relative);
            }
        }

        public void Libraries(JsonObject version)
        {
            var planned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var libraries = new Dictionary<string, (string Version, JsonObject Library)>();
            foreach (var lib in (version["libraries"]?.AsArray() ?? []).OfType<JsonObject>())
            {
                token.ThrowIfCancellationRequested();
                if (lib["rules"] is { } rules && !ModLibrary.McJsonRuleCheck(rules)) continue;
                var coordinate = lib["name"]?.ToString() ?? throw new InvalidDataException("支持库未指定名称。");
                var parts = coordinate.Split(':');
                if (parts.Length is < 3 or > 4) throw new InvalidDataException($"无法识别支持库 {coordinate}");
                // 与 PL 的类路径选择保持一致，仅保留同名、同分类下实际使用的版本。
                var key = $"{parts[0]}:{parts[1]}:{parts.ElementAtOrDefault(3)}:{lib["natives"] != null}";
                if (!libraries.TryGetValue(key, out var previous) || McVersionComparer.CompareVersionGe(parts[2], previous.Version))
                    libraries[key] = (parts[2], lib);
            }
            foreach (var (_, lib) in libraries.Values)
            {
                var coordinate = lib["name"]!.ToString();
                var parts = coordinate.Split(':').Select(Name).ToArray();
                var artifact = lib["downloads"]?["artifact"];
                var classifier = parts.ElementAtOrDefault(3);
                if (lib["natives"] is { } natives)
                {
                    if (natives["windows"]?.ToString() is not { } windows) continue;
                    classifier = Name(windows.Replace("${arch}", Environment.Is64BitOperatingSystem ? "64" : "32"));
                    artifact = lib["downloads"]?["classifiers"]?[classifier] ??
                        lib["downloads"]?["classifiers"]?["natives-windows"];
                }
                if (lib["hint"]?.ToString() == "local" && artifact == null)
                {
                    var file = Name(string.Join("-", parts.Skip(1)) + ".jar");
                    Add(TransferGuard.Under(selected.InstancePath, Path.Combine("libraries", file)),
                        Path.Combine("versions", newId, "libraries", file), null);
                    continue;
                }

                var filename = $"{parts[1]}-{parts[2]}" + (classifier == null ? "" : "-" + classifier) + ".jar";
                var artifactPath = artifact?["path"]?.ToString() ??
                                   Path.Combine(parts[0].Replace('.', '/'), parts[1], parts[2], filename);
                var path = Relative(artifactPath);
                var relative = Path.Combine("libraries", path);
                planned.Add(relative);
                var absolute = TransferGuard.Under(selected.SourceRoot, relative);
                if (parts[0].Equals("optifine", StringComparison.OrdinalIgnoreCase) && artifact == null)
                {
                    var installer = relative[..^4] + "-installer.jar";
                    var alternative = TransferGuard.Under(selected.SourceRoot, installer);
                    if (File.Exists(alternative))
                    {
                        Add(alternative, installer, null);
                        if (!File.Exists(absolute)) continue;
                    }
                }
                Add(absolute, relative, artifact, "https://libraries.minecraft.net/" + path.Replace('\\', '/'));
            }
            // Forge 的模块路径可显式指定另一个版本的 ASM 等依赖，不一定与类路径去重结果相同。
            const string marker = "${library_directory}/";
            foreach (var arg in (version["arguments"]?["jvm"]?.AsArray() ?? []).OfType<JsonValue>())
            {
                var paths = arg.ToString().Replace('\\', '/').Replace("${classpath_separator}", ";");
                foreach (var path in paths.Split(';'))
                {
                    if (!path.StartsWith(marker, StringComparison.Ordinal) || !path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) continue;
                    var relative = Path.Combine("libraries", Relative(path[marker.Length..]));
                    if (planned.Add(relative)) Add(TransferGuard.Under(selected.SourceRoot, relative), relative, null);
                }
            }
            ForgeRuntime(version);
        }

        private static string? FmlArgument(JsonObject version, string key)
        {
            if (version["arguments"]?["game"] is not JsonArray args) return null;
            for (int i = 0; i + 1 < args.Count; i++)
                if (args[i]?.ToString() == "--fml." + key && args[i + 1] is JsonValue value)
                    return Name(value.ToString());
            return null;
        }

        private static bool ModernForge(JsonObject version) =>
            FmlArgument(version, "neoForgeVersion") != null ||
            FmlArgument(version, "forgeVersion") != null &&
            Version.TryParse(FmlArgument(version, "mcVersion"), out var mc) && mc >= new Version(1, 17);

        // Forge 安装器产物由 FML 按启动参数动态定位，通常没有列入 libraries。
        private void ForgeRuntime(JsonObject version)
        {
            var neo = FmlArgument(version, "neoForgeVersion");
            var build = neo ?? FmlArgument(version, "forgeVersion");
            var mc = FmlArgument(version, "mcVersion");
            if (build == null || mc == null) return;

            var group = neo != null ? "net/neoforged" :
                (FmlArgument(version, "forgeGroup") ?? "net.minecraftforge").Replace('.', '/');
            var component = neo != null ? "neoforge" : "forge";
            var runtime = neo != null ? build : mc + "-" + build;
            var mapping = FmlArgument(version, neo != null ? "neoFormVersion" : "mcpVersion");

            void Include(string groupPath, string artifact, string versionId, string suffix, bool required)
            {
                var relative = Path.Combine("libraries", Relative(groupPath), artifact, versionId, $"{artifact}-{versionId}{suffix}.jar");
                var path = TransferGuard.Under(selected.SourceRoot, relative);
                if (required || File.Exists(path)) Add(path, relative, null);
            }

            var modern = ModernForge(version);
            Include(group, component, runtime, "-client", modern);
            Include(group, component, runtime, "-universal", modern);
            if (mapping != null) Include("net/minecraft", "client", mc + "-" + mapping, "-extra", modern);
            if (neo != null || !modern) return;
            foreach (var module in new[] { "fmlcore", "javafmllanguage", "mclanguage", "lowcodelanguage" })
                Include(group, module, runtime, "", module != "lowcodelanguage");
        }

        public void Assets(JsonObject version)
        {
            var metadata = version["assetIndex"];
            var id = metadata?["id"]?.ToString() ?? version["assets"]?.ToString();
            if (string.IsNullOrWhiteSpace(id)) return;
            var relativeIndex = Path.Combine("assets", "indexes", Name(id) + ".json");
            var index = TransferGuard.Under(selected.SourceRoot, relativeIndex);
            if (!File.Exists(index))
            {
                var target = TransferGuard.Under(plan.Target, relativeIndex);
                var sha = metadata?["sha1"]?.ToString();
                if (!IsSha1(sha) || Match(target, sha, 0) == null)
                {
                    Add(index, relativeIndex, metadata);
                    // 离线预览期间没有索引，不能声称已取得完整对象列表。
                    plan.RequireRepair($"{selected.Id} 的资源索引缺失，须在取得索引后再次检查资源。");
                    return;
                }
                index = target;
            }
            var manifest = ReadManifest(index);
            if (manifest["objects"] is not JsonObject objects)
                throw new InvalidDataException($"无效的资源索引 {id}");
            // 多个版本会更新同名的语言包索引，仍需逐项核对本地实际使用的对象。
            var hash = metadata?["sha1"]?.ToString();
            if (IsSha1(hash) && Match(index, hash, 0) == null)
                plan.Warn($"{selected.Id} 的本地资源索引 {id} 与版本清单记录的哈希不同，已按本地索引逐项校验。");
            bool remap = manifest["map_to_resources"]?.GetValue<bool>() == true;
            // 大型整合包经常共用数千个资源对象，同批同一来源只校验一次。
            if (!remap && plan.Files.Any(f => f.Relative == relativeIndex && f.Source == index &&
                f.WriteTicks == File.GetLastWriteTimeUtc(index).Ticks)) return;
            plan.AddFile(index, relativeIndex);
            bool legacy = manifest["virtual"]?.GetValue<bool>() == true;
            var planned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, item) in objects)
            {
                token.ThrowIfCancellationRequested();
                var sha = item?["hash"]?.ToString();
                if (!IsSha1(sha)) throw new InvalidDataException($"资源 {key} 缺少有效的 SHA-1。");
                var obj = Path.Combine("assets", "objects", sha![..2], sha);
                var local = TransferGuard.Under(selected.SourceRoot, obj);
                var relative = obj;
                var source = local;
                if (remap)
                {
                    var resource = Path.Combine("resources", Relative(key));
                    relative = Path.Combine("versions", newId, resource);
                    var game = selected.ConfirmedData ? selected.RunningDirectory : null;
                    source = TransferGuard.Under(game ?? selected.InstancePath, resource);
                }
                else if (legacy)
                {
                    relative = Path.Combine("assets", "virtual", "legacy", Relative(key));
                    source = TransferGuard.Under(selected.SourceRoot, relative);
                }
                if (planned.TryAdd(relative, sha))
                    Add(source, relative, item, ModAssets.McAssetsUrl(sha), source == local ? null : local);
                else if (!StringComparer.OrdinalIgnoreCase.Equals(planned[relative], sha))
                    throw new InvalidDataException($"资源索引中存在同名冲突 {relative}");
            }
        }

        public void ReportMissing()
        {
            if (_missing.Count != 0)
                plan.RequireRepair($"{selected.Id} 缺少或无法校验 {_missing.Count} 项依赖，需补齐后再启动。{string.Join("、", _missing.Take(4))}");
        }
    }
}
