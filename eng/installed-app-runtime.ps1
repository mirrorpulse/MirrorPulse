# Use the framework from the same locked NuGet graph as the packaged app.
function Get-InstalledAppRuntimeDependency {
    param([ValidateSet('win-x64','win-arm64')][string]$Runtime)
    $assetsPath = Join-Path $PSScriptRoot '../src/MirrorPulse.App/obj/project.assets.json'
    $assets = Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json -AsHashtable
    $keys = @($assets.libraries.Keys | Where-Object { $_ -cmatch '^Microsoft[.]WindowsAppSDK[.]Runtime/[0-9]+[.][0-9]+[.][0-9]+$' })
    if ($keys.Count -ne 1) { throw 'The locked App graph must contain exactly one stable Windows App SDK runtime.' }
    $library = $assets.libraries[$keys[0]]
    $arch = $Runtime.Substring(4)
    $version = [version]($keys[0].Split('/')[1] + '.0')
    $name = "Microsoft.WindowsAppRuntime.$($version.Major)"
    $relative = "tools/MSIX/win10-$arch/$name.msix"
    if ($library.path -cne $keys[0].ToLowerInvariant() -or $relative -notin $library.files) {
        throw 'The framework is absent from the restored runtime package.'
    }
    foreach ($folder in $assets.packageFolders.Keys) {
        $file = Join-Path $folder $library.path $relative
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { continue }
        $zip = [IO.Compression.ZipFile]::OpenRead($file)
        try {
            $reader = [IO.StreamReader]::new($zip.GetEntry('AppxManifest.xml').Open())
            try { $manifest = [xml]$reader.ReadToEnd() } finally { $reader.Dispose() }
        } finally { $zip.Dispose() }
        $identity = $manifest.Package.Identity
        if ($identity.Name -cne $name -or $identity.ProcessorArchitecture -ine $arch -or
            [version]$identity.Version -ne $version -or $manifest.Package.Properties.Framework -cne 'true' -or
            $identity.Publisher -cne 'CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US') {
            throw 'The Windows App Runtime framework identity does not match the locked build.'
        }
        return $file
    }
    throw 'Restore the locked App dependencies before installing the MSIX.'
}

function Install-EditionWithRuntime {
    param([Parameter(Mandatory)][string]$Path, [ValidateSet('win-x64','win-arm64')][string]$Runtime)
    $dependency = Get-InstalledAppRuntimeDependency -Runtime $Runtime
    for ($attempt = 1; $attempt -le 4; $attempt++) {
        try {
            # Only a disposable hosted VM can close a blocking inbox app on the final retry.
            $hostedRetry = $attempt -eq 4 -and $env:GITHUB_ACTIONS -ceq 'true' -and
                $env:RUNNER_ENVIRONMENT -ceq 'github-hosted' -and $env:RUNNER_OS -ceq 'Windows'
            Add-AppxPackage -Path $Path -DependencyPath $dependency -ForceApplicationShutdown:$hostedRetry -ErrorAction Stop
            return
        } catch {
            # An inbox app may briefly be registering the shared runtime on a cold hosted desktop.
            if ($attempt -eq 4 -or ($_.Exception.HResult -ne [int]0x80073D02 -and
                $_.Exception.Message -notmatch '\b0x80073D02\b')) { throw }
            Write-Warning "MSIX runtime is busy (0x80073D02), retrying after attempt $attempt."
            Start-Sleep -Seconds (5 * $attempt)
        }
    }
}
