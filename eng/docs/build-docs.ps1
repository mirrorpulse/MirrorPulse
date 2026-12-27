[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$Version = 'next'
)

$ErrorActionPreference = 'Stop'
$docsDirectory = $PSScriptRoot
$repoRoot = (Resolve-Path (Join-Path $docsDirectory '..\..')).Path
$artifactRoot = Join-Path $repoRoot 'artifacts\docs'
$workspaceRoot = Join-Path $artifactRoot 'workspace'
$outputRoot = Join-Path $artifactRoot 'mp'
$articlesRoot = Join-Path $workspaceRoot 'articles'
$manifestPath = Join-Path $outputRoot 'manifest.json'


function Set-Utf8File {
    param(
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)] [string]$Value
    )

    Set-Content -LiteralPath $Path -Value $Value -Encoding utf8NoBOM
}

function Invoke-Checked {
    param(
        [Parameter(Mandatory)] [string]$Command,
        [Parameter(Mandatory)] [string[]]$Arguments
    )

    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Command failed with exit code $LASTEXITCODE`: $Command $($Arguments -join ' ')"
    }
}

if (-not (Test-Path (Join-Path $repoRoot 'README.md'))) {
    throw "Repository root was not detected: $repoRoot"
}


if ((Test-Path $workspaceRoot) -or (Test-Path $outputRoot)) { throw 'Use a clean documentation workspace.' }
Push-Location $repoRoot
try {
    Invoke-Checked 'node' @('eng/docs/stage.mjs')
    Push-Location $docsDirectory
    try {
        Invoke-Checked 'dotnet' @('tool','run','docfx','build','docfx.json')
    } finally { Pop-Location }
    foreach ($htmlFile in Get-ChildItem -LiteralPath $outputRoot -Recurse -File -Filter '*.html') {
        $htmlText = Get-Content -LiteralPath $htmlFile.FullName -Raw
        $relative = [IO.Path]::GetRelativePath($outputRoot, $htmlFile.FullName).Replace('\','/')
        # Six language menus need more room than the SDK's three navigation groups.
        $rewritten = $htmlText.Replace('navbar-expand-md', 'navbar-expand-xl').Replace('d-md-none', 'd-xl-none')
        $locale = 'en'
        if ($relative -match '(?:^|/)(zh|ar|en|es|fr|ru)/') { $locale = $Matches[1] }
        $dir = if ($locale -eq 'ar') { 'rtl' } else { 'ltr' }
        $rewritten = $rewritten.Replace('<html>', "<html lang=`"$locale`" dir=`"$dir`">")
        if ($locale -eq 'ar') {
            $rewritten = $rewritten.Replace('</head>', '<style>article pre,article code{direction:ltr;unicode-bidi:isolate}article{letter-spacing:normal}</style></head>')
        }
        # Preserve bookmarks from the original help renderer when DocFX uses another slug.
        $ids = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        $rewritten = [regex]::Replace($rewritten, '<h[23] id="([^"]+)">(.+?)</h[23]>', {
            param($heading)
            $title = $heading.Groups[2].Value -replace '<[^>]*>', ''
            $slug = ($title.ToLowerInvariant() -replace '[^\p{L}\p{N}]+','-').Trim('-')
            if (!$slug) { $slug = 'section' }
            $id = $slug
            for ($n = 2; !$ids.Add($id); $n++) { $id = "$slug-$n" }
            if ($rewritten.Contains('id="' + $id + '"')) { return $heading.Value }
            return '<span id="' + $id + '"></span>' + $heading.Value
        })
        # Keep the return link beside the site brand in the shared navbar.
        $brandTag = '<a class="navbar-brand"'
        $homeLink = '<a class="mp-home-link" href="https://mirrorpulse.github.io/' + $locale + '/" aria-label="Back to MirrorPulse home" title="Back to MirrorPulse home"><span aria-hidden="true">MirrorPulse</span></a>'
        if ($rewritten.Contains($brandTag, [StringComparison]::Ordinal)) {
            $rewritten = $rewritten.Replace($brandTag, $homeLink + [Environment]::NewLine + '          ' + $brandTag)
        }

        # The modern template does not load a custom public/main.js by itself.
        # Load it from every generated page so breadcrumb repairs apply to
        # pages at the root and at arbitrary nested paths alike.
        $relativeDirectory = [System.IO.Path]::GetRelativePath($outputRoot, $htmlFile.DirectoryName).Replace('\', '/')
        $depth = if ($relativeDirectory -eq '.') { 0 } else { ($relativeDirectory -split '/').Count }
        $publicPrefix = if ($depth -eq 0) { './' } else { ('../' * $depth) }
        $customScript = '      <script type="module" src="' + $publicPrefix + 'public/main.js"></script>'
        if ($rewritten -notlike '*public/main.js*') {
            $rewritten = $rewritten.Replace('</head>', "$customScript`r`n  </head>")
        }

        if ($rewritten -cne $htmlText) {
            Set-Utf8File -Path $htmlFile.FullName -Value $rewritten
        }
    }

    # PrintWindow can include invisible resize margins even on clean desktops.
    # Check the actual output so stale source images cannot silently ship again.
    if ($IsWindows) {
        Add-Type -AssemblyName System.Drawing
        . (Join-Path $PSScriptRoot '../tutorial-content.ps1')
        foreach ($file in Get-ChildItem (Join-Path $outputRoot 'images') -Filter '*.png') {
            $bitmap = [Drawing.Bitmap]::new($file.FullName)
            try {
                $frame = [Drawing.Rectangle]::new(0, 0, $bitmap.Width, $bitmap.Height)
                if ((Get-TutorialContentBounds $bitmap $frame) -ne $frame) {
                    throw "Black edge in $($file.Name)"
                }
            } finally { $bitmap.Dispose() }
        }
    }
    $docfxVersion = '2.81.0'
    $fileRecords = @(
        foreach ($file in Get-ChildItem -LiteralPath $outputRoot -Recurse -File) {
            if ($file.FullName -eq $manifestPath) {
                continue
            }
            $relative = [System.IO.Path]::GetRelativePath($outputRoot, $file.FullName).Replace('\','/')
            $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
            [ordered]@{
                path = $relative
                bytes = $file.Length
                sha256 = $hash
            }
        }
    )

    $manifest = [ordered]@{
        schemaVersion = 1
        project = 'MirrorPulse'
        sourceCommit = (& git -C $repoRoot rev-parse HEAD).Trim()
        generatedAtUtc = [DateTime]::UtcNow.ToString('o')
        generator = [ordered]@{
            name = 'DocFX'
            version = $docfxVersion
        }
        configuration = $Configuration
        sourceVersion = $Version
        contentRoot = 'mp'
        sourceRepository = 'mirrorpulse/MirrorPulse'
        version = 'next'
        languages = @('en','zh','ar','fr','es','ru')
        releases = @(Get-Content eng/docs/releases.json -Raw | ConvertFrom-Json)
        files = @($fileRecords)
    }
    Set-Utf8File $manifestPath ($manifest | ConvertTo-Json -Depth 8)
    Write-Output "MirrorPulse documentation generated: $outputRoot"
}
finally {
    Pop-Location
}
