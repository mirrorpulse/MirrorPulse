param([Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference = 'Stop'
if ($env:TUTORIAL_IMAGES -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:GITHUB_EVENT_NAME -cne 'workflow_dispatch' -or (Split-Path $Folder -Leaf) -cne 'First Local folder' -or
    !(Test-Path -LiteralPath (Join-Path $Folder 'first-file.txt') -PathType Leaf)) {
    throw 'Expected the hosted tutorial deployment.'
}
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$shell = New-Object -ComObject Shell.Application
$shell.Open($Folder)
$element = [System.Windows.Automation.AutomationElement]
$scope = [System.Windows.Automation.TreeScope]
$condition = [System.Windows.Automation.PropertyCondition]::new($element::ClassNameProperty,'CabinetWClass')
for ($attempt=0; $attempt -lt 30; $attempt++) {
    Start-Sleep -Milliseconds 500
    $windows = $shell.Windows()
    for ($index=0; $index -lt $windows.Count; $index++) {
        $view = $windows.Item($index)
        if ($null -ne $view -and $view.Document.Folder.Self.Path -ieq $Folder) {
            $view.Visible = $true
            $view.Document.CurrentViewMode = 4
        }
    }
    $frames = $element::RootElement.FindAll($scope::Children,$condition)
    foreach ($frame in $frames) {
        $owner = Get-Process -Id $frame.Current.ProcessId
        if ($owner.Path -ine "$env:WINDIR\explorer.exe") { continue }
        $items = $frame.FindAll($scope::Descendants,[System.Windows.Automation.PropertyCondition]::new(
            $element::ControlTypeProperty,[System.Windows.Automation.ControlType]::ListItem))
        if (!@($items | Where-Object { $_.Current.Name -cin 'first-file','first-file.txt' }).Count) { continue }
        if (!$frame.Current.Name.Contains('First Local folder')) { continue }
        Start-Sleep -Seconds 2
        & (Join-Path $PSScriptRoot 'save-tutorial-window.ps1') $frame.Current.NativeWindowHandle standard-explorer
        return
    }
}
throw "No Explorer frame with the tutorial folder and file. Frames $($frames.Count), shell views $($windows.Count)."
