function Invoke-InstalledAuthorization($Edition) {
    $PSNativeCommandUseErrorActionPreference = $false
    $evidence.authorization = @{ fixtureSigner='ephemeral'; phase='Build Workers'; verified=$false }
    $workspaceFixture = Join-Path $scratch 'authorization'
    $worker = Join-Path $workspace 'tests/MirrorPulse.Worker.ProtocolFixture/MirrorPulse.Worker.ProtocolFixture.csproj'
    foreach ($target in 'win-arm64', 'win-x64') {
        $build = @("-p:DefaultAppHostRuntimeIdentifier=$target", "-p:AppHostRuntimeIdentifier=$target",
            "-p:ArtifactsPath=$(Join-Path $workspaceFixture "build/$target")")
        & dotnet restore $worker --locked-mode @build | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Could not restore the authorization Worker for $target." }
        $destination = Join-Path $workspaceFixture "payload/worker/$target"
        & dotnet publish $worker -c Release --self-contained false --no-restore -o $destination @build | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Could not publish the authorization Worker for $target." }
    }

    # The fixture produces bytes and an independent fingerprint. Only the installed Host changes trust or installs.
    $evidence.authorization.phase = 'Review and trust a signed third-party package'
    $data = @(Get-EditionDataRoots $Edition | Where-Object { Test-Path -LiteralPath (Join-Path $_ 'state/product.db') -PathType Leaf })
    if ($data.Count -ne 1) { throw 'Could not identify the unique installed verification catalog.' }
    $syncRoot = Join-Path $user $Edition.Prefix
    $dataRoot = $data[0]
    $topology = Invoke-EditionCli $Edition @('--no-start','adapter','list')
    if ($topology.installations.Count -ne 0 -or $topology.instances.Count -ne 0) { throw 'The authorization catalog is not empty.' }
    $logo = Join-Path $workspace 'src/MirrorPulse.App/Assets/Square44x44Logo.scale-200.png'
    $seed = & dotnet $probeAssembly --desktop-authorization-package $workspaceFixture $logo
    if ($LASTEXITCODE -ne 0) { throw 'Could not build the signed authorization fixture.' }
    $fixture = $seed | ConvertFrom-Json
    $package = Join-Path $workspaceFixture 'authorization.mpadapter'
    $key = Join-Path $workspaceFixture 'publisher.pem'
    function Test-SignedActivation([string]$Mode) {
        $fileApp = & powershell.exe -NoLogo -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'activate-edition-package.ps1') -Family $Edition.Installed.PackageFamilyName -PackagePath $package
        if ($LASTEXITCODE -or @($fileApp).Count -ne 1 -or [int]$fileApp -ne $Edition.WindowId) {
            throw 'The signed package did not activate the existing window.'
        }
        Assert-EditionProcess $Edition ([int]$fileApp) 'MirrorPulse.App.exe'
        & powershell.exe -NoLogo -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'verify-installed-navigation.ps1') -ProcessId $fileApp -PackagePath $package -InstallMode $Mode
        if ($LASTEXITCODE) { throw "Signed activation failed during $Mode." }
        $snapshot = Invoke-EditionCli $Edition @('--no-start','adapter','list')
        if ($snapshot.installations.Count -or $snapshot.instances.Count) { throw 'Activation installed or deployed a package.' }
    }
    $evidence.authorization.phase = 'Reject unknown signed activation'
    Test-SignedActivation 'Reject'
    $evidence.authorization.rejectedUnknownActivation = $true
    $reviewArgs = @('--no-start','adapter','review','--package',$package)
    $raw = & $Edition.AliasPath --json @reviewArgs 2>&1
    if (!$LASTEXITCODE -or ($raw | Out-String | ConvertFrom-Json).code -cne 'mp.adapter.unverified') {
        throw 'The installed Host did not reject an unknown publisher.'
    }
    $review = Invoke-EditionCli $Edition ($reviewArgs + @('--public-key',$key))
    if ($review.trusted -or $review.official -or $review.packageSha256 -cne $fixture.sha256 -or
        $review.identity.keySha256 -cne $fixture.fingerprint -or $review.identity.adapterId -cne $fixture.adapterId -or
        $review.identity.publisher -cne $fixture.publisher -or $review.identity.signer -cne $fixture.publisher -or
        @(Invoke-EditionCli $Edition @('--no-start','adapter','publishers')).Count -ne 0) {
        throw 'Review trusted an unknown publisher or returned the wrong package identity.'
    }
    $trusted = Invoke-EditionCli $Edition @('--no-start','adapter','trust','--package',$package,'--public-key',$key,
        '--fingerprint',$fixture.fingerprint,'--adapter-id',$fixture.adapterId,'--publisher',$fixture.publisher,
        '--signer',$fixture.publisher,'--package-sha256',$fixture.sha256,'--confirm')
    if ($trusted.keySha256 -cne $fixture.fingerprint -or
        (Invoke-EditionCli $Edition @('--no-start','adapter','list')).installations.Count -ne 0 -or
        !(Invoke-EditionCli $Edition $reviewArgs).trusted) { throw 'Trust and installation must be separate actions.' }
    $evidence.authorization.phase = 'Cancel trusted signed activation'
    Test-SignedActivation 'Review'
    $evidence.authorization.cancelledTrustedActivation = $true
    $installed = Invoke-EditionCli $Edition @('--no-start','adapter','install','--package',$package)
    Show-EditionWindow $Edition
    $receipt = @{ installId=$installed.installedAdapterId; sha256=$fixture.sha256 }
    $evidence.authorization.publisherReviewed = $true
    if ($receipt.installId -cnotmatch '^[0-9a-f-]{36}$' -or $receipt.sha256 -cnotmatch '^[a-fA-F0-9]{64}$') {
        throw 'The signed authorization fixture provided an invalid receipt.'
    }

    function Read-AuthorizedDeployment {
        $current = Invoke-EditionCli $Edition @('--no-start','adapter','list')
        if ($current.installations.Count -ne 1 -or $current.installations[0].installId -cne $receipt.installId -or
            $current.installations[0].packageSha256 -ine $receipt.sha256 -or !$current.installations[0].isSigned -or
            $current.instances.Count -ne 1 -or $current.roots.Count -ne 1) {
            throw 'The installed Host did not retain the signed authorization fixture and its deployment.'
        }
        $instance = $current.instances[0]
        if ($instance.installId -cne $receipt.installId -or $instance.displayName -cne 'Authorization desktop fixture' -or
            $instance.configuration.account -cne 'Synthetic desktop account' -or $null -ne $instance.configuration.token -or
            $instance.configuredPasswordFields.Count -ne 1 -or $instance.configuredPasswordFields[0] -cne 'token' -or
            $instance.credentialReferences.Count -ne 1 -or $current.roots[0].instanceId -cne $instance.instanceId) {
            throw 'The installed authorization result did not retain the expected form values and protected credential.'
        }
        [pscustomobject]@{ id=$instance.instanceId; rootId=$current.roots[0].rootId
            revision=$instance.configurationRevision; credential=$instance.credentialReferences[0] }
    }

    function Wait-AuthorizationHost {
        param([int]$ExpectedId = 0)
        # Restart may return before the namespace has admitted the deployment.
        # Observe only the replacement process and retain its identity for cleanup.
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        do {
            $owner = Invoke-EditionCli $Edition @('--no-start','host','status')
            if ($owner.controlPipeName -cne "$($Edition.Prefix)-control-v1-$sid" -or $owner.processId -le 0 -or
                ($ExpectedId -and $ExpectedId -ne $owner.processId)) {
                throw 'The authorization Host identity changed during readiness verification.'
            }
            Assert-EditionProcess $Edition $owner.processId 'host\MirrorPulse.Host.exe'
            $ExpectedId = $Edition.HostId = $owner.processId
            $evidence.authorization.hostState = $owner.state
            if ($owner.state -ceq 'Running') { return }
            if ($owner.state -cnotin @('Starting','Degraded') -or [DateTime]::UtcNow -ge $deadline) {
                throw 'The authorization Host did not reach Running.'
            }
            Start-Sleep -Milliseconds 300
        } while ($true)
    }

    function Stop-AuthorizationHost {
        $process = Get-Process -Id $Edition.HostId -ErrorAction Stop
        try {
            $null = Invoke-EditionCli $Edition @('--no-start','host','stop')
            if (!$process.WaitForExit(30000)) { throw 'The authorization Host did not release its catalog.' }
        } finally { $process.Dispose() }
    }

    $evidence.authorization.packageSha256 = $receipt.sha256
    $finished = $false
    try {
        $null = Invoke-EditionCli $Edition @('status')
        Wait-AuthorizationHost
        $evidence.authorization.phase = 'Verify packaged callback through the CLI'
        $startArguments = @('--json', '--no-start', 'instance', 'auth-start', '--install-id', $receipt.installId,
            '--callback', 'desktop-authorize', '--config', 'account=Synthetic desktop account')
        $authorizationStart = [DateTimeOffset]::UtcNow
        $raw = & $Edition.AliasPath @startArguments 2>&1
        $exitCode = $LASTEXITCODE
        $response = $raw | Out-String | ConvertFrom-Json
        $evidence.authorization.cliStart = @{ exitCode=$exitCode; kind=$response.kind; code=$response.code; phase=$response.data.phase }
        if ($exitCode -ne 11 -or $response.kind -cne 'result' -or $response.data.phase -ne 0 -or
            $response.data.authorizationId -cnotmatch '^[0-9a-f-]{36}$') {
            if ($response.data.deploymentId -cmatch '^[0-9a-f-]{36}$') {
                $evidence.authorization.workerFailure = Get-EditionWorkerFailure $Edition $response.data.deploymentId $authorizationStart -Authorization
            }
            throw 'The packaged Host did not start the authorization Worker through its control pipe.'
        }
        $raw = & $Edition.AliasPath --json --no-start instance auth-cancel $response.data.authorizationId 2>&1
        $exitCode = $LASTEXITCODE
        $response = $raw | Out-String | ConvertFrom-Json
        if ($exitCode -ne 10 -or $response.kind -cne 'result' -or $response.data.phase -ne 2) {
            throw 'The packaged Host did not cancel the authorization started by the CLI.'
        }
        $evidence.authorization.cliCancelled = $true
        $ui = Join-Path $PSScriptRoot 'verify-installed-authorization-ui.ps1'
        $evidence.authorization.phase = 'First configuration'
        & powershell.exe -NoLogo -NoProfile -NonInteractive -File $ui -ProcessId $Edition.WindowId -Action Create | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'The installed callback did not complete first authorization.' }
        $original = Read-AuthorizedDeployment
        $evidence.authorization.created = $true
        $evidence.authorization.phase = 'Restart the installed Host'
        $originalHost = $Edition.HostId
        $restarted = Invoke-EditionCli $Edition @('--no-start','host','restart')
        if ($restarted.processId -eq $originalHost) { throw 'The authorization Host did not restart.' }
        Wait-AuthorizationHost $restarted.processId
        $evidence.authorization.phase = 'Read deployment after Host restart'
        $reopened = Read-AuthorizedDeployment
        if ($Edition.HostId -eq $originalHost -or $reopened.id -cne $original.id -or $reopened.rootId -cne $original.rootId -or
            $reopened.revision -cne $original.revision -or $reopened.credential -cne $original.credential) {
            throw 'The created authorization did not survive Host restart intact.'
        }
        $evidence.authorization.reopened = $true
        $current = 'en-US'
        $navigation = Join-Path $PSScriptRoot 'verify-installed-navigation.ps1'
        $evidence.authorization.renewalLanguages = @()
        foreach ($next in 'zh-CN','ar-SA','fr-FR','ru-RU','es-ES','System') {
            $evidence.authorization.phase = "Reauthorize in $current"
            $previous = Read-AuthorizedDeployment
            & powershell.exe -NoLogo -NoProfile -NonInteractive -File $ui -ProcessId $Edition.WindowId -Action Renew -CurrentLanguage $current | Out-Host
            if ($LASTEXITCODE -ne 0) { throw 'The installed callback did not complete reauthorization.' }
            $renewed = Read-AuthorizedDeployment
            if ($renewed.id -cne $original.id -or $renewed.rootId -cne $original.rootId -or
                $renewed.revision -ceq $previous.revision -or $renewed.credential -ceq $previous.credential) {
                throw 'Reauthorization changed the deployment or did not advance its credential revision.'
            }
            & powershell.exe -NoLogo -NoProfile -NonInteractive -File $navigation -ProcessId $Edition.WindowId -CurrentLanguage $current -SetDisplayLanguage $next
            if ($LASTEXITCODE -ne 0) { throw 'Could not switch authorization language.' }
            Stop-EditionFromWindow $Edition -CurrentLanguage $current
            & dotnet $probeAssembly --desktop-authorization-finish $syncRoot $dataRoot $receipt.installId $previous.credential | Out-Host
            if ($LASTEXITCODE -ne 0) { throw 'Credential rotation left an obsolete credential or lost the new one.' }
            $null = Invoke-EditionCli $Edition @('status')
            Wait-AuthorizationHost
            $Edition.WindowId = Start-EditionWindow $Edition
            $restored = Read-AuthorizedDeployment
            if ($restored.id -cne $renewed.id -or $restored.rootId -cne $renewed.rootId -or
                $restored.revision -cne $renewed.revision -or $restored.credential -cne $renewed.credential) {
                throw 'The renewed deployment did not survive a language restart.'
            }
            $evidence.authorization.renewalLanguages += $current
            $current = $next
        }
        $evidence.authorization.phase = 'Verify protected edition storage'
        Stop-AuthorizationHost
        & dotnet $probeAssembly --desktop-authorization-finish $syncRoot $dataRoot $receipt.installId $original.credential | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'Could not verify the test credential in protected edition storage.' }
        $evidence.authorization.phase = 'Remove the paused deployment'
        $null = Invoke-EditionCli $Edition @('status')
        Wait-AuthorizationHost
        $deadline = [DateTime]::UtcNow.AddSeconds(45)
        do {
            $status = Invoke-EditionCli $Edition @('--no-start','status')
            $live = $status.instances[0]
            if ($live.workerConnected -and $status.pendingUploads -eq 0 -and $live.remotePolling[0].phase -eq 'Current') { break }
            if ([DateTime]::UtcNow -ge $deadline) {
                $evidence.authorization.pendingUploads = $status.pendingUploads
                $evidence.authorization.poll = $live.remotePolling[0]
                throw 'The signed authorization deployment did not finish initial synchronization.'
            }
            Start-Sleep -Milliseconds 500
        } while ($true)
        $null = Invoke-EditionCli $Edition @('--no-start','instance','disable','--instance-id',$renewed.id)
        $null = Invoke-EditionCli $Edition @('--no-start','instance','remove','--instance-id',$renewed.id,'--confirm')
        $replacement = Invoke-EditionCli $Edition @('--no-start','host','restart')
        Wait-AuthorizationHost $replacement.processId
        $removed = Invoke-EditionCli $Edition @('--no-start','adapter','list')
        if ($removed.instances.Count -ne 0 -or $removed.roots.Count -ne 0 -or $removed.installations.Count -ne 1) {
            throw 'The removed deployment was restored after restart or its package was lost.'
        }
        $evidence.authorization.phase = 'Revoke and reject subsequent authorization'
        $grants = @(Invoke-EditionCli $Edition @('--no-start','adapter','publishers'))
        if ($grants.Count -ne 1 -or $grants[0].keySha256 -cne $fixture.fingerprint) { throw 'Publisher did not survive restart.' }
        $null = Invoke-EditionCli $Edition @('--no-start','adapter','revoke','--adapter-id',$fixture.adapterId,
            '--fingerprint',$fixture.fingerprint,'--confirm')
        if (@(Invoke-EditionCli $Edition @('--no-start','adapter','publishers')).Count -ne 0) { throw 'Publisher survived revocation.' }
        $raw = & $Edition.AliasPath @startArguments 2>&1
        $denied = $raw | Out-String | ConvertFrom-Json
        if (!$LASTEXITCODE -or $LASTEXITCODE -eq 11 -or $denied.kind -cne 'error' -or $denied.code -cne 'mp.control.unauthorized') {
            throw 'Revocation did not prevent a new authorization.'
        }
        $evidence.authorization.publisherRevoked = $true
        Stop-AuthorizationHost
        & dotnet $probeAssembly --desktop-authorization-finish $syncRoot $dataRoot $receipt.installId ("removed-" + $renewed.credential) | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'The removed deployment retained a credential.' }
        $evidence.authorization.removed = $true
        $finished = $true
        $evidence.authorization.verified = $true
        $evidence.authorization.phase = 'Complete'
    } catch {
        $evidence.authorization.failureLine = $_.InvocationInfo.ScriptLineNumber
        Write-Warning "Installed authorization failed during $($evidence.authorization.phase) at line $($evidence.authorization.failureLine)."
        throw
    } finally {
        if (!$finished) {
            # A failed restart can leave a replacement alive after the original PID exits.
            if (!$Edition.HostId -or !(Get-Process -Id $Edition.HostId -ErrorAction SilentlyContinue)) {
                try {
                    $replacement = Invoke-EditionCli $Edition @('--no-start','host','status')
                    Assert-EditionProcess $Edition $replacement.processId 'host\MirrorPulse.Host.exe'
                    $Edition.HostId = $replacement.processId
                } catch { Write-Warning 'No replacement authorization Host could be verified.' }
            }
            if ($Edition.HostId -and (Get-Process -Id $Edition.HostId -ErrorAction SilentlyContinue)) {
                Stop-AuthorizationHost
            }
            & dotnet $probeAssembly --desktop-authorization-finish $syncRoot $dataRoot $receipt.installId cleanup | Out-Host
            if ($LASTEXITCODE -ne 0) { Write-Warning 'The disposable runner could not clean the test authorization.' }
        }
    }
}
