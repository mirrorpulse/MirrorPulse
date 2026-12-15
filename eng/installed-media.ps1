# Synthetic files only. Encode the same pixels, document and text on every clean Windows runner.
function New-InstalledMedia([string]$Directory) {
    Add-Type -AssemblyName System.Drawing
    $bitmap = [Drawing.Bitmap]::new(768, 512)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.Clear([Drawing.Color]::MidnightBlue)
        for ($i = 0; $i -lt 256; $i++) {
            $graphics.FillEllipse([Drawing.Brushes]::Coral, ($i * 71) % 755, ($i * 41) % 500, 13, 12)
        }
        $bitmap.Save((Join-Path $Directory 'photo.jpg'), [Drawing.Imaging.ImageFormat]::Jpeg)
        $bitmap.Save((Join-Path $Directory 'diagram.png'), [Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
    $drawing = '0 0 1 rg 20 20 80 80 re f'
    $objects = @(
        '<< /Type /Catalog /Pages 2 0 R >>'
        '<< /Type /Pages /Kids [3 0 R] /Count 1 >>'
        '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 160 160] /Resources << >> /Contents 4 0 R >>'
        "<< /Length $($drawing.Length) >>`nstream`n$drawing`nendstream"
    )
    $pdf = "%PDF-1.4`n"
    $table = "xref`n0 5`n0000000000 65535 f `n"
    for ($i = 0; $i -lt $objects.Count; $i++) {
        $table += $pdf.Length.ToString('D10') + " 00000 n `n"
        $pdf += "$($i + 1) 0 obj`n$($objects[$i])`nendobj`n"
    }
    $pdf += $table + "trailer`n<< /Size 5 /Root 1 0 R >>`nstartxref`n$($pdf.Length)`n%%EOF`n"
    [IO.File]::WriteAllText((Join-Path $Directory 'page.pdf'), $pdf, [Text.Encoding]::ASCII)
    [IO.File]::WriteAllText((Join-Path $Directory 'notes.txt'), ("MirrorPulse range verification`n" * 8193))
    $bytes = [byte[]]::new(16MB)
    [Random]::new(157).NextBytes($bytes)
    [IO.File]::WriteAllBytes((Join-Path $Directory 'stream.bin'), $bytes)
    'stream.bin','photo.jpg','diagram.png','page.pdf','notes.txt'
}

function Assert-ResidentMedia($Records, [string]$SourceDirectory, [string]$ManagedDirectory) {
    foreach ($entry in $Records) {
        $sourcePath = Join-Path $SourceDirectory $entry.Name
        $managedPath = Join-Path $ManagedDirectory $entry.Name
        # No Worker can open the original for data while the resident copy is read.
        $lock = [IO.File]::Open($sourcePath, 'Open', 'Read', 'None')
        try {
            if ((Get-FileHash -LiteralPath $managedPath -Algorithm SHA256 -ErrorAction Stop).Hash -cne $entry.Sha256) {
                throw "Resident file changed for $($entry.Name)."
            }
            if ($entry.Name -match '\.(jpg|png)$') {
                $image = [Drawing.Image]::FromFile($managedPath)
                try {
                    $thumb = $image.GetThumbnailImage(96, 64, $null, [IntPtr]::Zero)
                    try {
                        if ($image.Width -ne 768 -or $image.Height -ne 512 -or $thumb.Width -ne 96 -or $thumb.Height -ne 64) {
                            throw 'Media dimensions changed.'
                        }
                    } finally { $thumb.Dispose() }
                } finally { $image.Dispose() }
            }
        } finally { $lock.Dispose() }
    }
}
