[CmdletBinding()]
param([Parameter(Mandatory)][int]$ProcessId, [string]$PackagePath, [switch]$LongList,
    [ValidateSet('Reject','Cancel','Review')][string]$InstallMode, [switch]$ReleaseOnlinePlaceholders, [switch]$PrepareUninstall,
    [switch]$Quit,
    [switch]$SelectInitialLocation,
    [string]$NoticePath,
    [string]$NoticeIds,
    [ValidateRange(1,50)][int]$NoticeCount = 1,
    [ValidateSet('Observe','Retry')][string]$SettingsRecovery,
    [ValidateSet('en-US','zh-CN','ar-SA','fr-FR','ru-RU','es-ES')][string]$CurrentLanguage = 'en-US',
    [ValidateSet('en-US','zh-CN','ar-SA','fr-FR','ru-RU','es-ES','System')][string]$SetDisplayLanguage,
    [switch]$VerifyDisplayLanguage,
    [switch]$VerifyNarrow,
    [ValidatePattern('\A[0-9]+,[0-9]+,[0-9]+\z')][string]$ExpectedHomeCounts = '0,0,0')

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$process = Get-Process -Id $ProcessId
try {
    if ($process.ProcessName -cne 'MirrorPulse.App') { throw 'Unexpected application process.' }
    # File activation can expose a transient window before the WinUI provider is ready.
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $process.Refresh()
        if ($process.HasExited) { throw "Application exited before navigation with code $($process.ExitCode)." }
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
            try {
                $window = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
                if ($window -and $window.Current.ProcessId -eq $ProcessId) { break }
            } catch [System.Windows.Automation.ElementNotAvailableException] { }
        }
        if ([DateTime]::UtcNow -ge $deadline) { throw 'Unexpected application owner.' }
        Start-Sleep -Milliseconds 150
    } while ($true)
    $tree = [System.Windows.Automation.TreeScope]::Descendants
    $element = [System.Windows.Automation.AutomationElement]
    function Find-WindowElement($Condition, [DateTime]$Until) {
        # A WinUI dialog can replace its automation peers during a read. Never
        # interpret a timeout as absence, and never repeat a button invocation.
        do {
            try { return $window.FindFirst($tree, $Condition) }
            catch {
                if ($_.Exception.GetBaseException().HResult -ne 0x80131505 -or
                    $process.HasExited -or [DateTime]::UtcNow -ge $Until) { throw }
                Start-Sleep -Milliseconds 150
            }
        } while ([DateTime]::UtcNow -lt $Until)
        throw 'Window automation read timed out.'
    }
    function Wait-NavigationControl([string]$Id) {
        $condition = [System.Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty, $Id)
        $until = [DateTime]::UtcNow.AddSeconds(20)
        do {
            $match = Find-WindowElement $condition $until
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
            try {
                $control.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
            } catch {
                throw "Selection failed for $Id. Process exited: $($process.HasExited). $($_.Exception.Message)"
            }
        }
    }

    function Invoke-ButtonByName([string]$Name, [int]$TimeoutSeconds = 20) {
        $condition = [System.Windows.Automation.AndCondition]::new(
            [System.Windows.Automation.PropertyCondition]::new($element::IsEnabledProperty, $true),
            [System.Windows.Automation.PropertyCondition]::new($element::NameProperty, $Name),
            [System.Windows.Automation.PropertyCondition]::new($element::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button))
        $until = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
        do {
            $choice = Find-WindowElement $condition $until
            if ($choice -and $choice.Current.IsEnabled -and (!$NoticePath -or !$choice.Current.IsOffscreen)) {
                $choice.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                return
            }
            if ($process.HasExited) { break }
            Start-Sleep -Milliseconds 150
        } while ([DateTime]::UtcNow -lt $until)
        throw "The installed dialog did not offer '$Name'."
    }

    function Get-LocalizedLabel([string]$Key) {
        $path = Join-Path $PSScriptRoot "../src/MirrorPulse.UI.Resources/Strings/$CurrentLanguage/Resources.resw"
        $resources = [xml][IO.File]::ReadAllText((Resolve-Path -LiteralPath $path).Path)
        $entry = @($resources.root.data | Where-Object name -CEQ $Key)
        if ($entry.Count -ne 1) { throw 'The expected product label is missing from the test input.' }
        [string]$entry[0].value
    }

    function Get-WindowDpi {
        if (!('MirrorPulse.Acceptance.NavigationDesktop' -as [type])) {
            Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

namespace MirrorPulse.Acceptance
{
    public static class NavigationDesktop
    {
        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern uint GetDpiForWindow(IntPtr window);

        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern bool SetForegroundWindow(IntPtr window);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);

        public static void BringIntoView(IntPtr window)
        {
            // Place the test window at a visible origin even on small virtual displays.
            SetWindowPos(window, IntPtr.Zero, 16, 16, 0, 0, 0x0001 | 0x0040);
        }
    }
}
'@
        }
        $value = [MirrorPulse.Acceptance.NavigationDesktop]::GetDpiForWindow($process.MainWindowHandle)
        if ($value -eq 0) { throw 'Windows did not report DPI for the installed window.' }
        return $value
    }

    function Resize-Window([double]$WidthDip, [double]$HeightDip) {
        $scale = (Get-WindowDpi) / 96.0
        $transform = $window.GetCurrentPattern([System.Windows.Automation.TransformPattern]::Pattern)
        $transform.Resize(($WidthDip * $scale), ($HeightDip * $scale))
    }

    function Set-NarrowWindow {
        Resize-Window 540 700
        $until = [DateTime]::UtcNow.AddSeconds(10)
        $dpi = Get-WindowDpi
        $limitPixels = 640 * $dpi / 96.0
        do {
            $width = $window.Current.BoundingRectangle.Width
            if ($width -gt 0 -and $width -le $limitPixels) {
                return @{ dpi=$dpi; widthDip=[math]::Round($width * 96.0 / $dpi) }
            }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $until)
        throw 'Narrow navigation was not exercised.'
    }

    function Wait-ReleaseOutcome {
        $outcomes = [System.Windows.Automation.OrCondition]::new(
            [System.Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty, 'ReleaseChannel.GitHub'),
            [System.Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty, 'ReleaseChannel.Independent'))
        $deadline = [DateTime]::UtcNow.AddSeconds(35)
        do {
            if ($process.HasExited) { throw 'The app exited during the release channel check.' }
            $result = $window.FindFirst($tree, $outcomes)
            if ($result) { return $result.Current.AutomationId.Substring('ReleaseChannel.'.Length) }
            Start-Sleep -Milliseconds 150
        } while ([DateTime]::UtcNow -lt $deadline)
        throw 'The sideloaded edition did not give a release channel.'
    }

    function Test-ReleaseLiveRegion {
        $references = @($element.Assembly.Location,[System.Windows.Automation.AutomationElementIdentifiers].Assembly.Location)
        Add-Type -ReferencedAssemblies $references -TypeDefinition @'
using System;
using System.Collections.Concurrent;
using System.Windows.Automation;

namespace MirrorPulse.Acceptance
{
    public sealed class StatusListener : IDisposable
    {
        private readonly AutomationElement window;
        private readonly int processId;
        private readonly AutomationEventHandler handler;
        private readonly ConcurrentDictionary<string, string> observed = new ConcurrentDictionary<string, string>();

        public StatusListener(AutomationElement window, int processId)
        {
            this.window = window;
            this.processId = processId;
            handler = OnChanged;
            Automation.AddAutomationEventHandler(AutomationElementIdentifiers.LiveRegionChangedEvent,
                window, TreeScope.Descendants, handler);
        }

        private void OnChanged(object sender, AutomationEventArgs args)
        {
            var element = sender as AutomationElement;
            if (element == null) return;
            try
            {
                var current = element.Current;
                if (current.ProcessId == processId && current.AutomationId.StartsWith("ReleaseChannel.", StringComparison.Ordinal))
                    observed[current.AutomationId] = current.Name;
            }
            catch (ElementNotAvailableException) { }
        }

        public bool Contains(string id, string expected)
        {
            string actual;
            return observed.TryGetValue(id, out actual) && String.Equals(actual, expected, StringComparison.Ordinal);
        }

        public void Dispose()
        {
            Automation.RemoveAutomationEventHandler(AutomationElementIdentifiers.LiveRegionChangedEvent, window, handler);
        }
    }
}
'@
        $listener = [MirrorPulse.Acceptance.StatusListener]::new($window, $ProcessId)
        try {
            Invoke-NavigationControl 'ShowReleaseChannel'
            $state = Wait-ReleaseOutcome
            $label = Get-LocalizedLabel "Release.$state"
            $deadline = [DateTime]::UtcNow.AddSeconds(5)
            do {
                if ($listener.Contains("ReleaseChannel.$state", $label)) { return }
                Start-Sleep -Milliseconds 150
            } while ([DateTime]::UtcNow -lt $deadline)
            throw 'The localized release channel did not emit its UI Automation live-region event.'
        } finally { $listener.Dispose() }
    }

    if ($SelectInitialLocation) {
        $location = Wait-NavigationControl 'InitialSyncLocation'
        $value = $location.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
        if ($value.Current.Value -ine (Join-Path $env:USERPROFILE 'MirrorPulse')) {
            throw 'Unexpected default synchronization folder.'
        }
        Invoke-ButtonByName (Get-LocalizedLabel 'Common.Next')
        # An empty catalog opens Quick Start before Home. Leave the welcome
        # choice untouched for the next launch and the normal navigation test.
        $null = Wait-NavigationControl 'SetupDataFlow'
        $null = Wait-NavigationControl 'SetupLater'
        return
    }

    if ($SettingsRecovery) {
        $banner = Wait-NavigationControl 'CatalogRecovery'
        $button = Wait-NavigationControl 'StartupRecoveryAction'
        if ($banner.Current.Name -cne (Get-LocalizedLabel 'Error.ConfigurationRead') -or
            $button.Current.Name -cne (Get-LocalizedLabel 'Common.Refresh')) {
            throw 'The settings error did not expose the expected localized recovery action.'
        }
        if ($SettingsRecovery -ceq 'Retry') {
            Invoke-NavigationControl 'StartupRecoveryAction'
            $deadline = [DateTime]::UtcNow.AddSeconds(60)
            $errorAction = [System.Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty, 'StartupRecoveryAction')
            while ($window.FindFirst($tree,$errorAction)) {
                if ($process.HasExited -or [DateTime]::UtcNow -ge $deadline) { throw 'Settings retry did not recover the original window.' }
                Start-Sleep -Milliseconds 200
            }
            $null = Wait-NavigationControl 'HomeCounts'
        }
        return
    }
    if ($Quit) {
        Invoke-NavigationControl 'ShellSettings'
        Invoke-NavigationControl 'ExitAndStopSync'
        Invoke-ButtonByName (Get-LocalizedLabel 'Settings.Quit')
        if (!$process.WaitForExit(65000)) { throw 'The app did not quit after Host shutdown.' }
        return
    }

    $pending = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    if ($NoticePath) {
        foreach ($id in $NoticeIds.Split(',')) {
            if (!$pending.Add(([guid]::ParseExact($id,'D')).ToString('D'))) { throw 'Duplicate notification ID.' }
        }
        if ($pending.Count -ne $NoticeCount) { throw 'Unexpected notification count.' }
    }
    for ($notice = 0; $NoticePath -and $notice -lt $NoticeCount; $notice++) {
        $pathLabel = if ($CurrentLanguage -ceq 'ar-SA') { [string][char]0x2066 + $NoticePath + [char]0x2069 } else { $NoticePath }
        $template = Get-LocalizedLabel 'Notice.Body'
        foreach ($field in 'Notice.Title','Notice.Body','Notice.Later') {
            if ($field -eq 'Notice.Body') {
                $until = [DateTime]::UtcNow.AddSeconds(20)
                do {
                    $noticeId = $null
                    foreach ($candidate in $pending) {
                        $byId = [System.Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty, "ConflictNotice.$candidate")
                        $body = Find-WindowElement $byId $until
                        if ($body) { $noticeId = $candidate; break }
                    }
                    if ($noticeId) { break }
                    if ([DateTime]::UtcNow -ge $until) {
                        $peers = $window.FindAll($tree, [System.Windows.Automation.Condition]::TrueCondition)
                        $ids = @($peers | ForEach-Object { $_.Current.AutomationId } | Where-Object { $_ -clike 'ConflictNotice.*' })
                        $known = @($ids | Where-Object { $_.Substring(15) -cin $NoticeIds.Split(',') })
                        throw "Missing or repeated conflict notice identity. Visible peers $($ids.Count), known $($known.Count)."
                    }
                    Start-Sleep -Milliseconds 150
                } while ($true)
                $actual = $body.Current.Name
                # Remote and upload paths can use different separators. Match
                # the entire localized string, then require that exact title.
                if ($actual -cne ($template -f $pathLabel)) {
                    $alternate = if ($pathLabel.Contains('/')) { $pathLabel.Replace('/','\') } else { $pathLabel.Replace('\','/') }
                    if ($actual -cne ($template -f $alternate)) { throw 'Incorrect localized conflict notice text or path.' }
                    $pathLabel = $alternate
                }
                continue
            }
            $name = Get-LocalizedLabel $field
            $condition = [System.Windows.Automation.PropertyCondition]::new($element::NameProperty, $name)
            $until = [DateTime]::UtcNow.AddSeconds(25)
            while (!(Find-WindowElement $condition $until)) {
                if ($process.HasExited -or [DateTime]::UtcNow -ge $until) {
                    throw "Missing $field for notice $($notice+1)/$NoticeCount in $CurrentLanguage."
                }
                Start-Sleep -Milliseconds 150
            }
        }
        $field = 'Notice.Open'
        Invoke-ButtonByName (Get-LocalizedLabel 'Notice.Open')
        $field = 'Notice.Dismissed'
        $until = [DateTime]::UtcNow.AddSeconds(20)
        # Detached WinUI peers can still report IsOffscreen=false. Require
        # removal from the live tree and the exact destination in that tree.
        do {
            if (!(Find-WindowElement $byId $until)) {
                $field = 'ConflictTitle'
                $title = Wait-NavigationControl 'ConflictTitle'
                if ($title.Current.Name -ceq $pathLabel) {
                    $field = 'ConflictDetail'
                    $detail = (Wait-NavigationControl 'ConflictDetail').Current.Name
                    if ($detail.Contains($noticeId) -and $pending.Remove($noticeId)) { break }
                }
            }
            if ([DateTime]::UtcNow -ge $until) { throw 'The notice did not close and open its matching conflict.' }
            Start-Sleep -Milliseconds 100
        } while ($true)
        if ($notice + 1 -lt $NoticeCount) {
            # Stay for a full notification tick before leaving the center.
            if ($notice -eq 0) {
                Start-Sleep -Milliseconds 2300
                if (Find-WindowElement $condition ([DateTime]::UtcNow.AddSeconds(5))) {
                    throw 'Another reminder interrupted the active conflict review.'
                }
            }
            $field = 'ShellHome'
            Invoke-NavigationControl 'ShellHome'
        }
    }

    if ($SetDisplayLanguage -or $VerifyDisplayLanguage) {
        Resize-Window 1100 740
        if ($VerifyDisplayLanguage) {
            $homeControl = Wait-NavigationControl 'ShellHome'
            $about = Wait-NavigationControl 'ShellAbout'
            $minimum = 200 * (Get-WindowDpi) / 96.0
            if ($homeControl.Current.BoundingRectangle.Width -lt $minimum -or $about.Current.BoundingRectangle.Width -lt $minimum) {
                throw 'Expanded navigation retained icon-only menu items.'
            }
            if ($homeControl.Current.Name -cne (Get-LocalizedLabel 'Navigation.Home') -or
                $about.Current.Name -cne (Get-LocalizedLabel 'Navigation.About')) {
                throw "Installed navigation did not use $CurrentLanguage."
            }
            Invoke-NavigationControl 'ShellAbout'
            $version = Wait-NavigationControl 'AboutPackage'
            $check = Wait-NavigationControl 'ShowReleaseChannel'
            $daily = Wait-NavigationControl 'AutomaticChecks'
            $manual = Wait-NavigationControl 'CheckForUpdates'
            if ($daily.Current.Name -cne (Get-LocalizedLabel 'Release.Automatic') -or
                $manual.Current.Name -cne (Get-LocalizedLabel 'Release.Check') -or
                !$manual.Current.IsEnabled -or !$daily.Current.IsEnabled -or
                !$manual.Current.IsKeyboardFocusable -or !$daily.Current.IsKeyboardFocusable) {
                throw 'The standard edition lost localized or keyboard-accessible update controls.'
            }
            if ($check.Current.Name -cne (Get-LocalizedLabel 'Release.Channel') -or
                $version.Current.Name -cnotmatch '^MirrorPulse\s+\u00b7\s+[0-9]+(?:\.[0-9]+){3}$') {
                throw 'The localized About page lost its label or exact package identity.'
            }
            $product = Wait-NavigationControl 'AboutProduct'
            $direction = if ($homeControl.Current.BoundingRectangle.Left -gt $product.Current.BoundingRectangle.Left) { 'rtl' } else { 'ltr' }
            if (($direction -ceq 'rtl') -ne ($CurrentLanguage -ceq 'ar-SA')) {
                throw "Installed layout did not mirror as expected for $CurrentLanguage."
            }
            if ($VerifyNarrow) {
                Invoke-NavigationControl 'ShellSettings'
                $null = Set-NarrowWindow
                $settings = (Wait-NavigationControl 'DisplayLanguage').Current
                $bounds = $window.Current.BoundingRectangle
                if ($settings.IsOffscreen -or $settings.BoundingRectangle.Width -le 0 -or
                    $settings.BoundingRectangle.Left -lt $bounds.Left -or $settings.BoundingRectangle.Right -gt $bounds.Right) {
                    throw 'The display language control was outside the compact settings window.'
                }
                return "$CurrentLanguage|$direction|narrow"
            }
            if ($CurrentLanguage -ceq 'ar-SA') {
                Test-ReleaseLiveRegion
            }
            $helpPanel = Wait-NavigationControl 'SyncHelp'
            $helpPanel.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
            if ((Wait-NavigationControl 'SyncHelpText').Current.Name -cne (Get-LocalizedLabel 'Help.Sync')) {
                throw "Offline help did not use $CurrentLanguage."
            }
            $brand = $product.Current.Name
            if ($CurrentLanguage -ceq 'ar-SA') { $brand = [string][char]0x2066 + $brand + [char]0x2069 }
            Invoke-NavigationControl 'ShellMarket'
            if ((Wait-NavigationControl 'MarketDescription').Current.Name -cne ((Get-LocalizedLabel 'Market.Description') -f $brand)) {
                throw "Market description did not use $CurrentLanguage."
            }
            Invoke-NavigationControl 'ShellAbout'
            Invoke-NavigationControl 'OpenQuickStart'
            if ((Wait-NavigationControl 'SetupDataFlow').Current.Name -cne ((Get-LocalizedLabel 'QuickStart.DataFlow') -f $brand)) {
                throw "The setup explanation did not identify the edition in $CurrentLanguage."
            }
            Invoke-NavigationControl 'SetupLater'
            $null = Wait-NavigationControl 'AboutProduct'
            Invoke-NavigationControl 'ShellHome'
            $null = Wait-NavigationControl 'HomeCounts'
            if ($CurrentLanguage -ceq 'ar-SA') { "$CurrentLanguage|$direction|live-region" } else { "$CurrentLanguage|$direction" }
        }
        if ($SetDisplayLanguage) {
            Invoke-NavigationControl 'ShellSettings'
            $languages = Wait-NavigationControl 'DisplayLanguage'
            $languages.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
            $filter = [System.Windows.Automation.AndCondition]::new(
                [System.Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty, "DisplayLanguage.$SetDisplayLanguage"),
                [System.Windows.Automation.PropertyCondition]::new($element::ProcessIdProperty, $ProcessId))
            $deadline = [DateTime]::UtcNow.AddSeconds(10)
            do {
                $item = $element::RootElement.FindFirst($tree, $filter)
                if ($item) { break }
                if ($process.HasExited -or [DateTime]::UtcNow -ge $deadline) { throw 'The requested display language did not appear.' }
                Start-Sleep -Milliseconds 150
            } while ($true)
            $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
            $notice = Wait-NavigationControl 'DisplayLanguageNotice'
            if ($notice.Current.Name -cne (Get-LocalizedLabel 'Settings.LanguageRestart')) {
                throw 'The app could not save the display language for its next launch.'
            }
        }
        return
    }

    if ($ReleaseOnlinePlaceholders -or $PrepareUninstall) {
        Invoke-NavigationControl 'ShellSettings'
        if ($PrepareUninstall) {
            Invoke-NavigationControl 'PrepareUninstall'
            Invoke-ButtonByName 'Download and disconnect'
            Invoke-ButtonByName 'Done' 180
        } else {
            Invoke-NavigationControl 'PreviewPlaceholderRemoval'
            Invoke-NavigationControl 'ChangePlaceholderRegistration'
            Invoke-ButtonByName 'Release online files'
        }
        if (!$process.WaitForExit(180000)) { throw 'The installed app did not confirm the completed disconnect.' }
        return
    }

    if ($PackagePath) {
        $box = Wait-NavigationControl 'PackagePathTextBox'
        if ($box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value -ine $PackagePath) {
            throw 'Activated package did not reach this edition.'
        }
        if ($InstallMode -ceq 'Reject') {
            $null = Wait-NavigationControl 'InstallResult.failed'
            $condition = [System.Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty, 'InstallButton')
            $install = $window.FindFirst($tree, $condition)
            if (!$install -or $install.Current.IsEnabled) { throw 'Expected a disabled installation button for an unverified package.' }
            foreach ($id in 'VerifyPublisherKey','PublisherList') {
                $condition = [System.Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty, $id)
                if ($window.FindFirst($tree, $condition)) { throw 'File activation offered a trust change.' }
            }
        }
        if ($InstallMode -ceq 'Review') {
            $verified = Wait-NavigationControl 'InstallResult.verified'
            if (!$verified.Current.Name -or $verified.Current.Name -notlike '*example.desktop-authorization*') {
                throw 'The verified package review did not identify the Adapter.'
            }
            Invoke-NavigationControl 'InstallButton'
            Invoke-ButtonByName 'Cancel'
            $null = Wait-NavigationControl 'InstallResult.cancelled'
        }
        Invoke-NavigationControl 'CancelInstall'
        $until = [DateTime]::UtcNow.AddSeconds(10)
        $condition = [System.Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty, 'CancelInstall')
        while ($window.FindFirst($tree, $condition)) {
            if ([DateTime]::UtcNow -gt $until) { throw 'Cancel did not dismiss the install page.' }
            Start-Sleep -Milliseconds 100
        }
        $window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
        $deadline = [DateTime]::UtcNow.AddSeconds(15)
        do {
            $process.Refresh()
            if (!$process.HasExited -and $process.MainWindowHandle -eq [IntPtr]::Zero) { break }
            if ($process.HasExited -or [DateTime]::UtcNow -gt $deadline) { throw 'File activation window did not hide into the tray.' }
            Start-Sleep -Milliseconds 150
        } while ($true)
        return
    }

    Resize-Window 1100 740
    $null = Wait-NavigationControl 'ShellAdapters'
    Invoke-NavigationControl 'ShellHome'
    $setup = [System.Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty, 'SetupLater')
    $counts = [System.Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty, 'HomeCounts')
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    while (!$window.FindFirst($tree, $counts)) {
        if ($window.FindFirst($tree, $setup)) { Invoke-NavigationControl 'SetupLater'; break }
        if ([DateTime]::UtcNow -ge $deadline) { throw 'Neither the first-use page nor Home is ready.' }
        Start-Sleep -Milliseconds 150
    }
    $null = Wait-NavigationControl 'HomeCounts'
    (Wait-NavigationControl 'HomeSync').GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    $null = Wait-NavigationControl 'HomeCounts'
    $null = Wait-NavigationControl 'SyncRefresh'
    $progress = [System.Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty, 'SyncStatusLoading')
    if ($window.FindFirst($tree, $progress)) { throw 'Loading indicator remained after refresh.' }
    $message = (Wait-NavigationControl 'SyncStatusMessageText').Current.Name
    if ($LongList) {
        if ($message -cne (Get-LocalizedLabel 'Sync.FingerprintNote')) { throw 'The installed deployment list did not finish loading.' }
        $list = Wait-NavigationControl 'SyncInstanceStatusList'
        $scroll = $list.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
        if (!$scroll.Current.VerticallyScrollable) { throw 'Expected more deployments than the viewport can hold.' }
        foreach ($position in 100,0) {
            $scroll.SetScrollPercent(-1, $position)
            $deadline = [DateTime]::UtcNow.AddSeconds(10)
            while ([math]::Abs($scroll.Current.VerticalScrollPercent - $position) -gt 1) {
                if ([DateTime]::UtcNow -ge $deadline) { throw 'The deployment list failed to reach the requested edge.' }
                Start-Sleep -Milliseconds 100
            }
        }
        return
    }
    if ($message -cne (Get-LocalizedLabel 'Sync.NoDeployments')) { throw 'Expected an empty sync status.' }
    (Wait-NavigationControl 'AvailabilityPath').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('missing-file.txt')
    Invoke-NavigationControl 'CheckAvailability'
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    $expectedAvailability = Get-LocalizedLabel 'Sync.AvailabilityFailed'
    while ((Wait-NavigationControl 'AvailabilityState').Current.Name -cne $expectedAvailability) {
        if ([DateTime]::UtcNow -ge $deadline) { throw 'Missing file feedback was absent.' }
        Start-Sleep -Milliseconds 150
    }
    $null = Wait-NavigationControl 'CheckAvailability'
    Invoke-NavigationControl 'ShellMarket'
    if ((Wait-NavigationControl 'MarketPreview').Current.Name -cne (Get-LocalizedLabel 'Market.Soon')) { throw 'Market preview did not load.' }
    Invoke-NavigationControl 'ShellAbout'
    if ((Wait-NavigationControl 'AboutTeam').Current.Name -cne 'MirrorPulse Team' -or
        (Wait-NavigationControl 'AboutProduct').Current.Name -cne 'MirrorPulse' -or
        (Wait-NavigationControl 'AboutPackage').Current.Name -notlike 'MirrorPulse*') {
        throw 'The About page did not identify the installed standard edition.'
    }
    foreach ($key in 'Website','Source','Issues','Notice','License') {
        $link = Wait-NavigationControl "About$key"
        if ($link.Current.Name -cne (Get-LocalizedLabel "About.$key")) { throw "Incorrect About link label for $key." }
        $null = $link.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    }
    Invoke-NavigationControl 'ShowReleaseChannel'
    $channel = Wait-ReleaseOutcome
    $listing = $window.FindFirst($tree, [System.Windows.Automation.PropertyCondition]::new(
        $element::AutomationIdProperty, 'OpenReleasePage'))
    if (!$listing -or $channel -cne 'GitHub') { throw 'Missing standard release page.' }
    $cliPath = Join-Path (Split-Path $process.Path) 'mp.exe'
    function Assert-UpdatePreference([bool]$Expected) {
        $deadline = [DateTime]::UtcNow.AddSeconds(8)
        do {
            $reply = & $cliPath --json --no-start update status | ConvertFrom-Json
            if ($LASTEXITCODE -or $reply.data.source -cne 'https://github.com/mirrorpulse/MirrorPulse/releases') {
                throw 'Cannot verify the desktop release preference from the installed CLI.'
            }
            if ($reply.data.automatic -eq $Expected) { return }
            Start-Sleep -Milliseconds 200
        } while ([DateTime]::UtcNow -lt $deadline)
        throw 'The CLI did not observe the WinUI update setting.'
    }
    Assert-UpdatePreference $true
    $toggle = (Wait-NavigationControl 'AutomaticChecks').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    $toggle.Toggle()
    Assert-UpdatePreference $false
    try {
        Invoke-NavigationControl 'CheckForUpdates'
        $until = [DateTime]::UtcNow.AddSeconds(30)
        $result = Wait-NavigationControl 'UpdateResult'
        do {
            $label = $result.Current.Name
            if ($label -and $label -cne (Get-LocalizedLabel 'Release.Checking')) { break }
            Start-Sleep -Milliseconds 150
        } while ([DateTime]::UtcNow -lt $until)
        $outcome = @('Current','NoRelease','Offline','RateLimited','Unavailable','InvalidResponse' |
            Where-Object { $label -ceq (Get-LocalizedLabel "Release.$_") })
        if ($label -cmatch '^Version [0-9]+\.[0-9]+\.[0-9]+(-preview\.[0-9]+)? is available\.$') { $outcome = @('Available') }
        if ($outcome.Count -ne 1 -or $outcome[0] -eq 'InvalidResponse') { throw 'Unexpected manual release check response.' }
        Assert-UpdatePreference $false
    } finally {
        $toggle.Toggle()
        Assert-UpdatePreference $true
    }
    Invoke-NavigationControl 'ShellSettings'
    foreach ($id in 'DisplayLanguage','SettingsInstallAdapter','PreviewPlaceholderRemoval','PrepareUninstall','ExportDiagnostics','ExitAndStopSync') {
        $null = Wait-NavigationControl $id
    }
    # Reproduce an extreme resize and check the actual DPI-scaled tracking limits.
    Resize-Window 120 180
    $scale = (Get-WindowDpi) / 96.0
    $until = [DateTime]::UtcNow.AddSeconds(5)
    do {
        Start-Sleep -Milliseconds 100
        $bounds = $window.Current.BoundingRectangle
        $width = $bounds.Width / $scale
        $height = $bounds.Height / $scale
        if ($width -ge 479 -and $width -le 481 -and $height -ge 359 -and $height -le 361) { break }
        if ([DateTime]::UtcNow -ge $until) { throw "Window resized to unexpected dimensions: $width x $height DIP." }
    } while ($true)
    $narrow = Set-NarrowWindow
    # Exercise the actual accelerators on the installed app in compact mode.
    Add-Type -AssemblyName System.Windows.Forms
    $interactive = [Environment]::UserInteractive
    $keyboard = @{}
    $hosted = $env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_ENVIRONMENT -eq 'github-hosted' -and $env:RUNNER_ARCH -eq 'ARM64'
    function Invoke-NavigationShortcut([string]$ControlId, [string]$Shortcut, [string]$Route) {
        $deadline = [DateTime]::UtcNow.AddSeconds(12)
        $focused = $false
        [MirrorPulse.Acceptance.NavigationDesktop]::BringIntoView($process.MainWindowHandle)
        do {
            $null = [MirrorPulse.Acceptance.NavigationDesktop]::SetForegroundWindow($process.MainWindowHandle)
            $control = Wait-NavigationControl $ControlId
            $scroll = $null
            if ($control.Current.IsOffscreen -and
                $control.TryGetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern, [ref]$scroll)) {
                $scroll.ScrollIntoView()
            }
            $control.SetFocus()
            Start-Sleep -Milliseconds 150
            $target = $element::FocusedElement
            $foreground = [MirrorPulse.Acceptance.NavigationDesktop]::GetForegroundWindow() -eq $process.MainWindowHandle
            $focused = $foreground -and $control.Current.HasKeyboardFocus -and $target.Current.ProcessId -eq $ProcessId -and
                $target.Current.AutomationId -ceq $ControlId
        } until ($focused -or [DateTime]::UtcNow -ge $deadline)
        if (!$focused) {
            if ($hosted -and !$foreground -and $control.Current.HasKeyboardFocus -and
                !$control.Current.IsOffscreen -and $control.Current.ProcessId -eq $ProcessId) {
                # Never send global keys to a different foreground application.
                # Report UIA separately so the physical desktop check remains outstanding.
                $keyboard[$ControlId] = 'UIAutomationOnlyNoForeground'
                # Minimal mode collapses the navigation pane. Reopen the wide
                # pane for selection, then verify the destination at 540 DIP.
                Resize-Window 1100 740
                Invoke-NavigationControl $Route
                $destination = if ($Route -ceq 'ShellHome') { 'HomeCounts' } else { 'ExportDiagnostics' }
                $null = Wait-NavigationControl $destination
                $null = Set-NarrowWindow
                return
            }
            throw "Keyboard focus outside $ControlId. Expected process active=$($target.Current.ProcessId -eq $ProcessId), offscreen=$($control.Current.IsOffscreen), interactive=$interactive, foreground=$([MirrorPulse.Acceptance.NavigationDesktop]::GetForegroundWindow() -eq $process.MainWindowHandle), focus=$($control.Current.HasKeyboardFocus)."
        }
        [System.Windows.Forms.SendKeys]::SendWait($Shortcut)
        $keyboard[$ControlId] = 'SendKeys'
    }
    Invoke-NavigationShortcut 'ExportDiagnostics' '^1' 'ShellHome'
    $expectedCounts = @($ExpectedHomeCounts.Split(',') | ForEach-Object {
        [long]::Parse($_, [Globalization.CultureInfo]::InvariantCulture)
    })
    $expectedLabel = [string]::Format([Globalization.CultureInfo]::GetCultureInfo($CurrentLanguage),
        (Get-LocalizedLabel 'Home.Counts'), [object[]]$expectedCounts)
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $counts = Wait-NavigationControl 'HomeCounts'
        if ($counts.Current.Name -ceq $expectedLabel) { break }
        if ([DateTime]::UtcNow -ge $deadline) { throw 'The installed home page did not agree with the CLI Host counts.' }
        Start-Sleep -Milliseconds 150
    } while ($true)
    Invoke-NavigationShortcut 'GetStarted' '%{LEFT}' 'ShellSettings'
    Invoke-NavigationControl 'ExportDiagnostics'
    $until = [DateTime]::UtcNow.AddSeconds(45)
    do {
        # WinUI can replace peers during the export status transition. Retry
        # only the observation, never the export request or receipt check.
        try {
            $items = $window.FindAll($tree, [System.Windows.Automation.Condition]::TrueCondition)
            foreach ($item in $items) {
                if ($item.Current.AutomationId -cmatch '^ExportResult\.completed\.([0-9a-f-]{36})$') {
                    $id = [guid]::ParseExact($Matches[1], 'D')
                    if ($id -eq [guid]::Empty) { throw 'Missing export identity.' }
                    Resize-Window 1100 740
                    return (@{ operationId=$id.ToString('D'); keyboard=$keyboard; channel=$channel; updateCheck=$outcome[0]; homeCounts=$expectedCounts
                        dpi=$narrow.dpi; narrowWidthDip=$narrow.widthDip } | ConvertTo-Json -Compress)
                }
            }
        } catch [System.Windows.Automation.ElementNotAvailableException] {
            if ($process.HasExited -or [DateTime]::UtcNow -ge $until) { throw }
        }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $until)
    throw 'Installed WinUI did not confirm the diagnostic publication.'
} catch {
    [Console]::Error.WriteLine("Navigation failed at line $($_.InvocationInfo.ScriptLineNumber), notice $notice/$NoticeCount, field $field, locale $CurrentLanguage.")
    throw
} finally { $process.Dispose() }
