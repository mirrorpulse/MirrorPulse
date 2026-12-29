# Disposable account only. Alter independent copies, never the candidate package.
function New-FailurePackage([string]$Original, [string]$Destination, [ValidateSet('capacity','rollback','retirement')]$Mode) {
    [IO.File]::Copy($Original, $Destination, $false)
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $db = $installer.OpenDatabase($Destination, 1)
    function Invoke-Statement([string]$Sql) {
        $view = $db.OpenView($Sql)
        try { $view.Execute() } finally {
            $view.Close()
            $null = [Runtime.InteropServices.Marshal]::FinalReleaseComObject($view)
        }
    }
    try {
        if ($Mode -eq 'capacity') {
            # Charge 512 GiB in the costing model without allocating disk space.
            Invoke-Statement 'CREATE TABLE `ReserveCost` (`ReserveKey` CHAR(72) NOT NULL, `Component_` CHAR(72) NOT NULL, `ReserveFolder` CHAR(72), `ReserveLocal` LONG NOT NULL, `ReserveSource` LONG NOT NULL PRIMARY KEY `ReserveKey`)'
            foreach ($i in 1..512) {
                Invoke-Statement ("INSERT INTO ReserveCost (ReserveKey, Component_, ReserveFolder, ReserveLocal, ReserveSource) VALUES ('Cost$i','DesktopIntegration','EditionDir',1073741824,0)")
            }
        } elseif ($Mode -eq 'retirement') {
            # Simulate an older package refusing its own retirement after the new one commits.
            Invoke-Statement "INSERT INTO CustomAction (Action, Type, Target) VALUES ('RefuseRetirement', 19, 'Fixture cannot retire')"
            Invoke-Statement "INSERT INTO InstallExecuteSequence (Action, Condition, Sequence) VALUES ('RefuseRetirement', 'UPGRADINGPRODUCTCODE', 1499)"
        } else {
            # Execute the replacement files, then fail before commit to exercise native rollback.
            Invoke-Statement "INSERT INTO CustomAction (Action, Type, Target) VALUES ('AbortBeforeCommit', 19, 'Fixture interrupted before commit')"
            Invoke-Statement "INSERT INTO InstallExecuteSequence (Action, Sequence) VALUES ('AbortBeforeCommit', 6591)"
        }
        $db.Commit()
    } finally {
        $null = [Runtime.InteropServices.Marshal]::FinalReleaseComObject($db)
        $null = [Runtime.InteropServices.Marshal]::FinalReleaseComObject($installer)
    }
}

function Test-UpgradeCredential([string]$Mode) {
    & dotnet artifacts/probe/MirrorPulse.CfSharp.CrashProbe.dll --desktop-upgrade-credential $Mode $credentialId
    if ($LASTEXITCODE) { throw "Upgrade credential fixture failed: $Mode" }
}

function Assert-InstallerFailures {
    $original = (Resolve-Path artifacts/upgraded.msi).Path
    $hash = (Get-FileHash $original).Hash
    $catalog = "$env:LOCALAPPDATA\MirrorPulse\state\product.db"
    $before = (Get-FileHash $catalog).Hash
    $registration = 'HKCU:\Software\MirrorPulse\Editions\standard\Install'
    $product = Get-ItemPropertyValue $registration Product
    $binary = (Get-FileHash "$install\MirrorPulse.App.dll").Hash
    foreach ($mode in 'locked','capacity','rollback') {
        $copy = Join-Path $env:TEMP "$mode.msi"
        $log = Join-Path $env:TEMP "$mode.log"
        $lock = $null
        if ($mode -eq 'locked') {
            [IO.File]::Copy($original, $copy, $false)
            $lock = [IO.File]::Open($copy, 'Open', 'Read', 'None')
        } else {
            New-FailurePackage $original $copy $mode
            [IO.File]::Open($copy, 'Open', 'Read', 'None').Dispose()
        }
        try {
            $attempt = Start-Process msiexec.exe -ArgumentList "/i `"$copy`" /qn /norestart /L*v `"$log`"" -Wait -PassThru
        } finally {
            if ($lock) { $lock.Dispose() }
        }
        $trace = Get-Content -LiteralPath $log -Raw
        $expected = switch ($mode) {
            locked { $attempt.ExitCode -eq 1619 }
            capacity {
                $attempt.ExitCode -in 1603,112 -and
                    $trace -match "OutOfDiskSpace (?:= 1\b|property\. Its value is '1')|Error 1307|Disk space is insufficient"
            }
            rollback {
                # Silent MSI does not print the interactive "Rollback:" progress text.
                # Require both the replacement script and the injected terminal failure,
                # then compare the previous registration and payload below.
                $attempt.ExitCode -eq 1603 -and
                    $trace -match '(?s)InstallExecute\. Return value 1\..*AbortBeforeCommit\. Return value 3\.' -and
                    $trace -notmatch 'RemoveExistingProducts\. Return value 1\.'
            }
        }
        if (!$expected) {
            Select-String -Path $log -Pattern 'Return value 3|OutOfDiskSpace|Error [0-9]{4}|Rollback:|InstallExecute\. Return|RemoveExistingProducts\. Return|insufficient|costing' |
                Select-Object -Last 14 | Out-Host
            throw "Failure not exercised: $mode, exit $($attempt.ExitCode)"
        }
        $state = [ordered]@{
            version = [DesktopMsi]::Version()
            registeredProduct = (Get-ItemPropertyValue $registration Product -ErrorAction SilentlyContinue) -ceq $product
            registeredVersion = (Get-ItemPropertyValue $registration Version -ErrorAction SilentlyContinue) -ceq (ConvertTo-DesktopMsiVersion $Baseline)
            relatedProduct = [DesktopMsi]::Product() -ceq $product
            app = (Get-FileHash "$install\MirrorPulse.App.dll" -ErrorAction SilentlyContinue).Hash -ceq $binary
            catalog = (Get-FileHash $catalog).Hash -ceq $before
            pending = (Get-FileHash $otherFile).Hash -ceq $pendingDigest
            source = (Get-FileHash "$source2\sample.txt").Hash -ceq $other
            package = (Get-FileHash $original).Hash -ceq $hash
        }
        Write-Host "$mode state $($state | ConvertTo-Json -Compress)"
        if ($state.version -ne (ConvertTo-DesktopMsiVersion $Baseline) -or $state.Values -contains $false) {
            Write-Host "Original product $product, current related product $([DesktopMsi]::Product())"
            Select-String -Path $log -Pattern 'ProductCode =|ProductRegister|ProductPublish|InstallExecute\. Return|RemoveExistingProducts\. Return|RollbackDisabled|DisableRollback|Return value 3|Error [0-9]{4}|RollbackInfo|Rolling back|Rollback:|\\.App\\.dll' |
                Select-Object -Last 25 | ForEach-Object { Write-Host $_.Line.Substring(0, [Math]::Min(240, $_.Line.Length)) }
            throw "Failed $mode transaction did not restore the original state."
        }
        Test-UpgradeCredential read
        Assert-Root
        Write-Host "Verified $mode failure ($($attempt.ExitCode)), retained preview, catalog, credential and queued bytes."
    }
}

function Assert-RetirementRecovery {
    # This additional rehearsal starts and ends uninstalled and disconnected.
    # Never open an older client against the retained catalog.
    $catalog = "$env:LOCALAPPDATA\MirrorPulse\state\product.db"
    $before = (Get-FileHash $catalog).Hash
    $fixture = Join-Path $PWD 'artifacts\retirement.msi'
    New-FailurePackage (Resolve-Path artifacts/desktop.msi).Path $fixture retirement
    Invoke-MsiTransaction i retirement $Baseline
    $previous = [DesktopMsi]::Product()
    $log = Join-Path $env:TEMP 'retirement.log'
    $attempt = Start-Process msiexec.exe -ArgumentList "/i artifacts\upgraded.msi /qn /norestart /L*v `"$log`"" -Wait -PassThru
    if ($attempt.ExitCode -ne 1603 -or
        (Get-Content $log -Raw) -notmatch '(?s)InstallFinalize\. Return value 1\..*RefuseRetirement\. Return value 3\.' -or
        [Diagnostics.FileVersionInfo]::GetVersionInfo("$install\MirrorPulse.App.dll").ProductVersion.Split('+')[0] -cne $TargetVersion) {
        Select-String -Path $log -Pattern 'InstallFinalize\. Return|RefuseRetirement\. Return|RemoveExistingProducts\. Return|Return value 3' | Out-Host
        throw "Expected a committed upgrade with failed retirement, exit $($attempt.ExitCode)."
    }
    # Remove only the known previous product, then repair the retained newer one.
    $removal = Start-Process msiexec.exe -ArgumentList "/x $previous /qn /norestart" -Wait -PassThru
    if ($removal.ExitCode -or [DesktopMsi]::Version() -ne (ConvertTo-DesktopMsiVersion $TargetVersion)) { throw 'Previous registration recovery failed.' }
    Invoke-MsiTransaction fa upgraded $TargetVersion
    Invoke-MsiTransaction x upgraded ''
    if ((Get-FileHash $catalog).Hash -cne $before -or (Read-Shell read) -ne 'Absent') {
        throw 'Retirement recovery changed the retained catalog or remounted the root.'
    }
    Test-UpgradeCredential read
    Assert-Content $localFile "$source\sample.txt" $original
    Assert-Content $otherFile "$source2\sample.txt" $other
    Write-Host 'Verified failed post-commit retirement and isolated recovery of the newer installation.'
}
