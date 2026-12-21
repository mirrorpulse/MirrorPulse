[CmdletBinding()]
param([Parameter(Mandatory)][string]$Family, [Parameter(Mandatory)][string]$PackagePath)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Runtime.WindowsRuntime
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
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
$installed = Get-AppxPackage | Where-Object PackageFamilyName -CEQ $Family
if (@($installed).Count -ne 1) { throw 'Expected one installed edition for file activation.' }
$expectedImage = Join-Path $installed.InstallLocation 'MirrorPulse.App.exe'
$launch = [Windows.System.Launcher]::LaunchFileAsync($file.Result, $options)
$task = $asTask.MakeGenericMethod([bool]).Invoke($null, @($launch))
if (!$task.Wait(20000) -or !$task.Result) { throw 'Windows did not activate the selected package handler.' }
# Keep the file and launcher alive until the receiving app has consumed the WinRT payload.
$condition = [System.Windows.Automation.PropertyCondition]::new(
    [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'PackagePathTextBox')
$deadline = [DateTime]::UtcNow.AddSeconds(30)
$receiver = $null
do {
    $apps = @(Get-Process -Name MirrorPulse.App -ErrorAction SilentlyContinue | Where-Object {
        $_.Path -ieq $expectedImage -and $_.MainWindowHandle -ne [IntPtr]::Zero
    })
    if ($receiver -and $receiver.HasExited) {
        throw "File activation exited before consuming the payload. Exit code $($receiver.ExitCode)."
    }
    if ($apps.Count -eq 1) {
        if (!$receiver) {
            $receiver = $apps[0]
            $null = $receiver.Handle
        }
        if ($apps[0].Id -ne $receiver.Id) { throw 'File activation changed process.' }
        try {
            $window = [System.Windows.Automation.AutomationElement]::FromHandle($apps[0].MainWindowHandle)
            if ($window -and $window.Current.ProcessId -eq $receiver.Id) {
                $target = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
                if ($target -and $target.Current.IsEnabled) {
                    $value = $target.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
                    if ($value -ieq $PackagePath) {
                        [GC]::KeepAlive($launch)
                        [GC]::KeepAlive($file)
                        return $receiver.Id
                    }
                }
            }
        } catch [System.Windows.Automation.ElementNotAvailableException] { }
    }
    Start-Sleep -Milliseconds 200
} while ([DateTime]::UtcNow -lt $deadline)
throw 'The installed package window did not receive the activated file.'
