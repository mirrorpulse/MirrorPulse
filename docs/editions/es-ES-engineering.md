# Guía técnica · MirrorPulse

[English](en-US-engineering.md) · [中文](zh-CN-engineering.md) · [Français](fr-FR-engineering.md) · [Español](es-ES-engineering.md) · [Русский](ru-RU-engineering.md) · [العربية](ar-SA-engineering.md)

[Crear tu primera edición personalizada](es-ES.md) · [Sample.props](Sample.props)

Revisa el perfil como código. El GUID del proveedor identifica la cadena de actualización MSI. Incrementa la versión y usa una carpeta nueva para cada compilación y arquitectura. `-Version X.Y.Z`

`Directory.Build.props` → `eng/build-msi.ps1` → `eng/desktop.wxs` · `win-x64` / `win-arm64`

## MirrorPulseEditionDirectAdapter

Para navegación directa cambia el indicador a true e inserta este grupo antes del cierre de Project. Usa la ruta absoluta de un paquete verificado y conserva la firma a su lado. Vuelve a false antes de añadir otro Adapter. Cada paquete declara una raíz y admite varias implementaciones independientes.

```xml
<ItemGroup>
  <MirrorPulseEditionDefaultAdapter Include="C:\MP\artifacts\brand\local.mpadapter"
                                    AdapterId="com.mirrorpulse.adapter.local" />
</ItemGroup>
```

## ARM64 · MSI

Usa una máquina de prueba ARM64 limpia con PowerShell 7 y una sesión de GitHub CLI. Acepta la licencia WiX antes de compilar e instalar ambos MSI para tu cuenta. [WiX 7](https://docs.firegiant.com/wix/osmf/)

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

Revisa el manifiesto, alias, recursos y hash del paquete. Prueba el inicio, la persistencia de ajustes y el aislamiento de credenciales. No copies catálogos entre ediciones. Si falla una actualización conserva los datos y la identidad instalada y publica una corrección con versión superior. Restaura la instantánea para deshacer la prueba.

[CLI](../cli.md) · [Windows](../windows-support.md)

## Actualizaciones y privacidad

El ejemplo no busca actualizaciones. Para tu edición, añade esta línea en `PropertyGroup` y sustituye `owner/repository` por tu repositorio público de GitHub. Omite la línea para desactivar las comprobaciones. No uses el repositorio estándar.

`<MirrorPulseReleaseRepository>owner/repository</MirrorPulseReleaseRepository>`

Cada campo numérico admite valores de 0 a 255 y el número de versión preliminar de 1 a 255. Respeta el nombre del archivo y la etiqueta. Marca las versiones preliminares como tales. Conserva el GUID del proveedor al actualizar.

`v1.0.0-preview.1` → `MirrorPulse.sample-drive-1.0.0-preview.1-arm64.msi`

`v1.0.0` → `MirrorPulse.sample-drive-1.0.0-arm64.msi`

`MSI = major.minor.(patch × 256 + slot)` · `preview.N → N − 1` · `stable → 255`
