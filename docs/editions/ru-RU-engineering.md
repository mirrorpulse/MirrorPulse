# Руководство по сборке · MirrorPulse

[English](en-US-engineering.md) · [中文](zh-CN-engineering.md) · [Français](fr-FR-engineering.md) · [Español](es-ES-engineering.md) · [Русский](ru-RU-engineering.md) · [العربية](ar-SA-engineering.md)

[Первая сборка собственной редакции](ru-RU.md) · [Sample.props](Sample.props)

Проверяйте профиль как код. GUID поставщика определяет цепочку обновлений MSI. Увеличивайте версию и используйте новую папку для каждой сборки и архитектуры. `-Version X.Y.Z`

`Directory.Build.props` → `eng/build-msi.ps1` → `eng/desktop.wxs` · `win-x64` / `win-arm64`

## MirrorPulseEditionDirectAdapter

Для прямой навигации установите true и вставьте эту группу перед закрывающим тегом Project. Укажите абсолютный путь к проверенному пакету, оставьте подпись рядом. Перед добавлением второго адаптера верните false. Один пакет объявляет один корень и допускает несколько независимых подключений.

```xml
<ItemGroup>
  <MirrorPulseEditionDefaultAdapter Include="C:\MP\artifacts\brand\local.mpadapter"
                                    AdapterId="com.mirrorpulse.adapter.local" />
</ItemGroup>
```

## ARM64 · MSI

Используйте чистую тестовую машину ARM64 с PowerShell 7 и авторизованным GitHub CLI. Примите лицензию WiX до сборки и установки двух MSI для текущего пользователя. [WiX 7](https://docs.firegiant.com/wix/osmf/)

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

Проверьте манифест, псевдоним, изображения и хеш пакета. Проверьте запуск, сохранение настроек и изоляцию учётных данных. Не переносите каталог между редакциями. Если обновление не удалось, сохраните данные и идентификаторы и выпустите исправление с большей версией. Для отмены эксперимента восстановите снимок.

[CLI](../cli.md) · [Windows](../windows-support.md)

## Обновления и конфиденциальность

В примере проверка отключена. Для своей редакции добавьте эту строку в `PropertyGroup` и замените `owner/repository` на свой открытый репозиторий GitHub. Удалите строку для отключения проверки. Не используйте репозиторий стандартной редакции.

`<MirrorPulseReleaseRepository>owner/repository</MirrorPulseReleaseRepository>`

Каждое поле версии допускает значения от 0 до 255, номер предварительного выпуска — от 1 до 255. Соблюдайте имя файла и тег. Отмечайте предварительные выпуски. Сохраняйте GUID поставщика при обновлении.

`v1.0.0-preview.1` → `MirrorPulse.sample-drive-1.0.0-preview.1-arm64.msi`

`v1.0.0` → `MirrorPulse.sample-drive-1.0.0-arm64.msi`

`MSI = major.minor.(patch × 256 + slot)` · `preview.N → N − 1` · `stable → 255`
