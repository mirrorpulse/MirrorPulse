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
        $image.Save((Join-Path $directory.FullName "$Page.png"), [Drawing.Imaging.ImageFormat]::Png)
} finally { $image.Dispose() }
