using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;

namespace PCL;

public static partial class TransferJournal
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false });

    private static bool Exists(string path) => Directory.Exists(path) || File.Exists(path);

    private static void Relocate(string from, string to)
    {
        TransferGuard.PathSafe(from);
        TransferGuard.PathSafe(to);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        TransferGuard.PathSafe(to);
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to, overwrite: false);
    }

    private const int BufferSize = 128 * 1024;

    // 迁移本身已在后台执行。本地同步文件句柄按块读取，避免每一块再派发线程并同步等待。
    private static string Digest(FileStream input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (input.Length <= BufferSize) return Convert.ToHexString(SHA256.HashData(input));
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            int count;
            while ((count = input.Read(buffer)) != 0)
            {
                token.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, count);
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static string Digest(string file, CancellationToken token, FileShare share = FileShare.Read)
    {
        TransferGuard.PathSafe(file);
        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, share);
        return Digest(input, token);
    }

    private static void RequireDigest(Entry file, string path, CancellationToken token)
    {
        TransferGuard.PathSafe(path);
        using var input = File.OpenRead(path);
        if (input.Length != file.Size || Digest(input, token) != file.Hash)
            throw new IOException($"文件不一致，已停止迁移 {file.Relative}");
    }

    private static void CheckSource(Entry file, bool verifyContent = false, CancellationToken token = default)
    {
        if (file.Source == null) return;
        TransferGuard.PathSafe(file.Source);
        var info = new FileInfo(file.Source);
        if (!info.Exists || info.Length != file.Size || info.LastWriteTimeUtc.Ticks != file.Ticks)
            throw new IOException($"来源文件已变化，请重新预览 {file.Source}");
        if (verifyContent)
        {
            using var source = info.OpenRead();
            if (source.Length != file.Size || Digest(source, token) != file.Hash)
                throw new IOException($"文件不一致，已停止迁移 {file.Relative}");
        }
    }

    private static HttpResponseMessage Download(Entry file, CancellationToken token)
    {
        if (!Uri.TryCreate(file.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || uri.UserInfo != "" || uri.IdnHost is not ("piston-data.mojang.com" or
                "piston-meta.mojang.com" or "launcher.mojang.com" or "launchermeta.mojang.com" or
                "libraries.minecraft.net" or "resources.download.minecraft.net") ||
            file.Sha1?.Length != 40 || !file.Sha1.All(Uri.IsHexDigit) || file.Size < 1)
            throw new InvalidDataException("下载地址或校验信息不符合要求。");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        var response = Client.Send(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.IsSuccessStatusCode) return response;
        response.Dispose();
        throw new IOException($"官方依赖下载失败 {(int)response.StatusCode} {file.Relative}");
    }

    private static void PrepareFile(string root, string working, Entry file, byte[] buffer,
        CancellationToken token, ManualResetEventSlim? gate)
    {
        CheckSource(file);
        var path = TransferGuard.Under(root, file.Relative);
        if (file.Reuse || File.Exists(path))
        {
            // 中断后只复用与来源重新核对过的暂存文件。
            if (file.Source != null) file.Hash = Digest(file.Source, token);
            else if (file.Bytes != null) file.Hash = Convert.ToHexString(SHA256.HashData(file.Bytes));
            else
            {
                using var source = File.OpenRead(path);
                if (!Names.Equals(Convert.ToHexString(SHA1.HashData(source)), file.Sha1))
                    throw new IOException($"暂存依赖校验失败 {file.Relative}");
                file.Hash = Digest(path, token);
            }
            RequireDigest(file, path, token);
            return;
        }
        var temp = TransferGuard.Under(working, Path.GetRandomFileName());
        using var timeout = file.Url == null ? null : CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout?.CancelAfter(TimeSpan.FromMinutes(10));
        using var response = timeout == null ? null : Download(file, timeout.Token);
        using Stream input = response != null ? response.Content.ReadAsStream(timeout!.Token) :
            file.Source != null ? File.OpenRead(file.Source) : new MemoryStream(file.Bytes!, writable: false);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sha1 = response != null ? IncrementalHash.CreateHash(HashAlgorithmName.SHA1) : null;
        var created = false;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                created = true;
                int count;
                while ((count = timeout == null ? input.Read(buffer) :
                           input.ReadAsync(buffer.AsMemory(), timeout.Token).AsTask().GetAwaiter().GetResult()) != 0)
                {
                    gate?.Wait(token);
                    token.ThrowIfCancellationRequested();
                    if (count > file.Size - output.Position) throw new IOException($"文件超出预期长度 {file.Relative}");
                    digest.AppendData(buffer, 0, count);
                    sha1?.AppendData(buffer, 0, count);
                    output.Write(buffer, 0, count);
                }
                if (output.Position != file.Size ||
                    sha1 != null && !Names.Equals(Convert.ToHexString(sha1.GetHashAndReset()), file.Sha1))
                    throw new IOException($"文件长度或校验失败 {file.Relative}");
                output.Flush(true);
                file.Hash = Convert.ToHexString(digest.GetHashAndReset());
                // 保持独占到回读完成，避免为校验重新打开临时文件。
                output.Position = 0;
                if (output.Length != file.Size || Digest(output, token) != file.Hash)
                    throw new IOException($"文件不一致，已停止迁移 {file.Relative}");
            }
            Relocate(temp, path);
            created = false;
        }
        finally
        {
            // 只清理本次尚未完成的临时文件。
            if (created)
            {
                TransferGuard.PathSafe(temp);
                File.Delete(temp);
            }
        }
    }

    private static string? UnitName(Job job, Entry item)
    {
        var parts = item.Relative.Split('\\');
        if (parts[0] != "versions" || item.Reuse) return null;
        var version = job.Versions.FirstOrDefault(v => Names.Equals(v.TargetId, parts[1]));
        if (version?.Existing != true) return Path.Combine("versions", parts[1]);
        // 对已有实例只允许添加独立的新存档或新资源；整个存档作为一次不可拆分的提交。
        if (parts.Length < 4 || parts[2].ToLowerInvariant() is not ("saves" or "resourcepacks" or "shaderpacks" or
                "screenshots" or "replay_recordings" or "schematics") ||
            Names.Equals(parts[2], "saves") && parts.Length == 4)
            throw new IOException($"不能修改已有实例的文件 {item.Relative}");
        return Path.Combine("versions", parts[1], parts[2], parts[3]);
    }

    // 在预览和提交之间，其他启动器有可能又安装了引用同名父版本的实例。
    private static void RecheckReferences(Job job)
    {
        var incoming = job.Units.Where(unit => unit.Relative.Count(c => c == '\\') == 1)
            .Select(unit => unit.Relative.Split('\\')[1])
            .Where(name => !Directory.Exists(Folder(job.Target, name))).ToHashSet(Names);
        var versions = TransferGuard.Under(job.Target, "versions");
        if (incoming.Count == 0 || !Directory.Exists(versions)) return;
        foreach (var dir in new DirectoryInfo(versions).EnumerateDirectories())
        {
            TransferGuard.PathSafe(dir.FullName);
            // 在中断恢复时忽略已由本任务发布、随后再次验证的同一目录。
            var own = job.Units.FirstOrDefault(u => Names.Equals(u.Relative, Path.Combine("versions", dir.Name)));
            if (own != null && own.Identity == Identity(dir.FullName)) continue;
            var manifest = TransferGuard.Under(dir.FullName, dir.Name + ".json");
            if (!File.Exists(manifest)) continue;
            using var stream = File.OpenRead(manifest);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions
                { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            foreach (var key in new[] { "inheritsFrom", "jar" })
                if (document.RootElement.TryGetProperty(key, out var dependency) && dependency.ValueKind == JsonValueKind.String &&
                    incoming.Contains(dependency.GetString()!))
                    throw new IOException($"目标已有版本引用了待迁入的版本，已停止提交 {dir.Name}");
        }
    }

    // 只并行处理清单中互不覆盖的文件。一个工作线程失败时唤醒暂停中的其他线程，
    // 等它们关闭句柄、清理各自的临时文件后再向调用者抛出首个异常。
    private static void FilePass(Job job, CancellationToken token, ManualResetEventSlim? gate,
        Action<Entry, CancellationToken> process)
    {
        var workers = job.Files.Count < 8 || job.Files.Any(f => f.Url != null) ? 1 :
            Math.Min(Environment.ProcessorCount, 4);
        if (workers == 1)
        {
            foreach (var file in job.Files)
            {
                gate?.Wait(token);
                token.ThrowIfCancellationRequested();
                process(file, token);
            }
            return;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        ExceptionDispatchInfo? failure = null;
        int next = -1;
        Parallel.For(0, workers, _ =>
        {
            try
            {
                int index;
                while ((index = Interlocked.Increment(ref next)) < job.Files.Count)
                {
                    gate?.Wait(stop.Token);
                    stop.Token.ThrowIfCancellationRequested();
                    process(job.Files[index], stop.Token);
                }
            }
            catch (Exception ex)
            {
                if (Interlocked.CompareExchange(ref failure, ExceptionDispatchInfo.Capture(ex), null) == null)
                    stop.Cancel();
            }
        });
        // 保留最先发生的读写错误。取消时向调用方返回它传入的令牌。
        if (failure?.SourceException is null or OperationCanceledException) token.ThrowIfCancellationRequested();
        failure?.Throw();
    }

    private static void Continue(Job job, IProgress<string>? progress, CancellationToken token, ManualResetEventSlim? gate)
    {
        if (job.Phase == Phase.Preparing)
        {
            foreach (var version in job.Versions)
            {
                var dir = Folder(job.Target, version.TargetId);
                if (version.Existing ? !File.Exists(TransferGuard.Under(dir, version.TargetId + ".json")) : Exists(dir))
                    throw new IOException($"目标实例已改变，请重新预览 {version.TargetId}");
            }
            var working = Working(job.Target, job);
            var stage = TransferGuard.Under(working, "stage");
            Directory.CreateDirectory(stage);
            var clock = Stopwatch.StartNew();
            var total = job.Files.Where(f => !f.Reuse).Sum(f => f.Size);
            var free = new DriveInfo(Path.GetPathRoot(stage)!).AvailableFreeSpace;
            // 仅在空间紧张时逐个扣除上次中断已暂存的文件。复用前仍然校验内容。
            if (free < total && free < job.Files
                    .Where(f => !f.Reuse && !File.Exists(TransferGuard.Under(stage, f.Relative))).Sum(f => f.Size))
                throw new IOException("目标磁盘空间不足。");
            long bytes = 0;
            int done = 0;
            progress?.Report($"复制与校验 0/{job.Files.Count}  {0d:N1}/{total / 1048576d:N1} MiB\n{job.Files[0].Relative}");
            FilePass(job, token, gate, (item, cancellation) =>
            {
                var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                try { PrepareFile(item.Reuse ? job.Target : stage, working, item, buffer, cancellation, gate); }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
                if (progress == null) return;
                lock (clock)
                {
                    if (!item.Reuse) bytes += item.Size;
                    if (++done < job.Files.Count && clock.ElapsedMilliseconds < 120) return;
                    progress.Report($"复制与校验 {done}/{job.Files.Count}  {bytes / 1048576d:N1}/{total / 1048576d:N1} MiB\n{item.Relative}");
                    clock.Restart();
                }
            });
            gate?.Wait(token);
            token.ThrowIfCancellationRequested();
            job.Units = job.Files.Select(f => UnitName(job, f)).OfType<string>().Distinct(Names)
                .Select(name => new Unit(name, Identity(TransferGuard.Under(stage, name)))).ToList();
            foreach (var version in job.Versions.Where(v => !v.Existing))
                if (!File.Exists(TransferGuard.Under(Folder(stage, version.TargetId), version.TargetId + ".json")))
                    throw new IOException($"缺少迁入的版本清单 {version.TargetId}");
            Save(job, Phase.Publishing);
        }
        progress?.Report("核对目标和暂存文件，准备提交");
        var staging = Stage(job);
        // 在第一项对外可见前核对所有冲突。恢复时只接受本批次已发布的同一对象。
        foreach (var unit in job.Units)
        {
            var pending = TransferGuard.Under(staging, unit.Relative);
            var dest = TransferGuard.Under(job.Target, unit.Relative);
            if (Exists(dest) == Exists(pending)) throw new IOException($"目标冲突或暂存文件缺失 {unit.Relative}");
            VerifyUnit(job, unit, Exists(dest) ? dest : pending, false, token);
        }
        FilePass(job, token, gate, (file, cancellation) =>
        {
            CheckSource(file, verifyContent: !file.Reuse, token: cancellation);
            if (UnitName(job, file) != null) return;
            var dest = TransferGuard.Under(job.Target, file.Relative);
            var pending = file.Reuse ? null : TransferGuard.Under(staging, file.Relative);
            if (!File.Exists(pending)) RequireDigest(file, dest, cancellation);
            else
            {
                if (Exists(dest)) throw new IOException($"共享依赖发生冲突 {file.Relative}");
                RequireDigest(file, pending, cancellation);
            }
        });

        gate?.Wait(token);
        token.ThrowIfCancellationRequested();
        progress?.Report("提交已验证的文件，保留所有已有数据");
        token.ThrowIfCancellationRequested();
        CheckPlan(job);
        CheckSources(job);
        RecheckReferences(job);
        TransferSettings.ValidateTarget(job.Target, staging);
        foreach (var file in job.Files) CheckSource(file);
        // 从此处起禁止半途取消。先更新共享资源，再发布版本目录，不提供覆盖路径。
        foreach (var item in job.Files.Where(f => !f.Reuse && !f.Relative.StartsWith(@"versions\", StringComparison.Ordinal)))
        {
            var pending = TransferGuard.Under(staging, item.Relative);
            if (File.Exists(pending)) Relocate(pending, TransferGuard.Under(job.Target, item.Relative));
        }
        var moves = new List<(string From, string To, string Expected)>();
        foreach (var unit in job.Units)
        {
            var pending = TransferGuard.Under(staging, unit.Relative);
            var dest = TransferGuard.Under(job.Target, unit.Relative);
            if (Exists(pending)) moves.Add((pending, dest, unit.Identity));
            else if (Identity(dest) != unit.Identity) throw new IOException($"迁移对象已变化 {unit.Relative}");
        }
        CheckExistingTargets(job);
        MoveBatch(moves);
        Save(job, Phase.Copied);
    }
}
