# Capabilities and limits

MirrorPulse presents one Explorer sync root per installed edition and Windows user. Each connected
storage source has its own Adapter instance and appears as a top-level directory.
The current configuration uses one declared root per instance. You can connect
multiple independent instances.

| Area | Available behavior and limits |
| --- | --- |
| Adapters | Install official signed `.mpadapter` packages from a local file. Adapters with update discovery can offer a version from a local path or HTTPS. You confirm installation and choose which deployment uses the version. Adding an instance, changing its configuration, or selecting a package version may require restarting the Host. |
| File access and synchronization | Browse directories, read files on demand, and synchronize supported content changes. Disabled sources remain visible and ordinary synchronization stays paused. Local metadata-only changes are outside the content sync policy. |
| Moves and transfers | Managed commands cover local file and directory moves and transfers between independent instances. Directory transfers require compatible source and destination Adapters. Transfers between roots of the same instance are unavailable. |
| Conflicts | List, inspect, defer, and submit a resolution. A submitted decision can remain pending. Retry, DeleteLocal and DeleteRemote require original upload evidence. Inspect the current actions and refusal reasons with `conflict show`. |
| Windows integration | The MSIX exposes the `mp` app execution alias. Each installed edition has its own opt-in Windows startup task. Opening the app starts its Host. Closing the window keeps synchronization running. Use `sync pin` and `sync free-space` to set the availability of a managed file. |
| Maintenance | Preview deployment removal before confirming it. Local folders remain offline and the remote source stays intact. A populated edition requires a [current preview, local retention and explicit remount](cli.md#disconnect-and-reconnect-a-populated-edition). Empty-root unregistration is temporary. |
| Operations | Watch, reconnect and request cancellation with a persistent operation ID. Already published changes remain in effect. |
| Diagnostics | Export a local archive on request. MirrorPulse does not upload it automatically. |

The capabilities an Adapter offers depend on its package and configured source.
In particular, remote write, delete, and directory move support vary by backend.
See the [CLI reference](cli.md) for the commands, setup example, and exit codes.
