#requires -Version 5.1
param(
    [Parameter(Mandatory)][string]$Managed,
    [Parameter(Mandatory)][string]$DotnetRoot,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$native = Join-Path $root 'native\bootstrap'
$project = Join-Path $root 'dev\PCL-CE\Plain Craft Launcher 2'
$meta = & (Join-Path $PSScriptRoot 'Get-ReleaseVersion.ps1')
$version = $meta.Version
$fileVersion = $meta.BaseVersion + '.0'
$numeric = $fileVersion.Replace('.', ',')
$Managed = (Resolve-Path -LiteralPath $Managed).Path
$Output = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $Output) { throw "输出已存在 $Output" }
$build = Join-Path (Split-Path -Parent $Managed) ('native-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $build | Out-Null

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (!(Test-Path -LiteralPath $vswhere)) { throw '请安装 Visual Studio C++ 桌面开发工具。' }
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw '缺少 MSVC x64 编译器，请安装 Visual Studio C++ 桌面开发工作负载。' }
$hostPack = Get-ChildItem -Directory (Join-Path $DotnetRoot 'packs\Microsoft.NETCore.App.Host.win-x64') |
    Where-Object { $_.Name -match '^10\.0\.\d+$' } | Sort-Object { [Version]$_.Name } -Descending | Select-Object -First 1
if (!$hostPack) { throw '缺少 .NET 10 win-x64 宿主开发包。' }
$headers = Join-Path $hostPack.FullName 'runtimes\win-x64\native'
$rc = Join-Path $build 'bootstrap.rc'
$res = Join-Path $build 'bootstrap.res'
$list = Join-Path $build 'payload.txt'
$managedConfig = Get-Content -LiteralPath "$Managed\Plain Craft Launcher 2.runtimeconfig.json" -Raw -Encoding UTF8 | ConvertFrom-Json
$frameworks = $managedConfig.runtimeOptions.frameworks.name
if ('Microsoft.NETCore.App' -notin $frameworks -or 'Microsoft.WindowsDesktop.App' -notin $frameworks) {
    throw '托管入口必须依赖 .NET 10 桌面运行库。'
}
foreach ($file in @('PCL.Core.dll','Plain Craft Launcher 2.dll','e_sqlite3.dll','dtls_native.dll')) {
    if (!(Test-Path -LiteralPath (Join-Path $Managed $file) -PathType Leaf)) { throw "缺少 $file" }
}
$manifest = [Text.StringBuilder]::new()
$assets = [Text.StringBuilder]::new()
$resourceId = 1000
foreach ($file in (Get-ChildItem -LiteralPath $Managed -File -Recurse | Sort-Object FullName)) {
    if ($file.Extension -eq '.pdb') { continue }
    $name = $file.FullName.Substring($Managed.Length+1).Replace('\','/')
    if ($name -notmatch '^(?:[^/]+/)?[^/]+\.dll$|^Plain Craft Launcher 2\.(deps|runtimeconfig)\.json$') {
        throw "托管发布目录含有计划外文件 $name"
    }
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    [void]$manifest.Append($hash).Append([char]9).Append($name).Append([char]10)
    [void]$assets.AppendLine(('{0} RCDATA "{1}"' -f $resourceId, $file.FullName.Replace('\','/')))
    ++$resourceId
}
$utf8 = [Text.UTF8Encoding]::new($false)
[IO.File]::WriteAllText($list, $manifest.ToString(), $utf8)
$resourceText = @"
#pragma code_page(65001)
#include <windows.h>
#include <commctrl.h>
1 ICON "$($project.Replace('\','/'))/Images/icon.ico"
1 RT_MANIFEST "$($project.Replace('\','/'))/app.manifest"
1 VERSIONINFO
FILEVERSION $numeric
PRODUCTVERSION $numeric
FILEOS VOS_NT_WINDOWS32
FILETYPE VFT_APP
BEGIN
  BLOCK "StringFileInfo"
  BEGIN
    BLOCK "080404b0"
    BEGIN
      VALUE "CompanyName", "xcy1221\0"
      VALUE "FileDescription", "猪咪启动器（PigLauncher）\0"
      VALUE "FileVersion", "$fileVersion\0"
      VALUE "OriginalFilename", "PigLauncher.exe\0"
      VALUE "ProductName", "PigLauncher\0"
      VALUE "ProductVersion", "$version\0"
      VALUE "LegalCopyright", "Copyright © 2026 xcy1221. Based on PCL CE.\0"
    END
  END
  BLOCK "VarFileInfo"
  BEGIN
    VALUE "Translation", 0x0804, 1200
  END
END
$(Get-Content -LiteralPath "$native\dialog.rc" -Raw -Encoding UTF8)
900 RCDATA "$($list.Replace('\','/'))"
$($assets.ToString())
"@
[IO.File]::WriteAllText($rc, $resourceText, $utf8)
$sources = @(Get-ChildItem -LiteralPath $native -File -Filter '*.cpp' | Sort-Object Name | ForEach-Object { $_.FullName })
$envBackup = @{}
foreach ($name in @('PATH','INCLUDE','LIB','LIBPATH')) { $envBackup[$name] = [Environment]::GetEnvironmentVariable($name) }
Push-Location -LiteralPath $build
try {
    # 仅读取 VS 开发环境中的编译路径，避免将环境改动带回后续发布步骤。
    $vsDevCmd = Join-Path $vs 'Common7\Tools\VsDevCmd.bat'
    $settings = & $env:ComSpec /d /c "call `"$vsDevCmd`" -no_logo -arch=x64 -host_arch=x64 >nul && set"
    if ($LASTEXITCODE) { throw '初始化 MSVC 环境失败。' }
    foreach ($item in $settings) {
        if ($item -match '^(PATH|INCLUDE|LIB|LIBPATH)=(.*)$') {
            [Environment]::SetEnvironmentVariable($Matches[1], $Matches[2], 'Process')
        }
    }
    & rc.exe /nologo /c65001 /fo $res $rc
    if ($LASTEXITCODE) { throw '编译启动器资源失败。' }
    & cl.exe /nologo /std:c++20 /utf-8 /EHsc /W4 /O1 /MT /Gy /DUNICODE /D_UNICODE /DNOMINMAX /D_WIN32_WINNT=0x0A00 /I $headers @sources $res bcrypt.lib user32.lib gdi32.lib shell32.lib comctl32.lib winhttp.lib /link /SUBSYSTEM:WINDOWS /MACHINE:X64 /MANIFEST:NO /OPT:REF /OPT:ICF /INCREMENTAL:NO /DYNAMICBASE /NXCOMPAT "/OUT:$Output"
    if ($LASTEXITCODE) { throw '编译 C++ 引导程序失败。' }
    $dependencies = & dumpbin.exe /nologo /dependents $Output
    if ($LASTEXITCODE -or $dependencies -match '(MSVCP|VCRUNTIME|MSVCR)\d+.*\.dll') { throw '引导程序必须使用静态 C++ 运行库。' }
    $dependencies | Set-Content -LiteralPath "$build\dependencies.txt" -Encoding ASCII
} finally {
    Pop-Location
    foreach ($name in $envBackup.Keys) { [Environment]::SetEnvironmentVariable($name, $envBackup[$name],'Process') }
}
