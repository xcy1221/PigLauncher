#requires -Version 5.1
param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][string]$TestRoot,
    [Parameter(Mandatory)][string]$OfflineDirectory
)
$ErrorActionPreference = 'Stop'
$version = '10.0.16'
$archives = @("dotnet-runtime-$version-win-x64.zip", "windowsdesktop-runtime-$version-win-x64.zip")
$source = (Get-Item -LiteralPath $Executable).FullName
$OfflineDirectory = (Get-Item -LiteralPath $OfflineDirectory).FullName
$sourceFiles = @($source) + @(foreach ($name in $archives) {
    (Get-Item -LiteralPath (Join-Path $OfflineDirectory $name)).FullName
})
$TestRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($TestRoot).TrimEnd('\')
if ($TestRoot -notmatch '^[A-Za-z]:\\' -or (Test-Path -LiteralPath $TestRoot)) {
    throw '请为离线引导检查指定全新的本机测试目录。'
}

function Assert-TestPath([string]$Path) {
    $full = [IO.Path]::GetFullPath($Path)
    if (!$full.StartsWith($TestRoot + '\', [StringComparison]::OrdinalIgnoreCase)) { throw "路径超出测试目录 $full" }
    while ($full) {
        if ((Test-Path -LiteralPath $full) -and ([IO.File]::GetAttributes($full) -band [IO.FileAttributes]::ReparsePoint)) {
            throw "测试目录不能经过链接 $full"
        }
        $full = [IO.Path]::GetDirectoryName($full)
    }
}

function Get-SourceState {
    foreach ($path in $sourceFiles) {
        $file = Get-Item -LiteralPath $path
        "$($file.Name)|$($file.LastWriteTimeUtc.Ticks)|$((Get-FileHash -LiteralPath $path).Hash)"
    }
}

# 内容摘要可跨目录比较。另记录写入时间，检测复用时是否覆盖了相同内容的文件。
function Get-TestTree([string]$Directory) {
    Assert-TestPath $Directory
    $files = Get-ChildItem -LiteralPath $Directory -Force -Recurse | Sort-Object FullName
    $content = [Text.StringBuilder]::new()
    $writes = [Text.StringBuilder]::new()
    foreach ($file in $files) {
        # NTFS 目录枚举可能返回写入子文件前缓存的目录时间。对每个对象重新查询后再留存快照。
        $file.Refresh()
        if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "树中含有链接 $($file.FullName)" }
        $hash = if ($file.PSIsContainer) { 'DIR' } else { (Get-FileHash -LiteralPath $file.FullName).Hash }
        $null = $content.AppendLine($file.FullName.Substring($Directory.Length) + '|' + $hash)
        $null = $writes.AppendLine("$($file.CreationTimeUtc.Ticks)|$($file.LastWriteTimeUtc.Ticks)")
    }
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        [pscustomobject]@{
            Content = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($content.ToString()))).Replace('-','')
            Writes = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($writes.ToString()))).Replace('-','')
        }
    } finally { $sha.Dispose() }
}

function Assert-Unchanged([string]$Path, $Before) {
    $after = Get-TestTree $Path
    if ($after.Content -cne $Before.Content) { throw "测试期间目录结构或文件内容发生变化 $Path" }
    if ($after.Writes -cne $Before.Writes) { throw "测试期间创建或写入时间发生变化 $Path" }
}

function Get-Installs([string]$Path, [string]$Pattern, [int]$Count) {
    Assert-TestPath $Path
    $found = @(if (Test-Path -LiteralPath $Path) { Get-ChildItem -LiteralPath $Path -Force })
    if ($found.Count -ne $Count) { throw "安装数量与预期的 $Count 份不符 $Path" }
    foreach ($item in $found) {
        if (!$item.PSIsContainer -or $item.Name -cnotmatch $Pattern) { throw "安装目录无效 $($item.FullName)" }
        Assert-TestPath $item.FullName
        $item.FullName
    }
}

# 只替换本轮副本。将测试原件留在 temp，用同长度新文件模拟内容损坏。
function Set-TestCorruption([string]$Path) {
    Assert-TestPath $Path
    Assert-TestPath $temp
    $bytes = [IO.File]::ReadAllBytes($Path)
    $bytes[-1] = $bytes[-1] -bxor 1
    $backup = Join-Path $temp ([Guid]::NewGuid().ToString('N'))
    [IO.File]::Move($Path, $backup)
    $stream = [IO.File]::Open($Path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
    try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
}

function Invoke-PrivateProbe([string]$Name, [switch]$ExpectFailure) {
    # 私有引导在缺包时可能联网。每次调用前确认两个文件都在，损坏包也保留原名。
    foreach ($archive in $archives) {
        $path = Join-Path $offline $archive
        Assert-TestPath $path
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "缺少离线包 $path" }
    }
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $testExe
    $start.WorkingDirectory = $app
    $start.UseShellExecute = $false
    $start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    foreach ($key in @($start.EnvironmentVariables.Keys)) {
        if ($key -match '^(PCL_|PIGLAUNCHER_|DOTNET_|CORECLR_|COR_)') { $start.EnvironmentVariables.Remove($key) }
    }
    $start.EnvironmentVariables['PIGLAUNCHER_TEST_ROOT'] = $TestRoot
    $start.EnvironmentVariables['PIGLAUNCHER_TEST_BOOTSTRAP'] = 'private'
    $start.EnvironmentVariables['TEMP'] = $temp
    $start.EnvironmentVariables['TMP'] = $temp
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $process = [Diagnostics.Process]::Start($start)
    try {
        if (!$process.WaitForExit(180000)) { $process.Kill(); throw "引导检查超时 $Name" }
        $exitCode = $process.ExitCode
        if (($exitCode -ne 0) -ne $ExpectFailure.IsPresent) { throw "引导检查 $Name 返回意外退出码 $exitCode" }
    } finally { $process.Dispose() }
    $checks.Add([pscustomobject]@{ Case = $Name; ExitCode = $exitCode; Milliseconds = $timer.ElapsedMilliseconds })
    Assert-Unchanged $game $gameBefore
}

$app = Join-Path $TestRoot 'app'
$data = Join-Path $app '.piglauncher'
$apps = Join-Path $data 'app'
$runtimes = Join-Path $data "runtime\dotnet\win-x64\$version"
$offline = Join-Path $data 'runtime\offline'
$game = Join-Path $app '.minecraft'
$temp = Join-Path $TestRoot 'temp'
$evidence = Join-Path $TestRoot 'evidence'
$testExe = Join-Path $app 'PigLauncher.exe'
$checks = [Collections.Generic.List[object]]::new()
$inputsBefore = @(Get-SourceState)
Assert-TestPath $app
New-Item -ItemType Directory -Path $TestRoot | Out-Null
foreach ($dir in @($temp, $evidence, $offline, "$game\saves\共享世界", "$game\versions\Demo\saves\独立世界")) {
    [IO.Directory]::CreateDirectory($dir) | Out-Null
}
foreach ($file in 'saves\共享世界\level.dat','versions\Demo\saves\独立世界\level.dat','versions\Demo\Demo.json') {
    [IO.File]::WriteAllText((Join-Path $game $file), '{"id":"Demo"}')
}
$gameBefore = Get-TestTree $game
[IO.File]::Copy($source, $testExe)
foreach ($name in $archives) { [IO.File]::Copy((Join-Path $OfflineDirectory $name), (Join-Path $offline $name)) }
$appPattern = '^[0-9a-f]{64}(?:-1)?$'
$runtimePattern = '^[0-9a-f]{32}$'

$badZip = Join-Path $offline $archives[1]
Set-TestCorruption $badZip
$badPackages = Get-TestTree $offline
Invoke-PrivateProbe 'reject-corrupt-zip' -ExpectFailure
$null = Get-Installs $runtimes $runtimePattern 0
Assert-Unchanged $offline $badPackages
[IO.File]::Move($badZip, (Join-Path $temp 'corrupt.zip'))
[IO.File]::Copy($sourceFiles[2], $badZip)
$packagesBefore = Get-TestTree $offline

Invoke-PrivateProbe 'deploy-and-probe'
$originalApp = Get-Installs $apps '^[0-9a-f]{64}$' 1
$originalRuntime = Get-Installs $runtimes $runtimePattern 1
$initialApp = Get-TestTree $originalApp
$initialRuntime = Get-TestTree $originalRuntime
Invoke-PrivateProbe 'reuse'
$null = Get-Installs $apps $appPattern 1
$null = Get-Installs $runtimes $runtimePattern 1
Assert-Unchanged $originalApp $initialApp
Assert-Unchanged $originalRuntime $initialRuntime

Set-TestCorruption (Join-Path $originalApp 'Plain Craft Launcher 2.dll')
$damagedApp = Get-TestTree $originalApp
Invoke-PrivateProbe 'repair-app'
$allApps = @(Get-Installs $apps $appPattern 2)
$repairedApp = "$originalApp-1"
if ($allApps -cnotcontains $repairedApp) { throw '未生成新的程序目录。' }
$newApp = Get-TestTree $repairedApp
if ($newApp.Content -cne $initialApp.Content) { throw '程序重建后内容不一致。' }
Assert-Unchanged $originalApp $damagedApp
$null = Get-Installs $runtimes $runtimePattern 1
Assert-Unchanged $originalRuntime $initialRuntime

# 旧副本的入口文件无法读取时，仍应复用已经修好的副本。
$locked = [IO.File]::Open((Join-Path $originalApp 'Plain Craft Launcher 2.dll'), 'Open', 'Read', 'None')
try { Invoke-PrivateProbe 'skip-locked-cache' } finally { $locked.Dispose() }
$null = Get-Installs $apps $appPattern 2
Assert-Unchanged $originalApp $damagedApp
Assert-Unchanged $repairedApp $newApp

Set-TestCorruption (Join-Path $originalRuntime "shared\Microsoft.WindowsDesktop.App\$version\PresentationFramework.dll")
$damagedRuntime = Get-TestTree $originalRuntime
Invoke-PrivateProbe 'repair-runtime'
$null = Get-Installs $apps $appPattern 2
$allRuntimes = @(Get-Installs $runtimes $runtimePattern 2)
$repairedRuntime = $allRuntimes | Where-Object { $_ -cne $originalRuntime }
$newRuntime = Get-TestTree $repairedRuntime
if ($newRuntime.Content -cne $initialRuntime.Content) { throw '运行库重建后内容不一致。' }
Assert-Unchanged $originalRuntime $damagedRuntime
Assert-Unchanged $originalApp $damagedApp
Assert-Unchanged $repairedApp $newApp
Assert-Unchanged $offline $packagesBefore
$inputsAfter = @(Get-SourceState)
if (Compare-Object $inputsBefore $inputsAfter -CaseSensitive) { throw '原始 EXE 或离线包发生变化。' }

$result = [ordered]@{
    Checks = $checks
    SourceBefore = $inputsBefore; SourceAfter = $inputsAfter
    GameBefore = $gameBefore; GameAfter = (Get-TestTree $game)
    Application = @($originalApp, $repairedApp); Runtime = @($originalRuntime, $repairedRuntime)
    AppSHA256 = $initialApp.Content; RuntimeSHA256 = $initialRuntime.Content
    DamagedDirectoriesPreserved = $true; OfflineArchivesUnchanged = $true
}
$result | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $evidence 'summary.json') -Encoding UTF8
Write-Output "原生离线引导检查通过，证据位于 $evidence"
