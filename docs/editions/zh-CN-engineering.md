# 工程版指南 · MirrorPulse

[English](en-US-engineering.md) · [中文](zh-CN-engineering.md) · [Français](fr-FR-engineering.md) · [Español](es-ES-engineering.md) · [Русский](ru-RU-engineering.md) · [العربية](ar-SA-engineering.md)

[第一次构建定制版](zh-CN.md) · [Sample.props](Sample.props)

将配置文件视作构建代码审查。提供程序 GUID 决定 MSI 升级链。升级时递增版本号，每次为每个架构使用新的输出目录。 `-Version X.Y.Z`

`Directory.Build.props` → `eng/build-msi.ps1` → `eng/desktop.wxs` · `win-x64` / `win-arm64`

## MirrorPulseEditionDirectAdapter

直达模式将开关改成 true，在 Project 结束标签前插入以下项目组。填写核验过的包的绝对路径，签名文件放在旁边。加入第二个 Adapter 前先改回 false。每包只声明一个根，可以分别创建多次部署。

```xml
<ItemGroup>
  <MirrorPulseEditionDefaultAdapter Include="C:\MP\artifacts\brand\local.mpadapter"
                                    AdapterId="com.mirrorpulse.adapter.local" />
</ItemGroup>
```

## ARM64 · MSI

仅在可还原的干净 ARM64 测试机执行。使用 PowerShell 7 并登录 GitHub CLI。先确认 WiX 许可，脚本将为当前用户构建和安装两个 MSI。 [WiX 7](https://docs.firegiant.com/wix/osmf/)

```powershell
Set-Location C:\MP
$ErrorActionPreference = 'Stop'
gh auth status
if ($LASTEXITCODE) { throw 'GitHub CLI' }
./eng/restore-adapter-sdk.ps1
./eng/resolve-official-adapter-releases.ps1
$id = 'com.mirrorpulse.adapter.local'
$dir = 'artifacts/edition-local'
./eng/aggregate-official-adapters.ps1 -ReleaseLockPath artifacts/official-adapter-releases.json -OutputDirectory $dir -AdapterIds $id
$entries = @(Get-Content "$dir/official-adapters.manifest.json" -Raw | ConvertFrom-Json | Where-Object adapterId -CEQ $id)
if ($entries.Count -ne 1) { throw 'Local' }
$package = Join-Path "$dir/$id" $entries[0].package
./eng/verify-edition-coexistence.ps1 -ExpectedArchitecture Arm64 -EvidencePath artifacts/edition-coexistence.json -DirectLocalPackagePath $package -DirectLocalPackageSha256 $entries[0].packageSha256
$result = Get-Content artifacts/edition-coexistence.json -Raw | ConvertFrom-Json
if (!$result.verified -or !$result.cleanedUp -or !$result.standardStillRunningAfterCustomUninstall) { throw 'Lifecycle' }
$result.directLocal.upgrade
$result.standardUpgrade
```

核对生成的清单、别名、素材和包摘要，测试启动、设置保留和凭据隔离。不要跨版复制目录库。升级失败时保留用户数据和已安装身份，以更高版本发布修正。回退演练时恢复隔离机快照。

[CLI](../cli.md) · [Windows](../windows-support.md)

## 更新与隐私

示例默认关闭更新检查。为自己的定制版启用时，在配置文件的 `PropertyGroup` 内加入下行，把 `owner/repository` 换成自己的公开 GitHub 仓库。省略此行即可关闭检查。请勿指向普通版仓库。

`<MirrorPulseReleaseRepository>owner/repository</MirrorPulseReleaseRepository>`

三段数字各为 0–255，预览序号为 1–255。按示例标签和完整文件名上传，预览版须勾选预发布。升级沿用同一个提供程序 GUID。

`v1.0.0-preview.1` → `MirrorPulse.sample-drive-1.0.0-preview.1-arm64.msi`

`v1.0.0` → `MirrorPulse.sample-drive-1.0.0-arm64.msi`

`MSI = major.minor.(patch × 256 + slot)` · `preview.N → N − 1` · `stable → 255`
