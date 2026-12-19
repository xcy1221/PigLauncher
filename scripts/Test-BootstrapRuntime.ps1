#requires -Version 5.1
<#
.SYNOPSIS
只读核对 PL 私有运行库的两份官方 ZIP 及展开后的目录指纹。
.EXAMPLE
.\scripts\Test-BootstrapRuntime.ps1 -OfflineDirectory .\.local\runtime-downloads
.EXAMPLE
.\scripts\Test-BootstrapRuntime.ps1 -OfflineDirectory D:\dotnet\10.0.17 -Version 10.0.17
.DESCRIPTION
先将两份微软官方 win-x64 ZIP 放在同一目录，保留原始文件名。脚本不联网、不解压到磁盘。
不指定版本时，从 native/bootstrap/runtime.cpp 读取引导程序锁定的版本。
指定其他版本时仅输出候选清单。先独立核对微软 releases.json 中两个包的 SHA-512，
再更新 runtime.cpp 中版本、文件名、包长、SHA-512、文件数、展开长度和目录摘要。
更新后再次省略 -Version 运行本脚本，以 Verified 结果为准。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OfflineDirectory,
    [ValidatePattern('^10\.0\.(0|[1-9][0-9]*)$')][string]$Version
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression

function Get-LockValue([string]$Pattern) {
    $match = [regex]::Match($source, $Pattern)
    if (!$match.Success) { throw "无法从 runtime.cpp 读取锁定值 $Pattern" }
    return $match.Groups[1].Value
}

function Get-HexDigest([Security.Cryptography.HashAlgorithm]$Hasher, [IO.Stream]$Stream) {
    return [BitConverter]::ToString($Hasher.ComputeHash($Stream)).Replace('-', '').ToLowerInvariant()
}

function Assert-LocalRuntimePath([string]$Path) {
    if ($Path -notmatch '^[A-Za-z]:[\\/]' -or [IO.DriveInfo]::new($Path.Substring(0, 3)).DriveType -eq 'Network') {
        throw '请选择本地磁盘上的运行库目录。'
    }
    $current = $Path.Substring(0, 3)
    foreach ($part in ($Path.Substring(3) -split '[\\/]')) {
        if (!$part) { continue }
        $current = [IO.Path]::Combine($current, $part)
        if ([IO.File]::GetAttributes($current) -band [IO.FileAttributes]::ReparsePoint) {
            throw "不能通过目录联接或符号链接读取运行库 $current"
        }
    }
}

$root = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OfflineDirectory)
Assert-LocalRuntimePath $root
$source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\native\bootstrap\runtime.cpp'))
$lockedVersion = Get-LockValue '\bversion\[\]\s*=\s*L"([0-9.]+)"'
if (!$Version) { $Version = $lockedVersion }
$verify = $Version -ceq $lockedVersion
if (!$verify) {
    Write-Warning "仅生成候选清单 $Version。当前代码锁定 $lockedVersion，请独立核对微软发布的 SHA-512。"
}

$packages = @(
    @{ Folder = 'Runtime'; Filename = "dotnet-runtime-$Version-win-x64.zip" }
    @{ Folder = 'WindowsDesktop'; Filename = "windowsdesktop-runtime-$Version-win-x64.zip" }
)
$entries = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
[long]$total = 0
$sha512 = [Security.Cryptography.SHA512]::Create()
$sha256 = [Security.Cryptography.SHA256]::Create()
try {
    foreach ($pkg in $packages) {
        $path = [IO.Path]::Combine($root, $pkg.Filename)
        Assert-LocalRuntimePath $path
        $inputFile = [IO.File]::Open($path, 'Open', 'Read', 'Read')
        try {
            if ($inputFile.Length -gt 256MB) { throw "运行库文件过大 $path" }
            $pkg.Size = $inputFile.Length
            $pkg.SHA512 = Get-HexDigest $sha512 $inputFile
            if ($verify) {
                $pattern = '\{\s*L"' + [regex]::Escape($pkg.Folder) + '"\s*,\s*L"' +
                    [regex]::Escape($pkg.Filename) + '"\s*,\s*([0-9'']+)\s*,\s*((?:"[a-f0-9]+"\s*)+)\}'
                $lock = [regex]::Match($source, $pattern)
                if (!$lock.Success -or [long]$lock.Groups[1].Value.Replace("'", '') -ne $pkg.Size -or
                    ($lock.Groups[2].Value -replace '["\s]', '') -cne $pkg.SHA512) {
                    throw "运行库长度或 SHA-512 与 runtime.cpp 不一致 $path"
                }
            }
            $inputFile.Position = 0
            $zip = [IO.Compression.ZipArchive]::new($inputFile, [IO.Compression.ZipArchiveMode]::Read, $true)
            try {
                foreach ($entry in $zip.Entries) {
                    if (!$entry.Name) { continue }
                    $name = $entry.FullName
                    if ($name -cnotmatch '^[a-zA-Z0-9._/-]+$' -or $name -match '(^|/)(\.{0,2}|[^/]*\.)(/|$)' -or
                        $name.Split('/').Length -gt 5 -or $entries.ContainsKey($name)) {
                        throw "重复或无效的运行库文件名 $name"
                    }
                    if ($entries.Count -ge 4096 -or $entry.Length -gt 512MB - $total) {
                        throw '运行库解压长度或文件数超出上限。'
                    }
                    $total += $entry.Length
                    $stream = $entry.Open()
                    try { $entries.Add($name, (Get-HexDigest $sha256 $stream)) }
                    finally { $stream.Dispose() }
                }
            } finally { $zip.Dispose() }
        } finally { $inputFile.Dispose() }
    }

    foreach ($required in @('dotnet.exe', "host/fxr/$Version/hostfxr.dll",
        "shared/Microsoft.NETCore.App/$Version/coreclr.dll",
        "shared/Microsoft.WindowsDesktop.App/$Version/PresentationFramework.dll")) {
        if (!$entries.ContainsKey($required)) { throw "运行库版本不匹配或缺失文件 $required" }
    }

    [string[]]$paths = $entries.Keys
    [Array]::Sort($paths, [StringComparer]::Ordinal)
    $text = [Text.StringBuilder]::new()
    foreach ($name in $paths) {
        [void]$text.Append($name).Append([char]10).Append($entries[$name]).Append([char]10)
    }
    $hex = [BitConverter]::ToString($sha256.ComputeHash([Text.Encoding]::ASCII.GetBytes($text.ToString())))
    $hash = $hex.Replace('-', '').ToLowerInvariant()
    if ($verify -and ($entries.Count -ne [int](Get-LockValue '\bexpectedFiles\s*=\s*([0-9]+)') -or
        $total -ne [long](Get-LockValue '\bexpectedSize\s*=\s*([0-9'']+)').Replace("'", '') -or
        $hash -cne (Get-LockValue '\btreeHash\[\]\s*=\s*"([a-f0-9]+)"'))) {
        throw '展开后的运行库文件目录指纹与 runtime.cpp 不一致。'
    }
    [ordered]@{
        Status = if ($verify) { 'Verified' } else { 'Candidate' }
        Version = $Version
        Packages = $packages
        ExpectedFiles = $entries.Count
        ExpectedSize = $total
        TreeHash = $hash
    } | ConvertTo-Json -Depth 4
} finally {
    $sha256.Dispose()
    $sha512.Dispose()
}
