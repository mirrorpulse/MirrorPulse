[CmdletBinding()]
param(
    [Parameter(Mandatory)][int]$ProcessId,
    [ValidateSet('en-US','zh-CN','ar-SA','fr-FR','ru-RU','es-ES')][string]$CurrentLanguage = 'en-US',
    [Parameter(Mandatory)][ValidateSet('Create', 'Renew')][string]$Action
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$process = Get-Process -Id $ProcessId
try {
    if ($process.ProcessName -cne 'MirrorPulse.App' -or $process.MainWindowHandle -eq [IntPtr]::Zero) {
        throw 'The authorization fixture requires the installed MirrorPulse window.'
    }
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
    if ($window.Current.ProcessId -ne $ProcessId) { throw 'The authorization window belongs to another process.' }
    $descendants = [System.Windows.Automation.TreeScope]::Descendants
    $elementType = [System.Windows.Automation.AutomationElement]
    $authorizationErrors = @('The operation is not authorized for the current user.', 'The control request is invalid.',
        'The Host could not complete the operation.', 'The Host or one of its storage dependencies is unavailable.',
        'The operation was cancelled.', 'The operation timed out.', 'The requested operation is not supported.')

    function Wait-Control($Property, $Value, $Within = $window) {
        $condition = [System.Windows.Automation.PropertyCondition]::new($Property, $Value)
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        do {
            $control = $Within.FindFirst($descendants, $condition)
            if ($control -and $control.Current.IsEnabled) { return $control }
            Start-Sleep -Milliseconds 200
        } while ([DateTime]::UtcNow -lt $deadline)
        $shownError = foreach ($message in $authorizationErrors) {
            $messageCondition = [System.Windows.Automation.PropertyCondition]::new($elementType::NameProperty, $message)
            if ($window.FindFirst($descendants, $messageCondition)) { $message }
        }
        if ($shownError) { throw "The installed authorization form reported: $($shownError -join ' ')" }
        throw "The installed authorization form did not expose $Value."
    }

    function Find-Control([string]$Id) {
        Wait-Control ($elementType::AutomationIdProperty) $Id
    }

    function Invoke-Control([string]$Id) {
        $target = Find-Control $Id
        $pattern = $null
        if ($target.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern,[ref]$pattern)) {
            $pattern.Invoke()
        } else {
            $target.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        }
    }

    function Read-ValuePattern([string]$Id) {
        (Find-Control $Id).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    }

    $path = Join-Path $PSScriptRoot "../src/MirrorPulse.UI.Resources/Strings/$CurrentLanguage/Resources.resw"
    $resources = [xml][IO.File]::ReadAllText((Resolve-Path -LiteralPath $path).Path)
    function Get-AuthorizationLabel([string]$Key) {
        $entry = @($resources.root.data | Where-Object name -CEQ $Key)
        if ($entry.Count -ne 1 -or !$entry[0].value) { throw "Missing $Key for $CurrentLanguage." }
        [string]$entry[0].value
    }
    function Wait-Status([string]$Key) {
        $null = Wait-Control ($elementType::NameProperty) (Get-AuthorizationLabel $Key)
    }

    $account = 'Synthetic desktop account'
    if ($Action -ceq 'Create' -or $CurrentLanguage -cne 'en-US') {
        Invoke-Control 'ShellAdapters'
        $null = Find-Control 'AdapterSearch'
        Invoke-Control 'AdapterCatalogRefresh'
        $null = Find-Control 'AdapterPackage.example.desktop-authorization'
        $search = Read-ValuePattern 'AdapterSearch'
        $search.SetValue('no-such-adapter')
        $deadline = [DateTime]::UtcNow.AddSeconds(15)
        $emptyCondition = [System.Windows.Automation.PropertyCondition]::new($elementType::AutomationIdProperty,'AdapterSearchEmpty')
        do {
            $empty = $window.FindFirst($descendants,$emptyCondition)
            if ($empty -and !$empty.Current.IsOffscreen -and $empty.Current.Name -ceq (Get-AuthorizationLabel 'Adapters.NoMatches') -and
                $search.Current.Value -ceq 'no-such-adapter') { break }
            if ([DateTime]::UtcNow -ge $deadline) { throw 'The installed search did not report the empty result for the signed catalog.' }
            Start-Sleep -Milliseconds 150
        } while ($true)
        $search.SetValue('Desktop authorization')
        $package = Find-Control 'AdapterPackage.example.desktop-authorization'
        $expander = $package.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
        $expander.Collapse()
        $expander.Expand()
    }
    if ($Action -ceq 'Create') {
        Invoke-Control 'AdapterInstanceCreate'
        (Read-ValuePattern 'AdapterField.account').SetValue($account)
        (Read-ValuePattern 'AdapterInstanceName').SetValue('Authorization desktop fixture')

        Invoke-Control 'AdapterCallback.desktop-authorize.Start'
        $null = Find-Control 'AdapterCallback.desktop-authorize.Cancel'
        Invoke-Control 'AdapterInstanceSave'
        Wait-Status 'Authorization.FinishBeforeSaving'
        Invoke-Control 'AdapterCallback.desktop-authorize.Cancel'
        Wait-Status 'Authorization.Cancelled'
    } else {
        Invoke-Control 'AdapterInstanceConfigure'
        if ((Read-ValuePattern 'AdapterField.account').Current.Value -cne $account) {
            throw 'The installed form did not restore the account after Host restart.'
        }
    }

    Invoke-Control 'AdapterCallback.desktop-authorize.Start'
    Invoke-Control 'AdapterCallback.desktop-authorize.Check'
    Wait-Status 'Authorization.Ready'
    Invoke-Control 'AdapterInstanceSave'
    $null = Find-Control 'AdapterInstanceConfigure'
    Write-Output "Verified $Action through the installed authorization form."
} finally { $process.Dispose() }
