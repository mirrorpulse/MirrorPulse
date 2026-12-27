[CmdletBinding()]
param([Parameter(Mandatory)][string]$Family, [Parameter(Mandatory)][string]$PackagePath)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$prefix = switch ($Family) {
    'standard' { 'MirrorPulse' }
    'sample-drive' { 'MirrorPulse.sample-drive' }
    default { throw 'Unknown fixture.' }
}
$expectedImage = Join-Path $env:LOCALAPPDATA "Programs\$prefix\MirrorPulse.App.exe"
$command = (Get-Item -LiteralPath "HKCU:\Software\Classes\$prefix.Adapter\shell\open\command").GetValue('')
if ($command -ine ('"' + $expectedImage + '" --open "%1"') -or !(Test-Path -LiteralPath $PackagePath -PathType Leaf)) {
    throw 'Expected the installed edition file association and a real Adapter.'
}
$null = [Diagnostics.Process]::Start($expectedImage, ('--open "' + $PackagePath + '"'))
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
                        return $receiver.Id
                    }
                }
            }
        } catch [System.Windows.Automation.ElementNotAvailableException] { }
    }
    Start-Sleep -Milliseconds 200
} while ([DateTime]::UtcNow -lt $deadline)
throw 'The installed package window did not receive the activated file.'
