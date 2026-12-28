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
# Ask the Shell to open this file with the selected edition, without changing
# the user's default association or reconstructing its registered command.
if (!(Test-Path 'HKCU:\Software\Classes\.mpadapter\OpenWithProgids') -or
    "$prefix.Adapter" -notin (Get-Item 'HKCU:\Software\Classes\.mpadapter\OpenWithProgids').GetValueNames()) {
    throw 'The edition is missing from Open With.'
}
if (!('MirrorPulse.OpenWith' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
namespace MirrorPulse {
    public static class OpenWith {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ExecuteInfo {
            public uint size, mask;
            public IntPtr hwnd;
            public string verb, file, parameters, directory;
            public int show;
            public IntPtr instance, idList;
            public string className;
            public IntPtr classKey;
            public uint hotKey;
            public IntPtr icon, process;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool ShellExecuteExW(ref ExecuteInfo info);
        public static void Open(string path, string progId) {
            var info = new ExecuteInfo {
                size = (uint)Marshal.SizeOf<ExecuteInfo>(),
                mask = 0x401, // SEE_MASK_CLASSNAME | SEE_MASK_FLAG_NO_UI
                verb = "open", file = path, className = progId, show = 1
            };
            if (!ShellExecuteExW(ref info))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
    }
}
"@
}
[MirrorPulse.OpenWith]::Open($PackagePath, "$prefix.Adapter")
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
