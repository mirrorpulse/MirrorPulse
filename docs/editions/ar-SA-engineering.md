# الدليل الهندسي · MirrorPulse

[English](en-US-engineering.md) · [中文](zh-CN-engineering.md) · [Français](fr-FR-engineering.md) · [Español](es-ES-engineering.md) · [Русский](ru-RU-engineering.md) · [العربية](ar-SA-engineering.md)

[إنشاء أول إصدار مخصص](ar-SA.md) · [Sample.props](Sample.props)

راجع ملف التعريف مثل شيفرة البناء. يحدد GUID للموفر سلسلة ترقيات MSI. ارفع رقم الإصدار واستخدم مجلدًا جديدًا لكل بناء ومعمارية. `-Version X.Y.Z`

`Directory.Build.props` → `eng/build-msi.ps1` → `eng/desktop.wxs` · `win-x64` / `win-arm64`

## MirrorPulseEditionDirectAdapter

للتنقل المباشر اضبط الخيار على true وأضف المجموعة قبل وسم إغلاق Project. استخدم مسارًا مطلقًا لحزمة موثقة واترك توقيعها بجانبها. أعد الخيار إلى false قبل إضافة محوّل ثانٍ. تعلن كل حزمة جذرًا واحدًا وتسمح بعدة عمليات نشر مستقلة.

```xml
<ItemGroup>
  <MirrorPulseEditionDefaultAdapter Include="C:\MP\artifacts\brand\local.mpadapter"
                                    AdapterId="com.mirrorpulse.adapter.local" />
</ItemGroup>
```

## ARM64 · MSI

استخدم جهاز اختبار ARM64 نظيفًا مع PowerShell 7 وتسجيل الدخول إلى GitHub CLI. وافق على ترخيص WiX قبل بناء ملفي MSI وتثبيتهما للمستخدم الحالي. [WiX 7](https://docs.firegiant.com/wix/osmf/)

```powershell
Set-Location C:\MP
$ErrorActionPreference = 'Stop'
gh auth status
if ($LASTEXITCODE) { throw 'GitHub CLI' }
./eng/restore-adapter-sdk.ps1
./eng/resolve-official-adapter-releases.ps1
$id = 'com.mirrorpulse.adapter.local'
$dir = 'artifacts/edition-local'
./eng/aggregate-official-adapters.ps1 -ReleaseLockPath artifacts/official-adapter-releases.json -OutputDirectory $dir -AdapterIds $id
$entries = @(Get-Content "$dir/official-adapters.manifest.json" -Raw | ConvertFrom-Json | Where-Object adapterId -CEQ $id)
if ($entries.Count -ne 1) { throw 'Local' }
$package = Join-Path "$dir/$id" $entries[0].package
./eng/verify-edition-coexistence.ps1 -ExpectedArchitecture Arm64 -EvidencePath artifacts/edition-coexistence.json -DirectLocalPackagePath $package -DirectLocalPackageSha256 $entries[0].packageSha256
$result = Get-Content artifacts/edition-coexistence.json -Raw | ConvertFrom-Json
if (!$result.verified -or !$result.cleanedUp -or !$result.standardStillRunningAfterCustomUninstall) { throw 'Lifecycle' }
$result.directLocal.upgrade
$result.standardUpgrade
```

افحص البيان والاسم المستعار والصور وبصمة الحزمة. اختبر بدء التشغيل وحفظ الإعدادات وعزل بيانات الاعتماد. لا تنسخ الفهرس بين الإصدارين. عند فشل التحديث احتفظ بالبيانات والهوية المثبتة وانشر إصلاحًا برقم أعلى. استعد لقطة الجهاز لعكس التجربة.

[CLI](../cli.md) · [Windows](../windows-support.md)

## التحديثات والخصوصية

التحقق معطّل في المثال. لنسختك الخاصة أضف هذا السطر إلى `PropertyGroup` واستبدل `owner/repository` بمستودعك العام على GitHub. احذف السطر لتعطيل التحقق. لا تستخدم مستودع النسخة القياسية.

`<MirrorPulseReleaseRepository>owner/repository</MirrorPulseReleaseRepository>`

كل حقل رقمي بين 0 و255 ورقم المعاينة بين 1 و255. التزم باسم الملف والوسم وحدّد الإصدارات التجريبية عند نشرها. حافظ على معرّف الموفّر GUID عند الترقية.

`v1.0.0-preview.1` → `MirrorPulse.sample-drive-1.0.0-preview.1-arm64.msi`

`v1.0.0` → `MirrorPulse.sample-drive-1.0.0-arm64.msi`

`MSI = major.minor.(patch × 256 + slot)` · `preview.N → N − 1` · `stable → 255`
