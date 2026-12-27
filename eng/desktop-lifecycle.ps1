function Invoke-MsiTransaction([string]$Verb,[string]$Name,[string]$Expected){
    $p=Start-Process msiexec.exe -ArgumentList "/$Verb artifacts\$Name.msi /qn /norestart /L*v artifacts\$Name-$Verb.log" -Wait -PassThru
    if($p.ExitCode){throw "$Verb $Name failed $($p.ExitCode)"}
    $rows=@(Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*' | Where-Object DisplayName -eq 'MirrorPulse Desktop Test')
    if($Verb -eq 'x'){
        if($rows.Count -or (Test-Path "$install\mp.exe")){throw 'Per-user removal incomplete'}
    }elseif($rows.Count -ne 1 -or $rows[0].DisplayVersion -ne $Expected -or (Get-Content "$install\revision.txt") -ne $Expected){
        throw "Per-user registration mismatch $($rows.DisplayVersion)"
    }
    Write-Host "MSI $Verb $Name HKCU=$($rows.Count) version=$($rows.DisplayVersion)"
}
function Stop-DesktopFixture {
    if(!$app.HasExited){
        Assert-Unpackaged $app 'MirrorPulse.App.exe'
        Stop-Process -InputObject $app
        if(!$app.WaitForExit(15000)){throw 'Test window still open'}
    }
    $running=Get-Process -Id (Invoke-Client @('--no-start','host','status')).processId
    Assert-Unpackaged $running 'host\MirrorPulse.Host.exe'
    $null=Invoke-Client @('--no-start','host','stop')
    if(!$running.WaitForExit(30000)){throw 'Host did not exit'}
}
function Assert-Upgrade {
    Stop-DesktopFixture
    Invoke-MsiTransaction i upgraded '1.0.2'
    $null=Invoke-Client @('host','start')
    Assert-Root
    Assert-Content $localFile "$source\sample.txt" $original
    Assert-Content $otherFile "$source2\sample.txt" $other
    if((Get-Sample).memberId -ne $member.memberId){throw 'Changed file identity on upgrade'}
    Write-Host 'Upgrade kept both roots and the original item'
}
function Assert-Reinstall {
    $cfg=Invoke-Client @('config')
    if($cfg.removalState -ne 'Disconnected'){throw 'Lost disconnected state'}
    Stop-DesktopFixture
    Invoke-MsiTransaction x upgraded ''
    if((Read-Shell read) -ne 'Absent'){throw 'Root registered after uninstall'}
    Assert-Content $localFile "$source\sample.txt" $original
    Assert-Content $otherFile "$source2\sample.txt" $other
    Invoke-MsiTransaction i upgraded '1.0.2'
    $cfg=Invoke-Client @('config')
    if($cfg.removalState -ne 'Disconnected' -or (Read-Shell read) -ne 'Absent'){throw 'Reinstall automatically remounted'}
    Write-Host 'Reinstall kept the intentional disconnect'
}
