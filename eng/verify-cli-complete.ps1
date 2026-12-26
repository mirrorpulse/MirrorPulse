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
# Validate the commands in the capability table against the built CLI, including global switches.
$matrix = Get-Content -LiteralPath $matrixPath -Raw
$examples = [regex]::Matches($matrix, '`mp ([^`\r\n]+)`')
if (!$examples.Count) { throw 'The capability table has no CLI examples.' }
foreach ($example in $examples) {
    $raw = $example.Groups[1].Value
    if ($raw -ceq '--version') {
        $version = & $cliOutput.FullName --version
        if ($LASTEXITCODE -or !$version) { throw 'The version command in the capability table failed.' }
        continue
    }
    if ($raw -cmatch '^--language ([a-z]{2}-[A-Z]{2}) ') {
        $language = $Matches[1]
        $localized = & $cliOutput.FullName --language $language --help
        if ($LASTEXITCODE -or !$localized) { throw "The documented language switch failed: $language" }
    }
    $command = $raw -creplace '^--language [a-z]{2}-[A-Z]{2} ', ''
    $path = [regex]::Match($command, '^[a-z][a-z-]*(?: [a-z][a-z-]*)*').Value
    $row = @($lines | Where-Object { $_ -ceq $path -or $_.StartsWith("$path ", [StringComparison]::Ordinal) })
    if (!$path -or $row.Count -ne 1) { throw "Unknown or ambiguous command in the capability table: $raw" }
    foreach ($option in [regex]::Matches($command, '--[a-z-]+')) {
        if ($row[0] -cnotmatch ([regex]::Escape($option.Value) + '(?![a-z-])')) {
            throw "Unknown option in the capability table: $raw"
        }
    }
}
# Keep client entry points paired with the Host contracts exercised by the installed and CLI fixtures.
function Read-ControlSources([string]$Folder) {
    (Get-ChildItem -LiteralPath (Join-Path $repositoryRoot "src/$Folder") -Filter '*.cs' -File |
        ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw }) -join "`n"
}
$uiSources = Read-ControlSources 'MirrorPulse.App'
$cliSources = Read-ControlSources 'MirrorPulse.Cli'
$clientSources = Read-ControlSources 'MirrorPulse.Control/Client'
$handlers = (Read-ControlSources 'MirrorPulse.Host') + (Read-ControlSources 'MirrorPulse.Control/Compatibility') +
    (Read-ControlSources 'MirrorPulse.Control/Dispatch')
$shared = @{
    GetStatus = 'SyncStatus'
    QueryConflicts = 'ConflictList'
    SnoozeConflict = 'ConflictSnooze'
    SetInstanceEnabled = 'InstanceEnable'
    CreateInstance = 'InstanceCreate'
    ConfigureInstance = 'InstanceConfigure'
    StartInstanceAuthorization = 'InstanceAuthorizationStart'
    PollInstanceAuthorization = 'InstanceAuthorizationPoll'
    CancelInstanceAuthorization = 'InstanceAuthorizationCancel'
    ReviewAdapter = 'AdapterReview'
    ListAdapterPublishers = 'AdapterPublisherList'
    TrustAdapterPublisher = 'AdapterPublisherTrust'
    RevokeAdapterPublisher = 'AdapterPublisherRevoke'
    CheckInstanceUpdate = 'InstanceCheckUpdate'
    InstallInstanceUpdate = 'InstanceInstallUpdate'
    SelectInstallation = 'InstanceSelectVersion'
    InspectNamespaceMember = 'NamespaceMemberInspect'
    ResolveConflict = 'ConflictResolve'
    StartOperation = 'OperationStart'
    WaitForOperation = 'OperationWatch'
    CancelOperation = 'OperationCancel'
    PreviewDiagnostics = 'DiagnosticsPreview'
    GetBlockedOperations = 'SyncBlocked'
    GetSettings = 'SettingsGet'
    SetSettings = 'SettingsSet'
}
foreach ($entry in $shared.GetEnumerator()) {
    $method = '\.' + $entry.Key + 'Async\s*\('
    $contract = 'MirrorPulseControlCommands\.' + $entry.Value + '\b'
    if ($uiSources -cnotmatch $method -or $cliSources -cnotmatch $method -or
        $clientSources -cnotmatch $contract -or $handlers -cnotmatch $contract) {
        throw "Missing shared control path for $($entry.Value)."
    }
}
foreach ($action in 'AdapterInstall','SyncRefresh','DiagnosticsCollect','PinFile','FreeSpace') {
    $contract = 'MirrorPulseControlCommands\.' + $action + '\b'
    if ($uiSources -cnotmatch $contract -or $cliSources -cnotmatch $contract -or
        $handlers -cnotmatch ('case (?:MirrorPulseControlCommands\.PinFile or )?' + $contract)) { throw "Missing background action $action." }
}
Write-Output "Verified $($syntax.Count) commands against built CLI help and both completion scripts."
