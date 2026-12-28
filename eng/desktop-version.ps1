# A patch owns 256 consecutive MSI builds. The final slot is always stable.
function ConvertTo-DesktopMsiVersion([string]$Release) {
    if ($Release -cnotmatch '\A(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})(?:-preview\.([1-9][0-9]{0,2}))?\z' -or
        [int]$Matches[1] -gt 255 -or [int]$Matches[2] -gt 255 -or [int]$Matches[3] -gt 255 -or [int]$Matches[4] -gt 255) {
        throw 'Expected major.minor.patch (each 0..255), optionally followed by -preview.1 through -preview.255.'
    }
    $slot = if ($Matches[4]) { [int]$Matches[4] - 1 } else { 255 }
    return "$($Matches[1]).$($Matches[2]).$([int]$Matches[3] * 256 + $slot)"
}
