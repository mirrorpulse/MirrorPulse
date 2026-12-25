[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Family,
    [Parameter(Mandatory)][ValidateSet('standard', 'sample-drive')][string]$Edition,
    [Parameter(Mandatory)][guid]$ConflictId,
    [ValidateSet('en-US','zh-CN','ar-SA','fr-FR','ru-RU','es-ES')][string]$CurrentLanguage = 'en-US'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Runtime.WindowsRuntime, UIAutomationClient, UIAutomationTypes
$null = [Windows.System.Launcher, Windows.System, ContentType=WindowsRuntime]
$null = [Windows.System.LauncherOptions, Windows.System, ContentType=WindowsRuntime]
$options = [Windows.System.LauncherOptions]::new()
$options.TargetApplicationPackageFamilyName = $Family
$uri = [uri]("mirrorpulse-$Edition" + '://conflict/' + $ConflictId.ToString('D'))
$installed = Get-AppxPackage | Where-Object PackageFamilyName -CEQ $Family
if (@($installed).Count -ne 1) { throw 'Expected one installed edition for conflict activation.' }
$expectedImage = Join-Path $installed.InstallLocation 'MirrorPulse.App.exe'
$resources = [xml][IO.File]::ReadAllText((Join-Path $PSScriptRoot "../src/MirrorPulse.UI.Resources/Strings/$CurrentLanguage/Resources.resw"))
$missing = @($resources.root.data | Where-Object name -CEQ 'Conflict.Missing')
if ($missing.Count -ne 1 -or !$missing[0].value) { throw 'Missing localized conflict status.' }
$expectedDetail = $ConflictId.ToString('D')
if ($CurrentLanguage -ceq 'ar-SA') { $expectedDetail = [string][char]0x2066 + $expectedDetail + [char]0x2069 }
$stage = 'No matching window'
$launch = [Windows.System.Launcher]::LaunchUriAsync($uri, $options)
$asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -ceq 'AsTask' -and $_.IsGenericMethodDefinition -and $_.GetParameters().Length -eq 1 -and
    $_.GetParameters()[0].ParameterType.Name -ceq 'IAsyncOperation`1'
} | Select-Object -First 1
$task = $asTask.MakeGenericMethod([bool]).Invoke($null, @($launch))
if (!$task.Wait(20000) -or !$task.Result) { throw 'Windows did not activate the edition conflict protocol.' }

# A fresh random ID must show the exact missing-conflict detail, never a
# different pending row. The caller verifies the package identity of this PID.
$deadline = [DateTime]::UtcNow.AddSeconds(40)
$tree = [System.Windows.Automation.TreeScope]::Descendants
function Find-ConflictControl($Window, [string]$Id) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    $Window.FindFirst($tree, $condition)
}
do {
    foreach ($app in Get-Process -Name MirrorPulse.App -ErrorAction SilentlyContinue) {
        if ($app.Path -ine $expectedImage -or $app.MainWindowHandle -eq [IntPtr]::Zero) { continue }
        $window = [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
        if ($window.Current.ProcessId -ne $app.Id) { continue }
        $detail = Find-ConflictControl $window 'ConflictDetail'
        $title = Find-ConflictControl $window 'ConflictTitle'
        $history = Find-ConflictControl $window 'ConflictHistory'
        $stage = "title=$([bool]$title) history=$([bool]$history) detail=$([bool]$detail) exactId=$($detail -and $detail.Current.Name -ceq $expectedDetail)"
        if ($title -and $title.Current.Name -ceq $missing[0].value -and $history -and
            $detail -and $detail.Current.Name -ceq $expectedDetail) {
            return $app.Id
        }
    }
    Start-Sleep -Milliseconds 250
} while ([DateTime]::UtcNow -lt $deadline)
throw "The installed edition did not show the selected conflict ID in its conflict center ($CurrentLanguage, $stage)."
