[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Family,
    [Parameter(Mandatory)][ValidateSet('standard', 'sample-drive')][string]$Edition,
    [Parameter(Mandatory)][guid]$ConflictId,
    [int]$ContinueOwner,
    [ValidateSet('Retry','DeleteLocal','DeleteRemote')][string]$ReviewAction,
    [string]$ExpectedPath,
    [string]$ExpectedInstance,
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
if ($ContinueOwner) {
    if (!$ReviewAction -or $ContinueOwner -le 0) { throw 'Only an active review can reuse a conflict window.' }
} else {
    $launch = [Windows.System.Launcher]::LaunchUriAsync($uri, $options)
    $asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
        $_.Name -ceq 'AsTask' -and $_.IsGenericMethodDefinition -and $_.GetParameters().Length -eq 1 -and
        $_.GetParameters()[0].ParameterType.Name -ceq 'IAsyncOperation`1'
    } | Select-Object -First 1
    $task = $asTask.MakeGenericMethod([bool]).Invoke($null, @($launch))
    if (!$task.Wait(20000) -or !$task.Result) { throw 'Windows did not activate the edition conflict protocol.' }
}

# A fresh random ID must show the exact missing-conflict detail, never a
# different pending row. The caller verifies the package identity of this PID.
$deadline = [DateTime]::UtcNow.AddSeconds(40)
$tree = [System.Windows.Automation.TreeScope]::Descendants
function Find-ConflictControl($Window, [string]$Id) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    $Window.FindFirst($tree, $condition)
}

function Get-ConflictText([string]$Key) {
    $entry = @($resources.root.data | Where-Object name -CEQ $Key)
    if ($entry.Count -ne 1 -or !$entry[0].value) { throw "Missing conflict resource $Key." }
    [string]$entry[0].value
}

function Wait-ConflictElement([int]$Owner, $Selector) {
    $filter = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $Owner),
        $Selector)
    $until = [DateTime]::UtcNow.AddSeconds(12)
    do {
        $found = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst($tree, $filter)
        if ($found -and $found.Current.IsEnabled) { return $found }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $until)
    throw "Conflict review did not reach $stage for $ReviewAction ($CurrentLanguage)."
}

function Review-Conflict($Choice, [int]$Owner) {
    $element = [System.Windows.Automation.AutomationElement]
    $stage = 'choose action'
    $Choice.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    $item = Wait-ConflictElement $Owner ([System.Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty, "ConflictChoice.$ReviewAction"))
    if ($item.Current.Name -cne (Get-ConflictText "Conflict.Action.$ReviewAction")) { throw 'Incorrect conflict action translation.' }
    $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $stage = 'open confirmation'
    $apply = Wait-ConflictElement $Owner ([System.Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty, 'ConflictApply'))
    if ($apply.Current.Name -cne (Get-ConflictText 'Conflict.Apply')) { throw 'Unexpected review button.' }
    $apply.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $stage = 'read confirmation'
    $summary = Wait-ConflictElement $Owner ([System.Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty, 'ConflictConfirmation'))
    $body = $summary.Current.Name
    if (!$body.Contains($ExpectedPath) -or !$body.EndsWith((Get-ConflictText "Conflict.Confirm$ReviewAction"), [StringComparison]::Ordinal)) {
        throw "Incorrect path or consequence for $ReviewAction ($CurrentLanguage)."
    }
    # Only dismiss the dialog. Never invoke a primary action or synthesize keystrokes.
    $stage = 'cancel confirmation'
    if ($env:TUTORIAL_IMAGES -ceq 'true' -and $CurrentLanguage -ceq 'en-US' -and $ReviewAction -ceq 'Retry' -and $ExpectedPath -match '(^|[\\/])first-file\.txt$') {
        & (Join-Path $PSScriptRoot 'save-tutorial-window.ps1') (Get-Process -Id $Owner).MainWindowHandle standard-conflict
    }
    $cancel = Wait-ConflictElement $Owner ([System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new($element::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button),
        [System.Windows.Automation.PropertyCondition]::new($element::NameProperty, (Get-ConflictText 'Common.Cancel'))))
    $cancel.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $until = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $window = $element::FromHandle((Get-Process -Id $Owner).MainWindowHandle)
        if ($window.Current.ProcessId -ne $Owner) { throw 'Lost the review window after cancellation.' }
        if (!(Find-ConflictControl $window 'ConflictConfirmation')) {
            $selected = Find-ConflictControl $window 'ConflictDetail'
            $apply = Find-ConflictControl $window 'ConflictApply'
            if ($selected -and $selected.Current.Name.Contains($ConflictId.ToString('D')) -and
                $apply -and !$apply.Current.IsEnabled) { return }
        }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $until)
    throw 'The confirmation remained open after cancellation.'
}
do {
    foreach ($app in Get-Process -Name MirrorPulse.App -ErrorAction SilentlyContinue) {
        if ($ContinueOwner -and $app.Id -ne $ContinueOwner) { continue }
        if ($app.Path -ine $expectedImage -or $app.MainWindowHandle -eq [IntPtr]::Zero) { continue }
        $window = [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
        if ($window.Current.ProcessId -ne $app.Id) { continue }
        $detail = Find-ConflictControl $window 'ConflictDetail'
        $title = Find-ConflictControl $window 'ConflictTitle'
        $history = Find-ConflictControl $window 'ConflictHistory'
        if ($ReviewAction) {
            $choice = Find-ConflictControl $window 'ConflictChoice'
            $apply = Find-ConflictControl $window 'ConflictApply'
            $stage = 'pending upload detail'
            if ($choice -and $choice.Current.IsEnabled -and $apply -and !$apply.Current.IsEnabled -and
                $title -and $detail -and $ExpectedPath -and $ExpectedInstance -and
                $title.Current.Name.Contains($ExpectedPath) -and $detail.Current.Name.Contains($ExpectedInstance) -and
                $detail.Current.Name.Contains($ConflictId.ToString('D'))) {
                Review-Conflict $choice $app.Id
                return $app.Id
            }
            continue
        }
        $stage = "title=$([bool]$title) history=$([bool]$history) detail=$([bool]$detail) exactId=$($detail -and $detail.Current.Name -ceq $expectedDetail)"
        if ($title -and $title.Current.Name -ceq $missing[0].value -and $history -and
            $detail -and $detail.Current.Name -ceq $expectedDetail) {
            return $app.Id
        }
    }
    Start-Sleep -Milliseconds 250
} while ([DateTime]::UtcNow -lt $deadline)
throw "The installed edition did not show the selected conflict ID in its conflict center ($CurrentLanguage, $stage)."
