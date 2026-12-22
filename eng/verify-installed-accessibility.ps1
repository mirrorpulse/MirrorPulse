[CmdletBinding()]
param([Parameter(Mandatory)][int]$ProcessId)

$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_ARCH -cne 'ARM64') {
    throw 'Accessibility settings verification requires an isolated hosted ARM64 desktop.'
}
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

namespace MirrorPulse.Acceptance {
    public static class AccessibilityDesktop {
        [StructLayout(LayoutKind.Sequential)]
        private struct HighContrast {
            public uint Size, Flags;
            public IntPtr Scheme;
        }
        [DllImport("user32.dll", EntryPoint="SystemParametersInfoW", ExactSpelling=true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetContrast(uint action, uint size, ref HighContrast data, uint flags);
        [DllImport("user32.dll", EntryPoint="SystemParametersInfoW", ExactSpelling=true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetBoolean(uint action, uint size, out int data, uint flags);
        public static bool IsHighContrast() {
            var state = new HighContrast { Size = (uint)Marshal.SizeOf(typeof(HighContrast)) };
            if (!GetContrast(0x42, state.Size, ref state, 0)) throw new InvalidOperationException("Cannot read the high contrast setting.");
            return (state.Flags & 1) != 0;
        }
        public static bool AnimationsEnabled() {
            int value;
            if (!GetBoolean(0x1042, 0, out value, 0)) throw new InvalidOperationException("Cannot read the client area animation setting.");
            return value != 0;
        }
    }
}
'@

$ui = [System.Windows.Automation.AutomationElement]
$tree = [System.Windows.Automation.TreeScope]::Descendants
$native = [MirrorPulse.Acceptance.AccessibilityDesktop]
$process = Get-Process -Id $ProcessId
if ($process.ProcessName -cne 'MirrorPulse.App' -or $process.MainWindowHandle -eq [IntPtr]::Zero -or
    $ui::FromHandle($process.MainWindowHandle).Current.ProcessId -ne $ProcessId) {
    $process.Dispose()
    throw 'Accessibility verification requires the installed app window.'
}

function Get-SettingsWindows {
    $settingsPath = [IO.Path]::Combine($env:windir,'ImmersiveControlPanel','SystemSettings.exe')
    foreach ($settings in @(Get-Process SystemSettings -ErrorAction SilentlyContinue)) {
        try {
            if ($settings.Path -ine $settingsPath -or $settings.SessionId -ne $process.SessionId) { continue }
            $owned = [System.Windows.Automation.PropertyCondition]::new($ui::ProcessIdProperty,$settings.Id)
            $rootWindows = @($ui::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children,$owned))
            if ($settings.MainWindowHandle -ne [IntPtr]::Zero) {
                $main = $ui::FromHandle($settings.MainWindowHandle)
                if (!($rootWindows | Where-Object { $_.Equals($main) })) { $rootWindows += $main }
            } else {
                $named = [System.Windows.Automation.PropertyCondition]::new($ui::NameProperty,'Settings')
                foreach ($main in $ui::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children,$named)) {
                    if (!($rootWindows | Where-Object { $_.Equals($main) })) { $rootWindows += $main }
                }
            }
            foreach ($window in $rootWindows) { [pscustomobject]@{ Window=$window; OwnerId=$settings.Id } }
        } finally { $settings.Dispose() }
    }
}

function Find-Setting([string]$Name, $Capability) {
    $condition = [System.Windows.Automation.PropertyCondition]::new($Capability,$true)
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $matches = @(foreach ($entry in Get-SettingsWindows) {
            $entry.Window.FindAll($tree,$condition) | Where-Object {
                $_.Current.ProcessId -eq $entry.OwnerId -and $_.Current.Name -cmatch $Name -and
                $_.Current.IsEnabled -and !$_.Current.IsOffscreen
            }
        })
        if ($matches.Count -eq 1) { return $matches[0] }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "The Settings control '$Name' was not unique and available."
}

function Wait-Preference([scriptblock]$Read, [bool]$Value) {
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    do {
        if ((& $Read) -eq $Value) { return }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'Windows did not apply the requested accessibility preference.'
}

function Set-Contrast([bool]$Enabled) {
    if ($native::IsHighContrast() -eq $Enabled) { return }
    Start-Process 'ms-settings:easeofaccess-highcontrast'
    $picker = Find-Setting '^Contrast themes?$' ($ui::IsExpandCollapsePatternAvailableProperty)
    $picker.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    $label = if ($Enabled) { '^Aquatic$' } else { '^None$' }
    $selected = Find-Setting $label ($ui::IsSelectionItemPatternAvailableProperty)
    $selected.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $apply = Find-Setting '^Apply$' ($ui::IsInvokePatternAvailableProperty)
    $apply.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Preference { $native::IsHighContrast() } $Enabled
}

function Set-Animations([bool]$Enabled) {
    if ($native::AnimationsEnabled() -eq $Enabled) { return }
    Start-Process 'ms-settings:easeofaccess-visualeffects'
    $toggle = Find-Setting '^Animation effects$' ($ui::IsTogglePatternAvailableProperty)
    $toggle.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Wait-Preference { $native::AnimationsEnabled() } $Enabled
}

function Verify-InstalledLayout {
    $arguments = @('-NoLogo', '-NoProfile', '-NonInteractive', '-File',
        (Join-Path $PSScriptRoot 'verify-installed-navigation.ps1'), '-ProcessId', $ProcessId,
        '-CurrentLanguage', 'en-US', '-VerifyDisplayLanguage', '-VerifyNarrow')
    $result = & powershell.exe @arguments
    if ($LASTEXITCODE -ne 0 -or @($result).Count -ne 1 -or $result -cne 'en-US|ltr|narrow' -or $process.HasExited) {
        throw 'Installed navigation failed with the active accessibility settings.'
    }
}

try {
    $initialContrast = $native::IsHighContrast()
    $initialAnimations = $native::AnimationsEnabled()
    try {
        Set-Contrast $true
        Verify-InstalledLayout
        Set-Animations $false
        Verify-InstalledLayout
        if (!$native::IsHighContrast() -or $native::AnimationsEnabled()) {
            throw 'The verified accessibility preferences did not remain active.'
        }
    } finally {
        try { Set-Contrast $initialContrast } finally { Set-Animations $initialAnimations }
    }
    if ($native::IsHighContrast() -ne $initialContrast -or $native::AnimationsEnabled() -ne $initialAnimations) {
        throw 'The disposable desktop accessibility settings were not restored.'
    }
    @{ processId=$ProcessId; highContrast=$true; reducedMotion=$true; narrowNavigation=$true; restored=$true } |
        ConvertTo-Json -Compress
} finally { $process.Dispose() }
