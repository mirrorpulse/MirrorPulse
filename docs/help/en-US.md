# Start using MirrorPulse

Download the MSI for your architecture from [GitHub Releases](https://github.com/mirrorpulse/MirrorPulse/releases). The installation is for your account. On first launch choose an empty local NTFS folder separate from the sources.

Install the edition for your Windows 11 PC and open it from Start. Use a
[supported Windows version and architecture](../windows-support.md).

1. Open **Quick start** and read the preview of where files will appear in File
   Explorer. If you skip setup, you can reopen Quick start from **Settings**.
2. For an offline first run, choose the **Local folders** Adapter and select a
   source folder. Use a dedicated test folder outside the MirrorPulse sync
   folder. Add the display name shown in Explorer, check the configuration, and
   save. For WebDAV or SMB, use the server details and credentials supplied by
   your storage provider.
3. Wait for the first scan. When **Open in Explorer** becomes available, open
   the deployment and read a test file. Save a small change and check the
   original source for the result. If the deployment needs attention, open its
   configuration from **Home** or **Adapters**.

Click the notification-area icon to reopen the window. Closing the window
keeps synchronization running. In **Settings**, choose **Exit and stop
syncing** to stop this edition. Starting at Windows sign-in is optional.

Use **Conflicts** to review affected files and available choices. Compare the
local and remote versions before choosing a resolution. Use **Settings** to
preview placeholder removal before disconnecting a sync folder. Keep unsynced
changes in place and review the preview before confirming.

Choose your display language in **Settings** and reopen the app to apply it.
In PowerShell, run `mp --help` or `mp status`. Read the
[CLI reference](../cli.md) for syntax and recovery instructions.

## Install a signed Adapter

Open **Settings → Install Adapter** and select the package. Unsigned packages are rejected. For a new publisher, select its public key and verify the Adapter ID, publisher, purpose and key fingerprint through an independent channel. A Worker can access files and network resources under your Windows account. Grant trust only after verification, then confirm installation separately.

Use the publisher list on this page to revoke trust. This blocks new starts in this edition. Disable any running deployments separately. Installing an update leaves each deployment on its current version until you switch it in **Adapters**.

## If startup fails

Keep the app installed and leave your files in place. If another program has
locked `config.json`, close it. Check that the app can read and write its data
folder. If the drive is full, free space outside that folder. Choose **Refresh**
in the same window. If the problem persists, share only the error code and
app version with support. Keep your configuration and backups private.

## Check sync without changing files

Open the app, then use PowerShell under the same Windows account. For a custom edition replace `mp` with its alias. Use the label from the root list to find the deployment under the sync folder. Even a single deployment uses a subfolder. Keep output private.

```powershell
mp --json --no-start host status
$LASTEXITCODE
mp --json --no-start root list
$LASTEXITCODE
mp --json --no-start conflict list
$LASTEXITCODE
```

Read the exit code immediately after each command. 0 means the query succeeded. For 3 check that the Host is running. For 5 renew credentials in the deployment form. For 6 check access to the source. For 11 check the original operation before repeating it. Offline, keep local edits and reconnect before fetching online files.

Compare the path, deployment and versions. `Retry` resubmits the original operation. `DeleteLocal` keeps a recovery copy and leaves the server unchanged. `DeleteRemote` affects other devices. If a choice is unavailable, read the reason and preserve both copies. Never confirm a different revision.

## Update, migrate or uninstall

Keep a separate backup and update the same edition in place. Check each deployment after switching Adapter versions. If a catalog cannot be upgraded, stop and preserve the database and journals together. Keep credentials and diagnostics private. Only configured services receive the files you sync. MirrorPulse sends no telemetry.

Before uninstalling, reconnect sources, finish pending work and close editors. Choose Prepare to uninstall in Settings. Check that files open locally before removing this edition in Windows Settings. For temporary disconnection, preview removal first. Releasing verified online-only files removes their local placeholders and keeps remote content. Leave retained files unchanged until remount. If verification fails, keep both copies and contact support.

[CLI](../cli.md) · [MirrorPulse Issues](https://github.com/mirrorpulse/MirrorPulse/issues)

## Updates and privacy

While the app runs, it checks public GitHub Releases at most once every 24 hours, including failed attempts. GitHub receives your IP address and a request identifying the repository and app. No file names, credentials or sync data are sent. Turn this off in About or run `mp update disable`. Use `mp update check` to check manually. Preview accepts previews and stable releases. Stable accepts only stable releases. Open the release page to download the MSI for your processor. Keep Windows protection enabled. If the file is unsigned, verify the source and published SHA-256 before deciding whether to run it.

## Repair, recovery and permanent removal

For a damaged install, exit and stop sync. Run the same MSI from the same account and choose Repair, or run `msiexec /fa "C:\Path\MirrorPulse.msi"` with the actual path. After a failed upgrade, check `mp --version` and your files before retrying. Do not install an older build over a newer catalog.

If Windows lists two versions of the same edition after a failed update, do not start the older version. Back up your files. Use the newer version to prepare for uninstall and verify disconnection. Remove only the older entry, then repair the newer MSI. If either version is unclear or disconnection fails, stop and contact support.

Moving from a private MSIX build requires a separate migration. Finish all queued work, save independent copies of every file including online content, disconnect and check those copies before removing the old build. Set up the MSI in an empty folder and authorize each deployment again. Never copy a running database or assume an in-place conversion.

If a retired deployment leaves a nonempty folder, preserve the original folder and drive. Reconnect its source and compare a separate backup. Do not clear the folder or force an empty-root removal. If any placeholder or pending change remains, keep the installation and ask support to recover the original deployment.

Uninstall keeps settings and protected credentials for reinstall. For permanent cleanup only after a verified disconnect and uninstall, back up the private state. Explicitly select only the matching edition folder and user registry key below. Confirm their identity before deleting either. Keep the sync folder and source intact. If unsure, leave both settings locations in place.

| Edition | Data | Registry |
|---|---|---|
| `standard` | `%LOCALAPPDATA%\MirrorPulse` | `HKCU\Software\MirrorPulse\Editions\standard` |
| `sample-drive` | `%LOCALAPPDATA%\MirrorPulse.sample-drive` | `HKCU\Software\MirrorPulse\Editions\sample-drive` |
