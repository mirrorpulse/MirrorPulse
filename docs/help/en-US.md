# Start using MirrorPulse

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
