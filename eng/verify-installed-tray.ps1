[CmdletBinding()]
param(
    [Parameter(Mandatory)][int]$ProcessId,
    [Parameter(Mandatory)][string]$ProductName
)

$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString() -cne 'Arm64') {
    throw 'Tray interaction and Explorer restart require the isolated hosted ARM64 desktop.'
}

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, WindowsBase, System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
namespace MirrorPulse.Testing {
    public static class TrayDesktop {
        [StructLayout(LayoutKind.Sequential)]
        private struct IconIdentity { public uint Size; public IntPtr Window; public uint Id; public Guid Guid; }
        [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
        private struct NotifyIconData {
            public uint Size; public IntPtr Window; public uint Id, Flags, Callback;
            public IntPtr Icon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] public string Tip;
            public uint State, StateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=256)] public string Info;
            public uint Version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=64)] public string InfoTitle;
            public uint InfoFlags; public Guid Guid; public IntPtr BalloonIcon;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        public struct Point { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Mouse {
            public int X, Y;
            public uint Data, Flags, Time;
            public UIntPtr ExtraInfo;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Input { public uint Type; public Mouse Mouse; }

        [DllImport("shell32.dll", ExactSpelling = true)]
        private static extern int Shell_NotifyIconGetRect(ref IconIdentity icon, out Rect rect);
        [DllImport("shell32.dll", EntryPoint="Shell_NotifyIconW", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShellNotifyIcon(uint message, ref NotifyIconData data);
        [DllImport("user32.dll", EntryPoint="LoadIconW", ExactSpelling=true)]
        private static extern IntPtr LoadIcon(IntPtr instance, IntPtr icon);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowW", ExactSpelling = true)]
        public static extern IntPtr FindWindow(string cls, string name);
        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern bool GetPhysicalCursorPos(out Point point);
        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern bool SetPhysicalCursorPos(int x, int y);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern uint SendInput(uint count, Input[] input, int size);

        public static int FindIcon(IntPtr window, out Point point) {
            var icon = new IconIdentity { Size = (uint)Marshal.SizeOf(typeof(IconIdentity)), Window = window, Id = 1, Guid = Guid.Empty };
            Rect rect;
            int error = Shell_NotifyIconGetRect(ref icon, out rect);
            point = new Point { X = (rect.Left + rect.Right) / 2, Y = (rect.Top + rect.Bottom) / 2 };
            return error;
        }

        // Observe whether a separate reference icon can be registered in this
        // disposable desktop. The real installed application's click test remains required.
        public static bool ProbeShellRegistration(IntPtr window) {
            var data = new NotifyIconData { Size = (uint)Marshal.SizeOf(typeof(NotifyIconData)),
                Window = window, Id = 1, Flags = 7, Callback = 0x8001,
                Icon = LoadIcon(IntPtr.Zero, new IntPtr(32512)), Tip = "MirrorPulse acceptance control",
                Info = "", InfoTitle = "" };
            if (data.Icon == IntPtr.Zero) throw new InvalidOperationException("Missing reference icon.");
            bool added = ShellNotifyIcon(0, ref data);
            LastRegistrationError = added ? 0 : Marshal.GetLastWin32Error();
            if (added) ShellNotifyIcon(2, ref data);
            return added;
        }
        public static int LastRegistrationError { get; private set; }

        public static bool Click(Point point, bool right) {
            if (!SetPhysicalCursorPos(point.X, point.Y)) return false;
            var input = new[] {
                new Input { Mouse = new Mouse { Flags = right ? 8u : 2u } },
                new Input { Mouse = new Mouse { Flags = right ? 16u : 4u } }
            };
            return SendInput((uint)input.Length, input, Marshal.SizeOf(typeof(Input))) == input.Length;
        }
    }
}
'@

$native = [MirrorPulse.Testing.TrayDesktop]
$ui = [System.Windows.Automation.AutomationElement]
$scope = [System.Windows.Automation.TreeScope]::Descendants
$process = Get-Process -Id $ProcessId
$window = $process.MainWindowHandle
$initialPointer = [MirrorPulse.Testing.TrayDesktop+Point]::new()
$rememberedPointer = $native::GetPhysicalCursorPos([ref]$initialPointer)

function Get-ExplorerTaskbar([int]$Previous = 0) {
    $until = [DateTime]::UtcNow.AddSeconds(25)
    do {
        $tray = $native::FindWindow('Shell_TrayWnd', $null)
        [uint32]$ownerId = 0
        if ($tray -ne [IntPtr]::Zero -and $native::GetWindowThreadProcessId($tray,[ref]$ownerId) -ne 0 -and
            $ownerId -ne $Previous) {
            $owner = Get-Process -Id $ownerId -ErrorAction SilentlyContinue
            if ($owner -and $owner.SessionId -eq $process.SessionId -and
                $owner.Path -ieq (Join-Path $env:windir 'explorer.exe')) {
                return [pscustomobject]@{ Window=$tray; ProcessId=[int]$ownerId }
            }
        }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $until)
    throw 'The test desktop has no Explorer-owned taskbar.'
}

function Test-TrayTarget($Point, $Taskbar) {
    try {
        $element = $ui::FromPoint([Windows.Point]::new($Point.X,$Point.Y))
        $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
        for ($depth=0; $element -and $depth -lt 4; $depth++) {
            if ($element.Current.ProcessId -eq $Taskbar.ProcessId -and $element.Current.Name -ceq $ProductName) { return $true }
            $element = $walker.GetParent($element)
        }
    } catch [System.Windows.Automation.ElementNotAvailableException] { }
    return $false
}

function Restart-TestTaskbar($Taskbar) {
    $shell = [Diagnostics.Process]::GetProcessById($Taskbar.ProcessId)
    try {
        if ($shell.SessionId -ne $process.SessionId -or $shell.Path -ine (Join-Path $env:windir 'explorer.exe')) {
            throw 'Unexpected taskbar owner.'
        }
        Stop-Process -InputObject $shell -ErrorAction Stop
        if (!$shell.WaitForExit(10000)) { throw 'The original Explorer instance did not stop.' }
    } finally { $shell.Dispose() }
    if ($native::FindWindow('Shell_TrayWnd',$null) -eq [IntPtr]::Zero) {
        Start-Process -FilePath (Join-Path $env:windir 'explorer.exe') -WindowStyle Hidden
    }
    Get-ExplorerTaskbar -Previous $Taskbar.ProcessId
}

function Test-NotificationRegistration {
    $control = [System.Windows.Forms.NativeWindow]::new()
    try {
        $control.CreateHandle([System.Windows.Forms.CreateParams]::new())
        $native::ProbeShellRegistration($control.Handle)
    } finally { $control.DestroyHandle() }
}

function Open-EditionFromTray($Taskbar, [bool]$RightButton) {
    $point = [MirrorPulse.Testing.TrayDesktop+Point]::new()
    $until = [DateTime]::UtcNow.AddSeconds(16)
    $openedOverflow = $false
    do {
        $status = $native::FindIcon($window,[ref]$point)
        if ($status -eq 0 -and (Test-TrayTarget $point $Taskbar)) {
            if (!$native::Click($point,$RightButton)) { throw 'The desktop did not accept the tray button input.' }
            $activationDeadline = [DateTime]::UtcNow.AddSeconds(12)
            do {
                if ($process.HasExited) { throw 'The desktop owner exited during tray activation.' }
                if ($native::IsWindowVisible($window) -and !$native::IsIconic($window) -and
                    $native::GetForegroundWindow() -eq $window) { return }
                Start-Sleep -Milliseconds 150
            } while ([DateTime]::UtcNow -lt $activationDeadline)
            throw 'The tray button did not foreground the original window.'
        }
        if (!$openedOverflow) {
            $root = $ui::FromHandle($Taskbar.Window)
            $condition = [System.Windows.Automation.PropertyCondition]::new($ui::NameProperty, 'Show hidden icons')
            $button = $root.FindFirst($scope,$condition)
            $pattern = $null
            if ($button -and $button.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern,[ref]$pattern)) {
                $pattern.Invoke()
                $openedOverflow = $true
            }
        }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $until)
    $control = [System.Windows.Forms.NativeWindow]::new()
    try {
        $control.CreateHandle([System.Windows.Forms.CreateParams]::new())
        $referenceAdded = $native::ProbeShellRegistration($control.Handle)
        [Console]::Error.WriteLine("Independent notification registration: $referenceAdded")
    } catch {
        [Console]::Error.WriteLine("Independent notification registration unavailable: $($_.Exception.GetType().Name)")
    } finally { $control.DestroyHandle() }
    throw "The registered notification icon was not found in the taskbar or its overflow (HRESULT $($status.ToString('X8')))."
}

try {
    [uint32]$windowOwner = 0
    if ($process.ProcessName -cne 'MirrorPulse.App' -or $native::GetWindowThreadProcessId($window,[ref]$windowOwner) -eq 0 -or
        $windowOwner -ne $ProcessId) { throw 'The tray check does not own the expected application window.' }
    $taskbar = Get-ExplorerTaskbar
    $initialRegistration = Test-NotificationRegistration
    if (!$initialRegistration) {
        $taskbarRoot = $ui::FromHandle($taskbar.Window)
        $buttons = $taskbarRoot.FindAll($scope, [System.Windows.Automation.PropertyCondition]::new(
            $ui::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button))
        $policy = foreach ($hive in 'HKCU:', 'HKLM:') {
            $path = "$hive\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer"
            $key = Get-Item -LiteralPath $path -ErrorAction SilentlyContinue
            if (!$key) { 'unset'; continue }
            try {
                $hidden = $key.GetValue('NoTrayItemsDisplay', $null)
                if ($null -eq $hidden) { 'unset' } else { [bool]$hidden }
            } finally { $key.Dispose() }
        }
        [Console]::Error.WriteLine("Shell probe: code=$($native::LastRegistrationError) taskbarButtons=$($buttons.Count) hiddenByPolicy=$($policy -join ',') OS=$([Environment]::OSVersion.Version)")
        [Console]::Error.WriteLine('The independent notification probe failed before interaction. Restarting the hosted taskbar.')
        $taskbar = Restart-TestTaskbar $taskbar
        $deadline = [DateTime]::UtcNow.AddSeconds(20)
        while (!(Test-NotificationRegistration)) {
            if ([DateTime]::UtcNow -ge $deadline) { throw "The replacement taskbar refused independent notification registration (code $($native::LastRegistrationError))." }
            Start-Sleep -Milliseconds 500
        }
    }
    if (!$process.CloseMainWindow()) { throw 'The test could not close the app window.' }
    $until = [DateTime]::UtcNow.AddSeconds(10)
    while ($native::IsWindowVisible($window) -and !$process.HasExited -and [DateTime]::UtcNow -lt $until) {
        Start-Sleep -Milliseconds 150
    }
    if ($process.HasExited -or $native::IsWindowVisible($window)) { throw 'The application did not hide into the notification area.' }
    Open-EditionFromTray $taskbar $false
    [void]$native::ShowWindow($window,6)
    if (!$native::IsIconic($window)) { throw 'Minimization did not reach the app window.' }
    Open-EditionFromTray $taskbar $true

    $restarted = Restart-TestTaskbar $taskbar
    [void]$native::ShowWindow($window,6)
    Open-EditionFromTray $restarted $false
    [ordered]@{left=$true;right=$true;initialRegistration=$initialRegistration;explorerRestarted=$true;processId=$ProcessId;dpi=$native::GetDpiForWindow($window)} |
        ConvertTo-Json -Compress
} finally {
    if ($rememberedPointer) { [void]$native::SetPhysicalCursorPos($initialPointer.X,$initialPointer.Y) }
    $process.Dispose()
}
