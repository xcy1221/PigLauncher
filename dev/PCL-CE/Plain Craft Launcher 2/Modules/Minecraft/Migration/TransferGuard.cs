using System.Buffers;
using System.IO;
using System.Text.RegularExpressions;
using PCL.Core.App.Configuration;
using System.Runtime.InteropServices;

namespace PCL;

public static class TransferGuard
{
    private static readonly SearchValues<char> InvalidNameChars = SearchValues.Create(Path.GetInvalidFileNameChars());
    private static readonly Regex Reserved = new(@"^(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]|CONIN\$|CONOUT\$)(?:\.|$)", RegexOptions.IgnoreCase);

    public static void Name(string name) => CheckName(name.AsSpan());

    private static void CheckName(ReadOnlySpan<char> name)
    {
        if (name.IsWhiteSpace() || name[^1] is ' ' or '.' ||
            name.ContainsAny(InvalidNameChars) || Reserved.IsMatch(name))
            throw new InvalidDataException($"文件名不安全或不可用  {name}");
    }

    public static string Root(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("请指定本地磁盘的完整路径。");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        PathSafe(full);
        if (new DriveInfo(Path.GetPathRoot(full)!).DriveType == DriveType.Network)
            throw new InvalidDataException("请使用本地磁盘，迁移不支持映射网络驱动器。");
        if (full.Length <= 3) throw new InvalidDataException("请选择具体文件夹，不能直接使用盘符。");
        return full;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFileAttributesW(string fileName);

    public static void PathSafe(string absolute)
    {
        if (!Path.IsPathFullyQualified(absolute) || absolute.StartsWith('\\') || absolute.StartsWith('/') ||
            absolute.Length < 3 || absolute.AsSpan(2).Contains(':'))
            throw new InvalidDataException($"请使用本地磁盘路径  {absolute}");
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(absolute));
        // 由上往下检查，遇缺失的父目录后只验证剩余名称。避免逐个资源反复抛出找不到文件的异常。
        bool missing = false;
        for (int start = 3; start < path.Length;)
        {
            int end = path.IndexOf('\\', start);
            if (end < 0) end = path.Length;
            CheckName(path.AsSpan(start, end - start));
            if (!missing)
            {
                var component = path.AsSpan(0, end);
                var attrs = GetFileAttributesW(string.Concat(@"\\?\", component));
                if (attrs == uint.MaxValue)
                {
                    var error = Marshal.GetLastWin32Error();
                    if (error is not (2 or 3)) throw new IOException($"无法确认路径安全  {component} ({error})");
                    missing = true;
                }
                else if ((attrs & (uint)FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException($"迁移不跟随链接或目录联接  {component}");
            }
            start = end + 1;
        }
    }

    public static string Under(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
            throw new InvalidDataException($"需要相对路径  {relative}");
        foreach (var range in relative.AsSpan().SplitAny("\\/")) CheckName(relative.AsSpan(range));
        var full = Path.GetFullPath(relative, root);
        if (!Inside(root, full)) throw new InvalidDataException($"路径超出所选目录  {relative}");
        PathSafe(full);
        return full;
    }

    public static bool Inside(string root, string path) =>
        (Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + "\\").StartsWith(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + "\\", StringComparison.OrdinalIgnoreCase);

    public static void Separate(string sourceRoot, string targetRoot)
    {
        var a = Root(sourceRoot);
        var b = Root(targetRoot);
        if (Inside(a, b) || Inside(b, a))
            throw new InvalidDataException("来源与目标必须是两个互不包含的独立目录。");
    }

    // 包含重命名时要重建的清单，以及生成目标设置时读取的源文件。
    public static string SourceFingerprint(string instancePath, string id)
    {
        Name(id);
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (var relative in new[] { id + ".json", @"PCL\config.v1.yml", @"PCL\config.v1.json", @"PCL\Setup.ini",
            "hmclversion.cfg", "modpack.cfg", @".hmcl\config\instance-game-settings.json" })
        {
            var path = Under(instancePath, relative);
            if (!File.Exists(path)) continue;
            using var input = File.OpenRead(path);
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes(relative));
            hash.AppendData(System.Security.Cryptography.SHA256.HashData(input));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public static void ReleaseInstance(string instancePath)
    {
        if (ModWatcher.hasRunningMinecraft) throw new IOException("请先关闭正在运行的游戏。");
        if (!ConfigService.IsInitialized) return;
        var path = Root(instancePath);
        if (ModInstanceList.McMcInstanceSelected is { } active &&
            string.Equals(Path.TrimEndingDirectorySeparator(active.PathInstance), path, StringComparison.OrdinalIgnoreCase))
            throw new IOException("请先切换到其他实例再继续。");
        if (Directory.Exists(path)) TransferSettings.WithReleasedInstance(path, () => { });
    }
}
