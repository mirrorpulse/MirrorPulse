function Start-SecondEdition {
    $profile=(Resolve-Path docs/editions/Sample.props).Path
    $properties=@("-p:MirrorPulseEditionProfile=$profile","-p:ArtifactsPath=$env:RUNNER_TEMP\sample-build")
    $payload=Join-Path $env:RUNNER_TEMP 'sample-payload'
    $target=Join-Path $env:LOCALAPPDATA 'Programs\MirrorPulse.sample-drive'
    if(Test-Path $target){throw 'Existing Sample Drive'}
    Invoke-Checked dotnet (@('restore','MirrorPulse.sln','--locked-mode')+$properties) | Out-Host
    Invoke-Checked dotnet (@('publish','src/MirrorPulse.Cli')+$opts+$properties+@('-o',$payload)) | Out-Host
    Invoke-Checked dotnet (@('publish','src/MirrorPulse.Host')+$opts+$properties+@('-p:WindowsPackageType=None','-p:WindowsAppSDKSelfContained=true','-o',"$payload\host")) | Out-Host
    Add-Type -AssemblyName System.Drawing
    New-Item -ItemType Directory "$payload\Assets" | Out-Null
    $stream=[IO.File]::Create("$payload\Assets\AppIcon.ico")
    try{[Drawing.SystemIcons]::Information.Save($stream)}finally{$stream.Dispose()}
    if($Mode -eq 'msi'){
        $xml=(Get-Content artifacts/desktop.wxs -Raw).Replace($out,$payload).Replace('Name="MirrorPulse"','Name="MirrorPulse.sample-drive"').Replace('MirrorPulse Desktop Test','Sample Drive Test').Replace('502C1511-C744-4EE7-909C-AE530EA88C78','7AB773C4-C4BD-4D34-9655-80A34691E999')
        Set-Content artifacts/sample.wxs $xml
        Invoke-Checked ./artifacts/wix/wix.exe @('build','-acceptEula','wix7','-arch',$Arch,'artifacts/sample.wxs','-o','artifacts/sample.msi') | Out-Host
        $p=Start-Process msiexec.exe -ArgumentList '/i artifacts\sample.msi /qn /norestart' -Wait -PassThru
        if($p.ExitCode){throw "Sample MSI $($p.ExitCode)"}
    }else{
        Copy-Item $payload $target -Recurse
    }
    $null=Invoke-Checked "$target\sample-drive.exe" @('--json','host','start')
    $script:originalIconHash=(Get-FileHash "$install\Assets\AppIcon.ico").Hash
    $script:sampleIconHash=(Get-FileHash "$target\Assets\AppIcon.ico").Hash
    if($script:sampleIconHash -eq $script:originalIconHash){throw 'Identical edition icons'}
    Assert-SecondEdition
}
function Assert-SecondEdition {
    $expected=Join-Path $env:LOCALAPPDATA 'Programs\MirrorPulse.sample-drive\Assets\AppIcon.ico'
    $otherIcon=Invoke-Checked dotnet @($probe,'--edition-shell-registration','custom','icon')
    if($otherIcon -ine "$expected,0" -or (Get-FileHash $expected).Hash -ne $script:sampleIconHash){throw 'Edition icon isolation'}
    Write-Host 'Independent Sample Drive root, CFAPI identity and icon confirmed'
}
