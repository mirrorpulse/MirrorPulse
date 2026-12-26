[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AggregateDirectory,
    [Parameter(Mandatory)][string]$OutputPath
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$sdk = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'adapter-sdk.lock.json') -Raw | ConvertFrom-Json
$directory = (Resolve-Path -LiteralPath $AggregateDirectory).Path
$catalog = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'official-adapters.json') -Raw | ConvertFrom-Json
$manifest = @(Get-Content -LiteralPath (Join-Path $directory 'official-adapters.manifest.json') -Raw | ConvertFrom-Json)
if ($manifest.Count -ne $catalog.adapters.Count) { throw 'The standard bundle requires exactly three official releases.' }

$document = [Xml.XmlDocument]::new()
$project = $document.AppendChild($document.CreateElement('Project'))
$items = $project.AppendChild($document.CreateElement('ItemGroup'))
foreach ($approved in $catalog.adapters) {
    $records = @($manifest | Where-Object adapterId -CEQ $approved.adapterId)
    if ($records.Count -ne 1 -or $records[0].repository -ine $approved.repository) {
        throw "The expected official release for $($approved.adapterId) is missing or duplicated."
    }
    $record = $records[0]
    if ($record.tag -cne "v$($record.version)" -or $record.sourceSha -cnotmatch '\A[0-9a-f]{40}\z' -or
        $record.payload.adapterId -cne $approved.adapterId -or $record.payload.version -cne $record.version -or
        $record.payload.sdkVersion -cne $sdk.version -or $record.payload.sdkSourceSha -cne $sdk.sourceSha -or
        $record.payload.sdkAssemblySha256 -cne $sdk.assemblySha256 -or
        $record.payload.workerSha256.'win-arm64' -cnotmatch '\A[0-9A-F]{64}\z' -or
        $record.payload.workerSha256.'win-x64' -cnotmatch '\A[0-9A-F]{64}\z') {
        throw "Invalid frozen release provenance for $($approved.adapterId)."
    }
    $expectedPackage = "$($approved.adapterId)-$($record.version).mpadapter"
    if ($record.package -cne $expectedPackage -or $record.signature -cne "$expectedPackage.signature.json" -or
        [IO.Path]::GetFileName($expectedPackage) -cne $expectedPackage) {
        throw "Invalid frozen package filename for $($approved.adapterId)."
    }
    $package = Join-Path (Join-Path $directory $approved.adapterId) $expectedPackage
    $signature = "$package.signature.json"
    $packageHash = (Get-FileHash -LiteralPath $package).Hash
    if ($packageHash -ine $record.packageSha256 -or (Get-Item -LiteralPath $package).Length -ne $record.packageLength) {
        throw "The frozen package bytes changed for $($approved.adapterId)."
    }

    $item = $items.AppendChild($document.CreateElement('MirrorPulseEditionDefaultAdapter'))
    $item.SetAttribute('Include', $package)
    $item.SetAttribute('AdapterId', $approved.adapterId)
    $item.SetAttribute('PackageSha256', $packageHash)
    $signatureHash = (Get-FileHash -LiteralPath $signature).Hash
    if ($signatureHash -cne $record.signatureSha256) { throw 'The frozen signature changed.' }
    $envelope = Get-Content -LiteralPath $signature -Raw | ConvertFrom-Json
    foreach ($rid in 'win-x64', 'win-arm64') {
        $worker = @($envelope.files | Where-Object path -CEQ "worker/$rid/MirrorPulse.Adapter.Worker.exe")
        $assembly = @($envelope.files | Where-Object path -CEQ "worker/$rid/MirrorPulse.Adapter.Sdk.dll")
        if ($worker.Count -ne 1 -or $worker[0].sha256 -cne $record.payload.workerSha256.$rid -or
            $assembly.Count -ne 1 -or $assembly[0].sha256 -cne $sdk.assemblySha256) {
            throw "The $rid Worker or SDK receipt differs from the frozen inventory."
        }
    }
    $item.SetAttribute('SignatureSha256', $signatureHash)
}

$document.Save([IO.Path]::GetFullPath($OutputPath))
return [IO.Path]::GetFullPath($OutputPath)
