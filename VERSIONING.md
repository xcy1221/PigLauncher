# 版本规则

PigLauncher 独立维护版本号，手动递增。本轮版本为 [0.1.0-preview.4](releases/0.1.0-preview.4.md)。开发期间用构建编号（`yyyyMMdd-HHmmss`）和 EXE 的 SHA-256 区分同一版本的不同包，已验证的编号见[验证范围](VALIDATION.md#当前开发构建)。

| 部分 | 递增时机 |
|---|---|
| 主版本 | 重大改版；`0` 表示项目仍处于早期开发阶段 |
| 次版本 | 新增一轮功能 |
| 修订号 | 已发布稳定版本的问题修复 |
| `preview.N` | 同一目标版本的第 N 次预览，N 从 1 开始 |

例：`0.1.0-preview.1` → `0.1.0-preview.2` → `0.1.0`；之后修复问题为 `0.1.1`，下一轮功能为 `0.2.0-preview.1`。数字不使用前导零。

根目录 `VERSION` 是仓库版本索引；修改下述元数据和主程序版本时同步该文件。维护状态另见 [STATUS.md](STATUS.md)。

## 更新说明与界面预览

每次发布由 Codex 对照上一个已公开版本撰写中文更新说明，保存在 `releases/<完整版本>.md`。先写玩家能感受到的变化、操作入口与修复，再说明必要的兼容性提示、已知问题和实际验证范围。

有可见的界面改动时，从本版运行窗口截取几张有代表性的图，每张配一句操作说明。使用贴近实际的示例实例，避开真实账号、个人目录、服务器地址和桌面内容。没有界面改动时可省略配图。

**先给维护者预览，再公开配图。** 将候选图和图注按发布顺序发到对话中，标出推荐组合。确认选图后再将选中的图片放入 Release 正文。未确认的候选图保留在本地，避免提前推送到公开仓库。配图不改变安装包或校验文件。

下载链接、更新要点和验证说明保持可见。截图和图注统一放在默认收起的 `<details>` 中，不加 `open` 属性。`<summary>` 标明「界面预览」和截图数量，读者可按需展开。

确认的截图按版本存入 `releases/images/<完整版本>/`。仓库内的说明用相对路径。公开 Release 前，将正文中的图片地址换成指向配图提交的完整链接，检查图片及折叠区域能正常显示。给已发布版本补图时，只更新文档与 Release 正文，保留原构建链接、源码提交、标签和附件。

## 设置与构建

1. 修改 `dev/PCL-CE/Plain Craft Launcher 2/metadata.json`：`base` 为 `x.y.z`，`suffix` 为 `preview.N`；稳定版将 `suffix` 设为 `""`。
2. 同步主程序 `csproj`：`Version` 为完整版本，`AssemblyVersion` 和 `FileVersion` 为 `x.y.z.0`。`upstream`、`code` 是上游及内部信息，不按此规则自动递增。
3. 新建对应的 `releases/<完整版本>.md`，提交源码并推送 `v<完整版本>` 标签。
4. [Build release](.github/workflows/release.yml) 从标签构建并核对版本与[服务配置](SERVICE-CONFIGURATION.md)。启动检查通过后，只向 **Release 草稿** 上传 Windows x64 标准版 `PigLauncher.exe` 和 `SHA256SUMS.txt`。手动运行时必须填写目标标签。

### 本地打包与 CI 验证

[打包脚本](scripts/New-ReleasePackage.ps1) 默认使用项目的 `.local/dotnet`，也可用 `-UseSystemDotnet` 选择系统 SDK。构建需要 [global.json](global.json) 指定的 .NET SDK、.NET 10 win-x64 宿主开发包和 Visual Studio C++ 桌面开发工具（含 x64 MSVC 和 Windows SDK）。

运行 `./scripts/New-ReleasePackage.ps1` 默认只打包并做静态校验，**不会在本机运行生成的 EXE**。脚本先按框架依赖模式发布 WPF 主程序，再由 [C++ 构建脚本](scripts/Build-NativeLauncher.ps1) 把程序集、依赖和逐文件 SHA-256 清单嵌入唯一的原生入口。C++ 运行库静态链接，.NET 10 桌面运行库由启动器在运行时检测和准备。脚本检查核心文件、运行库依赖及 EXE 版本，最终目录为 `.local/releases/<标签>-win-x64/<构建编号>/release/`。

CI 使用干净的标签检出目录，由工作流从唯一构建目录读取 EXE 和校验文件路径并写入 `GITHUB_OUTPUT`。手动重建时可在 `main` 上运行工作流并指定原标签。此时 Actions 显示工作流提交，实际构建源码以检出的标签、打包脚本和草稿记录的提交号为准。

CI 显式传入 `-VerifyStartup`。该参数会在构建目录下的 `startup-standard/` 启动一份隔离副本，使用构建所选的 .NET 环境，检查主窗口、演示实例识别、正常退出、`.piglauncher/` 数据目录和日志。检查失败会阻止发布。单独验证私有运行库部署或在线服务时，需另记测试结果。

[草稿同步脚本](scripts/Sync-ReleaseDraft.ps1) 先核对本地 EXE 和校验文件中的唯一一条记录，再上传两个临时附件，核对远端大小与 SHA-256 后依次改名。两份正式附件都通过校验后才清理本工作流的临时附件。中断时保留草稿，核对后可重跑同一标签。遇到已公开版本、旧双包草稿或未知附件时停止，留待人工核对。

### 测试脚本如何选择构建

[Start-PigLauncherTest.ps1](scripts/Start-PigLauncherTest.ps1) 会在执行脚本的机器上启动程序。项目测试只在 Win Docker 内运行。脚本不会拉取源码、重新打包或下载 Release。

- 默认从当前版本的 `.local/releases/<标签>-win-x64/` 中，按构建编号从新到旧选择第一个含 `release/PigLauncher.exe` 的目录。源码有改动但未重新打包时，启动的仍是上次的成品。
- 复现指定构建时使用 `-BuildId <构建编号>`。找不到指定包时停止。选中成品后，脚本会将 EXE 复制到独立测试目录，再用同一构建的 `SHA256SUMS.txt` 校验。清单缺失、无效或哈希不符都会停止。
- 未指定编号且找不到当前版本的标准包时，脚本会警告并尝试使用 `dev/PigLauncher/`。`-UseDevBuild` 直接选择该目录。`-Compressed` 仅用于复测历史双包构建。

个人试用目录 `.local/try/<构建编号>/` 不参与脚本选包。向 Win Docker 传送时只使用无凭据的构建和相应的校验文件，避免携带个人配置、账号或 `service-config.json`。客机启动和恢复检查见[验证开发包](README.md#在-win-docker-验证开发包)。

## 从草稿到公开发布

1. **核对构建。** 确认 Actions 成功、标签指向预期源码提交，草稿中的构建链接和提交号与之对应。预览版使用 `prerelease=true`，稳定版使用 `prerelease=false`。工作流只创建或更新草稿，不会自动公开或覆盖已发布版本。
2. **核对附件。** 下载草稿中的两个文件，用 `Get-FileHash -Algorithm SHA256` 复算各自的哈希，与 GitHub 附件的 `digest` 比对。确认 `SHA256SUMS.txt` 只含一条记录，文件名为 `PigLauncher.exe`，哈希与实测一致。用该 EXE 复测受影响的入口，尤其是依赖发布配置的页面。
3. **按改动验收。** 仅改界面时，使用隔离档案和模拟实例，确认目标页面、弹窗或操作按钮可用。下载流程停在确认前。如遇网络异常，分别记录重试是否发起、数据是否加载成功。涉及底层行为变化时补测对应功能。
4. **检查正文。** 按上文流程确认选图。工作流读取标签内的说明，之后补充的图片和图注需要同步到草稿。检查更新要点、已知问题、验证范围和图片链接，确认截图默认收起。
5. **手动公开并复查。** 打开公开页，核对版本状态、下载链接、附件 ID 和哈希。检查折叠区外没有预览图，展开后图数、顺序和内容正确。将构建、实测与公开页结果记入 [VALIDATION.md](VALIDATION.md)。

## 发布后维护

已公开的版本标签保持固定。补图或更正说明前先保存原正文，核对线上内容是否已被其他人更新。只修改正文时无需重新构建。修改后复查公开页，必要时用保存的正文恢复。

仅调整下载形式且 EXE 内容不变时，可人工更新现有 Release 附件和校验文件，不移动标签或递增版本。程序或内嵌配置发生变化时发布新版本。

`v0.1.0-preview.1` 未发布，草稿已移除，标签与源码历史保留。

历史双包构建曾共用同一份 Windows x64 自包含编译结果，先生成标准版，再用 `--no-build` 和 `EnableCompressionInSingleFile=true` 生成 `PigLauncher-Compressed.exe`，两版都包含完整运行库。旧包及其双行校验文件按原记录保留，详见 [VALIDATION.md](VALIDATION.md)。当前单包流程不再生成压缩版，已公开版本的附件保持原样。
