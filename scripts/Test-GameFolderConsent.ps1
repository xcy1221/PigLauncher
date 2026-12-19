#requires -Version 5.1
<#
.SYNOPSIS
在 Win Docker 的交互式桌面检查首次游戏目录确认。仅控制脚本自己启动的进程。
.EXAMPLE
.\Test-GameFolderConsent.ps1 -Executable .\PigLauncher.exe -TestRoot C:\PL\case01 -DotnetRoot C:\PL\dotnet
.DESCRIPTION
使用新目录和已核验的 x64 .NET 10 桌面运行库。可用 -Scenario Skip、Copy、UseHere 或 Relocated 分开执行。
Skip 会在同一目录重开。Copy 只打开迁移界面并检查预填内容，不执行复制。
#>
param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][string]$TestRoot,
    [Parameter(Mandatory)][string]$DotnetRoot,
    [ValidateSet('Skip','Copy','UseHere','Relocated')][string[]]$Scenario = @('Skip','Copy','UseHere','Relocated')
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationTypes, UIAutomationClient
$Executable = (Get-Item -LiteralPath $Executable -ErrorAction Stop).FullName
$DotnetRoot = (Get-Item -LiteralPath $DotnetRoot -ErrorAction Stop).FullName
$TestRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($TestRoot).TrimEnd('\')
if ($TestRoot -notmatch '^[A-Za-z]:\\' -or (Test-Path -LiteralPath $TestRoot)) {
    throw '必须指定全新的本机隔离测试目录。'
}
foreach ($path in @($TestRoot, $Executable, $DotnetRoot)) {
    $part = $path
    while ($part) {
        if ((Test-Path -LiteralPath $part) -and ([IO.File]::GetAttributes($part) -band [IO.FileAttributes]::ReparsePoint)) {
            throw "路径不能经过目录联接或符号链接 $part"
        }
        $part = [IO.Path]::GetDirectoryName($part)
    }
}
if (!(Test-Path -LiteralPath "$DotnetRoot\shared\Microsoft.WindowsDesktop.App" -PathType Container)) {
    throw 'DotnetRoot 应指向含 shared\Microsoft.WindowsDesktop.App 的运行库根目录。'
}

# 包含根目录本身，临时创建后又删除文件也可能改变目录的写入时间。
function Get-HistorySnapshot([string]$Directory) {
    $files = @(Get-Item -Force -LiteralPath $Directory) + @(Get-ChildItem -LiteralPath $Directory -Force -Recurse)
    foreach ($file in ($files | Sort-Object FullName)) {
        $file.Refresh()
        if (!$file.Exists -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "测试目录中出现链接或文件丢失 $($file.FullName)"
        }
        $hash = if ($file.PSIsContainer) { 'DIR' } else { (Get-FileHash -LiteralPath $file.FullName).Hash }
        "$($file.FullName)|$hash|$($file.CreationTimeUtc.Ticks)|$($file.LastWriteTimeUtc.Ticks)"
    }
}

function Assert-History($Case, [string]$Step) {
    $current = @(foreach ($dir in $Case.Protected) { Get-HistorySnapshot $dir })
    $diff = Compare-Object -ReferenceObject $Case.Before -DifferenceObject $current -CaseSensitive
    if ($diff) {
        $diff | ConvertTo-Json | Set-Content -LiteralPath "$($Case.Root)\evidence\$Step-diff.json" -Encoding UTF8
        throw "$Step 旧游戏目录的内容、结构或时间被改变，见 $($Case.Root)\evidence"
    }
    $current | Set-Content -LiteralPath "$($Case.Root)\evidence\$Step-tree.txt" -Encoding UTF8
}

function New-GameFixture([string]$Directory) {
    foreach ($leaf in 'saves\共享世界','versions\Demo\saves\独立世界','versions\Demo\PCL') {
        [IO.Directory]::CreateDirectory((Join-Path $Directory $leaf)) | Out-Null
    }
    foreach ($leaf in 'saves\共享世界\level.dat','versions\Demo\saves\独立世界\level.dat') {
        [IO.File]::WriteAllText((Join-Path $Directory $leaf), [guid]::NewGuid().ToString())
    }
    [IO.File]::WriteAllText("$Directory\PCL.ini", "Version:Demo" + [Environment]::NewLine)
    [IO.File]::WriteAllText("$Directory\versions\Demo\PCL\config.v1.yml", "IsStar: true" + [Environment]::NewLine)
    [IO.File]::WriteAllText("$Directory\versions\Demo\Demo.json",
        '{"id":"Demo","type":"release","clientVersion":"1.21.1","releaseTime":"2024-08-08T00:00:00Z","time":"2024-08-08T00:00:00Z","mainClass":"net.minecraft.client.main.Main","assets":"17","logging":{},"libraries":[],"arguments":{"game":[],"jvm":[]}}')
}

function New-ConsentCase([string]$Name) {
    $base = Join-Path $TestRoot $Name
    New-Item -ItemType Directory -Path $base | Out-Null
    $app = Join-Path $base 'app'
    foreach ($leaf in 'app\.piglauncher','config','evidence','temp') {
        [IO.Directory]::CreateDirectory((Join-Path $base $leaf)) | Out-Null
    }
    [IO.File]::Copy($Executable, "$app\PigLauncher.exe", $false)
    $external = "$base\旧游戏\.minecraft"
    $protected = @($external)
    if ($Name -in 'Skip','Relocated') { $protected += "$app\.minecraft" }
    foreach ($dir in $protected) { New-GameFixture $dir }
    $entry = "旧目录>$external\"
    $globalConfig = @{ SystemEula=$true; SystemTelemetry=$false; SystemNetEnableDoH=$false; LaunchFolders=$entry }
    [IO.File]::WriteAllText("$base\config\config.v1.json", ($globalConfig | ConvertTo-Json))
    $local = "$app\.piglauncher\config.v1.yml"
    $quoted = $external.Replace("'", "''")
    [IO.File]::WriteAllLines($local, [string[]]@("LaunchFolderSelect: '$quoted\'", "LaunchInstanceSelect: Demo"))
    if ($Name -eq 'Relocated') {
        [IO.File]::WriteAllLines($local, [string[]]@("PigFolderHome: '$base\previous-app'", 'PigFolderChoiceMade: true',
            'PigHistoryReviewed: true', 'LaunchFolders: .minecraft>$.minecraft\', 'LaunchFolderSelect: $.minecraft\', 'LaunchInstanceSelect: Demo'))
    }
    $before = @(foreach ($dir in $protected) { Get-HistorySnapshot $dir })
    $before | Set-Content -LiteralPath "$base\evidence\before-tree.txt" -Encoding UTF8
    [pscustomobject]@{
        Root=$base; App=$app; Local=$local; Name=$Name; External=$external; Entry=$entry
        Protected=$protected; Before=$before
    }
}

function Start-ConsentProcess($Case) {
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = "$($Case.App)\PigLauncher.exe"
    $start.WorkingDirectory = $Case.App
    $start.UseShellExecute = $false
    $start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    foreach ($key in @($start.EnvironmentVariables.Keys)) {
        if ($key -match '^(PCL_|PIGLAUNCHER_|DOTNET_|CORECLR_|COR_)') { $start.EnvironmentVariables.Remove($key) }
    }
    $start.EnvironmentVariables['PIGLAUNCHER_TEST_ROOT'] = $Case.Root
    $start.EnvironmentVariables['PIGLAUNCHER_TEST_DOTNET'] = $DotnetRoot
    $start.EnvironmentVariables['PIGLAUNCHER_TEST_PROXY'] = 'http://127.0.0.1:1'
    $start.EnvironmentVariables['TEMP'] = "$($Case.Root)\temp"
    $start.EnvironmentVariables['TMP'] = "$($Case.Root)\temp"
    [Diagnostics.Process]::Start($start)
}

function Find-ControlById($Window, [string]$Id) {
    $property = [Windows.Automation.AutomationElement]::AutomationIdProperty
    $condition = [Windows.Automation.PropertyCondition]::new($property, $Id)
    $Window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}

# WPF 的有主窗口对话框可能在桌面根下，也可能作为主窗口子节点出现。
function Get-LauncherWindows($Process) {
    $Process.Refresh()
    if ($Process.HasExited) { throw "启动器提前退出，退出码 $($Process.ExitCode)" }
    $own = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, [int]$Process.Id)
    $isWindow = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Window)
    $desktop = [Windows.Automation.AutomationElement]::RootElement
    foreach ($window in $desktop.FindAll([Windows.Automation.TreeScope]::Children, $own)) {
        try {
            foreach ($child in $window.FindAll([Windows.Automation.TreeScope]::Descendants, $isWindow)) {
                if ($child.Current.ProcessId -eq $Process.Id) { $child }
            }
            $window
        } catch [Windows.Automation.ElementNotAvailableException] {
            # 正在切换窗口，下一次轮询重新取元素。
        }
    }
}

function Wait-LauncherControl($Process, [string]$Id, [string]$Title = '') {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.Elapsed.TotalSeconds -lt 55) {
        $seen = @()
        foreach ($window in (Get-LauncherWindows $Process)) {
            try {
                $seen += $window.Current.Name
                $control = Find-ControlById $window $Id
                if ($control -and $control.Current.ProcessId -eq $Process.Id -and $control.Current.IsEnabled) {
                    # 无边框窗口的 UIA 标题可能为空。备用判定只接受本轮进程里的完整对话框。
                    if ($Title -and !$window.Current.Name.Contains($Title)) {
                        if ($Id -eq 'Next') {
                            if (!(Find-ControlById $window 'Source') -or !(Find-ControlById $window 'Target')) { continue }
                        } elseif (!(Find-ControlById $window 'Skip') -or !(Find-ControlById $window 'UseHere')) {
                            continue
                        }
                    }
                    return [pscustomobject]@{ Dialog=$window; Element=$control }
                }
            } catch [Windows.Automation.ElementNotAvailableException] { continue }
        }
        Start-Sleep -Milliseconds 200
    }
    throw "等待控件 $Id 超时。当前窗口 $($seen -join ' / ')"
}

function Invoke-LauncherButton($Control) {
    $Control.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Assert-CopyFields($Dialog, $Case) {
    $expected = @{Source=$Case.External; Target="$($Case.App)\.minecraft"}
    foreach ($id in $expected.Keys) {
        $field = Find-ControlById $Dialog $id
        if (!$field) { throw "未找到迁移路径 $id" }
        $value = $field.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
        if ($value.TrimEnd('\') -ine $expected[$id]) { throw "预填路径不符 $id $value" }
    }
    if (Find-ControlById $Dialog 'SwitchAfter') { throw '复制入口不应提供迁移后切换选项。' }
}

function Wait-LauncherReady($Process, [string]$Step) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $stable = $null
    while ($timer.Elapsed.TotalSeconds -lt 50) {
        $ready = $false
        foreach ($window in (Get-LauncherWindows $Process)) {
            try {
                $title = $window.Current.Name
                if ($title.Contains('发现已有游戏目录') -or (Find-ControlById $window 'Skip')) {
                    if ($Step -eq 'Reopen') { throw '重开时重复询问历史目录。' }
                    continue
                }
                if ($title.Contains('迁移配置与版本')) { continue }
                if ($window.Current.IsEnabled -and $window.Current.NativeWindowHandle -eq $Process.MainWindowHandle.ToInt64() -and
                    $Process.MainWindowHandle -ne [IntPtr]::Zero) { $ready = $true }
            } catch [Windows.Automation.ElementNotAvailableException] { continue }
        }
        if (!$ready) { $stable = $null }
        elseif ($null -eq $stable) { $stable = $timer.Elapsed.TotalSeconds }
        elseif ($timer.Elapsed.TotalSeconds - $stable -ge 4) { return }
        Start-Sleep -Milliseconds 200
    }
    throw "$Step 主窗口未就绪或仍有弹窗。"
}

# 仅解析本脚本构造的单行标量。忽略 PigPrevious*，它们不是已接入的目录。
function Get-ConfigField([string]$Path, [string]$Key) {
    $row = Select-String -LiteralPath $Path -Pattern "^$Key\s*:" -CaseSensitive -Encoding UTF8
    if (!$row) { return '' }
    $value = ($row.Line -split ':',2)[1].Trim()
    if ($value.StartsWith('"')) { return ($value | ConvertFrom-Json) }
    if ($value.StartsWith("'")) { return $value.Trim("'").Replace("''", "'") }
    $value
}

function Assert-SavedChoice($Case, [string]$Step) {
    $globalConfig = [IO.File]::ReadAllText("$($Case.Root)\config\config.v1.json") | ConvertFrom-Json
    if ($globalConfig.LaunchFolders -cne $Case.Entry) { throw "$Step 全局旧目录记录被修改。" }
    $previous = Get-ConfigField $Case.Local 'PigPreviousLaunchFolderSelect'
    $expectedPrevious = if ($Case.Name -eq 'Relocated') { '$.minecraft' } else { $Case.External }
    if ($previous.TrimEnd('\') -ine $expectedPrevious -or (Get-ConfigField $Case.Local 'PigPreviousLaunchInstanceSelect') -cne 'Demo') {
        throw "$Step 旧本地选择未按预期保存为历史记录。"
    }
    $selected = (Get-ConfigField $Case.Local 'LaunchFolderSelect').Replace('$', ($Case.App + '\')).TrimEnd('\')
    $folders = (Get-ConfigField $Case.Local 'LaunchFolders').Replace('$', ($Case.App + '\'))
    $paths = @(foreach ($entry in ($folders -split '\|')) {
        if ($entry.Contains('>')) { ($entry -split '>',2)[1].TrimEnd('\') }
    })
    if ($Case.Name -eq 'UseHere') {
        if ($selected -ine $Case.External -or $paths -notcontains $Case.External) { throw '确认后没有接入并选择旧目录。' }
    } else {
        $targets = if ($Case.Name -in 'Skip','Relocated') { "$($Case.App)\.minecraft-PL", "$($Case.App)\.minecraft-PL-2" } else { "$($Case.App)\.minecraft" }
        if (($targets -notcontains $selected) -or $paths.Count -ne 1 -or $paths[0] -ine $selected -or
            !(Test-Path -LiteralPath "$selected\versions" -PathType Container)) {
            throw "$Step 期望仅使用独立目录，实际选中 $selected，列表 $folders"
        }
        if (Test-Path -LiteralPath "$selected\versions\Demo") { throw '未确认复制却已出现旧实例。' }
    }
    if ((Get-ConfigField $Case.Local 'PigFolderChoiceMade') -ine 'true' -or
        (Get-ConfigField $Case.Local 'PigHistoryReviewed') -ine 'true' -or
        (Get-ConfigField $Case.Local 'PigFolderHome') -ine $Case.App) {
        throw "$Step 未保存已选择标记。"
    }
    return $selected
}

function Invoke-ConsentCheck($Case, [string]$Step) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $process = Start-ConsentProcess $Case
    try {
        if ($Step -ne 'Reopen') {
            $buttonId = if ($Step -eq 'Relocated') { 'Skip' } else { $Step }
            $choice = Wait-LauncherControl $process $buttonId '发现已有游戏目录'
            Assert-History $Case "$Step-before"
            Invoke-LauncherButton $choice.Element
            if ($Step -eq 'Copy') {
                $editor = Wait-LauncherControl $process 'Next' '迁移配置与版本'
                Assert-CopyFields $editor.Dialog $Case
                Assert-History $Case 'Copy-scan'
                $editor.Dialog.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
            } elseif ($Step -eq 'UseHere') {
                $confirm = Wait-LauncherControl $process 'ConfirmHere'
                Assert-History $Case 'UseHere-before-confirm'
                Invoke-LauncherButton $confirm.Element
            }
        }
        Wait-LauncherReady $process $Step
        if (!$process.CloseMainWindow() -or !$process.WaitForExit(20000) -or $process.ExitCode -ne 0) {
            throw "$Step 主窗口未正常退出。"
        }
    } finally {
        try {
            if (!$process.HasExited) { $process.Kill(); $null = $process.WaitForExit(10000) }
        } finally { $process.Dispose() }
    }
    if ($Step -ne 'UseHere') { Assert-History $Case "$Step-after" }
    else {
        # 接入后可写入实例设置和缓存，存档、版本清单仍须保持不变。
        $protected = @(Get-HistorySnapshot $Case.External | Where-Object { $_ -match '\\(?:saves\\|Demo\.json\|)' })
        $original = @($Case.Before | Where-Object { $_ -match '\\(?:saves\\|Demo\.json\|)' })
        if (Compare-Object -ReferenceObject $original -DifferenceObject $protected -CaseSensitive) {
            throw '原地接入时版本清单或存档被改变。'
        }
    }
    $selected = Assert-SavedChoice $Case $Step
    [pscustomobject]@{
        Check=$Step; Selected=$selected; Milliseconds=$timer.ElapsedMilliseconds
        UnchangedBeforeConsent=$true; GlobalHistoryPreserved=$true
        ProtectedAfterClose=$(if ($Step -eq 'UseHere') { 'SavesAndManifest' } else { 'EntireSourceTrees' })
    }
}

New-Item -ItemType Directory -Path $TestRoot | Out-Null
$evidence = New-Item -ItemType Directory -Path "$TestRoot\evidence"
$checks = [Collections.Generic.List[object]]::new()
try {
    foreach ($name in $Scenario) {
        $fixture = New-ConsentCase $name
        $result = Invoke-ConsentCheck $fixture $name
        $checks.Add($result)
        Write-Output "$name 通过 $($result.Selected)"
        if ($name -eq 'Skip') {
            $next = Invoke-ConsentCheck $fixture 'Reopen'
            if ($result.Selected -ine $next.Selected) { throw '重开后默认目录改变。' }
            $checks.Add($next)
            Write-Output "Reopen 通过 $($next.Selected)"
        }
    }
} finally {
    [ordered]@{ ExecutableSHA256=(Get-FileHash -LiteralPath $Executable).Hash; Checks=$checks } |
        ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$evidence\summary.json" -Encoding UTF8
}
Write-Output "游戏目录确认检查通过，证据位于 $evidence"
