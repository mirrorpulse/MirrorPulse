# MirrorPulse CLI

The MSI adds `mp` to your user PATH. Open a new PowerShell window and
run `mp --help`. Use the package that matches your system architecture. See
[Windows support](windows-support.md) and [capabilities and limits](cli-capabilities.md).

Most commands start the current user's MirrorPulse Host if needed. Pass
`--no-start` to require a running Host. `mp host restart` waits for the current
Host to exit, starts its replacement, and returns the new process ID when it
is ready to handle commands.
During startup, `mp --json --no-start host status` can report `Starting` with
an optional startup phase. Requests that need the storage session may return
`mp.control.hostBusy` until startup finishes.

### If the Host cannot open local storage

The app and CLI report a recovery code even when the Host exits before the
control channel opens. The CLI returns exit code `9` for these storage errors.

| Code | What to do |
| --- | --- |
| `mp.catalog.CatalogVersionUnsupported` | Open the existing data with a compatible app version. Keep the edition installed. |
| `mp.configuration.readFailed` | Keep the original `config.json`. Check its contents and permissions. Close any editor holding the file open, then retry. |
| `mp.catalog.CatalogUnavailable` | Check that this edition’s app data folder is available and writable. Retry when access is restored. |
| `mp.catalog.CatalogStorageFull` | Free space outside the app data folder, then retry. |
| `mp.catalog.CatalogInUse` | Wait for the current owner to exit before trying again. |
| `mp.catalog.CatalogCorrupt` | Keep the database, journal and backups together. Contact support before restoring anything. |
| `mp.catalog.CatalogRecoveryRequired` | Leave the stored schema unchanged and give support the recovery code. |

For configuration, access, space or lock errors, choose **Refresh** in the same
window or repeat the CLI command after fixing the cause. A catalog backup is
available in the recovery banner for version, corruption and schema errors.
With the Host stopped, choose **Back up catalog locally** when offered or
run `mp host backup`. This command uses the installed Host without
starting synchronization. It checks the edition’s exclusive catalog lease,
copies committed SQLite data including WAL changes, then reopens and checks
the copy before publishing it. It never upgrades the original schema.
A successful operation creates a separate `state/product.db.recovery-*.backup`
in the edition’s private data folder. This only covers the product catalog.
It cannot restore file contents, protected credentials or the Cloud Files
journal. Uninstalling the edition can remove this copy.

If the integrity check fails, leave the original files in place. For help,
[report the recovery code](https://github.com/mirrorpulse/MirrorPulse/issues)
and app version. Do not attach your database, backups, logs or private paths.

Keep the original files and backups private. Do not delete journal files,
reset version numbers or reinstall to clear a startup error.

## Connect an Adapter

The standard edition includes Local, WebDAV and SMB. Find the Local
installation ID and create an instance. The configuration keys depend on
the Adapter. This example connects a Documents directory.

```powershell
mp --json adapter list
mp instance create --install-id INSTALL_ID --name Documents `
  --config 'sourceDirectory=C:\Users\me\Documents'
mp --json status
```

Replace the installation ID and directory with your own values.
Pass repeated `--config k=v` options for settings. Use `--root KEY=LABEL`
to choose the folder name that MirrorPulse displays. For a signed setup form,
use `--secret-field KEY=VALUE` for a declared password field and
`--clear-secret-field KEY` to remove it when editing. Legacy packages take a
single secret through `--secret`. Avoid shell history and log capture when
entering a credential. A configuration patch preserves omitted fields.

## Verify a third-party Adapter

A Worker runs under your Windows account and can access your files and
network. Only install code you trust. MirrorPulse rejects unsigned packages.
Opening an unknown signed package in Explorer cannot grant trust.

Obtain a public key in SubjectPublicKeyInfo PEM format. Confirm the Adapter
ID, publisher, signer, purpose and public key fingerprint through an
independently trusted channel. The fingerprint is SHA-256 of the DER-encoded
public key. A PEM downloaded with the package alone cannot establish trust.

```powershell
mp --json adapter review --package .\storage.mpadapter --public-key .\publisher.pem
mp adapter publishers
```

Compare the response with the independent information. Stop on any mismatch.
Replace the capitalized placeholders below, using the package SHA-256 from
the review and the key fingerprint from the independent source.

```powershell
mp adapter trust --package .\storage.mpadapter --public-key .\publisher.pem `
  --adapter-id ID --publisher "PUBLISHER" --signer "SIGNER" `
  --fingerprint KEY_SHA256 --package-sha256 PACKAGE_SHA256 --confirm
mp adapter install --package .\storage.mpadapter
```

Trust is scoped to this edition and Adapter ID. To rotate keys, verify the
new key independently and add `--replace-key OLD_KEY_SHA256` to the trust
command. To revoke a key, run `mp adapter revoke --adapter-id ID --fingerprint KEY_SHA256 --confirm`.
Revocation blocks new starts using that key. Disable running deployments
separately if necessary. Files, existing installations and Windows certificate
stores are unchanged.

## Check for desktop updates

Use `mp update status` to see the installed version, source and automatic setting.
`mp update check` reads public GitHub release metadata even when automatic checks
are off. `mp update disable` and `mp update enable` control the daily desktop
check. No Host session is needed. These commands never install software.

With `--json`, read `data.state`. An explicit check returns `Available` with
`version` and `releasePage`, `Current`, `NoRelease` or `Disabled` on success.
`Offline`, `RateLimited`, `Unavailable` and `InvalidResponse` return exit code 1.
Check the matching architecture and edition before running an installer.

## Choose an Adapter update

Run `mp instance check-update --instance-id ID` on an enabled deployment.
Discovery is optional. If unsupported, obtain the signed file from the
publisher and use `mp adapter update PACKAGE`. Otherwise inspect the offered
source and version. To decline, leave the offer unused. Offers expire in
five minutes and can be used once.

Use `mp instance install-update OFFER_ID` to add the version, then
`mp instance select-version --instance-id ID --install-id INSTALL_ID`
to switch one deployment. Select a retained trusted installation to roll back.
If verification fails, check the source and publisher before trying again.
For a rejected configuration, check the form and the current deployment
in `mp --json instance list`. Other deployments keep their selected versions.

## Commands

Global options precede the command. Use `--language LOCALE` to choose the
language of help and localized messages for one run. For example, run
`mp --language fr-FR --help`. JSON field names and error codes stay stable.
Use `--json` for automation, `--version`
for the version, and `-h` or `--help` for help. `--developer-mode` allows the
configured development Host. Official package signature checks still apply.
Use `--timeout SEC` to bound the whole invocation, including startup and observation.
Generate shell completions with `mp completion powershell` or `mp completion bash`.
Run `mp --help` for the complete syntax.

| Command | Purpose |
| --- | --- |
| `mp sync blocked [--limit N] [--cursor CURSOR]` | Review local operations that need attention. Status includes the first 50. Use the next cursor to continue, with 1–100 rows per page. |
| `mp sync pin --path RELATIVE_PATH`, `mp sync free-space --path RELATIVE_PATH` | Keep one file offline or release its local data. Use `--wait` to confirm completion or `--detach` to observe the operation later. Reuse `--operation-id GUID` only for the same request. |
| `mp status`, `mp sync status`, `mp sync refresh [--force]` | Inspect work or request a synchronization pass. Use `--force` to retry immediately during backoff. |
| `mp host status\|start\|stop\|restart` | Inspect or control the current user's Host. |
| `mp adapter list` | List packages, versions, and instances. |
| `mp adapter review --package FILE [--public-key PEM]` | Inspect a signed package without installing it or changing trust. |
| `mp adapter publishers`, `mp adapter trust`, `mp adapter revoke` | [Manage trust for this edition](#verify-a-third-party-adapter). |
| `mp adapter install PACKAGE`, `mp adapter update PACKAGE` | Install a signed file or add a newer version. |
| `mp adapter remove --adapter-id ID [--install-id ID]` | Remove one unused installation. Referenced or running versions are refused. If a file is locked after removal, the Host retries cleanup at startup. `uninstall` is an alias. |
| `mp instance remove --instance-id ID --preview` | Check a paused deployment for unfinished work without changing credentials or files. Repeat with `--confirm` instead of `--preview` to recheck and retire it. The folder is reserved offline, online-only items become unavailable and the remote source stays unchanged. |
| `mp instance list` | List Adapter instances and their roots. |
| `mp instance create --install-id ID --name NAME [--config k=v] [--root k=v] [--disabled]` | Connect a source. For a signed setup form, include `--secret-field KEY=VALUE` or `--authorization ID` when the Adapter requires it. |
| `mp instance configure --instance-id ID --name NAME [--config k=v] [--root k=v]` | Update the instance. For a signed form, also pass `--revision GUID` from `mp --json instance list`. |
| `mp instance auth-start --install-id ID --callback ID [--config k=v]` | Start a signed form's authorization callback. |
| `mp instance auth-poll AUTHORIZATION_ID`, `mp instance auth-cancel AUTHORIZATION_ID` | Check or cancel authorization. Pass the completed authorization ID when saving the form. |
| `mp instance enable\|disable --instance-id ID` | Turn synchronization for an instance on or off. |
| `mp instance check-update --instance-id ID` | Ask a running Adapter whether a new package is available. |
| `mp instance install-update OFFER_ID` | Confirm and install the signed update alongside existing versions. |
| `mp instance retry --instance-id ID` | Restart a failed Worker or clear its crash quarantine. The deployment must be enabled. |
| `mp instance select-version --instance-id ID --install-id ID` | Select an installed package version. |
| `mp conflict list\|show\|snooze\|resolve` | Inspect, defer, or submit a decision. Use `--conflict-id ID` and, for resolve, `--action ACTION` and optional `--preserved-path PATH`. |
| `mp operation get\|watch\|cancel --operation-id ID` | Read operation state or request cancellation. Watch streams transitions. Check the returned state after requesting cancellation. |
| `mp config` | Set Adapter resource language with `--locale` and appearance with `--theme System\|Light\|Dark`. Reopen the app after CLI theme changes. Inspect upload budget and disk reserve in bytes. Change `--start-with-windows` separately. Use deployment commands for enablement and names. |
| `mp config --reset-preferences --confirm` | Restore English Adapter resources and the system theme in this edition. Deployments, credentials and sign-in startup are preserved. |
| `mp config --unregister-empty-root --confirm` | Disconnect an installed edition with sign-in startup off, no deployments, no pending work and an empty sync folder. Stops its Host. Starting it again restores registration with retained settings. |
| `mp developer-mode` | Inspect the edition’s package trust policy. The global development Host option does not permit unsigned installation. |
| `mp startup [--start-with-windows true\|false]` | Read or change the installed edition’s Windows sign-in task separately. The returned startupState reflects Windows policy and user overrides. Unpackaged hosts report Unavailable. |
| `mp diagnostics [--include-logs] [--output PATH]` | Export a local diagnostic archive. |

Conflict actions include `KeepLocal`, `KeepRemote`, `KeepBoth`, `Retry`,
`DeleteLocal`, and `DeleteRemote`. See [capabilities and limits](cli-capabilities.md)
for the scope of those actions.

## Managed files and roots

Use `mp root list` to find a root ID, see its current label, and inspect
pending recovery. A label change updates the name shown in MirrorPulse. The
storage source directory stays in place.

| Command | Purpose |
| --- | --- |
| `mp root prepare-rename ROOT_ID LABEL` | Prepare a label change and return its operation ID. |
| `mp root execute-rename OPERATION_ID`, `mp root recover OPERATION_ID` | Execute or recover that change. |
| `mp root cancel-rename OPERATION_ID` | Cancel a preparation before the move starts. |
| `mp namespace member inspect RELATIVE_PATH [--directory]`, `mp namespace member tree MEMBER_ID` | Find a managed item or list its current subtree. |
| `mp namespace member create PARENT_ID NAME [--directory] [--operation-id GUID]` | Create an empty file or directory in a managed parent. |
| `mp namespace member prepare-import PARENT_ID NAME SOURCE_PATH [--operation-id GUID]` | Stage a file and obtain an import operation ID. |
| `mp namespace member import OPERATION_ID`, `mp namespace member import-status OPERATION_ID` | Run or inspect the import. |
| `mp namespace member prepare-replace MEMBER_ID SOURCE_PATH [--operation-id GUID]` | Stage replacement of an existing file. Managed inputs and targets must be available locally. |
| `mp namespace member replace OPERATION_ID`, `mp namespace member replace-recover OPERATION_ID`, `mp namespace member replacement-status OPERATION_ID` | Run, resume, or inspect the replacement. |
| `mp namespace member prepare-move MEMBER_ID PARENT_ID NAME [--operation-id GUID]` | Prepare a move within a managed root. |
| `mp namespace member move OPERATION_ID`, `mp namespace member move-status OPERATION_ID` | Run or inspect the move. |
| `mp namespace member prepare-retire MEMBER_ID [--recursive] [--operation-id GUID]` | Prepare deletion of a managed item. Use `--recursive` for a subtree. |
| `mp namespace member retire OPERATION_ID [--recursive]`, `mp namespace member retirement-status OPERATION_ID [--recursive]` | Run or inspect the deletion. Use the same recursive mode when resuming. |

Save the original operation ID and reuse it on retry. Local completion is
reported separately from synchronization to the storage source. Explicit local
operations on a disabled root keep ordinary synchronization paused.

### Transfers

Transfers require distinct Adapter instances. Directory transfers require
compatible source and destination Adapters. Use a unique operation ID and keep
it for retries or status queries.

| Command | Purpose |
| --- | --- |
| `mp namespace transfer move OPERATION_ID SOURCE_MEMBER_ID TARGET_PARENT_ID NAME` | Start a transfer. |
| `mp namespace transfer prepare OPERATION_ID SOURCE_MEMBER_ID TARGET_PARENT_ID NAME` | Prepare a transfer for later execution. |
| `mp namespace transfer resume OPERATION_ID` | Continue the original transfer, including after a Host restart. |
| `mp namespace transfer status OPERATION_ID`, `mp namespace transfer list ROOT_ID` | Inspect transfer progress. |

### Disconnect and reconnect a populated edition

Run `mp --json config --preview-removal` to inspect the local inventory without
downloading content. Review the file counts and hydration space estimate under
`data.removalPreview`. Resolve unsynced or unknown items first. Keep all
deployments enabled, their sources reachable and enough free space for every
online file. Close editors before confirming.

To retain the files locally and disconnect **the whole edition**, run
`mp config --remove-placeholders DIGEST --confirm` with the exact
`inventorySha256` from that preview. This operation can download all online
content. If the inventory changes, review a new preview. A failed command
does not prove that the folder is detached. Check `mp config` for its
registration state before making further changes.

Use **Release online files** in the confirmation dialog or add
`--release-online` to the confirmed CLI command if you want the
verified online-only placeholders removed locally. MirrorPulse checks
the original backend object, revision and downloadable content for each one.
Resident files remain on disk. Partially hydrated files are fully downloaded
before disconnecting. If the version or available space changes, check the
new preview before trying again. Reconnecting recreates released files
as online placeholders using the verified backend version.

For uninstall preparation in WinUI, open Settings and choose **Disconnect sync root**.
The app verifies and keeps all files locally before directing you to Windows Settings.

A successful disconnect stops the Host. Starting the Host while disconnected
leaves synchronization suspended. Keep the same directory and deployment
settings. While disconnected, use **Review local changes** in Settings or
`mp config --preview-removal` to compare ordinary files with the original
inventory. The report gives a total and up to 16 relative paths, shortened
for display. A rename can appear as a missing path and an added path.
Keep a separate copy of your changes. Recreating a missing file with the
same name and bytes does not restore its original Windows file identity.
If the identity changed, keep sync paused and request recovery assistance.
The review does not change files or contact the Adapter.

Run `mp config --remount --confirm` to verify the retained files
and remote revisions, then `mp host start` to resume. Unexpected files,
changed content or a different remote identity can prevent reconnecting.
Preserve both copies for review. The empty-root command has a separate
lifecycle and automatically registers again on startup.

### Namespace recovery

Before first use choose a folder in the app or run `mp host start --sync-root "D:\My files"` with an empty local NTFS folder. Reconnect the original drive if unavailable. Prepare for removal in Settings before uninstalling. The MSI retains the catalog and user files. A fresh installation
refuses to adopt unknown folders in the sync root. Keep the original data and
contact support before changing any retained folders or registration.

| Command | Purpose |
| --- | --- |
| `mp namespace protection initialize [--operation-id GUID]` | Initialize protection for the configured roots. |
| `mp namespace protection recover-current [--operation-id GUID]` | Audit and recover the current registered tree. |
| `mp namespace protection recover-root ROOT_ID [--operation-id GUID]` | Audit and recover one root. |
| `mp namespace protection initialization-status OPERATION_ID` | Check an initialization or recovery attempt. |
| `mp namespace protection initializations [--after OPERATION_ID]` | Find saved attempts, including one whose response was lost. |
| `mp namespace protection captures ROOT_ID [--after MANIFEST_ID]` | List saved tree captures. |
| `mp namespace protection recover-tree MANIFEST_ID` | Recover one sealed capture. Changes to the tree can require current-tree recovery. |

## Credentials

Use `--field KEY` for a signed password field. Supply exactly one source with
`--password-prompt`, `--password-stdin`, `--password VALUE`, `--token VALUE` or
`--credential-ref GUID`. A reference must belong to the same installation,
field and configuration. The Host creates a separate stored copy. Prefer a
prompt or standard input to keep values out of shell history.

```powershell
mp credential set --instance-id ID --revision GUID --field password --password-prompt
mp credential remove --instance-id ID --revision GUID --field optionalPin
```

Use the current revision from `mp --json instance list` for each signed form edit.
Creation and configuration accept the same input sources.

## Background operations

Run `mp diagnostics --preview` to see the local ZIP destination and contents without writing it.
Reuse the returned ID with `mp diagnostics --operation-id GUID --wait` and the same log option to export there.
Check a managed file without downloading it with `mp namespace member inspect RELATIVE_PATH`
or **Check availability** on the Sync status page.
Choose **Always keep on this device** or **Free up space** there, or run
`mp sync pin --path "Storage/report.pdf" --wait` or
`mp sync free-space --path "Storage/report.pdf" --wait`.
Use a path relative to this edition's sync folder. The deployment must be active.
Wait for edits to upload and resolve conflicts before freeing space. Once Windows
starts the native change, cancellation may be too late. Inspect the file again
if a change fails, since Windows may have applied only part of it.

Use `--detach` with Adapter install or update, sync refresh or diagnostics.
An accepted operation returns exit 11. Keep the operation ID. Pass it back
with `--operation-id GUID` and the original arguments to retry safely.
Use `--wait` for the final result. A detached export uses the edition's local
diagnostics directory. Use synchronous diagnostics for a custom output path.

```powershell
mp --json diagnostics --detach
mp --json operation watch --operation-id GUID --cursor 0
mp operation cancel --operation-id GUID
mp operation get --operation-id GUID
```

Watch writes one JSON object per transition. Resume from the last cursor.
The Host keeps 16 transitions per operation and sets `reset` when earlier
events have expired. Ctrl+C stops the client. A cancellation request may
return `too-late` once publication has begun. Check the terminal state before
assuming work stopped. Interrupted commands remain queryable after restart.

## JSON output and exit codes

Successful data commands write a JSON object with `schemaVersion: "1"`,
`kind: "result"`, and `data` to stdout. Request errors write an object with
`kind: "error"`, `exitCode`, `code`, and `message` to stderr. Help and version
use the `help` and `version` kinds.

Opt in to `--json=2` for `payloadType` and `payloadVersion` on results.
Operation results include `terminal`. Paged blocked operations, conflicts, remote deletions and
remote retirements include `page.count`, `page.hasMore` and, when present,
`page.nextCursor`. The original `data` shape remains available.
Use `conflict show --conflict-id GUID` before choosing an action. Check the
deployment, path and both revisions. Only the listed actions are available.
List pages carry observations. Use the detail response for current `actions`
and the `blockedActions` reason for each unavailable choice. For example,
`ConflictUploadRequired` means the action needs an original upload journal.
For `ConflictRemoteEvidenceUnavailable`, reconnect the deployment and refresh
the detail. Defer a decision with `conflict snooze`.
Pass the displayed uppercase value as `--snapshot HEX` to `conflict resolve`
to bind admission to that exact observation. A changed observation returns
`ConflictSnapshotChanged` without queuing a new choice. Refresh the detail
and review it again.

For `DeleteLocal` and `DeleteRemote`, you must supply all three options
`--snapshot HEX --operation-id GUID --confirm`. Choose a new operation ID
before submitting. Confirm the selected deployment and file, the direction
and the exact revision shown. DeleteLocal retains a local recovery copy
and leaves the remote file intact. DeleteRemote affects other devices.
Clients predating confirmation must upgrade before starting a new deletion.

For other choices without a snapshot the Host checks the current observation
at submission time. Reuse the original operation ID and arguments after an
interrupted response. Use `conflict resolve --wait` to wait for settlement.

An accepted Retry queues the original operation. If the remote outcome is
unknown, it stays pending until readback can verify the result. An unchanged
remote revision can leave the choice pending. Use `operation get --operation-id
GUID` to check the same request after reconnecting.

For conflict resolutions, inspect `data.conflictCommand.state`. A pending
decision returns exit `11`, a resolved decision returns `0`, and a failed
decision can return `7` with its result on stdout.

| Code | Meaning |
| ---: | --- |
| 0 | Success |
| 1 | Usage |
| 2 | Validation |
| 3 | Unavailable |
| 4 | Timeout |
| 5 | Authentication |
| 6 | Authorization |
| 7 | Conflict |
| 8 | Unsupported |
| 9 | Storage |
| 10 | Cancelled |
| 11 | Pending or completion unknown |
| 70 | Internal failure |
