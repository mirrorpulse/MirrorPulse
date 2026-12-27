# Guía técnica · MirrorPulse

[English](en-US-engineering.md) · [中文](zh-CN-engineering.md) · [Français](fr-FR-engineering.md) · [Español](es-ES-engineering.md) · [Русский](ru-RU-engineering.md) · [العربية](ar-SA-engineering.md)

[Crear tu primera edición personalizada](es-ES.md) · [Sample.props](Sample.props)

El perfil contiene instrucciones de compilación. Revísalo antes de importarlo. Conserva la identidad, el GUID, el editor y el alias. Aumenta la versión de cuatro componentes al actualizar. Separa las salidas por edición y arquitectura. Cambia el runtime en los comandos iniciales para compilar ambos destinos. Verifica cada paquete firmado en su arquitectura.

`Directory.Build.props` → `src/MirrorPulse.App/MirrorPulse.EditionPackaging.targets` · `win-x64` / `win-arm64`

## MirrorPulseEditionDirectAdapter

Para navegación directa cambia el indicador a true e inserta este grupo antes del cierre de Project. Usa la ruta absoluta de un paquete verificado y conserva la firma a su lado. Vuelve a false antes de añadir otro Adapter. Cada paquete declara una raíz y admite varias implementaciones independientes.

```xml
<ItemGroup>
  <MirrorPulseEditionDefaultAdapter Include="C:\MP\artifacts\brand\local.mpadapter"
                                    AdapterId="com.mirrorpulse.adapter.local" />
</ItemGroup>
```

## ARM64 · MSIX

Para probar la instalación local abre PowerShell 7 como administrador en la raíz del repositorio en una máquina ARM64 desechable. Instala GitHub CLI e inicia sesión para descargar las versiones públicas. Revisa los scripts antes de confiar en el certificado. Usa una copia limpia sin datos personales. La prueba utiliza el perfil del repositorio. Para distribuir tu marca usa identidad, almacén de certificados y perfil revisado propios.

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
