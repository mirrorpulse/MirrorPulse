# Первая сборка собственной редакции

[English](en-US.md) · [中文](zh-CN.md) · [Français](fr-FR.md) · [Español](es-ES.md) · [Русский](ru-RU.md) · [العربية](ar-SA.md)

Подготовьте временную машину ARM64 с Windows 11 24H2 или новее и чистой учётной записью. Создайте снимок виртуальной машины. Не используйте компьютер с личными папками синхронизации. Идентификаторы примера предназначены только для испытаний. Не распространяйте эту сборку.

## 1 · Git + PowerShell 7

Установите Git for Windows и PowerShell 7. Откройте PowerShell 7 через меню «Пуск». Выполняйте блоки по порядку до первой ошибки. Если каталог существует, выберите другой короткий путь к пустой папке. Последняя строка покажет точную версию .NET SDK.

```powershell
git --version
git clone --branch develop https://github.com/mirrorpulse/MirrorPulse.git C:\MP
if ($LASTEXITCODE) { throw 'git clone' }
Set-Location C:\MP
(Get-Content global.json -Raw | ConvertFrom-Json).sdk.version
```

## 2 · .NET SDK + MSI

Установите указанную версию .NET SDK ARM64 и Windows SDK. Снова откройте PowerShell 7. Перед сборкой прочитайте и примите лицензию. [WiX 7](https://docs.firegiant.com/wix/osmf/) · `-AcceptWix7`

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

В Проводнике включите Вид → Показать → Расширения имён файлов. Откройте указанный файл в Блокноте и сохраните расширение .props. Каждая строка описывает элемент XML. Меняйте только текст между тегами. Для первого запуска оставьте пример без изменений. Сравните значения стандартной редакции и примера.

`C:\MP\artifacts\brand\Sample.props`

| XML | MirrorPulse | Sample Drive |
|---|---|---|
| Внутренний код · `MirrorPulseEditionId` | `standard` | `sample-drive` |
| Заголовок окна · `MirrorPulseEditionName` | `MirrorPulse` | `Sample Drive` |
| Команда без .exe · `MirrorPulseEditionCommand` | `mp` | `sample-drive` |
| Поставщик Проводника · `MirrorPulseEditionProviderId` | `d194eacd-c38c-49df-a238-49871f9c8d1b` | `7e2494ee-f27a-44cd-a564-15dc2eee476e` |
| Имя издателя · `MirrorPulseEditionPublisherName` | `MirrorPulse Team` | `MirrorPulse Team` |
| Папка изображений · `MirrorPulseEditionAssetsDirectory` | `src/MirrorPulse.App/Assets` | `EditionAssets` |
| Прямая навигация · `MirrorPulseEditionDirectAdapter` | `false` | `false` |
| Встроенный адаптер · `MirrorPulseEditionDefaultAdapter` | `Local + WebDAV + SMB` | `0 → Local` |

Выберите уникальные идентификатор и команду. Начните со строчной латинской буквы, используйте строчные буквы, цифры и одиночные дефисы между группами, до 48 символов. Создайте GUID один раз. Сохраните все три значения. Укажите издателя и замените значок. `[guid]::NewGuid()` · `EditionAssets\AppIcon.ico` · ⛔ `standard` / `mp`

## 4 · Сборка без установки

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

Проверьте успешное завершение в последней строке. Результаты останутся в папке марки. Если восстановление не удалось, проверьте сеть и SDK. При отсутствии значка восстановите все изображения. При ошибке идентификации восстановите профиль и меняйте по одному полю. Сохраните проверку подписей и закреплённых зависимостей.

## 5 · Проверка двух редакций

Используйте чистый облачный исполнитель Windows ARM64 в доверенном репозитории с включёнными Actions. Откройте Actions → Installed edition coexistence → Run workflow. Выберите проверенную ветку. Сначала включите только signed direct Local, затем запустите отдельно только standard first use. Остальные параметры оставьте выключенными. Каждая сборка использует пример из репозитория без локальных изменений. Первый запуск добавляет один подписанный пакет Local и включает прямую навигацию.

[Installed edition coexistence](https://github.com/mirrorpulse/MirrorPulse/actions/workflows/edition-coexistence.yml) · `verify_signed_direct_local` / `verify_standard_first_use`

Проверьте отдельные команды, значки и папки. Оба флага должны иметь значение true. Сравните версии после обновления в прямом режиме. При ошибке проверьте этап.

`edition-coexistence-arm64/edition-coexistence.json` · `verified` · `cleanedUp` · `directLocal.upgrade` · `standardUpgrade`

## 6 · MirrorPulse + Sample Drive

В быстром запуске выберите Local и временную папку вне обеих корневых папок. Сохраните уникальную метку и откройте папку в Проводнике. Даже в прямом режиме сохраняется подпапка с этой меткой. Дождитесь синхронизации, подготовьте удаление в настройках и проверьте локальные файлы. Удалите только нужную редакцию через Параметры Windows → Приложения → Установленные приложения. Проверьте другой псевдоним и тестовый файл. Если очистка не удалась, восстановите снимок.

![MirrorPulse](images/standard-welcome.png)

![MirrorPulse](images/standard-configuration.png)

![Sample Drive](images/custom-welcome.png)

![Sample Drive](images/custom-configuration.png)

[Руководство по сборке](ru-RU-engineering.md) · [CLI](../cli.md)

## Обновления и конфиденциальность

В примере проверка отключена. Для своей редакции добавьте эту строку в `PropertyGroup` и замените `owner/repository` на свой открытый репозиторий GitHub. Удалите строку для отключения проверки. Не используйте репозиторий стандартной редакции.

`<MirrorPulseReleaseRepository>owner/repository</MirrorPulseReleaseRepository>`
