# `.mpadapter` package layout

This legacy fixture models these paths in a ZIP archive. Executables and the signature are intentionally absent from the checkout.

```text
manifest.json
worker/
  win-x64/MirrorPulse.Adapter.Worker.exe
  win-arm64/MirrorPulse.Adapter.Worker.exe
locales/
  en-US.json
META-INF/mirrorpulse/signature.json
```

The embedded signature covers the other package files. A third-party publisher also needs an independently verified key. See the [current signing guide](https://mirrorpulse.github.io/adapter/articles/getting-started.html).
