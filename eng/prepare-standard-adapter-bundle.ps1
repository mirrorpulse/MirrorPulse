[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AggregateDirectory,
    [Parameter(Mandatory)][string]$OutputPath
)

$ErrorActionPreference = 'Stop'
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
    $item.SetAttribute('SignatureSha256', (Get-FileHash -LiteralPath $signature).Hash)
}

$document.Save([IO.Path]::GetFullPath($OutputPath))
return [IO.Path]::GetFullPath($OutputPath)
