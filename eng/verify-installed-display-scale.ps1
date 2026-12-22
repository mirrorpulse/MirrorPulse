[CmdletBinding()]
param([Parameter(Mandatory)][int]$ProcessId)

$ErrorActionPreference = 'Stop'
if ($env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_ARCH -cne 'ARM64') {
    throw 'Display scale verification requires the isolated hosted ARM64 desktop.'
}
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

namespace MirrorPulse.Acceptance
{
    public static class DisplayScaleDesktop
    {
        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern uint GetDpiForWindow(IntPtr window);
    }
}
'@

$ui = [System.Windows.Automation.AutomationElement]
$native = [MirrorPulse.Acceptance.DisplayScaleDesktop]
$tree = [System.Windows.Automation.TreeScope]::Descendants
$process = Get-Process -Id $ProcessId
$target = $process.MainWindowHandle
if ($process.ProcessName -cne 'MirrorPulse.App' -or $target -eq [IntPtr]::Zero -or
    $ui::FromHandle($target).Current.ProcessId -ne $ProcessId) {
    throw 'Display scale verification needs the expected installed app window.'
}

function Get-ScaleSettings {
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    $windowsPath = [IO.Path]::Combine($env:windir,'ImmersiveControlPanel','SystemSettings.exe')
    $combo = [System.Windows.Automation.PropertyCondition]::new($ui::ControlTypeProperty,[System.Windows.Automation.ControlType]::ComboBox)
    do {
        foreach ($owner in @(Get-Process SystemSettings -ErrorAction SilentlyContinue)) {
            if ($owner.Path -ine $windowsPath -or $owner.SessionId -ne $process.SessionId) { continue }
            $windows = if ($owner.MainWindowHandle -ne [IntPtr]::Zero) { @($ui::FromHandle($owner.MainWindowHandle)) } else {
                $ui::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children,
                    [System.Windows.Automation.PropertyCondition]::new($ui::NameProperty,'Settings'))
            }
            foreach ($window in $windows) {
                foreach ($element in $window.FindAll($tree,$combo)) {
                    if ($element.Current.ProcessId -eq $owner.Id -and (
                        $element.Current.Name -match '^Scale$|size of text,? apps' -or $element.Current.AutomationId -match 'Display.*Scal')) {
                        return $element
                    }
                }
            }
        }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'The disposable desktop did not expose the predefined Windows display Scale control.'
}

function Set-Scale([int]$Percent) {
    $requiredDpi = [int][math]::Round(96 * $Percent / 100.0)
    if ($native::GetDpiForWindow($target) -eq $requiredDpi) { return }
    Start-Process 'ms-settings:display'
    $control = Get-ScaleSettings
    $expand = $control.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    $expand.Expand()
    $itemType = [System.Windows.Automation.PropertyCondition]::new($ui::IsSelectionItemPatternAvailableProperty,$true)
    $label = '^' + $Percent + '\s*%(?:\s+\(.+\))?$'
    $deadline = [DateTime]::UtcNow.AddSeconds(8)
    do {
        $choices = @($control.FindAll($tree,$itemType) | Where-Object { $_.Current.Name -match $label -and $_.Current.IsEnabled })
        if ($choices.Count -eq 0) {
            # Settings can expose the open ComboBox popup as a sibling window in
            # the automation tree. Inspect only windows owned by that Settings process.
            $ownerId = $control.Current.ProcessId
            $ownedWindow = [System.Windows.Automation.PropertyCondition]::new($ui::ProcessIdProperty,$ownerId)
            $settingsWindows = @($ui::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children,$ownedWindow))
            $ancestor = $control
            $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
            for ($parent = $walker.GetParent($ancestor); $parent -and !$parent.Equals($ui::RootElement); $parent = $walker.GetParent($ancestor)) {
                $ancestor = $parent
            }
            if ($ancestor -and !($settingsWindows | Where-Object { $_.Equals($ancestor) })) { $settingsWindows += $ancestor }
            $choices = @(foreach ($settingsWindow in $settingsWindows) {
                $settingsWindow.FindAll($tree,$itemType) | Where-Object {
                    $_.Current.ProcessId -eq $ownerId -and $_.Current.Name -match $label -and
                    $_.Current.IsEnabled -and !$_.Current.IsOffscreen
                }
            })
        }
        if ($choices.Count -eq 1) {
            $choices[0].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
            break
        }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    if ($choices.Count -ne 1) { throw "Windows did not expose a unique predefined $Percent% scale." }

    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        if ($native::GetDpiForWindow($target) -eq $requiredDpi) { return }
        if ($process.HasExited) { throw 'The installed app exited during a DPI change.' }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "The existing WinUI window did not observe the $Percent% display scale."
}

try {
    $initialDpi = $native::GetDpiForWindow($target)
    if ($initialDpi -lt 96) { throw 'The installed window did not report its initial DPI.' }
    $report = @()
    try {
        foreach ($percent in 100,150,200) {
            Set-Scale $percent
            $observation = & powershell.exe -NoLogo -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'verify-installed-navigation.ps1') `
                -ProcessId $ProcessId -CurrentLanguage en-US -VerifyDisplayLanguage -VerifyNarrow
            if ($LASTEXITCODE -ne 0 -or @($observation).Count -ne 1 -or $observation -cne 'en-US|ltr|narrow') {
                throw "The installed layout did not pass navigation at $percent%."
            }
            $report += @{ scale=$percent; dpi=$native::GetDpiForWindow($target); narrow=$true }
        }
    } finally {
        Set-Scale ([int][math]::Round(100 * $initialDpi / 96.0))
    }
    @{ processId=$ProcessId; restoredDpi=$native::GetDpiForWindow($target); initialDpi=$initialDpi; observations=$report } |
        ConvertTo-Json -Depth 5 -Compress
} finally { $process.Dispose() }
