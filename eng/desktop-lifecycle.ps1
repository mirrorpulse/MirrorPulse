Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class DesktopMsi {
    [DllImport("msi.dll",CharSet=CharSet.Unicode)]
    static extern uint MsiEnumRelatedProducts(string code,uint reserved,uint index,StringBuilder product);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)]
    static extern uint MsiGetProductInfoEx(string product,string sid,uint context,string name,StringBuilder value,ref uint size);
    public static string Version() {
        var product=new StringBuilder(39);
        const string upgrade="{D194EACD-C38C-49DF-A238-49871F9C8D1B}";
        uint result=MsiEnumRelatedProducts(upgrade,0,0,product);
        if(result==259)return null;
        if(result!=0)throw new Exception("Related products "+result);
        var version=new StringBuilder(64);
        uint size=64;
        result=MsiGetProductInfoEx(product.ToString(),null,2,"VersionString",version,ref size);
        if(result!=0)throw new Exception("Current user unmanaged install "+result);
        if(MsiEnumRelatedProducts(upgrade,0,1,product)!=259)throw new Exception("Duplicate product registration");
        return version.ToString();
    }
}
'@
function Invoke-MsiTransaction([string]$Verb,[string]$Name,[string]$Expected){
    $p=Start-Process msiexec.exe -ArgumentList "/$Verb artifacts\$Name.msi /qn /norestart /L*v $env:TEMP\$Name-$Verb.log" -Wait -PassThru
    if($p.ExitCode){
        Select-String -Path "$env:TEMP\$Name-$Verb.log" -Pattern 'Return value 3|Error [0-9]{4}' -Context 2,0 | Select-Object -First 5 | Out-Host
        throw "$Verb $Name failed $($p.ExitCode)"}
    $version=[DesktopMsi]::Version()
    if($Verb -eq 'x'){
        if($version -or (Test-Path "$install\mp.exe")){throw 'Per-user removal incomplete'}
    }elseif($version -ne $Expected -or [Reflection.AssemblyName]::GetAssemblyName("$install\MirrorPulse.App.dll").Version.ToString(3) -ne $Expected){
        throw "Per-user registration mismatch $version"
    }
    Write-Host "MSI $Verb $Name user-unmanaged version=$version"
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
    $blocked=Start-Process msiexec.exe -ArgumentList '/x artifacts\desktop.msi /qn /norestart' -Wait -PassThru
    if($blocked.ExitCode -ne 1603 -or [DesktopMsi]::Version() -ne '1.0.1'){throw 'Active registration did not block removal'}
    Assert-Root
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
    Assert-LocationRecovery
    Invoke-MsiTransaction x upgraded ''
    if(([string][Environment]::GetEnvironmentVariable('Path','User')).TrimEnd(';') -cne ([string]$priorPath).TrimEnd(';')){
        throw 'Removal changed the existing user PATH'
    }
    if(Test-Path "$install\Assets\AppIcon.ico"){throw 'Uninstalled icon remained'}

    if((Read-Shell read) -ne 'Absent'){throw 'Root registered after uninstall'}
    Assert-Content $localFile "$source\sample.txt" $original
    Assert-Content $otherFile "$source2\sample.txt" $other
    Invoke-MsiTransaction i upgraded '1.0.2'
    if((Get-FileHash "$install\Assets\AppIcon.ico").Hash -ne $script:originalIconHash){throw 'Reinstalled icon changed'}
    $cfg=Invoke-Client @('config')
    if($cfg.removalState -ne 'Disconnected' -or (Read-Shell read) -ne 'Absent'){throw 'Reinstall automatically remounted'}
    Write-Host 'Reinstall kept the intentional disconnect'
}

function Assert-LocationRecovery {
    if ($root -cne (Join-Path $env:USERPROFILE '同步 Files') -or (Read-Shell read) -ne 'Absent') {
        throw 'Recovery requires the disconnected disposable test folder.'
    }
    $saved = "$root-$([guid]::NewGuid().ToString('N'))"
    $key = 'HKCU:\Software\MirrorPulse\Editions\standard'
    $before = Get-ItemPropertyValue $key SyncLocation
    # Exercise the old catalog boundary without rewriting the real test database.
    $catalog = Join-Path $env:LOCALAPPDATA 'MirrorPulse\state\product.db'
    $digest = (Get-FileHash -LiteralPath $catalog).Hash
    $holding = [guid]::NewGuid().ToString('N')
    Rename-ItemProperty -LiteralPath $key -Name SyncLocation -NewName $holding
    try {
        $null = & "$install\mp.exe" --json host start --sync-root $saved 2>$null
        if (!$LASTEXITCODE -or (Test-Path $saved) -or (Get-FileHash -LiteralPath $catalog).Hash -cne $digest) {
            throw 'An unbound retained catalog was moved or silently adopted.'
        }
    } finally {
        Rename-ItemProperty -LiteralPath $key -Name $holding -NewName SyncLocation
    }
    if ((Get-ItemPropertyValue $key SyncLocation) -cne $before) { throw 'Original binding not restored.' }
    [IO.Directory]::Move($root, $saved)
    try {
        $null = & "$install\mp.exe" --json host start 2>$null
        if (!$LASTEXITCODE -or (Test-Path $root)) { throw 'An unavailable location was silently recreated.' }
        $null = New-Item -ItemType Directory -Path $root
        $null = & "$install\mp.exe" --json host start 2>$null
        if (!$LASTEXITCODE -or (Get-ItemPropertyValue $key SyncLocation) -cne $before) {
            throw 'A substitute directory was accepted.'
        }
    } finally {
        if (Test-Path -LiteralPath $root) { [IO.Directory]::Delete($root, $false) }
        [IO.Directory]::Move($saved, $root)
    }
    Assert-Content $localFile "$source\sample.txt" $original
    Assert-Content $otherFile "$source2\sample.txt" $other
    Write-Host 'Unavailable and substituted folders refused, original identity and bytes restored'
}
