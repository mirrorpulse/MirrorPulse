[CmdletBinding()]
param([string]$SignaturePath)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'adapter-signature-policy.ps1')
$inventory = @(foreach ($path in @('worker/a.dll', 'worker/B.dll', 'worker/A.dll', 'locales/é&.txt')) {
    [ordered]@{ path = $path; length = 7L; sha256 = ('A' * 64) }
})
$expected = '[{"path":"locales/\u00E9\u0026.txt","length":7,"sha256":"' + ('A' * 64) + '"},' +
    '{"path":"worker/A.dll","length":7,"sha256":"' + ('A' * 64) + '"},' +
    '{"path":"worker/B.dll","length":7,"sha256":"' + ('A' * 64) + '"},' +
    '{"path":"worker/a.dll","length":7,"sha256":"' + ('A' * 64) + '"}]'
$previousCulture = [Globalization.CultureInfo]::CurrentCulture
try {
    foreach ($culture in @('en-US', 'tr-TR', 'fr-FR')) {
        [Globalization.CultureInfo]::CurrentCulture = [Globalization.CultureInfo]::GetCultureInfo($culture)
        if ((Get-AdapterSignatureCanonical -Inventory $inventory) -cne $expected) { throw 'Official signature encoding differs from the product contract.' }
    }
    if ($SignaturePath) {
        $envelope = Get-Content -LiteralPath $SignaturePath -Raw | ConvertFrom-Json
        $trust = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../src/MirrorPulse.Core/Security/MirrorPulseOfficialAdapterTrust.cs') -Raw
        $publicKey = [regex]::Match($trust, '(?s)-----BEGIN PUBLIC KEY-----.*?-----END PUBLIC KEY-----').Value
        $key = [Security.Cryptography.RSA]::Create()
        try {
            $key.ImportFromPem($publicKey)
            if ($envelope.signer -cne 'MirrorPulse Team' -or $envelope.algorithm -cne 'RSA-SHA256' -or
                !$key.VerifyData([Text.Encoding]::UTF8.GetBytes((Get-AdapterSignatureCanonical -Inventory @($envelope.files))),
                    [Convert]::FromBase64String($envelope.signature), [Security.Cryptography.HashAlgorithmName]::SHA256,
                    [Security.Cryptography.RSASignaturePadding]::Pkcs1)) { throw 'The official signature is not trusted.' }
        } finally { $key.Dispose() }
    }
} finally { [Globalization.CultureInfo]::CurrentCulture = $previousCulture }
Write-Host 'Official signature ordinal order, invariant length and product JSON encoding verified.'

# Exercise the archive boundary without requiring downloads, a signing key or a real Worker.
$sdk = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'adapter-sdk.lock.json') -Raw | ConvertFrom-Json
$buffer = [IO.MemoryStream]::new()
$writer = [IO.Compression.ZipArchive]::new($buffer, [IO.Compression.ZipArchiveMode]::Create, $true)
$payload = [ordered]@{
    'manifest.json' = '{"adapterId":"fixture","version":"1.0.0","entrypoints":{"win-x64":"worker/win-x64/MirrorPulse.Adapter.Worker.exe","win-arm64":"worker/win-arm64/MirrorPulse.Adapter.Worker.exe"}}'
}
foreach ($rid in 'win-x64', 'win-arm64') {
    $payload["worker/$rid/MirrorPulse.Adapter.Worker.exe"] = $rid
    $payload["worker/$rid/MirrorPulse.Adapter.Sdk.dll"] = 'fixture assembly'
}
$files = @(foreach ($path in $payload.Keys) {
    $bytes = [Text.Encoding]::UTF8.GetBytes($payload[$path])
    $target = $writer.CreateEntry($path).Open()
    try { $target.Write($bytes, 0, $bytes.Length) } finally { $target.Dispose() }
    [pscustomobject]@{ path = $path; length = $bytes.Length; sha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) }
})
$writer.Dispose()
$sdk.assemblySha256 = $files[2].sha256
$archive = [IO.Compression.ZipArchive]::new($buffer, [IO.Compression.ZipArchiveMode]::Read)
try {
    $receipt = Get-VerifiedAdapterPayload $archive @{ files = $files } $sdk
    if ($receipt.workerSha256.'win-x64' -cne $files[1].sha256 -or $receipt.workerSha256.'win-arm64' -cne $files[3].sha256) {
        throw 'The receipt did not identify both Worker payloads.'
    }
    foreach ($case in 'missing', 'duplicate', 'length', 'hash', 'sdk') {
        $bad = $files | ConvertTo-Json | ConvertFrom-Json
        switch ($case) {
            'missing' { $bad = $bad[0..3] }
            'duplicate' { $bad[1].path = $bad[0].path }
            'length' { $bad[2].length++ }
            'hash' { $bad[3].sha256 = '0' * 64 }
            'sdk' { $sdk.assemblySha256 = '0' * 64 }
        }
        $refused = $false
        try { $null = Get-VerifiedAdapterPayload $archive @{ files = $bad } $sdk } catch { $refused = $true }
        if (!$refused) { throw "Official payload check accepted a $case mismatch." }
    }
} finally { $archive.Dispose(); $buffer.Dispose() }
Write-Host 'Verified both Worker receipts and rejected five archive mismatches.'
