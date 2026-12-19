# 服务配置

官方发布的 `PigLauncher.exe` 已内嵌项目服务配置。自行构建或需要覆盖配置时，可在 **`PigLauncher.exe` 同目录** 创建 `service-config.json`。[C++ 原生入口](README.md#首次启动)将主程序展开到 `.piglauncher/app/` 后，服务配置仍从原 EXE 旁读取。

```json
{
  "MS_CLIENT_ID": "<your-microsoft-application-client-id>",
  "CURSEFORGE_API_KEY": "<your-curseforge-api-key>"
}
```

配置按字段覆盖，未提供的字段沿用内嵌值。读取时会校验微软应用标识是否为非零 GUID，CurseForge API Key 去除首尾空白后须只含可见 ASCII 字符且不能为空。文件无法解析或字段值无效时，对应服务会报错。请使用自己的有效参数，勿将真实配置提交到仓库。`service-config.json` 已加入忽略规则。

## 本地开发

[隔离启动脚本](scripts/Start-PigLauncherTest.ps1) 会在执行脚本的机器上启动程序，选包规则见[版本规则](VERSIONING.md#测试脚本如何选择构建)。迁移和界面回归使用 Win Docker 中的无凭据构建，无需复制个人试用目录或服务配置。

脚本检测到 `.local/service-config.json` 时，会校验测试参数并写到测试副本旁。该文件存在时需要填写 `MS_CLIENT_ID`，`CURSEFORGE_API_KEY` 可选。独立登录检查读取同一文件，默认只检查微软应用标识，不发起网络请求。

```powershell
./scripts/Test-MicrosoftLogin.ps1
```

显式添加 `-Run` 才开始登录测试，账号授权在微软官方页面完成。

## 本地打包

[打包脚本](scripts/New-ReleasePackage.ps1) 默认不嵌入服务凭证，也不会在本机运行生成的 EXE。`.local/service-config.json` 仅供测试脚本使用。需要内嵌服务配置时，从安全的凭证来源设置当前进程的 `PCL_MS_CLIENT_ID` 和 `PCL_CURSEFORGE_API_KEY`，再运行以下命令。

```powershell
./scripts/New-ReleasePackage.ps1 -EmbedServiceCredentials
```

不要在命令文本中写入真实 Key。内嵌值会随程序集分发，应仅使用可随客户端分发的配置。若要在隔离目录实际运行启动检查，另加 `-VerifyStartup`。

## GitHub Actions

[构建工作流](.github/workflows/release.yml) 仅在打包步骤传入以下仓库 Secrets。

| 仓库 Secret | 打包步骤环境变量 | 用途 |
|---|---|---|
| `MS_CLIENT_ID` | `PCL_MS_CLIENT_ID` | 微软应用标识 |
| `CURSEFORGE_API_KEY` | `PCL_CURSEFORGE_API_KEY` | CurseForge API 凭证 |

CI 传入 `-EmbedServiceCredentials` 和 `-VerifyStartup`。脚本在托管编译阶段写入服务配置与源码提交号，核对 `PCL.Core.dll` 中的值，再从进程环境清除 `PCL_*` 变量，随后编译 C++ 入口并执行隔离启动检查。启动检查覆盖主窗口和演示实例识别，微软登录与 CurseForge 联网可用性需单独验证。

当前 Windows x64 [发布流程](VERSIONING.md) 仅向草稿上传 `PigLauncher.exe` 和 `SHA256SUMS.txt`。历史双包构建曾让标准版和压缩版共用同一次编译的服务配置，旧附件按原记录保留。
