# الدليل الهندسي · MirrorPulse

[English](en-US-engineering.md) · [中文](zh-CN-engineering.md) · [Français](fr-FR-engineering.md) · [Español](es-ES-engineering.md) · [Русский](ru-RU-engineering.md) · [العربية](ar-SA-engineering.md)

[إنشاء أول إصدار مخصص](ar-SA.md) · [Sample.props](Sample.props)

يحتوي ملف التعريف على تعليمات بناء. راجعه قبل الاستيراد. حافظ على الهوية ومعرف GUID والناشر والاسم المستعار. ارفع رقم الإصدار المكون من أربعة أجزاء عند التحديث. افصل مجلدات الإخراج لكل إصدار ومعمارية. غيّر بيئة التشغيل في الأوامر الأولى لبناء الهدفين. تحقق من كل حزمة موقعة على معماريتها.

`Directory.Build.props` → `src/MirrorPulse.App/MirrorPulse.EditionPackaging.targets` · `win-x64` / `win-arm64`

## MirrorPulseEditionDirectAdapter

للتنقل المباشر اضبط الخيار على true وأضف المجموعة قبل وسم إغلاق Project. استخدم مسارًا مطلقًا لحزمة موثقة واترك توقيعها بجانبها. أعد الخيار إلى false قبل إضافة محوّل ثانٍ. تعلن كل حزمة جذرًا واحدًا وتسمح بعدة عمليات نشر مستقلة.

```xml
<ItemGroup>
  <MirrorPulseEditionDefaultAdapter Include="C:\MP\artifacts\brand\local.mpadapter"
                                    AdapterId="com.mirrorpulse.adapter.local" />
</ItemGroup>
```

## ARM64 · MSIX

للتجربة المحلية افتح PowerShell 7 كمسؤول من جذر المستودع على جهاز ARM64 مؤقت فقط. ثبّت GitHub CLI وسجّل الدخول لتنزيل الإصدارات العامة. راجع البرامج النصية قبل الوثوق بالشهادة. استخدم نسخة نظيفة بلا بيانات شخصية. تستعمل التجربة ملف المستودع. للتوزيع بعلامتك استخدم هويتك ومخزن شهاداتك وملفًا مراجعًا.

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
