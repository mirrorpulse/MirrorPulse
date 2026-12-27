param([string]$Folder)
$ErrorActionPreference='Stop'
if($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_REF -ne 'refs/heads/codex/desktop-deployment-probe' -or
    $Folder -ine "$env:USERPROFILE\MirrorPulse\Photos"){ throw 'Isolated comparison desktop required' }
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$element=[System.Windows.Automation.AutomationElement]
$scope=[System.Windows.Automation.TreeScope]
$condition=[System.Windows.Automation.PropertyCondition]::new($element::ClassNameProperty,'CabinetWClass')
function Assert-Navigation {
    $shell=New-Object -ComObject Shell.Application
    $shell.Open($Folder)
    for($i=0;$i -lt 40;$i++){
        Start-Sleep -Milliseconds 500
        foreach($frame in $element::RootElement.FindAll($scope::Children,$condition)){
            $owner=Get-Process -Id $frame.Current.ProcessId
            if($owner.Path -ine "$env:windir\explorer.exe" -or $frame.Current.Name -notmatch 'Photos'){continue}
            $list=$frame.FindAll($scope::Descendants,[System.Windows.Automation.PropertyCondition]::new(
                $element::ControlTypeProperty,[System.Windows.Automation.ControlType]::ListItem))
            $tree=$frame.FindAll($scope::Descendants,[System.Windows.Automation.PropertyCondition]::new(
                $element::ControlTypeProperty,[System.Windows.Automation.ControlType]::TreeItem))
            $named=$frame.FindAll($scope::Descendants,[System.Windows.Automation.PropertyCondition]::new(
                $element::NameProperty,'MirrorPulse'))
            $rootSeen=@($named | Where-Object {$_.Current.ControlType.ProgrammaticName -in 'ControlType.TreeItem','ControlType.ListItem' -and !$_.Current.IsOffscreen}).Count
            if($i -in 4,15,36){
                Write-Host "Named controls: $($named | ForEach-Object {$_.Current.ControlType.ProgrammaticName})"
                Write-Host "Tree controls: $($tree.Count) list=$($list.Count)"
                Write-Host "Shell namespace: $(@($shell.NameSpace(0).Items() | Where-Object {$_.Path -eq (Split-Path $Folder)}).Count)"
            }
            $fileSeen=@($list | Where-Object {$_.Current.Name -in 'sample','sample.txt'}).Count
            $namespace=@($shell.NameSpace(0).Items() | Where-Object {$_.Path -eq (Split-Path $Folder)})
            if($fileSeen -and $namespace.Count -eq 1 -and $i -ge 5){
                foreach($node in $named){
                    $box=$node.Current.BoundingRectangle
                    Write-Host "Control $($node.Current.ControlType.ProgrammaticName) pos=$($box.Left - $frame.Current.BoundingRectangle.Left),$($box.Top - $frame.Current.BoundingRectangle.Top)"
                }
                & "$PSScriptRoot/desktop-view.ps1" $frame.Current.NativeWindowHandle $owner.Id
                Write-Host "Explorer PID=$($owner.Id) namespace=$($namespace.Count) tree=$rootSeen file=$fileSeen. Inspect captured navigation pane."
                return $owner.Id
            }
        }
    }
    throw "Explorer visibility: tree=$($tree.Count) root=$rootSeen file=$fileSeen"
}
$previous=Assert-Navigation
$owner=Get-Process -Id $previous
if($owner.SessionId -ne (Get-Process -Id $PID).SessionId -or $owner.Path -ine "$env:windir\explorer.exe"){throw 'Wrong Explorer instance'}
Stop-Process -InputObject $owner
if(!$owner.WaitForExit(10000)){throw 'Explorer still running'}
Start-Sleep -Seconds 3
Start-Process -FilePath "$env:windir\explorer.exe" -ArgumentList $Folder
Start-Sleep -Seconds 3
$next=Assert-Navigation
if($next -eq $previous){throw 'Explorer did not restart'}
