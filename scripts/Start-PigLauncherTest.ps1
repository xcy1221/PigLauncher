#requires -Version 5.1
param(
    [string]$RunId = (Get-Date -Format 'yyyyMMdd-HHmmss'),
    [switch]$UseDevBuild,
    [ValidatePattern('^\d{8}-\d{6}$')]
    [string]$BuildId,
    # 仅用于复测历史双版本构建。
    [switch]$Compressed
)
$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$testsRoot = Join-Path $projectRoot '.local\functional-tests'
if ($RunId -notmatch '^[a-zA-Z0-9_-]+$') { throw '运行编号只能包含字母、数字、下划线和连字符。' }
$runRoot = [IO.Path]::GetFullPath((Join-Path $testsRoot $RunId))
if (Test-Path -LiteralPath $runRoot) { throw '运行目录已存在，请使用新的编号。' }

# 仅在当前源码版本的打包目录中寻找成品，避免选到其他版本或构建中间文件。
$package = $null
$exeName = if ($Compressed) { 'PigLauncher-Compressed.exe' } else { 'PigLauncher.exe' }
if ($BuildId -and $UseDevBuild) { throw '本地构建编号和开发版不能同时指定。' }
if ($Compressed -and $UseDevBuild) { throw '历史压缩包不能与 -UseDevBuild 同时指定。' }
if ($Compressed) { Write-Warning '正在选择历史压缩包。测试新架构请省略 -Compressed。' }
if (!$UseDevBuild) {
    $version = & (Join-Path $PSScriptRoot 'Get-ReleaseVersion.ps1')
    $releaseRoot = Join-Path $projectRoot ".local\releases\$($version.Tag)-win-x64"
    if (Test-Path -LiteralPath $releaseRoot -PathType Container) {
        $package = Get-ChildItem -LiteralPath $releaseRoot -Directory |
            Where-Object {
                $_.Name -match '^\d{8}-\d{6}$' -and (!$BuildId -or $_.Name -eq $BuildId) -and
                    (Test-Path -LiteralPath (Join-Path $_.FullName "release\$exeName") -PathType Leaf)
            } |
            Sort-Object Name -Descending | Select-Object -First 1
    }
    if ($BuildId -and !$package) { throw "当前版本的本地构建 $BuildId 中未找到 $exeName，请核对 $releaseRoot。" }
    if ($Compressed -and !$package) { throw "未找到历史构建 $exeName。当前工作流仅生成 PigLauncher.exe。" }
}
if ($package) {
    $distribution = Join-Path $package.FullName 'release'
    $checksum = Join-Path $distribution 'SHA256SUMS.txt'
    if (!(Test-Path -LiteralPath $checksum -PathType Leaf)) {
        throw "本地包缺少校验文件，请重新打包。$checksum"
    }
    # 新包仅含 PigLauncher.exe 的记录。兼容历史双版本清单，不依赖行序。
    $hashes = @{}
    foreach ($line in (Get-Content -LiteralPath $checksum -Encoding UTF8)) {
        if ($line -cnotmatch '\A([a-fA-F0-9]{64})[ \t]+(PigLauncher(?:-Compressed)?\.exe)[ \t]*\z' -or
            $hashes.ContainsKey($Matches[2])) {
            throw "本地包的校验记录无效或重复，请重新打包。$checksum"
        }
        $hashes[$Matches[2]] = $Matches[1]
    }
    if (!$hashes.ContainsKey('PigLauncher.exe') -or !$hashes.ContainsKey($exeName)) {
        throw "本地包的校验文件缺少标准版或所选文件 $exeName 的记录。$checksum"
    }
    $expectedHash = $hashes[$exeName]
} else {
    $distribution = Join-Path $projectRoot 'dev\PigLauncher'
    if (!(Test-Path -LiteralPath (Join-Path $distribution 'PigLauncher.exe') -PathType Leaf)) {
        throw '未找到可测试的构建。请先用 PowerShell 7 运行 scripts\New-ReleasePackage.ps1，或准备 dev\PigLauncher 开发版。'
    }
    if (!$UseDevBuild) { Write-Warning '未找到当前版本的本地包，将使用 dev\PigLauncher，界面可能较旧。' }
}
$sourceExe = Join-Path $distribution $exeName
$buildVersion = (Get-Item -LiteralPath $sourceExe).VersionInfo.ProductVersion
Write-Host "测试版本 $buildVersion`n来源 $sourceExe"
Write-Host '正在记录测试前状态。测试使用独立数据，不会载入日常账号和游戏实例。'
New-Item -ItemType Directory -Path $runRoot | Out-Null
$evidence = New-Item -ItemType Directory -Path (Join-Path $runRoot 'evidence')

function Get-ProtectedState {
    $gameParent = [IO.Path]::GetFullPath((Join-Path $projectRoot '..'))
    $protectedPaths = @(
        (Join-Path $gameParent '.minecraft'), (Join-Path $gameParent '.piglauncher'), (Join-Path $gameParent 'PCL'),
        "$env:APPDATA\PCL", "$env:APPDATA\PCLCE", "$env:APPDATA\PCLCE_Debug",
        "$env:APPDATA\.PCLCE", "$env:APPDATA\.PCLCEDebug",
        "$env:APPDATA\PigLauncher", "$env:LOCALAPPDATA\PigLauncher"
    )
    $localPathsFile = Join-Path $projectRoot '.local/protected-test-paths.json'
    if (Test-Path -LiteralPath $localPathsFile) {
        $protectedPaths += @(Get-Content -LiteralPath $localPathsFile -Raw -Encoding UTF8 | ConvertFrom-Json)
    }
    $files = foreach ($path in $protectedPaths) {
        [pscustomobject]@{
            Path = $path; Exists = (Test-Path -LiteralPath $path)
            Files = @(if (Test-Path -LiteralPath $path) {
                Get-ChildItem -LiteralPath $path -File -Recurse -Force |
                    Sort-Object FullName | Select-Object FullName,Length,@{n='Ticks';e={$_.LastWriteTimeUtc.Ticks}}
            })
        }
    }
    $proxy = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
    [ordered]@{
        Files = @($files); Proxy = @($proxy.ProxyEnable, $proxy.ProxyServer)
        PATH = $env:PATH; JAVA_HOME = $env:JAVA_HOME
        AumidExists = (Test-Path 'HKCU:\Software\Classes\AppUserModelId\xcy1221.PigLauncher')
    } | ConvertTo-Json -Depth 7
}

$before = Get-ProtectedState
$before | Set-Content (Join-Path $evidence 'before.json')
$process = $null
try {
    foreach ($name in @('app','temp','config')) { New-Item -ItemType Directory -Path (Join-Path $runRoot $name) | Out-Null }
    $testExe = Join-Path $runRoot "app\$exeName"
    if ($package) {
        Copy-Item -LiteralPath $sourceExe -Destination $testExe
        if ((Get-FileHash -LiteralPath $testExe -Algorithm SHA256).Hash -ne $expectedHash) {
            throw "本地包 $exeName 的 SHA-256 校验失败，已停止启动。$sourceExe"
        }
    } else {
        # 开发版旁可能已有日常数据，避免触发旧配置迁移或载入真实实例。
        Get-ChildItem -LiteralPath $distribution |
            Where-Object Name -notin @('.piglauncher','PCL','.minecraft') |
            Copy-Item -Destination (Join-Path $runRoot 'app') -Recurse
    }
    @("Version=$buildVersion", "Source=$sourceExe") | Set-Content (Join-Path $evidence 'build.txt') -Encoding UTF8
    $serviceConfigPath = Join-Path $projectRoot '.local\service-config.json'
    if (Test-Path -LiteralPath $serviceConfigPath) {
        $services = [IO.File]::ReadAllText($serviceConfigPath) | ConvertFrom-Json
        $clientId = [string]$services.MS_CLIENT_ID
        if ([Guid]::Parse($clientId) -eq [Guid]::Empty) { throw 'MS_CLIENT_ID 不能为空。' }
        $testServices = @{ MS_CLIENT_ID = $clientId }
        if ($null -ne $services.CURSEFORGE_API_KEY) {
            $cfKey = [string]$services.CURSEFORGE_API_KEY
            if ($cfKey.Trim() -notmatch '^[\x21-\x7E]+$') { throw 'CURSEFORGE_API_KEY 格式无效。' }
            $testServices.CURSEFORGE_API_KEY = $cfKey.Trim()
        }
        [IO.File]::WriteAllText((Join-Path $runRoot 'app\service-config.json'),
            ($testServices | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
    }
    # 独立测试配置；不读取真实账号、配置或现有实例。
    $testConfig = @{ SystemEula = $true; SystemTelemetry = $false; SystemNetEnableDoH = $false } | ConvertTo-Json
    [IO.File]::WriteAllText((Join-Path $runRoot 'config\config.v1.json'), $testConfig, [Text.UTF8Encoding]::new($false))
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $testExe
    $start.WorkingDirectory = Join-Path $runRoot 'app'
    $start.UseShellExecute = $false
    $start.EnvironmentVariables['PIGLAUNCHER_TEST_ROOT'] = $runRoot
    $start.EnvironmentVariables['DOTNET_ROOT'] = Join-Path $projectRoot '.local\dotnet'
    # 供原生引导程序在隔离测试中复用项目 SDK，避免每个新目录重复下载运行库。
    $start.EnvironmentVariables['PIGLAUNCHER_TEST_DOTNET'] = $start.EnvironmentVariables['DOTNET_ROOT']
    $start.EnvironmentVariables['TEMP'] = Join-Path $runRoot 'temp'
    $start.EnvironmentVariables['TMP'] = Join-Path $runRoot 'temp'
    $networkConfigPath = Join-Path $projectRoot '.local\network-config.json'
    if (Test-Path -LiteralPath $networkConfigPath) {
        $network = [IO.File]::ReadAllText($networkConfigPath) | ConvertFrom-Json
        $start.EnvironmentVariables['PIGLAUNCHER_TEST_PROXY'] = $network.proxy
        $start.EnvironmentVariables['PIGLAUNCHER_TEST_PROXY_BYPASS'] = $network.bypass -join ';'
    }
    $javaHome = Join-Path $projectRoot '.local\java\25'
    if (Test-Path -LiteralPath (Join-Path $javaHome 'bin\java.exe')) {
        $start.EnvironmentVariables['JAVA_HOME'] = $javaHome
        $start.EnvironmentVariables['PATH'] = (Join-Path $javaHome 'bin') + ';' + $start.EnvironmentVariables['PATH']
    }
    foreach ($key in @('PCL_PATH','PCL_PATH_SHARED','PCL_PATH_LOCAL','PCL_PATH_TEMP')) { $start.EnvironmentVariables.Remove($key) }
    Write-Host "测试目录：$runRoot；关闭启动器后自动清理本轮数据，保留 evidence。"
    $process = [Diagnostics.Process]::Start($start)
    $process.Id | Set-Content (Join-Path $evidence 'launcher.pid')
    $process.WaitForExit()
    $process.ExitCode | Set-Content (Join-Path $evidence 'exit-code.txt')
    if ($process.ExitCode -ne 0) { throw "启动器异常退出，退出码 $($process.ExitCode)。请查看 $evidence" }
}
finally {
    Write-Host '正在清理测试目录并核对保护状态，请等待脚本结束。'
    if ($process -and !$process.HasExited) { $process.Kill(); $process.WaitForExit() }
    $logs = Join-Path $runRoot 'app\.piglauncher\Log'
    # 手工对比旧构建时仍保留它的日志。
    if (!(Test-Path -LiteralPath $logs -PathType Container)) { $logs = Join-Path $runRoot 'app\PCL\Log' }
    if (Test-Path -LiteralPath $logs) { Copy-Item -LiteralPath $logs -Destination (Join-Path $evidence 'launcher-logs') -Recurse }
    $removed = @()
    foreach ($item in Get-ChildItem -LiteralPath $runRoot -Force | Where-Object Name -ne 'evidence') {
        $absolute = [IO.Path]::GetFullPath($item.FullName)
        if (![string]::Equals([IO.Path]::GetDirectoryName($absolute), $runRoot, [StringComparison]::OrdinalIgnoreCase)) { throw '清理路径越界。' }
        $removed += $absolute
        Remove-Item -LiteralPath $absolute -Recurse -Force
    }
    $removed | Set-Content (Join-Path $evidence 'cleaned-paths.txt')
    $after = Get-ProtectedState
    $after | Set-Content (Join-Path $evidence 'after.json')
    @{ ProtectedStateUnchanged = ($before -ceq $after); Remaining = @(Get-ChildItem -LiteralPath $runRoot | Select-Object -ExpandProperty Name) } |
        ConvertTo-Json | Set-Content (Join-Path $evidence 'cleanup.json')
    if ($before -cne $after) { Write-Warning '保护目录或设置有变化，详见 before.json / after.json；脚本不会覆盖真实用户数据。' }
    Write-Host "测试记录已保存至 $evidence"
}
