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

## 2 · .NET SDK + MSIX

Instala esa versión para Windows ARM64, el SDK de Windows con las herramientas MSIX y la carga de trabajo de desarrollo de aplicaciones de Windows en Visual Studio Installer. Vuelve a abrir PowerShell 7 y comprueba que coincidan las versiones. Los comandos crean tu copia de trabajo y duplican todas las imágenes.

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
| Identidad MSIX · `MirrorPulseEditionPackageName` | `0B72358D-6DC9-479D-8C28-F0232B42A0B3` | `MirrorPulse.SampleDrive` |
| Sujeto del certificado · `MirrorPulseEditionPublisher` | `CN=AppPublisher` | `CN=AppPublisher` |
| Nombre del editor · `MirrorPulseEditionPublisherName` | `AppPublisher` | `MirrorPulse Team` |
| Carpeta de imágenes · `MirrorPulseEditionAssetsDirectory` | `src/MirrorPulse.App/Assets` | `EditionAssets` |
| Navegación directa · `MirrorPulseEditionDirectAdapter` | `false` | `false` |
| Versión del paquete · `MirrorPulseEditionPackageVersion` | `1.0.0.0` | `1.0.0.0 → 1.0.1.0` |
| Adapter incluido · `MirrorPulseEditionDefaultAdapter` | `Local + WebDAV + SMB` | `0 → Local` |

Para tu marca elige identificadores, comando y editor propios. Genera una vez el identificador del proveedor con `[guid]::NewGuid()` y consérvalo al actualizar. El ejemplo usa un editor de prueba. Sustituye las nueve imágenes respetando nombres, formatos y tamaños. Guarda una copia del perfil original.  Inicia el ID con una minúscula. Usa minúsculas y dígitos agrupados con guiones simples, hasta 48 caracteres. Reserva `standard` y `mp`. El nombre de paquete admite entre 3 y 50 letras ASCII, dígitos, puntos o guiones. Publisher debe coincidir con el sujeto del certificado. Las dos últimas filas son opcionales. Escribe la versión en PropertyGroup y el Adapter en ItemGroup según la guía técnica. Un segundo paquete requiere navegación normal. Desplázate hacia abajo para guardar.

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
dotnet build src/MirrorPulse.App/MirrorPulse.App.csproj -c Release -r $rid --no-restore @brand
if ($LASTEXITCODE) { throw 'build' }
"OK $output"
```

Comprueba el éxito en la última línea. Los resultados quedan en la carpeta de la marca. Si falla la restauración, comprueba la red y el SDK. Si falta un icono, restaura todas las imágenes. Ante un error de identidad, recupera el perfil y cambia un campo cada vez. Mantén activas las verificaciones de firmas y dependencias bloqueadas.

## 5 · Probar ambas ediciones

Usa un ejecutor hospedado y limpio de Windows ARM64 en un repositorio de confianza con Actions activo. Abre Actions → Installed edition coexistence → Run workflow y selecciona la rama revisada. Ejecuta primero solo signed direct Local y después solo standard first use. Desactiva las demás opciones. Cada ejecución compila el ejemplo del repositorio sin cambios locales. La primera añade un paquete Local firmado y activa la navegación directa.

[Installed edition coexistence](https://github.com/mirrorpulse/MirrorPulse/actions/workflows/edition-coexistence.yml) · `verify_signed_direct_local` / `verify_standard_first_use`

El ejecutor crea un certificado temporal de firma para CN=AppPublisher, confía en él en la máquina de prueba, compila e instala ambos MSIX y comprueba alias, iconos y raíces independientes. La primera prueba actualiza las ediciones, quita y reinstala la estándar y comprueba la implementación personalizada. Al terminar elimina los paquetes y el certificado. Descarga el artefacto indicado, comprueba que ambos indicadores sean true y compara las versiones. Si falla, consulta phase y repite en una máquina limpia tras corregirlo.

`edition-coexistence-arm64/edition-coexistence.json` · `verified` · `cleanedUp` · `directLocal.upgrade` · `standardUpgrade`

## 6 · MirrorPulse + Sample Drive

En Inicio rápido selecciona Local y una carpeta desechable fuera de ambas raíces. Guarda una etiqueta exclusiva y abre la carpeta en el Explorador. Incluso en modo directo se conserva la subcarpeta con esa etiqueta. Termina de sincronizar, prepara la desinstalación en Configuración y comprueba los archivos locales. Quita solo la edición elegida en Configuración de Windows → Aplicaciones → Aplicaciones instaladas. Comprueba el otro alias y su archivo. Restaura la instantánea si falla la limpieza.

![MirrorPulse](images/standard-welcome.png)

![MirrorPulse](images/standard-configuration.png)

![Sample Drive](images/custom-welcome.png)

![Sample Drive](images/custom-configuration.png)

[Guía técnica](es-ES-engineering.md) · [CLI](../cli.md)
