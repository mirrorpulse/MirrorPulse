# Crear tu primera edición personalizada

[English](en-US.md) · [中文](zh-CN.md) · [Français](fr-FR.md) · [Español](es-ES.md) · [Русский](ru-RU.md) · [العربية](ar-SA.md)

Usa una máquina ARM64 desechable con Windows 11 24H2 o posterior y una cuenta limpia. Crea una instantánea de la máquina virtual. Evita equipos con carpetas personales sincronizadas. La identidad de ejemplo es solo para pruebas. No la distribuyas.

## 1 · Git + PowerShell 7

Instala Git for Windows y PowerShell 7. Abre PowerShell 7 desde Inicio. Ejecuta los bloques en orden y detente ante el primer error. Si la carpeta existe, elige otra ruta corta y vacía. La última línea indica la versión exacta del SDK de .NET.

```powershell
git --version
git clone --branch develop https://github.com/mirrorpulse/MirrorPulse.git C:\MP
if ($LASTEXITCODE) { throw 'git clone' }
Set-Location C:\MP
(Get-Content global.json -Raw | ConvertFrom-Json).sdk.version
```

## 2 · .NET SDK + MSI

Instala el SDK de .NET ARM64 indicado y el SDK de Windows. Vuelve a abrir PowerShell 7. Lee y acepta la licencia antes de compilar. [WiX 7](https://docs.firegiant.com/wix/osmf/) · `-AcceptWix7`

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

En el Explorador elige Ver → Mostrar → Extensiones de nombre de archivo. Abre el archivo indicado en el Bloc de notas. Conserva la extensión .props. Cada fila identifica un elemento XML. Cambia solo el texto entre etiquetas. La primera vez conserva el ejemplo intacto. Compara los valores estándar con los del ejemplo.

`C:\MP\artifacts\brand\Sample.props`

| XML | MirrorPulse | Sample Drive |
|---|---|---|
| Identificador interno · `MirrorPulseEditionId` | `standard` | `sample-drive` |
| Nombre de ventana · `MirrorPulseEditionName` | `MirrorPulse` | `Sample Drive` |
| Comando sin .exe · `MirrorPulseEditionCommand` | `mp` | `sample-drive` |
| Proveedor del Explorador · `MirrorPulseEditionProviderId` | `d194eacd-c38c-49df-a238-49871f9c8d1b` | `7e2494ee-f27a-44cd-a564-15dc2eee476e` |
| Nombre del editor · `MirrorPulseEditionPublisherName` | `MirrorPulse Team` | `MirrorPulse Team` |
| Carpeta de imágenes · `MirrorPulseEditionAssetsDirectory` | `src/MirrorPulse.App/Assets` | `EditionAssets` |
| Navegación directa · `MirrorPulseEditionDirectAdapter` | `false` | `false` |
| Adapter incluido · `MirrorPulseEditionDefaultAdapter` | `Local + WebDAV + SMB` | `0 → Local` |

Elige un identificador y un comando únicos que empiecen por minúscula, con minúsculas, cifras y guiones simples internos (48 caracteres máximo). Genera el GUID una sola vez. Conserva los tres valores. Indica el editor y sustituye el icono. `[guid]::NewGuid()` · `EditionAssets\AppIcon.ico` · ⛔ `standard` / `mp`

## 4 · Compilar sin instalar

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

Comprueba el éxito en la última línea. Los resultados quedan en la carpeta de la marca. Si falla la restauración, comprueba la red y el SDK. Si falta un icono, restaura todas las imágenes. Ante un error de identidad, recupera el perfil y cambia un campo cada vez. Mantén activas las verificaciones de firmas y dependencias bloqueadas.

## 5 · Probar ambas ediciones

Usa un ejecutor hospedado y limpio de Windows ARM64 en un repositorio de confianza con Actions activo. Abre Actions → Installed edition coexistence → Run workflow y selecciona la rama revisada. Ejecuta primero solo signed direct Local y después solo standard first use. Desactiva las demás opciones. Cada ejecución compila el ejemplo del repositorio sin cambios locales. La primera añade un paquete Local firmado y activa la navegación directa.

[Installed edition coexistence](https://github.com/mirrorpulse/MirrorPulse/actions/workflows/edition-coexistence.yml) · `verify_signed_direct_local` / `verify_standard_first_use`

Comprueba los comandos, iconos y carpetas independientes. Los dos indicadores deben ser true. Compara las versiones tras la actualización directa. Si falla, revisa la fase.

`edition-coexistence-arm64/edition-coexistence.json` · `verified` · `cleanedUp` · `directLocal.upgrade` · `standardUpgrade`

## 6 · MirrorPulse + Sample Drive

En Inicio rápido selecciona Local y una carpeta desechable fuera de ambas raíces. Guarda una etiqueta exclusiva y abre la carpeta en el Explorador. Incluso en modo directo se conserva la subcarpeta con esa etiqueta. Termina de sincronizar, prepara la desinstalación en Configuración y comprueba los archivos locales. Quita solo la edición elegida en Configuración de Windows → Aplicaciones → Aplicaciones instaladas. Comprueba el otro alias y su archivo. Restaura la instantánea si falla la limpieza.

![MirrorPulse](images/standard-welcome.png)

![MirrorPulse](images/standard-configuration.png)

![Sample Drive](images/custom-welcome.png)

![Sample Drive](images/custom-configuration.png)

[Guía técnica](es-ES-engineering.md) · [CLI](../cli.md)

## Actualizaciones y privacidad

El ejemplo no busca actualizaciones. Para tu edición, añade esta línea en `PropertyGroup` y sustituye `owner/repository` por tu repositorio público de GitHub. Omite la línea para desactivar las comprobaciones. No uses el repositorio estándar.

`<MirrorPulseReleaseRepository>owner/repository</MirrorPulseReleaseRepository>`
