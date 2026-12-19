#requires -Version 5.1
param(
    [switch]$UseSystemDotnet,
    [switch]$EmbedServiceCredentials,
    [switch]$VerifyStartup,
    [string]$ExpectedTag = ''
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Use-ProjectTools.ps1') -UseSystemDotnet:$UseSystemDotnet
$dotnetExe = (Get-Command dotnet -ErrorAction Stop).Source
$project = Join-Path $projectRoot 'dev\PCL-CE\Plain Craft Launcher 2'
$releaseVersion = & (Join-Path $PSScriptRoot 'Get-ReleaseVersion.ps1') -ProjectDirectory $project -ExpectedTag $ExpectedTag
$version = $releaseVersion.Version
$sourceCommit = (& git -C $projectRoot rev-parse HEAD | Out-String).Trim()
if ($LASTEXITCODE -ne 0) { throw '无法读取源码提交。' }
$embeddedClientId = ([string]$env:PCL_MS_CLIENT_ID).Trim()
$embeddedCfKey = ([string]$env:PCL_CURSEFORGE_API_KEY).Trim()
if ($EmbedServiceCredentials) {
    $parsedClientId = [Guid]::Empty
    if ([string]::IsNullOrWhiteSpace($embeddedClientId) -or
        ![Guid]::TryParse($embeddedClientId, [ref]$parsedClientId) -or $parsedClientId -eq [Guid]::Empty) {
        throw '缺少有效的 MS_CLIENT_ID Secret。'
    }
    if ([string]::IsNullOrWhiteSpace($embeddedCfKey) -or $embeddedCfKey -notmatch '^[\x21-\x7E]+$') {
        throw '缺少有效的 CURSEFORGE_API_KEY Secret。'
    }
}
$releaseRoot = Join-Path $localRoot "releases\v$version-win-x64\$(Get-Date -Format 'yyyyMMdd-HHmmss')"
if (Test-Path -LiteralPath $releaseRoot) { throw "输出目录已存在：$releaseRoot" }
$staging = Join-Path $releaseRoot 'staging'
$packageRoot = Join-Path $releaseRoot 'release'
New-Item -ItemType Directory -Path $staging | Out-Null

$managed = Join-Path $releaseRoot 'managed'
$oldTestRoot = $env:PIGLAUNCHER_TEST_ROOT
$oldPclEnvironment = @{}
Get-ChildItem Env:PCL_* | ForEach-Object { $oldPclEnvironment[$_.Name] = $_.Value }
try {
    $env:PIGLAUNCHER_TEST_ROOT = $releaseRoot
    foreach ($name in $oldPclEnvironment.Keys) { [Environment]::SetEnvironmentVariable($name, $null, 'Process') }
    if ($EmbedServiceCredentials) {
        $env:PCL_WRITE_SECRET = '1'
        $env:PCL_MS_CLIENT_ID = $embeddedClientId
        $env:PCL_CURSEFORGE_API_KEY = $embeddedCfKey
        $env:PCL_GITHUB_SHA = $sourceCommit
    }
    $projectFile = Join-Path $project 'Plain Craft Launcher 2.csproj'
    $logPath = Join-Path $releaseRoot 'managed.log'
    & $dotnetExe publish $projectFile -c Release -r win-x64 --self-contained false '-p:Platform=x64' `
        '-p:PigNativeHost=true' '-p:UseSharedCompilation=false' '-p:NuGetAudit=false' `
        '-p:RestoreIgnoreFailedSources=true' --verbosity minimal -o $managed *> $logPath
    if ($LASTEXITCODE -ne 0) {
        Get-Content -LiteralPath $logPath -Tail 20
        throw "托管程序构建失败，见 $logPath"
    }
    if ($EmbedServiceCredentials) {
        $corePath = Join-Path $managed 'PCL.Core.dll'
        $coreHex = [BitConverter]::ToString([IO.File]::ReadAllBytes($corePath))
        foreach ($value in @($embeddedCfKey, $embeddedClientId, $sourceCommit)) {
            if (!$coreHex.Contains([BitConverter]::ToString([Text.Encoding]::Unicode.GetBytes($value)))) {
                throw '编译结果缺少要求内嵌的服务配置或源码提交。'
            }
        }
        Write-Output 'Embedded service configuration verified.'
    }
    Get-ChildItem Env:PCL_* | ForEach-Object { [Environment]::SetEnvironmentVariable($_.Name, $null, 'Process') }
    $dotnetRoot = Split-Path -Parent $dotnetExe
    $file = Join-Path $staging 'PigLauncher.exe'
    & (Join-Path $PSScriptRoot 'Build-NativeLauncher.ps1') -Managed $managed -DotnetRoot $dotnetRoot -Output $file
    $info = (Get-Item -LiteralPath $file).VersionInfo
    if ($info.ProductName -cne 'PigLauncher' -or $info.ProductVersion -cne $version -or
        $info.FileVersion -cne "$($releaseVersion.BaseVersion).0") { throw '原生入口版本校验失败。' }
    $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host ('PigLauncher.exe  {0:N2} MiB  SHA256 {1}' -f ((Get-Item $file).Length / 1MB), $hash)
    if ($VerifyStartup) {
        $testRoot = Join-Path $releaseRoot 'startup-standard'
        $elapsed = & (Join-Path $PSScriptRoot 'Test-ReleaseStartup.ps1') -Executable $file -TestRoot $testRoot -DotnetRoot $dotnetRoot
        Write-Host "Startup verified in $elapsed ms."
    }
    "$hash  PigLauncher.exe" | Set-Content -LiteralPath "$staging\SHA256SUMS.txt" -Encoding ASCII
} finally {
    $env:PIGLAUNCHER_TEST_ROOT = $oldTestRoot
    Get-ChildItem Env:PCL_* | ForEach-Object { [Environment]::SetEnvironmentVariable($_.Name, $null, 'Process') }
    foreach ($name in $oldPclEnvironment.Keys) { [Environment]::SetEnvironmentVariable($name, $oldPclEnvironment[$name], 'Process') }
}

[IO.Directory]::Move($staging, $packageRoot)
$exePath = Join-Path $packageRoot 'PigLauncher.exe'
$checksumPath = Join-Path $packageRoot 'SHA256SUMS.txt'
Write-Output "Release: $packageRoot"
if ($env:GITHUB_ACTIONS -eq 'true' -and $env:GITHUB_OUTPUT) {
    $outputs = @("exe_path=$exePath", "checksum_path=$checksumPath", "version=$version")
    [IO.File]::AppendAllLines($env:GITHUB_OUTPUT, $outputs, [Text.UTF8Encoding]::new($false))
}
