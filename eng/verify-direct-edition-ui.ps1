[CmdletBinding()]
param(
    [Parameter(Mandatory)][int]$ProcessId,
    [Parameter(Mandatory)][string]$SourcePath,
    [Parameter(Mandatory)][string]$RootKey,
    [Parameter(Mandatory)][string]$RootLabel,
    [Parameter(Mandatory)][string]$InstanceName,
    [switch]$VerifyRegisteredRoot,
    [string]$StandardSyncPath,
    [string]$LocalizedTitle,
    [ValidateSet('en-US','zh-CN','ar-SA','fr-FR','ru-RU','es-ES')][string]$SetupLanguage
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$process = Get-Process -Id $ProcessId
try {
    if ($process.ProcessName -cne 'MirrorPulse.App' -or $process.MainWindowHandle -eq [IntPtr]::Zero) {
        throw 'The direct edition UI probe requires the activated MirrorPulse window.'
    }
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
    if ($window.Current.ProcessId -ne $ProcessId) { throw 'The UI window belongs to another process.' }

    function Save-TutorialPage([string]$Page) {
        if ($env:TUTORIAL_IMAGES -cne 'true') { return }
        if ($env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:GITHUB_EVENT_NAME -cne 'workflow_dispatch' -or
            $VerifyRegisteredRoot -or $process.HasExited -or $window.Current.ProcessId -ne $ProcessId) {
            throw 'Tutorial images require an empty setup on a disposable hosted desktop.'
        }
        if (-not ('TutorialWindow' -as [type])) {
            Add-Type -AssemblyName System.Drawing
            Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TutorialWindow {
    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
}
'@
        }
        # Render only this verified app window, before entering any deployment data.
        Start-Sleep -Milliseconds 600
        $bounds = $window.Current.BoundingRectangle
        $image = [Drawing.Bitmap]::new([int]$bounds.Width, [int]$bounds.Height)
        try {
            $canvas = [Drawing.Graphics]::FromImage($image)
            try {
                $dc = $canvas.GetHdc()
                try {
                    if (![TutorialWindow]::PrintWindow($process.MainWindowHandle, $dc, 2)) {
                        throw 'Could not render the setup window.'
                    }
                } finally { $canvas.ReleaseHdc($dc) }
            } finally { $canvas.Dispose() }
            $directory = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot '../artifacts/tutorial-pages'))
            $edition = if ($StandardSyncPath) { 'standard' } else { 'custom' }
            $image.Save((Join-Path $directory.FullName "$edition-$Page.png"), [Drawing.Imaging.ImageFormat]::Png)
        } finally { $image.Dispose() }
    }

    function Find-Control([string]$AutomationId) {
        $condition = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $AutomationId)
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        do {
            $control = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
            if ($control -and $control.Current.IsEnabled) { return $control }
            Start-Sleep -Milliseconds 200
        } while ([DateTime]::UtcNow -lt $deadline)
        throw "The installed direct edition did not expose the enabled control $AutomationId."
    }

    function Read-ValuePattern([string]$AutomationId) {
        (Find-Control $AutomationId).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    }

    function Invoke-Control([string]$AutomationId) {
        $target = Find-Control $AutomationId
        $pattern = $null
        if ($target.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
            $pattern.Invoke()
        } else {
            $target.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        }
    }

    function Open-LocalSetupForm {
        $menu = (Find-Control 'SetupSource').GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
        $menu.Expand()
        Invoke-Control 'SetupAdapter.com.mirrorpulse.adapter.local'
        Invoke-Control 'SetupConfigure'
        # The static name box exists before OnNavigatedTo finishes reading the
        # topology. The signed source input is created after the title is set.
        $null = Find-Control 'AdapterField.sourceDirectory'
    }

    $fields = [ordered]@{
        'AdapterField.sourceDirectory' = $SourcePath
        'AdapterInstanceName' = $InstanceName
        "AdapterRoot.$RootKey" = $RootLabel
    }
    if ($VerifyRegisteredRoot) {
        Invoke-Control 'DirectConfigureStorage'
    } else {
        if ($StandardSyncPath) {
            $window.GetCurrentPattern([System.Windows.Automation.TransformPattern]::Pattern).Resize(1100, 740)
            Invoke-Control 'ShellSettings'
            Invoke-Control 'OpenQuickStart'
            $null = Find-Control 'SetupLater'
            Save-TutorialPage 'welcome'
            Invoke-Control 'SetupLater'
            $null = Find-Control 'HomeCounts'
            Invoke-Control 'ShellSettings'
            Invoke-Control 'OpenQuickStart'
            Open-LocalSetupForm
            if ($SetupLanguage) {
                $labels = [xml][IO.File]::ReadAllText((Join-Path $PSScriptRoot "../src/MirrorPulse.UI.Resources/Strings/$SetupLanguage/Resources.resw"))
                $create = @($labels.root.data | Where-Object name -CEQ 'Form.Create')
                if (!$LocalizedTitle -or (Read-ValuePattern 'AdapterInstanceName').Current.Value -cne $LocalizedTitle) {
                    throw 'The loaded first deployment form did not use the signed title.'
                }
                if ($create.Count -ne 1 -or (Find-Control 'AdapterInstanceSave').Current.Name -cne $create[0].value) {
                    throw 'The loaded first deployment form did not use the localized create action.'
                }
            }
            (Read-ValuePattern 'AdapterField.sourceDirectory').SetValue('')
            Invoke-Control 'AdapterInstanceSave'
            $deadline = [DateTime]::UtcNow.AddSeconds(10)
            do {
                $source = Find-Control 'AdapterField.sourceDirectory'
                if ($source.Current.HasKeyboardFocus -and ![string]::IsNullOrWhiteSpace($source.Current.HelpText)) { break }
                if ([DateTime]::UtcNow -ge $deadline) { throw 'Required-source feedback did not reach the input field.' }
                Start-Sleep -Milliseconds 150
            } while ($true)
            Invoke-Control 'AdapterInstanceCancel'
            Open-LocalSetupForm
        } else {
            $null = Find-Control 'SetupConfigure'
            Save-TutorialPage 'welcome'
            Invoke-Control 'SetupConfigure'
        }
        if ($env:TUTORIAL_IMAGES -ceq 'true') {
            if ((Read-ValuePattern 'AdapterField.sourceDirectory').Current.Value) {
                throw 'The tutorial requires an empty source field.'
            }
            Save-TutorialPage 'configuration'
        }
        foreach ($field in $fields.GetEnumerator()) {
            (Read-ValuePattern $field.Key).SetValue($field.Value)
        }
        if ($StandardSyncPath) {
            $preview = Find-Control 'SetupFolderPreview'
            $until = [DateTime]::UtcNow.AddSeconds(10)
            do {
                if ($preview.Current.Name -ieq $StandardSyncPath) { break }
                if ($process.HasExited -or [DateTime]::UtcNow -ge $until) {
                    throw 'The first-use form did not preview the exact deployment path.'
                }
                Start-Sleep -Milliseconds 150
            } while ($true)
        }
        Invoke-Control 'AdapterInstanceSave'
        if ($StandardSyncPath) {
            $until = [DateTime]::UtcNow.AddSeconds(60)
            $condition = [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'SetupExplorer')
            do {
                $open = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
                if ($open -and $open.Current.IsEnabled) { break }
                Invoke-Control 'SetupRefresh'
                Start-Sleep -Milliseconds 350
            } while ([DateTime]::UtcNow -lt $until)
            Invoke-Control 'SetupExplorer'
            Invoke-Control 'SetupLater'
            $null = Find-Control 'HomeCounts'
            Invoke-Control 'ShellSettings'
            Invoke-Control 'OpenQuickStart'
            $null = Find-Control 'SetupExplorer'
            $setup = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
                [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'SetupConfigure'))
            if ($setup -and !$setup.Current.IsOffscreen) { throw 'Quick Start offered a second first deployment.' }
            Invoke-Control 'SetupLater'
            $null = Find-Control 'HomeCounts'
            return
        }
        Invoke-Control 'SetupLater'
        $null = Find-Control 'DirectConfigureStorage'
        $adapterMenu = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
            [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ShellAdapters'))
        if ($adapterMenu) { throw 'The direct edition exposed a redundant Adapter menu.' }
        Invoke-Control 'ShellMarket'
        if ([string]::IsNullOrWhiteSpace((Find-Control 'MarketPreview').Current.Name)) { throw 'The Market preview was empty.' }
        Invoke-Control 'ShellAbout'
        if ((Find-Control 'AboutProduct').Current.Name -cne 'Sample Drive' -or
            (Find-Control 'AboutTeam').Current.Name -cne 'MirrorPulse Team' -or
            (Find-Control 'AboutPackage').Current.Name -cnotlike 'MirrorPulse.SampleDrive *') {
            throw 'The direct edition About page did not identify the installed custom package.'
        }
        Invoke-Control 'ShellSettings'
        foreach ($id in 'DisplayLanguage','SettingsInstallAdapter','OpenQuickStart','PreviewPlaceholderRemoval','PrepareUninstall','ExportDiagnostics','ExitAndStopSync') {
            $null = Find-Control $id
        }
        Invoke-Control 'ShellHome'
        Invoke-Control 'DirectConfigureStorage'
    }
    foreach ($field in $fields.GetEnumerator()) {
        if ((Read-ValuePattern $field.Key).Current.Value -cne $field.Value) {
            throw "The installed form did not restore the saved value for $($field.Key)."
        }
    }
    if ($VerifyRegisteredRoot) {
        (Read-ValuePattern "AdapterRoot.$RootKey").SetValue($RootLabel + ' changed')
        Invoke-Control 'AdapterInstanceSave'
        $expected = 'Rename an existing Sample Drive folder with the protected root rename command.'
        $message = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty, $expected)
        $statusPage = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'DirectConfigureStorage')
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        do {
            if ($window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $message)) { break }
            if ($window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $statusPage)) {
                throw 'The installed form navigated away after trying to change the registered root.'
            }
            if ([DateTime]::UtcNow -ge $deadline) { throw 'The installed form did not show the protected root rename guidance.' }
            Start-Sleep -Milliseconds 200
        } while ($true)
    }
    Invoke-Control 'AdapterInstanceCancel'
    $null = Find-Control 'DirectConfigureStorage'
    if ($VerifyRegisteredRoot) {
        Write-Output 'Verified protected root rename guidance through the installed UI.'
    } else {
        Write-Output 'Verified first configuration, save, direct status and form readback through the installed UI.'
    }
} finally { $process.Dispose() }
