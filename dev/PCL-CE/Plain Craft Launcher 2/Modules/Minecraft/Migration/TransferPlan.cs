using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PCL.Core.App;

namespace PCL;

public sealed class TransferSelection(string sourceRoot, string id)
{
    public string SourceRoot { get; init; } = TransferGuard.Root(sourceRoot);
    public string Id { get; init; } = id;
    public string InstancePath { get; init; } = Path.Combine(sourceRoot, "versions", id);
    public string TargetId { get; set; } = id;
    public bool CanArchive { get; set; }
    public bool ExistingTarget { get; set; }
    public string? SourceFingerprint { get; set; }
    public string? ExistingFingerprint { get; set; }
    public string? RunningDirectory { get; set; }
    public LauncherMigration.LaunchOptions Options { get; set; } = new();
    public LauncherMigration.LaunchOptions? Global { get; set; }
    public bool ConfirmedData { get; set; }
    public HashSet<string> Extras { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string>? Worlds { get; set; }
    public TransferFileSelection? FileSelection { get; set; }
    public TransferData Data { get; set; } = TransferData.Standard;
    public InstancePreferences Preferences { get; set; } = InstancePreferences.All;
    public InstancePreferences IncludedPreferences =>
        Data.HasFlag(TransferData.Preferences) && !ExistingTarget ? Preferences : InstancePreferences.None;
}

// 仅覆盖启动器可安全迁移的实例选项。存档位置、隔离、命令行和账号不属于可重置项。
[Flags]
public enum InstancePreferences
{
    None = 0, Memory = 1, Title = 2, TypeInfo = 4, Description = 8, Starred = 16,
    LaunchCount = 32, LastPlayed = 64, Icon = 128,
    Existing = Memory | Title | Description | Starred | LaunchCount | LastPlayed,
    All = Existing | TypeInfo | Icon
}

[Flags]
public enum TransferData
{
    None = 0, Mods = 1, Config = 2, Worlds = 4, Packs = 8, Game = 16, Maps = 32, Scripts = 64,
    Media = 128, Backups = 256, Preferences = 512,
    Standard = Mods | Config | Worlds | Packs | Game | Maps | Scripts | Preferences,
    Append = Worlds | Packs | Media
}

public sealed class TransferFile
{
    public string Relative { get; init; } = "";
    public string? Source { get; init; }
    public byte[]? Bytes { get; init; }
    public string? Url { get; init; }
    public string? Sha1 { get; init; }
    public long Size { get; init; }
    public long WriteTicks { get; init; }
    public bool Reuse { get; set; }
}

public sealed class TransferPlan(string target, List<TransferSelection> selections, bool move = false, bool allowDownload = false)
{
    public string Target { get; } = TransferGuard.Root(target);
    public bool Move { get; } = move;
    public bool AllowDownload { get; } = allowDownload;
    public bool NeedsRepair { get; private set; }
    public List<TransferSelection> Selections { get; } = selections;
    public List<TransferFile> Files { get; } = [];
    public List<string> Warnings { get; } = [];
    public long AddedSize => Files.Where(f => !f.Reuse).Sum(f => f.Size);
    public long ReusedSize => Files.Where(f => f.Reuse).Sum(f => f.Size);
    public long DownloadSize => Files.Where(f => !f.Reuse && f.Url != null).Sum(f => f.Size);
    public long Available => new DriveInfo(Path.GetPathRoot(Target)!).AvailableFreeSpace;
    private readonly Dictionary<string, TransferFile> _index = new(StringComparer.OrdinalIgnoreCase);

    public void Warn(string message)
    {
        if (Warnings.Count < 200 && !Warnings.Contains(message)) Warnings.Add(message);
        else if (Warnings.Count == 200) Warnings.Add("更多警告已省略，请按单个实例重新预览。");
    }

    public void RequireRepair(string message)
    {
        NeedsRepair = true;
        Warn(message);
    }

    public void AddFile(string sourceAbsolute, string targetRelative)
    {
        TransferGuard.PathSafe(sourceAbsolute);
        AddMatchedFile(new FileInfo(sourceAbsolute), targetRelative, null);
    }

    // 依赖解析已通过 Under 检查路径并核对来源。摘要仅用于当次预览的冲突比较，不跨阶段缓存。
    internal void AddMatchedFile(FileInfo info, string targetRelative, string? verifiedSha1)
    {
        Add(new TransferFile { Relative = targetRelative.Replace('/', '\\'), Source = info.FullName,
            Size = info.Length, WriteTicks = info.LastWriteTimeUtc.Ticks }, verifiedSha1);
    }

    public void AddBytes(byte[] bytes, string targetRelative) => Add(new TransferFile
        { Relative = targetRelative.Replace('/', '\\'), Bytes = bytes, Size = bytes.LongLength });

    public void AddDownload(string httpsUrl, string sha1, long size, string targetRelative)
    {
        if (!AllowDownload || !Uri.TryCreate(httpsUrl, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.Host is not ("libraries.minecraft.net" or "piston-data.mojang.com" or "launcher.mojang.com" or
                "resources.download.minecraft.net" or "launchermeta.mojang.com" or "piston-meta.mojang.com") ||
            !uri.IsDefaultPort || uri.UserInfo.Length > 0 || size <= 0 || sha1.Length != 40 || !sha1.All(Uri.IsHexDigit))
            throw new InvalidDataException($"无法验证下载来源  {targetRelative}");
        Add(new TransferFile { Relative = targetRelative.Replace('/', '\\'), Url = httpsUrl, Sha1 = sha1, Size = size });
    }

    private static string Digest(TransferFile file)
    {
        if (file.Sha1 != null) return file.Sha1;
        if (file.Bytes != null) return Convert.ToHexString(SHA1.HashData(file.Bytes));
        using var stream = File.OpenRead(file.Source!);
        return Convert.ToHexString(SHA1.HashData(stream));
    }

    private void Add(TransferFile file, string? verifiedSha1 = null)
    {
        if (_index.TryGetValue(file.Relative, out var other))
        {
            if (other.Size == file.Size && ((other.Source != null && other.Source == file.Source && other.WriteTicks == file.WriteTicks) ||
                Digest(other).Equals(verifiedSha1 ?? Digest(file), StringComparison.OrdinalIgnoreCase))) return;
            throw new IOException($"所选实例的同名文件内容不同，请分开迁移  {file.Relative}");
        }
        var dest = TransferGuard.Under(Target, file.Relative);
        if (Directory.Exists(dest)) throw new IOException($"目标文件与文件夹重名  {file.Relative}");
        if (File.Exists(dest))
        {
            // 缺少源依赖时，清单校验通过的目标本身即可复用。
            var verifiedTarget = verifiedSha1 != null && dest == file.Source;
            if (new FileInfo(dest).Length != file.Size || !verifiedTarget && !(verifiedSha1 ?? Digest(file)).Equals(
                    Digest(new TransferFile { Relative = file.Relative, Source = dest }), StringComparison.OrdinalIgnoreCase))
                throw new IOException($"目标已有不同内容，已停止以保护原文件。请改用其他游戏目录  {file.Relative}");
            file.Reuse = true;
        }
        _index.Add(file.Relative, file);
        Files.Add(file);
    }
}
