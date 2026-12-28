# MirrorPulse

**Mirror files in rhythm — one pulse at a time**

MirrorPulse brings local and remote storage into one Windows Explorer sync root.
MirrorPulse is in development. The first release will include Adapters for local
directories, WebDAV, and SMB.

## Getting started

Check [GitHub Releases](https://github.com/mirrorpulse/MirrorPulse/releases)
for published installers. If no matching MSI is listed, a public build is
not yet available for your architecture. About and `mp update check` show
compatible releases without automatically installing them.

Read the first-use guide in [English](docs/help/en-US.md),
[中文](docs/help/zh-CN.md), [العربية](docs/help/ar-SA.md),
[français](docs/help/fr-FR.md), [русский](docs/help/ru-RU.md), or
[español](docs/help/es-ES.md).

Use a Microsoft-supported Windows 11 desktop release, version 24H2 or later,
and choose the package for your system's x64 or ARM64 architecture. See
[Windows support](docs/windows-support.md).

After installing MirrorPulse, run `mp --help` in PowerShell. The
[CLI reference](docs/cli.md) shows how to install a signed Adapter package,
connect a storage source, and check synchronization status. See
[capabilities and limits](docs/cli-capabilities.md) for supported operations.

To build from source, clone the development branch on Windows and follow the
[contribution guide](CONTRIBUTING.md) for prerequisites and offline restore.

```powershell
git clone -b develop https://github.com/mirrorpulse/MirrorPulse.git C:\MP
Set-Location C:\MP
pwsh ./eng/verify-build.ps1
```

Build a [custom edition](docs/editions/en-US.md) or use the
[engineering guide](docs/editions/en-US-engineering.md). Both guides include
links to all six languages and use the same [sample profile](docs/editions/Sample.props)
as the installed edition tests.

See the [project site](https://mirrorpulse.github.io/), [Adapter SDK](https://mirrorpulse.github.io/adapter/)
and [CfSharp](https://mirrorpulse.github.io/cfsharp/). Use [Issues](https://github.com/mirrorpulse/MirrorPulse/issues)
for support and [Security](SECURITY.md) for private reports.

## Privacy

MirrorPulse keeps configuration, credentials, logs, and synchronization state on the user's device. It does not upload telemetry or diagnostics. Synchronization transfers files only to sources the user configures and authorizes.

By default the desktop app checks public GitHub Releases at most once every
24 hours. GitHub sees the request, repository and IP address. Checks include
no file paths, credentials or sync data. Disable automatic checks in About
or with `mp update disable`. Manual checks remain available.

## License

MirrorPulse is available under the [Apache License 2.0](LICENSE). See
[NOTICE](NOTICE) and the [third-party notices](docs/third-party-notices.md) for
attribution.
