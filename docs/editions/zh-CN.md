# 第一次构建定制版

[English](en-US.md) · [中文](zh-CN.md) · [Français](fr-FR.md) · [Español](es-ES.md) · [Русский](ru-RU.md) · [العربية](ar-SA.md)

准备一台可还原的 Windows 11 24H2 或更高版本 ARM64 测试机和干净账户。先拍虚拟机快照。不要在已有个人同步目录的电脑上做安装练习。示例身份仅供测试，请勿分发。

## 1 · Git + PowerShell 7

安装 Git for Windows 和 PowerShell 7。在开始菜单打开 PowerShell 7，按顺序逐段执行。报错立即停下。如果目录已存在，请改用另一个空的短路径。最后一行会显示需要安装的 .NET SDK 精确版本。

```powershell
git --version
git clone --branch develop https://github.com/mirrorpulse/MirrorPulse.git C:\MP
if ($LASTEXITCODE) { throw 'git clone' }
Set-Location C:\MP
(Get-Content global.json -Raw | ConvertFrom-Json).sdk.version
```

## 2 · .NET SDK + MSIX

安装该版本的 Windows ARM64 SDK、带 MSIX 打包工具的 Windows SDK，并在 Visual Studio Installer 安装 Windows 应用开发工作负载。重新打开 PowerShell 7，核对 SDK 版本一致后再继续。下面的命令建立工作副本并复制整套图片。

```powershell
Set-Location C:\MP
$ErrorActionPreference = 'Stop'
if ((dotnet --version) -ne (Get-Content global.json -Raw | ConvertFrom-Json).sdk.version) { throw 'SDK' }
New-Item -ItemType Directory -Path artifacts\brand
Copy-Item docs\editions\Sample.props artifacts\brand\Sample.props
Copy-Item src\MirrorPulse.App\Assets artifacts\brand\EditionAssets -Recurse
notepad.exe artifacts\brand\Sample.props
```

## 3 · [Sample.props](Sample.props)

在文件资源管理器选“查看 → 显示 → 文件扩展名”。用记事本打开下面的文件，保留 .props 扩展名。表格每行对应一个 XML 元素，只替换开始和结束标签之间的值。第一次保留示例原样。表格对照普通版设置和示例设置。

`C:\MP\artifacts\brand\Sample.props`

| XML | MirrorPulse | Sample Drive |
|---|---|---|
| 内部标识 · `MirrorPulseEditionId` | `standard` | `sample-drive` |
| 窗口名称 · `MirrorPulseEditionName` | `MirrorPulse` | `Sample Drive` |
| 不带 .exe 的命令 · `MirrorPulseEditionCommand` | `mp` | `sample-drive` |
| 资源管理器提供程序 · `MirrorPulseEditionProviderId` | `d194eacd-c38c-49df-a238-49871f9c8d1b` | `7e2494ee-f27a-44cd-a564-15dc2eee476e` |
| MSIX 身份 · `MirrorPulseEditionPackageName` | `0B72358D-6DC9-479D-8C28-F0232B42A0B3` | `MirrorPulse.SampleDrive` |
| 证书主体 · `MirrorPulseEditionPublisher` | `CN=AppPublisher` | `CN=AppPublisher` |
| 发布者显示名 · `MirrorPulseEditionPublisherName` | `AppPublisher` | `MirrorPulse Team` |
| 素材文件夹 · `MirrorPulseEditionAssetsDirectory` | `src/MirrorPulse.App/Assets` | `EditionAssets` |
| 直接导航 · `MirrorPulseEditionDirectAdapter` | `false` | `false` |
| 包版本 · `MirrorPulseEditionPackageVersion` | `1.0.0.0` | `1.0.0.0 → 1.0.1.0` |
| 内置 Adapter · `MirrorPulseEditionDefaultAdapter` | `Local + WebDAV + SMB` | `0 → Local` |

自有品牌请更换标识、命令和发布者。用 `[guid]::NewGuid()` 生成一次提供程序标识，升级时沿用。示例使用测试发布者。替换九个素材文件时保持名称、格式和尺寸。先备份原配置文件。  内部标识以小写字母开头，只用小写字母和数字，分组间用单个短横线，总长不超过 48。避开保留值 `standard` 和 `mp`。包名使用 3 至 50 个 ASCII 字母、数字、点或短横线。Publisher 必须与证书主体完全一致。表末两项为可选覆盖值。包版本写入 PropertyGroup，内置 Adapter 按工程版指南写入 ItemGroup。第二个包需要普通导航。配置页向下滚动即可保存。

## 4 · 只构建，暂不安装

```powershell
$profilePath = (Resolve-Path .\artifacts\brand\Sample.props).Path
$rid = 'win-arm64'
$output = Join-Path $PWD "artifacts\brand\$rid"
$brand = @("-p:MirrorPulseEditionProfile=$profilePath", "-p:ArtifactsPath=$output")
pwsh ./eng/restore-adapter-sdk.ps1
if ($LASTEXITCODE) { throw 'SDK restore' }
dotnet restore MirrorPulse.sln --locked-mode @brand
if ($LASTEXITCODE) { throw 'restore' }
dotnet build src/MirrorPulse.App/MirrorPulse.App.csproj -c Release -r $rid --no-restore @brand
if ($LASTEXITCODE) { throw 'build' }
"OK $output"
```

最后一行应显示成功。产物留在品牌目录中。还原失败请检查网络和 SDK 版本，图标缺失请恢复整套素材，身份报错则恢复示例后每次只改一项。不要关闭签名或锁定校验。

## 5 · 试用两个版型

使用可信仓库中启用 Actions 的干净 Windows ARM64 托管运行器。依次打开 Actions → Installed edition coexistence → Run workflow，选择审查过的分支。第一次只勾选 signed direct Local，第二次只勾选 standard first use。其余开关保持关闭。每次都从仓库里的示例重新构建，不会读取本机修改。直达模式会加入一个已签名 Local 包并打开直接导航。

[Installed edition coexistence](https://github.com/mirrorpulse/MirrorPulse/actions/workflows/edition-coexistence.yml) · `verify_signed_direct_local` / `verify_standard_first_use`

运行器为 CN=AppPublisher 创建临时代码签名证书，仅在测试机上信任它，构建并安装两个 MSIX，核对独立命令、图标和同步根。直达测试会升级两个版型，移除再重装普通版，并持续核对定制版部署。清理阶段移除测试包和临时证书。下载下方列出的产物，核对两个标志均为 true 并比较升级版本。出错时查看 phase，修正后使用新运行器重试。

`edition-coexistence-arm64/edition-coexistence.json` · `verified` · `cleanedUp` · `directLocal.upgrade` · `standardUpgrade`

## 6 · MirrorPulse + Sample Drive

在已安装的应用中打开快速入门，选择 Local，填写两个同步文件夹之外的临时来源。保存独立的显示名并在资源管理器中打开。直达模式仍保留显示名子目录。移除某版前等同步完成，在设置中准备卸载，核对本地文件。到 Windows 设置 → 应用 → 已安装的应用，只卸载这个版型。再次验证另一个命令和测试文件。清理失败则还原虚拟机快照。

![MirrorPulse](images/standard-welcome.png)

![MirrorPulse](images/standard-configuration.png)

![Sample Drive](images/custom-welcome.png)

![Sample Drive](images/custom-configuration.png)

[工程版指南](zh-CN-engineering.md) · [CLI](../cli.md)
