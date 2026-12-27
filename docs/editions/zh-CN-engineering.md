# 工程版指南 · MirrorPulse

[English](en-US-engineering.md) · [中文](zh-CN-engineering.md) · [Français](fr-FR-engineering.md) · [Español](es-ES-engineering.md) · [Русский](ru-RU-engineering.md) · [العربية](ar-SA-engineering.md)

[第一次构建定制版](zh-CN.md) · [Sample.props](Sample.props)

配置文件会参与构建，导入前需审查。身份、提供程序 GUID、发布者与别名要保持稳定。升级使用更高的四段包版本。每个版型和架构使用独立输出目录。修改首次构建命令中的运行时以构建两个目标。分发前在对应架构上验证签名包。

`Directory.Build.props` → `src/MirrorPulse.App/MirrorPulse.EditionPackaging.targets` · `win-x64` / `win-arm64`

## MirrorPulseEditionDirectAdapter

直达模式将开关改成 true，在 Project 结束标签前插入以下项目组。填写核验过的包的绝对路径，签名文件放在旁边。加入第二个 Adapter 前先改回 false。每包只声明一个根，可以分别创建多次部署。

```xml
<ItemGroup>
  <MirrorPulseEditionDefaultAdapter Include="C:\MP\artifacts\brand\local.mpadapter"
                                    AdapterId="com.mirrorpulse.adapter.local" />
</ItemGroup>
```

## ARM64 · MSIX

本机安装演练仅限一次性 ARM64 测试机，在仓根以管理员身份运行 PowerShell 7。安装 GitHub CLI 并登录，以下载公开发布资产。授予证书信任前先检查脚本。使用不含用户数据的干净检出。此演练使用仓库中的配置。独立品牌交付请使用自有签名身份、证书存储和审查后的配置。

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
