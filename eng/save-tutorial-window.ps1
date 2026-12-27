param([IntPtr]$Handle, [ValidateSet('standard-conflict','standard-explorer','standard-welcome','standard-configuration','custom-welcome','custom-configuration')][string]$Page)
$ErrorActionPreference = 'Stop'
if ($env:TUTORIAL_IMAGES -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:GITHUB_EVENT_NAME -cne 'workflow_dispatch' -or !$Handle) {
    throw 'Tutorial images require a verified fixture window on a disposable runner.'
}
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$window = [System.Windows.Automation.AutomationElement]::FromHandle($Handle)
if (-not ('TutorialWindow' -as [type])) {
    Add-Type -AssemblyName System.Drawing
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TutorialWindow {
    public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Rect rect, int size);
    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
}
'@
}

Start-Sleep -Milliseconds 600
$bounds = $window.Current.BoundingRectangle
$image = [Drawing.Bitmap]::new([int]$bounds.Width, [int]$bounds.Height)
try {
    $canvas = [Drawing.Graphics]::FromImage($image)
    try {
        $dc = $canvas.GetHdc()
        try {
            if (![TutorialWindow]::PrintWindow($Handle, $dc, 2)) {
                throw 'Could not render the setup window.'
            }
        } finally { $canvas.ReleaseHdc($dc) }
    } finally { $canvas.Dispose() }
    $directory = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot '../artifacts/tutorial-pages'))
    $path = Join-Path $directory.FullName "$Page.png"
    if ($Page -eq 'standard-conflict') {
        # PrintWindow includes invisible resize margins. Publish only the visible DWM frame.
        $outer = [TutorialWindow+Rect]::new()
        $frame = [TutorialWindow+Rect]::new()
        if (![TutorialWindow]::GetWindowRect($Handle, [ref]$outer) -or
            [TutorialWindow]::DwmGetWindowAttribute($Handle, 9, [ref]$frame, 16) -ne 0) {
            throw 'Could not measure the visible conflict window.'
        }
        $region = [Drawing.Rectangle]::FromLTRB(($frame.Left - $outer.Left), ($frame.Top - $outer.Top),
            ($frame.Right - $outer.Left), ($frame.Bottom - $outer.Top))
        if ($region.X -lt 0 -or $region.Y -lt 0 -or $region.Right -gt $image.Width -or
            $region.Bottom -gt $image.Height -or $region.Width -le 0 -or $region.Height -le 0) {
            throw 'Conflict frame exceeds the captured window.'
        }
        $visible = $image.Clone($region, $image.PixelFormat)
        try { $visible.Save($path, [Drawing.Imaging.ImageFormat]::Png) } finally { $visible.Dispose() }
    } else {
        $image.Save($path, [Drawing.Imaging.ImageFormat]::Png)
    }
} finally { $image.Dispose() }
