[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repositoryRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$schemaPath = Join-Path $repositoryRoot "src\MirrorPulse.Control\Contracts\ControlSchema.cs"
$parserPath = Join-Path $repositoryRoot "src\MirrorPulse.Cli\CommandSchema.cs"
$helpPath = Join-Path $repositoryRoot "docs\cli.md"
$matrixPath = Join-Path $repositoryRoot "docs\cli-capabilities.md"

foreach ($path in @($schemaPath, $parserPath, $helpPath, $matrixPath)) {
    if (-not (Test-Path -LiteralPath $path)) {
        throw "CLI completion input is missing: $path"
    }
}

$schema = Get-Content -LiteralPath $schemaPath -Raw
if ($schema -notmatch 'CurrentVersion\s*=\s*1\b') {
    throw "The Control protocol is not frozen at schema version 1."
}

$cliOutput = Get-ChildItem -LiteralPath (Join-Path $repositoryRoot "src\MirrorPulse.Cli\bin\$Configuration") `
    -Filter "mp.exe" -File -Recurse -ErrorAction SilentlyContinue |
    Select-Object -First 1
if ($null -eq $cliOutput) {
    throw "The built CLI executable was not found under src/MirrorPulse.Cli/bin/$Configuration."
}
$help = & $cliOutput.FullName --help 2>&1 | Out-String
if ($LASTEXITCODE -ne 0) {
    throw "The built CLI help command failed with exit code $LASTEXITCODE."
}
$source = Get-Content -LiteralPath $parserPath -Raw
$syntax = ([regex]::Match($source, '(?s)const string Usage = """(.*?)""";').Groups[1].Value.Trim() -split '\r?\n')
if ($syntax.Count -lt 2) { throw 'Command schema could not be read.' }
$required = 'status','sync','adapter','instance','credential','conflict','operation','config',
    'diagnostics','developer-mode','startup','host','root','namespace','completion'
$lines = @($help -split '\r?\n' | ForEach-Object { $_.Trim() })
foreach ($token in $required) {
    if (-not ($lines -cmatch ('^' + [regex]::Escape($token) + '( |$)'))) {
        throw "The executable does not advertise $token."
    }
}
$bash = & $cliOutput.FullName completion bash | Out-String
if ($LASTEXITCODE -ne 0) { throw 'Bash completion generation failed.' }
$ps = & $cliOutput.FullName completion powershell | Out-String
if ($LASTEXITCODE -ne 0) { throw 'PowerShell completion generation failed.' }
$parseErrors = $null
[void][Management.Automation.Language.Parser]::ParseInput($ps, [ref]$null, [ref]$parseErrors)
if ($parseErrors) { throw 'The generated PowerShell script is not valid.' }
foreach ($entry in $syntax) {
    $line = $entry.Trim()
    if ($lines -cnotcontains $line) { throw "Built CLI help differs from $line." }
    $command = [regex]::Match($line, '^[a-z][a-z-]*(?: [a-z][a-z-]*)*').Value
    $options = @([regex]::Matches($line, '--[a-z-]+') | ForEach-Object Value | Sort-Object -CaseSensitive)
    foreach ($script in @($bash, $ps)) {
        $row = @($script -split '\r?\n' | Where-Object { $_.TrimStart().StartsWith("'$command'", [StringComparison]::Ordinal) })
        if ($row.Count -ne 1) { throw "Missing completion entry for $command." }
        $actual = @([regex]::Matches($row[0], '--[a-z-]+') | ForEach-Object Value | Sort-Object -CaseSensitive)
        if (($actual -join ' ') -cne ($options -join ' ')) { throw "Incorrect completion options for $command." }
    }
}
Write-Output "Verified $($syntax.Count) commands against built CLI help and both completion scripts."
