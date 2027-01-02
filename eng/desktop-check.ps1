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
$files = $database.OpenView('SELECT `FileName`, `FileSize` FROM `File`')
$files.Execute()
$views = @{}
while ($file = $files.Fetch()) {
    $name = $file.GetType().InvokeMember('StringData', 'GetProperty', $null, $file, @(1)).Split('|')[-1]
    if ($name -like '*.xbf') {
        $views[$name] = $file.GetType().InvokeMember('IntegerData', 'GetProperty', $null, $file, @(2))
    }
}
$files.Close()
foreach ($view in Get-ChildItem src/MirrorPulse.App -File -Filter '*.xaml') {
    if ($views[$view.BaseName + '.xbf'] -le 0) { throw "MSI missing compiled view $($view.Name)." }
}
Write-Host "Verified $($views.Count) compiled desktop views in the MSI."
function Set-TestProperty([string]$Name, [string]$Value) {
    $session.GetType().InvokeMember('Property', 'SetProperty', $null, $session, @($Name, $Value))
}
$sequence = $database.OpenView('SELECT * FROM `InstallExecuteSequence`')
$sequence.Execute()
$actions = @{}
$guards = @{}
while ($entry = $sequence.Fetch()) {
    $action = $entry.GetType().InvokeMember('StringData', 'GetProperty', $null, $entry, @(1))
    $guards[$action] = $entry.GetType().InvokeMember('StringData', 'GetProperty', $null, $entry, @(2))
    $actions[$action] = $entry.GetType().InvokeMember('IntegerData', 'GetProperty', $null, $entry, @(3))
}
if ($actions.RemoveExistingProducts -le $actions.InstallFinalize -or
    $actions.InstallExecute -le $actions.WriteRegistryValues -or $actions.InstallExecute -ge $actions.RegisterProduct -or
    $actions.InstallExecute -ge $actions.PublishProduct -or $actions.PublishProduct -ge $actions.InstallFinalize) {
    throw 'Stage files before product publication and retain the previous registration until commit.'
}
$view = $database.OpenView('SELECT `Condition` FROM `LaunchCondition`')
$view.Execute()
$conditions = @(while ($row = $view.Fetch()) { $row.GetType().InvokeMember('StringData', 'GetProperty', $null, $row, @(1)) })
if (!$conditions.Count) { throw 'No launch conditions' }
Set-TestProperty 'Installed' ''
Set-TestProperty 'ALLUSERS' ''
Set-TestProperty 'VersionNT64' '603'
Set-TestProperty 'MsiNTProductType' '1'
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

# Use the actual property-setting actions from the MSI, never run the install sequence.
Set-TestProperty 'MsiNTProductType' '3'
Set-TestProperty 'DETECTEDBUILD' '26100'
Set-TestProperty 'NATIVEMACHINE' (@{arm64='ARM64';x64='AMD64'}[$Architecture])
if (!($conditions | Where-Object { $session.EvaluateCondition($_) -eq 0 })) { throw 'Server accepted.' }
Set-TestProperty 'MsiNTProductType' '1'
foreach ($scope in '1','2') {
    Set-TestProperty 'ALLUSERS' $scope
    if (!($conditions | Where-Object { $session.EvaluateCondition($_) -eq 0 })) { throw "Machine scope $scope accepted." }
}
Set-TestProperty 'ALLUSERS' ''
Set-TestProperty 'WIX_DOWNGRADE_DETECTED' '{00000000-0000-0000-0000-000000000001}'
if (!($conditions | Where-Object { $session.EvaluateCondition($_) -eq 0 })) { throw 'Downgrade accepted.' }
$locales = [ordered]@{En='1033'; Zh='2052'; Fr='1036'; Es='3082'; Ru='1049'; Ar='1025'}
$labels = @{}
foreach ($locale in $locales.Keys) {
    Set-TestProperty 'UserLanguageID' $locales[$locale]
    foreach ($suffix in $locales.Keys | Where-Object { $_ -ne 'En' }) {
        Set-TestProperty "Language$suffix" ''
        $select = "SetLanguage$suffix"
        if (!$guards[$select] -or $actions[$select] -ge $actions.LaunchConditions) { throw "Missing selector $select." }
        if ($session.EvaluateCondition($guards[$select]) -eq 1) {
            if ($suffix -ne $locale -or $session.DoAction($select) -ne 1) { throw "Wrong language selected: $suffix" }
        }
    }
    foreach ($field in 'CurrentUserOnly','NativeRequired','DesktopRequired','NewerInstalled','PrepareRemoval') {
        if ($locale -ne 'En') {
            $assign = "$field$locale"
            if ($actions[$assign] -le $actions["SetLanguage$locale"] -or $actions[$assign] -ge $actions.LaunchConditions -or
                $session.EvaluateCondition($guards[$assign]) -ne 1 -or $session.DoAction($assign) -ne 1) {
                throw "Missing or unordered message $assign"
            }
        }
        $message = $session.GetType().InvokeMember('Property', 'GetProperty', $null, $session, @($field))
        if (!$message -or $message -match '[?\uFFFD]' -or $labels.ContainsKey($message)) { throw "Missing or duplicate $locale $field" }
        $labels[$message] = $true
    }
}
Write-Host "Verified current-user scope, server and downgrade refusal and $($labels.Count) installer messages in six languages."
