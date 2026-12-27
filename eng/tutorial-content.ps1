# DWM can still report a solid resize strip on a hosted Windows desktop.
# Only exclude complete black scanlines. Never infer margins from corner pixels.
function Get-TutorialContentBounds([Drawing.Bitmap]$Bitmap, [Drawing.Rectangle]$Frame) {
    $bounds = $Frame
    foreach ($edge in 'Left','Right','Top','Bottom') {
        $vertical = $edge -in 'Left','Right'
        $length = if ($vertical) { $bounds.Height } else { $bounds.Width }
        for ($margin = 0; $margin -le 16; $margin++) {
            for ($i = 0; $i -lt $length; $i++) {
                switch ($edge) {
                    Left   { $pixel = $Bitmap.GetPixel($bounds.Left, ($bounds.Top + $i)) }
                    Right  { $pixel = $Bitmap.GetPixel(($bounds.Right - 1), ($bounds.Top + $i)) }
                    Top    { $pixel = $Bitmap.GetPixel(($bounds.Left + $i), $bounds.Top) }
                    Bottom { $pixel = $Bitmap.GetPixel(($bounds.Left + $i), ($bounds.Bottom - 1)) }
                }
                if (($pixel.ToArgb() -band 0xffffff) -ne 0) { break }
            }
            if ($i -lt $length) { break }
            if ($margin -eq 16) { throw "Unexpected blank region on $edge." }
            if ($edge -eq 'Left') { $bounds.X++ }
            if ($edge -eq 'Top') { $bounds.Y++ }
            if ($vertical) { $bounds.Width-- } else { $bounds.Height-- }
        }
    }
    return $bounds
}
