#requires -Version 5.1
param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][string]$TestRoot,
    [string]$DotnetRoot,
    [string]$OfflineDirectory
)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $TestRoot) { throw '独立启动检查需要新的测试目录。' }
if ($DotnetRoot -and $OfflineDirectory) { throw '请单独验证已有运行库或离线部署。' }
$TestRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($TestRoot)
$app = Join-Path $TestRoot 'app'
$launcherData = Join-Path $app '.piglauncher'
$temp = Join-Path $TestRoot 'temp'
$game = Join-Path $app '.minecraft'
$fixture = Join-Path $game 'versions\Demo'
foreach ($dir in @($fixture,$temp,"$TestRoot\config","$TestRoot\evidence")) {
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
}
# 此项专测已接入的 Demo 实例。首次确认的三种选择由 Test-GameFolderConsent.ps1 独立验证。
New-Item -ItemType Directory -Path $launcherData -Force | Out-Null
@("PigFolderHome: '$($app.Replace("'", "''"))'", 'PigFolderChoiceMade: true', 'PigHistoryReviewed: true', 'LaunchFolders: .minecraft>$.minecraft\', 'LaunchFolderSelect: $.minecraft\') |
    Set-Content -LiteralPath "$launcherData\config.v1.yml" -Encoding UTF8
$exe = Join-Path $app ([IO.Path]::GetFileName($Executable))
Copy-Item -LiteralPath $Executable -Destination $exe
'{"SystemEula":true,"SystemTelemetry":false,"SystemNetEnableDoH":false}' |
    Set-Content -LiteralPath "$TestRoot\config\config.v1.json" -Encoding ASCII
'{"id":"Demo","type":"release","clientVersion":"1.21.1","releaseTime":"2024-08-08T00:00:00Z","time":"2024-08-08T00:00:00Z","mainClass":"net.minecraft.client.main.Main","assets":"17","logging":{},"libraries":[],"arguments":{"game":[],"jvm":[]}}' |
    Set-Content -LiteralPath "$fixture\Demo.json" -Encoding ASCII
if ($OfflineDirectory) {
    $offline = Join-Path $launcherData 'runtime\offline'
    New-Item -ItemType Directory -Path $offline -Force | Out-Null
    foreach ($name in 'dotnet-runtime-10.0.16-win-x64.zip','windowsdesktop-runtime-10.0.16-win-x64.zip') {
        Copy-Item -LiteralPath (Join-Path $OfflineDirectory $name) -Destination $offline
    }
}
$start = [Diagnostics.ProcessStartInfo]::new()
$start.FileName = $exe
$start.WorkingDirectory = $app
$start.UseShellExecute = $false
$start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
foreach ($key in @($start.EnvironmentVariables.Keys)) {
    if ($key -like 'PCL_*' -or $key -like 'DOTNET_ROOT*' -or $key -like 'PIGLAUNCHER_*') {
        $start.EnvironmentVariables.Remove($key)
    }
}
$start.EnvironmentVariables['PIGLAUNCHER_TEST_ROOT'] = [IO.Path]::GetFullPath($TestRoot)
if ($DotnetRoot) { $start.EnvironmentVariables['PIGLAUNCHER_TEST_DOTNET'] = [IO.Path]::GetFullPath($DotnetRoot) }
$start.Arguments = '--native-smoke "猪咪 测试"'
$start.EnvironmentVariables['PIGLAUNCHER_TEST_PROXY'] = 'http://127.0.0.1:1'
$start.EnvironmentVariables['DOTNET_BUNDLE_EXTRACT_BASE_DIR'] = Join-Path $temp 'bundle'
$start.EnvironmentVariables['TEMP'] = $temp
$start.EnvironmentVariables['TMP'] = $temp
$timer = [Diagnostics.Stopwatch]::StartNew()
$process = [Diagnostics.Process]::Start($start)
try {
    $windowMs = $null
    $ini = Join-Path $game 'PCL.ini'
    while ($timer.Elapsed.TotalSeconds -lt 45) {
        $process.Refresh()
        if ($process.HasExited) { throw "主窗口加载前已退出，见 $TestRoot" }
        if (!$windowMs -and $process.MainWindowHandle -ne [IntPtr]::Zero -and
            (!$OfflineDirectory -or (Test-Path -LiteralPath $ini))) { $windowMs = $timer.ElapsedMilliseconds }
        if ($windowMs -and (Test-Path -LiteralPath $ini) -and
            (Select-String -LiteralPath $ini -Pattern '^Version:Demo$' -Quiet)) { break }
        Start-Sleep -Milliseconds 50
    }
    if (!$windowMs -or $timer.Elapsed.TotalSeconds -ge 45) { throw "加载主窗口或识别演示实例超时，见 $TestRoot" }
    Start-Sleep -Milliseconds 1000
    if (!$process.CloseMainWindow() -or !$process.WaitForExit(20000) -or $process.ExitCode -ne 0) {
        throw "单文件程序未正常退出，见 $TestRoot"
    }
    if (Test-Path -LiteralPath "$app\PCL") { throw "首次启动意外创建了旧目录 $app\PCL" }
    $localConfig = Join-Path $launcherData 'config.v1.yml'
    if (!(Test-Path -LiteralPath $localConfig -PathType Leaf) -or (Get-Item -LiteralPath $localConfig).Length -eq 0) {
        throw "首次启动未写入本地配置 $localConfig"
    }
    foreach ($name in @('Log','Pictures','Musics')) {
        if (!(Test-Path -LiteralPath "$launcherData\$name" -PathType Container)) {
            throw "首次启动未创建目录 $launcherData\$name"
        }
    }
    $logs = Get-ChildItem -LiteralPath "$launcherData\Log" -File -Filter '*.log'
    if (!$logs -or !($logs | Select-String -SimpleMatch '第三阶段加载用时' -Quiet) -or
        ($logs | Select-String -Pattern 'NullReferenceException|PageChangeActual|XamlParseException' -Quiet)) {
        throw "主窗口日志未通过检查，见 $TestRoot"
    }
    if ($DotnetRoot -and !(Test-Path -LiteralPath "$launcherData\app" -PathType Container)) {
        throw "未找到本机引导程序展开的应用目录。"
    }
    if ($OfflineDirectory -and !(Test-Path -LiteralPath "$launcherData\runtime\dotnet\win-x64\10.0.16" -PathType Container)) {
        throw '未触发首次离线部署，请使用没有系统 .NET 10 桌面运行库的虚拟机。'
    }
    if ($DotnetRoot -and (Test-Path -LiteralPath "$launcherData\runtime")) { throw '已有运行库时不应再部署私有运行库。' }
    $windowMs | Set-Content -LiteralPath "$TestRoot\evidence\window-ms.txt" -Encoding ASCII
    return $windowMs
}
finally {
    if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
    $process.Dispose()
}
