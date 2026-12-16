# 猪咪启动器（PigLauncher）

基于 PCL CE 维护的 Minecraft Java 版 Windows 启动器。

[下载预览版](https://github.com/xcy1221/PigLauncher/releases/tag/v0.1.0-preview.3) · [版本说明](releases/0.1.0-preview.3.md) · [问题反馈](https://github.com/xcy1221/PigLauncher/issues)

## 主要功能

- Minecraft 实例、Java 和常用模组加载器管理。
- CurseForge / Modrinth 资源搜索与整合包安装。
- 默认官方下载源，文件、版本列表与社区资源可分别选择镜像策略。
- 猪咪粉主题、首页场景插画与可旋转的经典 3D 猪咪。
- 实例搜索、收藏，以及按游戏版本或加载器分类。

## 新界面使用指南

| 入口 | 可用操作 |
|---|---|
| 启动 | 点实例名或按 Ctrl+K，按名称、游戏版本或加载器搜索。方向键选中，回车切换，Esc 收起。也可以点下方的卡片切换实例、点星标收藏。没有实例时，可直接下载游戏或添加已有游戏目录。 |
| 实例库 | Ctrl+F 搜索，按收藏、安装未完成或错误状态筛选，可一键清除条件。聚焦实例后按回车选用，Shift+F10 打开操作菜单。可直接启动、管理、打开目录或查看安装报告。F11 查看隐藏实例。 |
| 下载 | 搜索时精确匹配的版本优先显示，按回车进入配置，Esc 返回并保留搜索。版本和加载器沿用内置图标，加载失败的组件可单独重试。在底栏核对所选组件、修改实例名并开始下载。 |
| 工具 | 对照当前实例使用服务器查询、头像生成、创建快捷方式等常用功能。 |
| 右上角 | 进入任务、设置或账号与皮肤面板。首次使用可直接选择微软、第三方或离线登录。启动游戏时自动显示启动进度和取消入口。 |
| 任务 | 查看下载进度或取消任务。没有任务时可直接进入游戏安装或整合包页面。 |
| 设置 → 首页与猪咪 | 预览当前场景，开启或关闭“优先使用场景插画”。首页右下角的调色盘也能切换背景。 |

默认首页的背景选择“跟随实例类型”时，原版、NeoForge、Fabric、Forge、Quilt 和 OptiFine 各用一张带猪咪的场景插画。Legacy Fabric 共用 Fabric 的布卷插画。固定风景和暂时没有插画的实例继续使用经典 3D 猪咪。

**切回旧版**时，在“设置 → 首页与猪咪”关闭“优先使用场景插画”，即可恢复旋转、大小和角度设置。重新开启后原参数仍会保留。关闭“在首页显示猪咪”会同时隐藏插画中的猪咪与 3D 模型。

首页下方卡片、实例切换列表和实例库仍按类型显示无猪咪的缩略图。原版、快照、Forge、Fabric、NeoForge、Quilt 和 OptiFine 各有一套，Legacy Fabric 沿用 Fabric，其他类型使用云海浮岛。实例库保留已有自定义图标角标。下载页和版本信息小图标继续使用内置图标。

从这版起，启动器在原有启动次数增加时记录该实例的上次游玩时间。老实例沿用已有次数，缺少日期时显示“其他实例”，不推算历史日期。自定义主页保留精简启动区和原有内容。

## 下载与运行

1. 下载 Release 中的 Windows x64 `PigLauncher.exe`。
2. 运行 `PigLauncher.exe`。
3. 准备 Java，或通过启动器下载所需版本。

支持 Windows 10 1809 及以上的 x64 系统；发布包已包含 .NET 运行时。文件完整性可通过 Release 中的 `SHA256SUMS.txt` 校验。

部分图片使用 WebP；系统缺少解码支持时，可能影响缩略图或背景显示。程序会提供相应提示。

## 受限文件与整合包

CurseForge 不允许第三方下载或未提供 API 下载地址的文件，需要前往官网手动下载。

整合包遇到这类文件时，会保留实例和已下载内容，标记“安装未完成”，并生成 `PCL/CurseForgeManualDownloads.html`。清单包含文件名、官网链接和放置位置；补齐前整合包可能无法正常运行。

## 从源码构建

使用项目内工具链：

```powershell
./scripts/Install-ProjectTools.ps1
./scripts/dotnet.ps1 build "dev/PCL-CE/Plain Craft Launcher 2/Plain Craft Launcher 2.csproj" -c Release '-p:Platform=x64'
```

开发环境需要 .NET SDK，固定版本见 `global.json`。脚本将工具和缓存放入 `.local/`，只设置当前进程的环境变量。

本地打包：

```powershell
./scripts/New-ReleasePackage.ps1
```

在仓库根目录运行[隔离测试脚本](scripts/Start-PigLauncherTest.ps1)可体验本地包。Windows 自带的 PowerShell 若默认限制脚本，可用以下命令，仅对该进程设置执行策略。

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File ".\scripts\Start-PigLauncherTest.ps1"
```

脚本优先选择当前版本最新的本地单文件包，启动前核对 SHA-256。修改源码后请先重新打包。运行时不加载日常账号或实例。关闭窗口后等脚本完成清理，测试记录保存在 `.local\functional-tests\<运行编号>\evidence`。

对比旧界面时，在命令末尾加 `-BuildId yyyyMMdd-HHmmss`，使用 `.local\releases\<版本标签>-win-x64\` 下实际存在的构建目录名。此参数只影响本次运行，找不到指定构建时脚本会停止。省略编号且没有本地包时会提示并使用 `dev\PigLauncher`。也可单独指定 `-UseDevBuild` 测试开发版。

服务参数与 CI 配置见 [服务配置](SERVICE-CONFIGURATION.md)。账号、本地配置、工具链和游戏实例不纳入源码。

## 目录与文档

| 路径 | 内容 |
|---|---|
| `dev/PCL-CE/` | 启动器源码 |
| `scripts/` | 构建、打包与功能检查工具 |
| `assets/` | 品牌图片素材 |
| `releases/` | 版本说明 |

[版本规则](VERSIONING.md) · [开发路线](ROADMAP.md) · [验证范围](VALIDATION.md) · [下载策略](RESOURCE-DOWNLOAD.md) · [许可与来源](LICENSES.md)

当前版本见 [VERSION](VERSION)，维护状态见 [STATUS.md](STATUS.md)。项目由 [xcy1221](https://github.com/xcy1221) 维护，基于 PCL CE v2.15.1；上游版权和组件声明保留。
