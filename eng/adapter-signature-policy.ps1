Set-StrictMode -Version Latest

function Get-VerifiedAdapterPayload {
    param([IO.Compression.ZipArchive]$Archive, [object]$Envelope, [object]$Sdk)
    $inventory = $Envelope.files
    $embedded = $Archive.GetEntry('META-INF/mirrorpulse/signature.json')
    if ($null -ne $embedded) {
        if ($embedded.Length -gt 1MB) { throw 'Oversized embedded signature.' }
        $reader = [IO.StreamReader]::new($embedded.Open())
        try { $inner = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
        if ($inner.algorithm -cne $Envelope.algorithm -or $inner.signer -cne $Envelope.signer -or
            $inner.signature -cne $Envelope.signature -or
            (Get-AdapterSignatureCanonical $inner.files) -cne (Get-AdapterSignatureCanonical $inventory)) {
            throw 'The embedded and detached signatures disagree.'
        }
    }
    if ($Archive.Entries.Count -ne ($Inventory.Count + [int]($null -ne $embedded)) -or $Archive.Entries.Count -gt 4096) {
        throw 'Package file count differs from the signed inventory or exceeds the limit.'
    }
    $files = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    foreach ($file in $Inventory) { $files.Add($file.path, $file) }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $remaining = 2GB
    foreach ($entry in $Archive.Entries) {
        if ((($entry.ExternalAttributes -shr 16) -band 0xF000) -eq 0xA000) { throw 'Unsupported package link.' }
        if ($entry -eq $embedded) { continue }
        $path = $entry.FullName
        if (!$seen.Add($path) -or !$files.ContainsKey($path) -or $entry.Length -gt $remaining -or
            $entry.Length -ne $files[$path].length) { throw 'Unexpected, duplicated or incorrectly sized package file.' }
        $remaining -= $entry.Length
        $stream = $entry.Open()
        try {
            if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) -cne $files[$path].sha256) {
                throw 'Package file hash differs from the signed inventory.'
            }
        } finally { $stream.Dispose() }
    }
    $stream = $Archive.GetEntry('manifest.json').Open()
    try { $manifest = [Text.Json.JsonDocument]::Parse($stream) } finally { $stream.Dispose() }
    try {
        $root = $manifest.RootElement
        $workers = [ordered]@{}
        foreach ($rid in 'win-x64', 'win-arm64') {
            $exe = $root.GetProperty('entrypoints').GetProperty($rid).GetString()
            if ($exe -cne "worker/$rid/MirrorPulse.Adapter.Worker.exe" -or !$files.ContainsKey($exe) -or
                $files[$exe].length -le 0 -or $files["worker/$rid/MirrorPulse.Adapter.Sdk.dll"].sha256 -cne $Sdk.assemblySha256) {
                throw "Official $rid Worker or SDK does not match the product policy."
            }
            $workers[$rid] = $files[$exe].sha256
        }
        return [ordered]@{
            adapterId = $root.GetProperty('adapterId').GetString()
            version = $root.GetProperty('version').GetString()
            workerSha256 = $workers
            sdkVersion = $Sdk.version
            sdkSourceSha = $Sdk.sourceSha
            sdkAssemblySha256 = $Sdk.assemblySha256
        }
    } finally { $manifest.Dispose() }
}


function Get-AdapterSignatureCanonical {
    param([Parameter(Mandatory)][object[]]$Inventory)
    $entries = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
    foreach ($file in $Inventory) {
        Assert-AdapterPackagePath $file.path
        if ($file.length -lt 0 -or $file.sha256 -cnotmatch '\A[0-9A-F]{64}\z' -or $entries.ContainsKey($file.path)) {
            throw 'The signature inventory is invalid.'
        }
        $entries.Add($file.path, $file)
    }
    $paths = [string[]]@($entries.Keys)
    [Array]::Sort($paths, [StringComparer]::Ordinal)
    $builder = [Text.StringBuilder]::new('[')
    $separator = ''
    foreach ($path in $paths) {
        $file = $entries[$path]
        # Match the product UTF-8 JSON encoder, ordinal order and exact field order.
        $encoded = [Text.Json.JsonSerializer]::Serialize($path, [string], [Text.Json.JsonSerializerOptions]::Default)
        $null = $builder.Append($separator).Append('{"path":').Append($encoded).Append(',"length":')
        $null = $builder.Append(([long]$file.length).ToString([Globalization.CultureInfo]::InvariantCulture))
        $null = $builder.Append(',"sha256":"').Append($file.sha256).Append('"}')
        $separator = ','
    }
    return $builder.Append(']').ToString()
}

function Assert-AdapterPackagePath {
    param([Parameter(Mandatory)][string]$Path)
    if ($Path.Length -gt 1024 -or $Path.Contains('\') -or $Path.StartsWith('/') -or $Path.Contains('~')) { throw 'The package path is not canonical.' }
    foreach ($segment in $Path.Split('/')) {
        if ([string]::IsNullOrWhiteSpace($segment) -or $segment.Length -gt 255 -or $segment.Trim() -cne $segment -or
            $segment.EndsWith('.') -or $segment -in @('.', '..') -or $segment -match '[\x00-\x1f\x7f<>:"|?*]' -or
            $segment.Split('.')[0] -match '^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|CLOCK\$|COM[1-9¹²³]|LPT[1-9¹²³])$' -or
            $segment.Normalize() -cne $segment) { throw 'The package path is not canonical.' }
    }
}
