# Legacy Adapter contract fixture

These files support product compatibility tests. For new development, use the
[current template](https://github.com/mirrorpulse/adapter-template) and
[SDK walkthrough](https://mirrorpulse.github.io/adapter/). The nested workflow
is a test input and does not publish Adapters from the application repository.

## Manifest contract

The [fixture](manifest.json) declares schema 1, protocol 1, a Documents root
and two Windows entrypoints. Its historical policy fields describe the input
to the tests. Current packages declare one root per package.

## Worker process contract

MirrorPulse launches a separate Worker per enabled instance and communicates
over a current-user Named Pipe. The empty architecture directories keep
the expected paths available to the tests.

## Configuration and storage

The Host owns settings and credentials. Keep real configuration, secrets and
source files out of this fixture.

## Packaging and signing

The [package layout](package/README.md) describes archive paths. No executable
or signing key belongs here. An unsigned fixture is not an installable
`.mpadapter` release.

## Localization

The example references [en-US](package/locales/en-US.json). The maintained
template includes all supported languages.

## Release checklist

Start with the maintained template, choose an independent identity, test the
signed Worker on x64 and ARM64, and publish the verified payload from its
own repository. See [test and publish](https://mirrorpulse.github.io/adapter/articles/test-and-publish.html).
