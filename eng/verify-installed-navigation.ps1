[CmdletBinding()]
param([Parameter(Mandatory)][int]$ProcessId)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$process = Get-Process -Id $ProcessId
try {
    if ($process.ProcessName -cne 'MirrorPulse.App' -or $process.MainWindowHandle -eq [IntPtr]::Zero) {
        throw 'Navigation requires an installed application window.'
    }
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
    if ($window.Current.ProcessId -ne $ProcessId) { throw 'Unexpected application owner.' }
    $tree = [System.Windows.Automation.TreeScope]::Descendants
    $element = [System.Windows.Automation.AutomationElement]
    function Wait-NavigationControl([string]$Id) {
        $condition = [System.Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty, $Id)
        $until = [DateTime]::UtcNow.AddSeconds(20)
        do {
            $match = $window.FindFirst($tree, $condition)
            if ($match -and $match.Current.IsEnabled) { return $match }
            Start-Sleep -Milliseconds 150
        } while ([DateTime]::UtcNow -lt $until)
        throw "The installed window did not expose $Id."
    }
    function Invoke-NavigationControl([string]$Id) {
        $control = Wait-NavigationControl $Id
        $pattern = $null
        if ($control.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
            $pattern.Invoke()
        } else {
            $control.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        }
    }

    $resize = $window.GetCurrentPattern([System.Windows.Automation.TransformPattern]::Pattern)
    $resize.Resize(1100, 740)
    $null = Wait-NavigationControl 'ShellAdapters'
    Invoke-NavigationControl 'ShellSettings'
    $null = Wait-NavigationControl 'ExportDiagnostics'
    $resize.Resize(540, 700)
    $until = [DateTime]::UtcNow.AddSeconds(10)
    while ($window.Current.BoundingRectangle.Width -gt 640 -and [DateTime]::UtcNow -lt $until) {
        Start-Sleep -Milliseconds 100
    }
    if ($window.Current.BoundingRectangle.Width -gt 640) { throw 'Narrow navigation was not exercised.' }
    Invoke-NavigationControl 'ExportDiagnostics'
    $until = [DateTime]::UtcNow.AddSeconds(45)
    do {
        $items = $window.FindAll($tree, [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($item in $items) {
            if ($item.Current.AutomationId -cmatch '^ExportResult\.completed\.([0-9a-f-]{36})$') {
                $id = [guid]::ParseExact($Matches[1], 'D')
                if ($id -eq [guid]::Empty) { throw 'Missing export identity.' }
                $resize.Resize(1100, 740)
                return $id.ToString('D')
            }
        }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $until)
    throw 'Installed WinUI did not confirm the diagnostic publication.'
} finally { $process.Dispose() }
