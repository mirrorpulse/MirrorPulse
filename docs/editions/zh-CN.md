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

## 2 · .NET SDK + MSI

安装上述 ARM64 .NET SDK 和 Windows SDK，重新打开 PowerShell 7。构建前请自行阅读并接受下方许可。 [WiX 7](https://docs.firegiant.com/wix/osmf/) · `-AcceptWix7`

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
| 发布者显示名 · `MirrorPulseEditionPublisherName` | `MirrorPulse Team` | `MirrorPulse Team` |
| 素材文件夹 · `MirrorPulseEditionAssetsDirectory` | `src/MirrorPulse.App/Assets` | `EditionAssets` |
| 直接导航 · `MirrorPulseEditionDirectAdapter` | `false` | `false` |
| 内置 Adapter · `MirrorPulseEditionDefaultAdapter` | `Local + WebDAV + SMB` | `0 → Local` |

选择独立的版型 ID 和命令，以小写字母开头，仅使用小写字母、数字和组间单个连字符，最多 48 个字符。生成一次提供程序 GUID，之后三者保持不变。填写发布者并替换图标。 `[guid]::NewGuid()` · `EditionAssets\AppIcon.ico` · ⛔ `standard` / `mp`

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
$msi = ./eng/build-msi.ps1 -Architecture $rid.Substring(4) -Destination "$output/installer" -Version 1.0.1 -BuildProperties $brand -AcceptWix7
if (!(Test-Path $msi.FullName)) { throw 'MSI' }
"OK $($msi.FullName)"
```

最后一行应显示成功。产物留在品牌目录中。还原失败请检查网络和 SDK 版本，图标缺失请恢复整套素材，身份报错则恢复示例后每次只改一项。不要关闭签名或锁定校验。

## 5 · 试用两个版型

使用可信仓库中启用 Actions 的干净 Windows ARM64 托管运行器。依次打开 Actions → Installed edition coexistence → Run workflow，选择审查过的分支。第一次只勾选 signed direct Local，第二次只勾选 standard first use。其余开关保持关闭。每次都从仓库里的示例重新构建，不会读取本机修改。直达模式会加入一个已签名 Local 包并打开直接导航。

[Installed edition coexistence](https://github.com/mirrorpulse/MirrorPulse/actions/workflows/edition-coexistence.yml) · `verify_signed_direct_local` / `verify_standard_first_use`

核对两版命令、图标和目录独立。下方两个标志必须均为 true。直达测试还需比较升级版本。失败时查看报告中的 phase。

`edition-coexistence-arm64/edition-coexistence.json` · `verified` · `cleanedUp` · `directLocal.upgrade` · `standardUpgrade`

## 6 · MirrorPulse + Sample Drive

在已安装的应用中打开快速入门，选择 Local，填写两个同步文件夹之外的临时来源。保存独立的显示名并在资源管理器中打开。直达模式仍保留显示名子目录。移除某版前等同步完成，在设置中断开同步根，核对本地文件。到 Windows 设置 → 应用 → 已安装的应用，只卸载这个版型。再次验证另一个命令和测试文件。清理失败则还原虚拟机快照。

![MirrorPulse](images/standard-welcome.png)

![MirrorPulse](images/standard-configuration.png)

![Sample Drive](images/custom-welcome.png)

![Sample Drive](images/custom-configuration.png)

[工程版指南](zh-CN-engineering.md) · [CLI](../cli.md)

## 更新与隐私

示例默认关闭更新检查。为自己的定制版启用时，在配置文件的 `PropertyGroup` 内加入下行，把 `owner/repository` 换成自己的公开 GitHub 仓库。省略此行即可关闭检查。请勿指向普通版仓库。

`<MirrorPulseReleaseRepository>owner/repository</MirrorPulseReleaseRepository>`
