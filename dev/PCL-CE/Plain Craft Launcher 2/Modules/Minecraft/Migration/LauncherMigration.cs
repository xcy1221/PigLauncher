using System.IO;
using System.Text;

namespace PCL;

/// <summary>扫描阶段只读来源，不实例化可能回写缓存的 McInstance 或配置提供方。</summary>
public sealed partial class LauncherMigration
{
    public sealed class GameFolder(string path, string name)
    {
        public string Path { get; } = path;
        public string Name { get; } = name;
        public string? SelectedInstance { get; set; }
        public Dictionary<string, LaunchOptions> Instances { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class LaunchOptions
    {
        public int? MemoryMode, MemoryTick, InitialTick, Width, Height, WindowMode, Visibility, Isolation,
            LaunchCount, Priority, FileSource, VersionSource;
        public bool? Isolated, Starred;
        public string? LastPlayed, Description, Title, TypeInfo;
        public string? RunningDirectory;
        // 每次扫描为每个实例创建独立对象，核对凭据不在窗口、来源或任务之间共享。
        internal string? ExistingSettingsStamp;

        public void SetMemoryMiB(int max, int? min = null)
        {
            // 与启动设置共用非线性刻度，向下取整，避免超过原上限。
            static int Tick(int mib) => Enumerable.Range(0, 154).LastOrDefault(i =>
                Math.Floor(PageSetupLaunch.GetRamFromTick(i) * 1024) <= mib);
            if (max is < 307 or > 262144) return;
            MemoryMode = 1;
            MemoryTick = Tick(max);
            InitialTick = min is > 0 ? Tick(Math.Min(min.Value, max)) : 0;
        }
    }

    public Dictionary<string, GameFolder> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);
    public LaunchOptions Global { get; } = new();
    public GameFolder? Selected { get; set; }
    public List<string> Warnings { get; } = [];
    private bool IncludeShared { get; init; }
    private bool ForTransfer { get; init; }

    public static LauncherMigration Scan(string root, string source, bool includeShared = false, bool forTransfer = false)
    {
        var result = new LauncherMigration { IncludeShared = includeShared, ForTransfer = forTransfer };
        root = LocalDirectory(root);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException();
        switch (source)
        {
            case "PCL":
                result.ReadPcl(root);
                break;
            case "PL":
                result.ReadPcl(root, pigLauncher: true);
                break;
            case "Folder":
                result.ReadStandaloneFolder(root);
                break;
            case "HMCL":
                var dir = new DirectoryInfo(root);
                if (dir.Name.Equals("config", StringComparison.OrdinalIgnoreCase) &&
                    dir.Parent?.Name.Equals(".hmcl", StringComparison.OrdinalIgnoreCase) == true) dir = dir.Parent;
                if (dir.Name.Equals(".hmcl", StringComparison.OrdinalIgnoreCase) && dir.Parent != null) dir = dir.Parent;
                result.ReadHmcl(LocalDirectory(dir.FullName));
                break;
            case "Minecraft":
                result.ReadOfficial(root);
                break;
            default:
                throw new ArgumentException("未知的启动器类型。", nameof(source));
        }
        foreach (var folder in result.Folders.Values)
        {
            if (folder.SelectedInstance is not { Length: > 0 } id) continue;
            folder.SelectedInstance = folder.Instances.Keys.FirstOrDefault(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (folder.SelectedInstance == null) result.Warnings.Add($"{folder.Name} 未找到上次选择的实例，将自动选择。");
        }
        result.Selected ??= result.Folders.Values.FirstOrDefault(x => x.Instances.Count > 0)
            ?? result.Folders.Values.FirstOrDefault();
        return result;
    }

    internal static string LocalDirectory(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full.StartsWith(@"\\") || full.Contains('$') || full.Contains('|') || full.Contains('>') ||
            full.Any(char.IsControl) || full.AsSpan(2).Contains(':'))
            throw new InvalidDataException("无法用作游戏目录。");
        if (Environment.GetEnvironmentVariable("PIGLAUNCHER_TEST_ROOT") is { Length: > 0 } sandbox &&
            !(full + "\\").StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(sandbox)) + "\\",
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("目录在隔离环境外。");
        return TransferGuard.Root(full);
    }

    private GameFolder? AddFolder(string basePath, string? path, string? name = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var full = LocalDirectory(Path.GetFullPath(path, basePath));
            string location = Path.EndsInDirectorySeparator(full) ? full : full + "\\";
            if (Folders.TryGetValue(location, out var existing)) return existing;
            var versions = new DirectoryInfo(Path.Combine(full, "versions"));
            TransferGuard.PathSafe(versions.FullName);
            if (!versions.Exists) throw new DirectoryNotFoundException();
            // 简单迁移会原地挂载整个目录。高级迁移只复制选中项，坏实例不应挡住其余实例。
            if (!ForTransfer) TransferSettings.ValidateTarget(full);
            if (string.IsNullOrWhiteSpace(name) || name.Length > 100 || name.Any(char.IsControl) || name.IndexOfAny(['|', '>']) >= 0)
                name = new DirectoryInfo(full).Name;
            var folder = new GameFolder(location, name);
            foreach (var version in versions.EnumerateDirectories())
            {
                try
                {
                    if (ForTransfer) TransferSettings.ValidateInstance(version);
                    if (File.Exists(Path.Combine(version.FullName, version.Name + ".json")))
                        folder.Instances.Add(version.Name, new LaunchOptions());
                }
                catch (Exception ex) when (ForTransfer && IsReadError(ex))
                {
                    Warnings.Add($"跳过配置损坏、目录链接或无法读取的实例  {version.FullName}");
                }
            }
            Folders.Add(location, folder);
            return folder;
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            Warnings.Add($"跳过无效、无法读取或实例配置损坏的目录  {path}" +
                         (ex is InvalidDataException ? $"（{ex.Message}）" : ""));
            return null;
        }
    }

    internal static string ReadText(string path)
    {
        TransferGuard.PathSafe(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (stream.Length > 8 * 1024 * 1024) throw new InvalidDataException("配置文件过大。");
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true);
        return reader.ReadToEnd();
    }

    internal static JsonObject? ReadJson(string path) => !File.Exists(path) ? null :
        JsonNode.Parse(ReadText(path), documentOptions: new JsonDocumentOptions
            { AllowDuplicateProperties = false, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject
        ?? throw new InvalidDataException("无效的 JSON 配置。");

    internal static bool IsReadError(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException
        or JsonException or ArgumentException or FormatException or InvalidOperationException or NotSupportedException
        or YamlDotNet.Core.YamlException or System.Security.SecurityException;

    private void TryRead(string path, Action action)
    {
        try { action(); }
        catch (Exception ex) when (IsReadError(ex))
        {
            Warnings.Add($"无法读取配置，已跳过  {path}");
        }
    }
}
