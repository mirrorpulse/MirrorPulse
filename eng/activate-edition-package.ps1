[CmdletBinding()]
param([Parameter(Mandatory)][string]$Family, [Parameter(Mandatory)][string]$PackagePath)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$null = [Windows.System.Launcher, Windows.System, ContentType=WindowsRuntime]
$null = [Windows.System.LauncherOptions, Windows.System, ContentType=WindowsRuntime]
$null = [Windows.Storage.StorageFile, Windows.Storage, ContentType=WindowsRuntime]
$asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -ceq 'AsTask' -and $_.IsGenericMethodDefinition -and $_.GetParameters().Length -eq 1 -and
    $_.GetParameters()[0].ParameterType.Name -ceq 'IAsyncOperation`1'
} | Select-Object -First 1
$options = [Windows.System.LauncherOptions]::new()
$options.TargetApplicationPackageFamilyName = $Family
$file = $asTask.MakeGenericMethod([Windows.Storage.StorageFile]).Invoke($null, @(
    [Windows.Storage.StorageFile]::GetFileFromPathAsync($PackagePath)))
if (!$file.Wait(10000)) { throw 'The test package did not open.' }
$previous = @(Get-Process -Name MirrorPulse.App -ErrorAction SilentlyContinue | ForEach-Object Id)
$launch = [Windows.System.Launcher]::LaunchFileAsync($file.Result, $options)
$task = $asTask.MakeGenericMethod([bool]).Invoke($null, @($launch))
if (!$task.Wait(20000) -or !$task.Result) { throw 'Windows did not activate the selected package handler.' }
$deadline = [DateTime]::UtcNow.AddSeconds(20)
do {
    $apps = @(Get-Process -Name MirrorPulse.App -ErrorAction SilentlyContinue | Where-Object {
        $_.Id -notin $previous -and $_.MainWindowHandle -ne [IntPtr]::Zero
    })
    if ($apps.Count -eq 1) { return $apps[0].Id }
    Start-Sleep -Milliseconds 200
} while ([DateTime]::UtcNow -lt $deadline)
throw 'Expected one new installed package window.'
