#requires -Version 7.3
param(
    [Parameter(Mandatory)][string]$PackageDirectory,
    [Parameter(Mandatory)][string]$Tag
)
$ErrorActionPreference = 'Stop'
$version = & (Join-Path $PSScriptRoot 'Get-ReleaseVersion.ps1') -ExpectedTag $Tag
$prerelease = $version.IsPrerelease.ToString().ToLowerInvariant()
$title = "猪咪启动器 $($version.Version)"
$endpoint = "repos/$env:GH_REPO/releases"
# 单包工作流只接管自己生成的临时附件。旧的双包草稿和中断记录需人工核对。
$temporaryName = '^(?:pending|previous)-native-[0-9a-f]{32}-(?:PigLauncher\.exe|SHA256SUMS\.txt)$'

# 本地 EXE 和唯一一条校验记录全部通过后再访问草稿。
$files = [ordered]@{}
foreach ($name in 'PigLauncher.exe', 'SHA256SUMS.txt') {
    $file = Get-Item -LiteralPath (Join-Path $PackageDirectory $name)
    if ($file.Name -cne $name -or $file.PSIsContainer -or !$file.Length) { throw "附件无效 $name" }
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $files[$name] = @{ Path = $file.FullName; Hash = $hash; Size = $file.Length }
}
$lines = @(Get-Content -LiteralPath $files['SHA256SUMS.txt'].Path -Encoding ASCII)
if ($lines.Count -ne 1 -or $lines[0] -cne "$($files['PigLauncher.exe'].Hash)  PigLauncher.exe") {
    throw '本地校验清单必须只包含一条匹配 PigLauncher.exe 的 SHA-256 记录。'
}

$notes = Get-Content -LiteralPath (Join-Path $PSScriptRoot "../releases/$($version.Version).md") -Raw -Encoding UTF8
$commit = git -C $PSScriptRoot rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw '无法读取源码提交。' }
$runUrl = "$env:GITHUB_SERVER_URL/$env:GH_REPO/actions/runs/$env:GITHUB_RUN_ID"
$bodyFile = Join-Path $env:RUNNER_TEMP 'release-notes.md'
[IO.File]::WriteAllText($bodyFile, $notes + "`n`n自动构建记录 $runUrl`n源码提交 $commit`n", [Text.UTF8Encoding]::new($false))

function Invoke-ReleaseGh {
    $output = & gh @args
    if ($LASTEXITCODE -ne 0) { throw "gh $($args[0]) $($args[1]) 失败。请保留草稿并重跑工作流。" }
    $output
}

function Find-ReleaseId {
    # 列表查询失败时立即停止。只有明确不存在目标版本才创建草稿。
    Invoke-ReleaseGh api "$($endpoint)?per_page=100" --paginate --jq ".[] | select(.tag_name == `"$Tag`") | .id"
}

function Get-ReleaseDraft {
    $draft = Invoke-ReleaseGh api "$endpoint/$releaseId" | ConvertFrom-Json
    if (!$draft.draft -or $draft.tag_name -cne $Tag -or $draft.id -ne $releaseId) {
        throw '仅允许修改目标标签的未发布草稿。'
    }
    foreach ($asset in $draft.assets) {
        if ($asset.name -cnotin $files.Keys -and $asset.name -cnotmatch $temporaryName) {
            throw "草稿包含非工作流附件 $($asset.name)，请先人工核对。"
        }
    }
    $draft
}

function Get-VerifiedAsset($Draft, $Name, $RemoteName) {
    $assets = @($Draft.assets | Where-Object name -ceq $RemoteName)
    if ($assets.Count -ne 1 -or $assets[0].state -ne 'uploaded' -or
        $assets[0].size -ne $files[$Name].Size -or $assets[0].digest -cne "sha256:$($files[$Name].Hash)") {
        throw "远程附件缺失或校验失败 $RemoteName"
    }
    $assets[0]
}

function Assert-DraftAsset($Asset, [switch]$CheckPackage) {
    $current = Get-ReleaseDraft
    if (!($current.assets | Where-Object { $_.id -eq $Asset.id -and $_.name -ceq $Asset.name })) {
        throw '草稿附件已被其他人修改，请核对后重试。'
    }
    if ($CheckPackage) {
        foreach ($name in $files.Keys) { $null = Get-VerifiedAsset $current $name $name }
    }
}

function Rename-DraftAsset($Asset, $Name) {
    Assert-DraftAsset $Asset
    Invoke-ReleaseGh api "$endpoint/assets/$($Asset.id)" --method PATCH -f "name=$Name" --silent
}

$ids = @(Find-ReleaseId)
if (!$ids.Count) {
    Invoke-ReleaseGh release create $Tag --draft --verify-tag "--prerelease=$prerelease" --title $title --notes-file $bodyFile
    # 新建草稿可能稍后才出现在列表中。只重试空结果，不重复创建或忽略 API 错误。
    foreach ($delay in 0, 1, 2, 4, 8) {
        if ($delay) { Start-Sleep -Seconds $delay }
        $ids = @(Find-ReleaseId)
        if ($ids.Count) { break }
    }
}
if ($ids.Count -ne 1) { throw '未找到唯一的目标 Release。' }
$releaseId = [long]$ids[0]
$null = Get-ReleaseDraft

# 上传期间保留旧附件的名称和内容。任何中断都可以从同一草稿重跑。
$batch = 'native-' + [Guid]::NewGuid().ToString('N')
$staged = @{}
$uploads = foreach ($name in $files.Keys) {
    $staged[$name] = "pending-$batch-$name"
    $path = Join-Path $env:RUNNER_TEMP $staged[$name]
    Copy-Item -LiteralPath $files[$name].Path -Destination $path
    $path
}
Invoke-ReleaseGh release upload $Tag @uploads
$draft = Get-ReleaseDraft
$candidates = @{}
foreach ($name in $files.Keys) {
    $candidates[$name] = Get-VerifiedAsset $draft $name $staged[$name]
}

# 两个临时附件全部通过后再替换。改名中断时可通过 previous-native-* 找回原附件。
foreach ($name in $files.Keys) {
    foreach ($old in $draft.assets | Where-Object name -eq $name) {
        Rename-DraftAsset $old "previous-$batch-$name"
    }
    Rename-DraftAsset $candidates[$name] $name
}
$draft = Get-ReleaseDraft
foreach ($name in $files.Keys) { $null = Get-VerifiedAsset $draft $name $name }
Invoke-ReleaseGh release edit $Tag --draft "--prerelease=$prerelease" --title $title --notes-file $bodyFile

# 只清理本工作流的临时附件，保留其他来源的文件。
$draft = Get-ReleaseDraft
if ($draft.prerelease -ne $version.IsPrerelease) { throw '草稿预览标志不匹配。' }
foreach ($asset in $draft.assets | Where-Object { $_.name -cmatch $temporaryName }) {
    Assert-DraftAsset $asset -CheckPackage
    Invoke-ReleaseGh api "$endpoint/assets/$($asset.id)" --method DELETE --silent
}
$draft = Get-ReleaseDraft
if ($draft.prerelease -ne $version.IsPrerelease -or $draft.assets.Count -ne $files.Count) {
    throw '草稿状态或附件数量异常，请检查后重新运行工作流。'
}
foreach ($name in $files.Keys) { $null = Get-VerifiedAsset $draft $name $name }
Write-Output '已核对草稿、PigLauncher.exe 和 SHA256SUMS.txt。'
