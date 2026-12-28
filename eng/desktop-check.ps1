param([Parameter(Mandatory)][string]$Package, [Parameter(Mandatory)][ValidateSet('arm64','x64')][string]$Architecture)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot desktop-version.ps1)
$previous = $null
foreach ($release in '0.0.0-preview.1','0.0.0-preview.255','0.0.0','0.0.1-preview.1','0.0.255','0.1.0-preview.1','0.255.255','1.0.0-preview.1','255.255.255') {
    $mapped = [version](ConvertTo-DesktopMsiVersion $release)
    if ($previous -and $mapped -le $previous) { throw "Version ordering failed at $release" }
    $previous = $mapped
}
if ($previous -ne [version]'255.255.65535') { throw 'MSI upper limit mismatch' }
foreach ($invalid in '1.0','01.2.3','1.2.3.0','256.0.0','1.256.0','1.2.256','1.2.3-preview.0','1.2.3-preview.01','1.2.3-preview.256','1.2.3-alpha.1','1.2.3+metadata') {
    try { $null = ConvertTo-DesktopMsiVersion $invalid } catch { continue }
    throw "Noncanonical version accepted: $invalid"
}

# Evaluate the compiled launch conditions in Windows Installer, without installing.
$installer = New-Object -ComObject WindowsInstaller.Installer
$session = $installer.OpenPackage((Resolve-Path $Package).Path, 1)
$database = $session.GetType().InvokeMember('Database', 'GetProperty', $null, $session, $null)
function Set-TestProperty([string]$Name, [string]$Value) {
    $session.GetType().InvokeMember('Property', 'SetProperty', $null, $session, @($Name, $Value))
}
$sequence = $database.OpenView('SELECT * FROM `InstallExecuteSequence`')
$sequence.Execute()
$actions = @{}
while ($entry = $sequence.Fetch()) {
    $action = $entry.GetType().InvokeMember('StringData', 'GetProperty', $null, $entry, @(1))
    $actions[$action] = $entry.GetType().InvokeMember('IntegerData', 'GetProperty', $null, $entry, @(3))
}
if ($actions.RemoveExistingProducts -le $actions.InstallInitialize -or $actions.RemoveExistingProducts -ge $actions.InstallFiles) {
    throw 'The old installation must be removed within the rollback transaction, before installing replacement files.'
}
$view = $database.OpenView('SELECT `Condition` FROM `LaunchCondition`')
$view.Execute()
$conditions = @(while ($row = $view.Fetch()) { $row.GetType().InvokeMember('StringData', 'GetProperty', $null, $row, @(1)) })
if (!$conditions.Count) { throw 'No launch conditions' }
Set-TestProperty 'Installed' ''
Set-TestProperty 'VersionNT64' '603'
foreach ($machine in 'ARM64','AMD64','') {
    foreach ($build in '26099','26100','26200','') {
        Set-TestProperty 'NATIVEMACHINE' $machine
        Set-TestProperty 'DETECTEDBUILD' $build
        $allowed = $true
        foreach ($condition in $conditions) {
            $result = $session.EvaluateCondition($condition)
            if ($result -notin 0,1) { throw "Invalid MSI condition $condition" }
            if (!$result) { $allowed = $false }
        }
        $expected = $machine -eq (@{arm64='ARM64';x64='AMD64'}[$Architecture]) -and [int]$build -ge 26100
        if ($expected -ne $allowed) { throw "Unexpected MSI launch policy $machine $build allowed=$allowed" }
    }
}
Write-Host "Verified release order, build floor and native $Architecture launch conditions."
