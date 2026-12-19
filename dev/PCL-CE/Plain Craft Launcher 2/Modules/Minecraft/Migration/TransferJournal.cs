using System.IO;
using System.Security.Cryptography;
using System.Text;
using PCL.Core.App;

namespace PCL;

public sealed record TransferRecord(string Id, string Summary, bool CanUndo, bool CanResume, bool CanArchive);

/// <summary>
/// 每批迁移在目标卷预备，提交只用不覆盖的重命名。历史记录绑定当前用户和配置目录；
/// 阶段转换先持久化，再操作目录。重启后通过文件标识及完整性检查识别已经完成的步骤。
/// </summary>
public static partial class TransferJournal
{
    private enum Phase { Preparing, Publishing, Copied, Archiving, Archived, Undoing, Undone }
    private sealed record VersionInfo(string Root, string Id, string TargetId, bool Existing)
    {
        public string? Fingerprint { get; init; }
        public string? SourceVersion { get; init; }
        public string? SourcePreview { get; init; }
        public string? Identity { get; set; }
        public string? Snapshot { get; set; }
        public string? RootIdentity { get; set; }
    }
    private sealed record Entry(string Relative, string? Source, byte[]? Bytes, string? Url, string? Sha1,
        long Size, long Ticks, bool Reuse)
    {
        public string? Hash { get; set; }
    }
    private sealed record Unit(string Relative, string Identity);
    private sealed class Job
    {
        public required string Id { get; init; }
        public required string Target { get; init; }
        public string? TargetIdentity { get; set; }
        public required List<VersionInfo> Versions { get; init; }
        public required List<Entry> Files { get; init; }
        public List<Unit> Units { get; set; } = [];
        public DateTime Created { get; init; } = DateTime.UtcNow;
        public Phase Phase { get; set; }
        public bool Move { get; init; }
        public string? NoArchive { get; set; }
    }

    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static string HistoryRoot => TransferGuard.Under(Paths.Data, "Transfers");
    private static string Journal(string id) => Guid.TryParseExact(id, "N", out _)
        ? TransferGuard.Under(HistoryRoot, id + ".pltransfer") : throw new InvalidDataException("迁移记录编号无效。");
    private static string Working(string root, Job job) => TransferGuard.Under(root, Path.Combine(".piglauncher-transfer", job.Id));
    private static string Stage(Job job) => TransferGuard.Under(Working(job.Target, job), "stage");
    private static string Folder(string root, string name) => TransferGuard.Under(root, Path.Combine("versions", Segment(name)));
    private static string Segment(string name)
    {
        TransferGuard.Name(name);
        return name;
    }

    private static byte[] Entropy(string id) => SHA256.HashData(Encoding.UTF8.GetBytes(
        "PigLauncher transfer 1\n" + Path.GetFullPath(Journal(id)).ToUpperInvariant()));

    // 不从未经认证的 JSON 读取待移动路径，也不允许在另一个目录重放此记录。
    private static Job Load(string id)
    {
        var path = Journal(id);
        if (new FileInfo(path).Length > 128 * 1024 * 1024) throw new InvalidDataException("迁移记录过大。");
        var data = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy(id), DataProtectionScope.CurrentUser);
        var job = JsonSerializer.Deserialize<Job>(data);
        if (job is null || job.Id != id) throw new InvalidDataException("迁移记录不匹配。");
        return job;
    }

    private static void Save(Job job, Phase phase, bool first = false)
    {
        job.Phase = phase;
        Directory.CreateDirectory(HistoryRoot);
        var path = Journal(job.Id);
        if (!first) _ = Load(job.Id);
        var data = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(job), Entropy(job.Id), DataProtectionScope.CurrentUser);
        if (data.Length > 128 * 1024 * 1024) throw new InvalidDataException("迁移清单过大，请分批迁移。");
        var temp = TransferGuard.Under(HistoryRoot, Path.GetRandomFileName());
        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(data);
            stream.Flush(true);
        }
        File.Move(temp, path, overwrite: !first);
    }

    public static List<TransferRecord> History()
    {
        if (!Directory.Exists(HistoryRoot)) return [];
        var result = new List<TransferRecord>();
        foreach (var item in new DirectoryInfo(HistoryRoot).EnumerateFiles("*.pltransfer")
                     .OrderByDescending(x => x.LastWriteTimeUtc))
        {
            var id = Path.GetFileNameWithoutExtension(item.Name);
            try
            {
                var job = Load(id);
                var state = job.Phase switch
                {
                    Phase.Preparing => "待继续复制", Phase.Publishing => "待继续提交",
                    Phase.Copied => job.Move ? "已复制，源实例保留" : "已复制",
                    Phase.Archiving => "待继续归档", Phase.Archived => "已归档源实例",
                    Phase.Undoing => "待继续撤销", Phase.Undone => "已撤销", _ => "无法识别"
                };
                var summary = $"{job.Created.ToLocalTime():yyyy-MM-dd HH:mm}  {state}  " +
                              $"{string.Join("、", job.Versions.Select(v => v.TargetId))} → {job.Target}";
                if (job.NoArchive != null && job.Phase == Phase.Copied) summary += "  " + job.NoArchive;
                result.Add(new TransferRecord(id, summary, job.Phase != Phase.Undone,
                    job.Phase is Phase.Preparing or Phase.Publishing,
                    job.Move && job.NoArchive == null && job.Phase is Phase.Copied or Phase.Archiving));
            }
            catch (Exception ex) when (ex is IOException or CryptographicException or InvalidDataException or
                                          ArgumentException or JsonException or UnauthorizedAccessException)
            {
                result.Add(new TransferRecord(id, "迁移记录不可验证，已禁用操作", false, false, false));
            }
        }
        return result;
    }

    // 同一用户会话中的多个 PL 进程不可交叉提交、撤销、归档。
    internal static void Locked(Action operation)
    {
        using var mutex = new Mutex(false, @"Local\PigLauncher-Transfer-v1");
        try
        {
            if (!mutex.WaitOne(0)) throw new IOException("另一个迁移任务正在执行。");
        }
        catch (AbandonedMutexException) { /* 已取得锁，继续按已持久化的阶段复核 */ }
        try
        {
            if (ModWatcher.hasRunningMinecraft) throw new IOException("请先关闭正在运行的游戏。");
            operation();
        }
        finally { mutex.ReleaseMutex(); }
    }

    public static string Execute(TransferPlan plan, IProgress<string>? progress, CancellationToken token,
        ManualResetEventSlim? pauseGate = null)
    {
        var id = Guid.NewGuid().ToString("N");
        Locked(() =>
        {
            token.ThrowIfCancellationRequested();
            var job = new Job
            {
                Id = id, Target = plan.Target, Move = plan.Move,
                Versions = plan.Selections.Select(s => new VersionInfo(s.SourceRoot, s.Id, s.TargetId, s.ExistingTarget)
                    { Fingerprint = s.ExistingFingerprint, SourceVersion = s.InstancePath, SourcePreview = s.SourceFingerprint }).ToList(),
                Files = plan.Files.Select(f => new Entry(f.Relative, f.Source, f.Bytes, f.Url, f.Sha1, f.Size,
                    f.WriteTicks, f.Reuse)).ToList()
            };
            if (!plan.AllowDownload && job.Files.Any(x => x.Url != null && !x.Reuse))
                throw new InvalidDataException("未允许下载缺失的依赖。");
            CheckPlan(job);
            CheckSources(job);
            var physical = PhysicalDirectory(job.Target);
            foreach (var s in plan.Selections)
            {
                EnsureSeparate(s.InstancePath, physical);
                if (s.RunningDirectory != null) EnsureSeparate(s.RunningDirectory, physical);
            }
            if (job.Move)
            {
                if (plan.NeedsRepair || plan.Selections.Any(s => !s.CanArchive || s.ExistingTarget ||
                    !Names.Equals(Path.TrimEndingDirectorySeparator(s.InstancePath), Folder(s.SourceRoot, s.Id))))
                    job.NoArchive = "有待修复、非独立或未完整迁移的实例，不能归档。";
                else
                {
                    progress?.Report("核对源实例及其他版本的引用");
                    try { PrepareArchive(job, token); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
                    {
                        job.NoArchive = "不能安全归档，源实例保留。" + ex.Message;
                    }
                }
            }
            Directory.CreateDirectory(job.Target);
            job.TargetIdentity = Identity(job.Target);
            Save(job, Phase.Preparing, first: true);
            Continue(job, progress, token, pauseGate);
        });
        return id;
    }

    public static void Resume(string id, IProgress<string>? progress, CancellationToken token,
        ManualResetEventSlim? pauseGate = null) => Locked(() =>
    {
        var job = Load(id);
        if (job.Phase is not (Phase.Preparing or Phase.Publishing)) throw new IOException("当前任务不能继续复制。");
        CheckPlan(job);
        CheckSources(job);
        Continue(job, progress, token, pauseGate);
    });

    /// <summary>绑定预览中的目标实例身份、版本清单和隔离设置，禁止向后来替换或改为共享的实例追加。</summary>
    public static string ExistingFingerprint(string targetRoot, string id)
    {
        var dir = Folder(TransferGuard.Root(targetRoot), id);
        var identity = Identity(dir);
        var manifest = TransferGuard.Under(dir, id + ".json");
        if (!File.Exists(manifest) || !TransferSettings.ExplicitlyIsolated(dir))
            throw new IOException($"目标实例缺少版本清单或没有明确开启隔离 {id}");
        var values = new StringBuilder(identity);
        foreach (var relative in new[] { id + ".json", @"PCL\config.v1.yml", @"PCL\config.v1.json", @"PCL\Setup.ini" })
        {
            var file = TransferGuard.Under(dir, relative);
            values.Append('\n').Append(relative).Append('\0').Append(File.Exists(file) ? Digest(file, default) : "-");
        }
        if (Identity(dir) != identity || !File.Exists(manifest) || !TransferSettings.ExplicitlyIsolated(dir))
            throw new IOException($"读取期间目标实例发生变化 {id}");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(values.ToString())));
    }

    private static void CheckSources(Job job)
    {
        foreach (var v in job.Versions)
            if (v.SourcePreview != null && (v.SourceVersion == null ||
                !string.Equals(v.SourcePreview, TransferGuard.SourceFingerprint(v.SourceVersion, v.Id), StringComparison.Ordinal)))
                throw new IOException($"源实例的版本清单或设置已变化，请重新预览 {v.Id}");
    }

    private static void CheckExistingTargets(Job job)
    {
        foreach (var v in job.Versions.Where(v => v.Existing))
            if (v.Fingerprint == null || v.Fingerprint != ExistingFingerprint(job.Target, v.TargetId))
                throw new IOException($"原有实例、版本清单或配置发生变化，请重新预览 {v.TargetId}");
    }

    private static void CheckPlan(Job job)
    {
        if (job.Versions.Count == 0 || job.Files.Count == 0) throw new InvalidDataException("没有迁移内容。");
        if (job.TargetIdentity != null && Identity(job.Target) != job.TargetIdentity)
            throw new IOException("目标游戏目录已被替换，已停止操作。");
        var physical = PhysicalDirectory(job.Target);
        var ids = new HashSet<string>(Names);
        foreach (var v in job.Versions)
        {
            TransferGuard.Separate(v.Root, job.Target);
            EnsureSeparate(v.Root, physical);
            if (!ids.Add(Segment(v.TargetId))) throw new InvalidDataException("存在重复目标实例。");
            Segment(v.Id);
        }
        CheckExistingTargets(job);
        var paths = new HashSet<string>(Names);
        foreach (var item in job.Files)
        {
            var parts = item.Relative.Split('\\');
            if (parts.Length < 2 || item.Relative.Contains('/') || parts[0] is not ("versions" or "assets" or "libraries") ||
                (parts[0] == "versions" && parts.Length < 3) || !paths.Add(item.Relative) ||
                (item.Source != null ? 1 : 0) + (item.Bytes != null ? 1 : 0) + (item.Url != null ? 1 : 0) != 1)
                throw new InvalidDataException($"迁移条目不完整或重复 {item.Relative}");
            TransferGuard.Under(job.Target, item.Relative);
        }
    }
}
