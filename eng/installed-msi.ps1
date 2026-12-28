. (Join-Path $PSScriptRoot desktop-version.ps1)

function Invoke-InstallerTransaction([string]$Action, [string]$Target) {
    $log = Join-Path $scratch ("msi-" + [guid]::NewGuid().ToString("N") + ".log")
    $process = Start-Process msiexec.exe -ArgumentList "/$Action ""$Target"" /qn /norestart /L*v ""$log""" -Wait -PassThru
    if ($process.ExitCode) {
        Select-String -LiteralPath $log -Pattern 'Return value 3|Error [0-9]{4}' -Context 2,0 | Select-Object -First 5 | Out-Host
        throw "Windows Installer $Action failed with $($process.ExitCode)."
    }
}

function Get-InstalledEdition($Edition) {
    $key = "HKCU:\Software\MirrorPulse\Editions\$($Edition.PackageName)\Install"
    if (!(Test-Path $key)) { return }
    $registration = Get-ItemProperty -LiteralPath $key
    $location = Join-Path $local "Programs\$($Edition.Prefix)"
    if ($registration.App -ine "$location\MirrorPulse.App.exe" -or ![guid]::Parse($registration.Product)) {
        throw 'Unexpected installed application path or MSI product code.'
    }
    $version = [Reflection.AssemblyName]::GetAssemblyName("$location\MirrorPulse.App.dll").Version
    $semantic = [Diagnostics.FileVersionInfo]::GetVersionInfo("$location\MirrorPulse.App.dll").ProductVersion.Split('+')[0]
    if ((ConvertTo-DesktopMsiVersion $semantic) -ne $registration.Version -or $version.ToString(3) -ne $semantic.Split('-')[0]) { throw 'Installed binaries disagree with MSI registration.' }
    $stream = [IO.File]::OpenRead($registration.App)
    try {
        $reader = [IO.BinaryReader]::new($stream)
        $stream.Position = 60
        $stream.Position = $reader.ReadInt32() + 4
        $machine = switch ($reader.ReadUInt16()) { 43620 { 'arm64' } 34404 { 'x64' } default { throw 'Unknown PE machine.' } }
    } finally { $stream.Dispose() }
    [pscustomobject]@{
        EditionId=$Edition.PackageName; ProductCode=$registration.Product; InstallLocation=$location
        Architecture=$machine; Version=$version
    }
}

function Build-EditionPackage([string]$PackageDirectory, [string[]]$Overrides) {
    $version = [version]'1.0.1'
    $properties = @(foreach ($item in $Overrides) {
        if ($item -match '^-p:MirrorPulseEditionPackageVersion=(.*)$') { $version = [version]$Matches[1] }
        else { $item }
    })
    & (Join-Path $PSScriptRoot 'build-msi.ps1') -Destination $PackageDirectory -Version $version.ToString(3) -Architecture $architecture.ToLowerInvariant() -BuildProperties $properties -AcceptWix7
}
