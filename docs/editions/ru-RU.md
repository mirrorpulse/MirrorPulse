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

## 2 · .NET SDK + MSIX

Установите эту версию для Windows ARM64, Windows SDK с инструментами упаковки MSIX и рабочую нагрузку для разработки приложений Windows в Visual Studio Installer. Снова откройте PowerShell 7 и сверьте версии. Следующие команды создают рабочую копию и копируют весь набор изображений.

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
| Идентификатор MSIX · `MirrorPulseEditionPackageName` | `0B72358D-6DC9-479D-8C28-F0232B42A0B3` | `MirrorPulse.SampleDrive` |
| Субъект сертификата · `MirrorPulseEditionPublisher` | `CN=AppPublisher` | `CN=AppPublisher` |
| Имя издателя · `MirrorPulseEditionPublisherName` | `AppPublisher` | `MirrorPulse Team` |
| Папка изображений · `MirrorPulseEditionAssetsDirectory` | `src/MirrorPulse.App/Assets` | `EditionAssets` |
| Прямая навигация · `MirrorPulseEditionDirectAdapter` | `false` | `false` |
| Версия пакета · `MirrorPulseEditionPackageVersion` | `1.0.0.0` | `1.0.0.0 → 1.0.1.0` |
| Встроенный адаптер · `MirrorPulseEditionDefaultAdapter` | `Local + WebDAV + SMB` | `0 → Local` |

Для своей марки задайте собственные идентификаторы, команду и издателя. Один раз создайте код поставщика командой `[guid]::NewGuid()` и сохраняйте его при обновлении. В примере указан тестовый издатель. Заменяйте девять изображений с сохранением имён, форматов и размеров. Сохраните копию исходного профиля.  Начните код со строчной буквы. Используйте строчные латинские буквы и цифры, разделяя группы одним дефисом, до 48 символов. Значения `standard` и `mp` зарезервированы. Имя пакета содержит 3–50 букв ASCII, цифр, точек или дефисов. Publisher должен совпадать с субъектом сертификата. Последние две строки необязательны. Запишите версию в PropertyGroup, а адаптер в ItemGroup по техническому руководству. Для второго пакета нужна обычная навигация. Прокрутите форму вниз для сохранения.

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
dotnet build src/MirrorPulse.App/MirrorPulse.App.csproj -c Release -r $rid --no-restore @brand
if ($LASTEXITCODE) { throw 'build' }
"OK $output"
```

Проверьте успешное завершение в последней строке. Результаты останутся в папке марки. Если восстановление не удалось, проверьте сеть и SDK. При отсутствии значка восстановите все изображения. При ошибке идентификации восстановите профиль и меняйте по одному полю. Сохраните проверку подписей и закреплённых зависимостей.

## 5 · Проверка двух редакций

Используйте чистый облачный исполнитель Windows ARM64 в доверенном репозитории с включёнными Actions. Откройте Actions → Installed edition coexistence → Run workflow. Выберите проверенную ветку. Сначала включите только signed direct Local, затем запустите отдельно только standard first use. Остальные параметры оставьте выключенными. Каждая сборка использует пример из репозитория без локальных изменений. Первый запуск добавляет один подписанный пакет Local и включает прямую навигацию.

[Installed edition coexistence](https://github.com/mirrorpulse/MirrorPulse/actions/workflows/edition-coexistence.yml) · `verify_signed_direct_local` / `verify_standard_first_use`

Исполнитель создаёт временный сертификат подписи кода для CN=AppPublisher, добавляет его в доверенные на тестовой машине, собирает и устанавливает два MSIX и проверяет отдельные псевдонимы, значки и корни. Первый тест обновляет обе редакции, удаляет и переустанавливает стандартную, проверяя сохранность собственного подключения. Очистка удаляет пакеты и сертификат. Скачайте указанный артефакт, проверьте оба значения true и сравните версии. При ошибке посмотрите phase и после исправления повторите на чистой машине.

`edition-coexistence-arm64/edition-coexistence.json` · `verified` · `cleanedUp` · `directLocal.upgrade` · `standardUpgrade`

## 6 · MirrorPulse + Sample Drive

В быстром запуске выберите Local и временную папку вне обеих корневых папок. Сохраните уникальную метку и откройте папку в Проводнике. Даже в прямом режиме сохраняется подпапка с этой меткой. Дождитесь синхронизации, подготовьте удаление в настройках и проверьте локальные файлы. Удалите только нужную редакцию через Параметры Windows → Приложения → Установленные приложения. Проверьте другой псевдоним и тестовый файл. Если очистка не удалась, восстановите снимок.

![MirrorPulse](images/standard-welcome.png)

![MirrorPulse](images/standard-configuration.png)

![Sample Drive](images/custom-welcome.png)

![Sample Drive](images/custom-configuration.png)

[Руководство по сборке](ru-RU-engineering.md) · [CLI](../cli.md)
