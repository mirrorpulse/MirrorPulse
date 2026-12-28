# Capabilities and limits

MirrorPulse presents one Explorer sync root per installed edition and Windows user. Each connected
storage source has its own Adapter instance and appears as a top-level directory.
The current configuration uses one declared root per instance. You can connect
multiple independent instances.

| Area | Available behavior and limits |
| --- | --- |
| Adapters | Install signed `.mpadapter` files from official or explicitly trusted publishers. Adapters with update discovery can offer a version from a local path or HTTPS. Confirm installation and choose which deployment uses the version. |
| File access and synchronization | Browse directories, read files on demand, and synchronize supported content changes. Disabled sources remain visible and ordinary synchronization stays paused. Local metadata-only changes are outside the content sync policy. |
| Moves and transfers | Managed commands cover local file and directory moves and transfers between independent instances. Directory transfers require compatible source and destination Adapters. Transfers between roots of the same instance are unavailable. |
| Conflicts | List, inspect, defer, and submit a resolution. A submitted decision can remain pending. Retry, DeleteLocal and DeleteRemote require original upload evidence. Inspect the current actions and refusal reasons with `conflict show`. |
| Windows integration | The MSI adds the edition directory to the user PATH. Each edition has an opt-in Windows startup entry. Opening the app starts its Host. Closing the window keeps synchronization running. Use `sync pin` and `sync free-space` to set the availability of a managed file. |
| Maintenance | Preview deployment removal before confirming it. Local folders remain offline and the remote source stays intact. A populated edition requires a [current preview, local retention and explicit remount](cli.md#disconnect-and-reconnect-a-populated-edition). Empty-root unregistration is temporary. |
| Operations | Watch, reconnect and request cancellation with a persistent operation ID. Already published changes remain in effect. |
| Diagnostics | Export a local archive on request. MirrorPulse does not upload it automatically. |

The capabilities an Adapter offers depend on its package and configured source.
In particular, remote write, delete, and directory move support vary by backend.
See the [CLI reference](cli.md) for the commands, setup example, and exit codes.

## Finding the same task in the app and CLI

Use your edition’s alias in place of `mp` for a custom build. A single-Adapter
edition can open its configuration directly from Home. The deployment still
has its own folder under that edition’s sync root.

| In the app | In PowerShell | Scope |
| --- | --- | --- |
| Home and Quick start | `mp status`, `mp adapter list`, `mp instance create` | Quick start guides the first deployment. You can reopen it in Settings. |
| Conflicts or a Windows conflict notification | `mp conflict list`, then `mp conflict show --conflict-id ID` | Check both revisions and the available choices. Cancelling a confirmation leaves the conflict pending. A notification opens the affected edition. |
| Adapters or direct configuration | `mp instance list`, `mp instance configure` | Select the deployment by ID. Each deployment has independent settings. |
| Settings → install an Adapter | `mp adapter install --package FILE` | Choose a local signed package. The file picker and CLI use the Host’s trust checks. |
| Settings → install an Adapter → publisher verification | `mp adapter review`, `mp adapter trust`, `mp adapter publishers`, `mp adapter revoke` | [Check the publisher independently](cli.md#verify-a-third-party-adapter). Grant or revoke trust for one Adapter ID in this edition. |
| Settings → language and appearance | `mp --language fr-FR status`, `mp config --theme Dark` | The app language takes effect on reopening. CLI language applies to one invocation. `mp config --locale` controls Adapter resources separately. |
| Settings → start at sign-in | `mp startup` | Windows policy can restrict changes. Each edition has a separate startup task. |
| Settings → placeholder management | `mp config --preview-removal`, `mp config --remount --confirm` | Review the [disconnect procedure](cli.md#disconnect-and-reconnect-a-populated-edition) before changing registration. |
| Settings → diagnostics | `mp diagnostics --preview` | Review the archive contents before choosing what to export. |
| Settings → exit and stop syncing | `mp host stop` | The app action closes the window and stops its Host. The CLI stops the Host only. Later commands can start it again unless you pass `--no-start`. |
| About → Updates | `mp update check`, `mp update status`, `mp update enable`, `mp update disable` | Checks GitHub Releases for a matching MSI. Downloads require a browser. |
| About | `mp --version` | About also shows the edition identity, MirrorPulse Team attribution, offline help and the edition release channel. Market is a preview page. |
