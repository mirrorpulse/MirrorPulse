# إنشاء أول إصدار مخصص

[English](en-US.md) · [中文](zh-CN.md) · [Français](fr-FR.md) · [Español](es-ES.md) · [Русский](ru-RU.md) · [العربية](ar-SA.md)

استخدم جهاز اختبار مؤقتًا بمعمارية ARM64 ونظام Windows 11 24H2 أو أحدث وحسابًا نظيفًا. التقط لقطة للجهاز الافتراضي. تجنب الأجهزة التي تزامن مجلدات شخصية. هوية المثال للاختبار فقط فلا توزعها.

## 1 · Git + PowerShell 7

ثبّت Git for Windows وPowerShell 7. افتح PowerShell 7 من قائمة ابدأ. نفّذ الكتل بالترتيب وتوقف عند أول خطأ. إن كان المجلد موجودًا فاختر مسارًا قصيرًا آخر فارغًا. يعرض السطر الأخير إصدار ‎.NET SDK المطلوب بدقة.

```powershell
git --version
git clone --branch develop https://github.com/mirrorpulse/MirrorPulse.git C:\MP
if ($LASTEXITCODE) { throw 'git clone' }
Set-Location C:\MP
(Get-Content global.json -Raw | ConvertFrom-Json).sdk.version
```

## 2 · .NET SDK + MSI

ثبّت إصدار ‎.NET SDK ARM64 المحدد وWindows SDK. أعد فتح PowerShell 7. اقرأ الترخيص ووافق عليه قبل البناء. [WiX 7](https://docs.firegiant.com/wix/osmf/) · `-AcceptWix7`

```powershell
Set-Location C:\MP
$ErrorActionPreference = 'Stop'
if ((dotnet --version) -ne (Get-Content global.json -Raw | ConvertFrom-Json).sdk.version) { throw 'SDK' }
New-Item -ItemType Directory -Path artifacts\brand
Copy-Item docs\editions\Sample.props artifacts\brand\Sample.props
Copy-Item src\MirrorPulse.App\Assets artifacts\brand\EditionAssets -Recurse
notepad.exe artifacts\brand\Sample.props
```

## 3 · [Sample.props](Sample.props)

في مستكشف الملفات اختر عرض ← إظهار ← ملحقات أسماء الملفات. افتح الملف الموضح بالمفكرة واحتفظ بالامتداد ‎.props. يقابل كل صف عنصر XML. غيّر النص بين الوسمين فقط. اترك المثال كما هو في أول محاولة. قارن إعدادات الإصدار العادي بقيم المثال.

`C:\MP\artifacts\brand\Sample.props`

| XML | MirrorPulse | Sample Drive |
|---|---|---|
| المعرف الداخلي · `MirrorPulseEditionId` | `standard` | `sample-drive` |
| اسم النافذة · `MirrorPulseEditionName` | `MirrorPulse` | `Sample Drive` |
| الأمر بلا ‎.exe · `MirrorPulseEditionCommand` | `mp` | `sample-drive` |
| موفر المستكشف · `MirrorPulseEditionProviderId` | `d194eacd-c38c-49df-a238-49871f9c8d1b` | `7e2494ee-f27a-44cd-a564-15dc2eee476e` |
| اسم الناشر · `MirrorPulseEditionPublisherName` | `MirrorPulse Team` | `MirrorPulse Team` |
| مجلد الصور · `MirrorPulseEditionAssetsDirectory` | `src/MirrorPulse.App/Assets` | `EditionAssets` |
| التنقل المباشر · `MirrorPulseEditionDirectAdapter` | `false` | `false` |
| المحوّل المضمن · `MirrorPulseEditionDefaultAdapter` | `Local + WebDAV + SMB` | `0 → Local` |

اختر معرّفًا وأمرًا فريدين يبدأ كل منهما بحرف لاتيني صغير، واستخدم حروفًا صغيرة وأرقامًا وشرطات مفردة بين المجموعات بحد أقصى 48 محرفًا. أنشئ GUID مرة واحدة واحتفظ بالقيم الثلاث. أدخل اسم الناشر واستبدل الأيقونة. `[guid]::NewGuid()` · `EditionAssets\AppIcon.ico` · ⛔ `standard` / `mp`

## 4 · البناء دون تثبيت

```powershell
$profilePath = (Resolve-Path .\artifacts\brand\Sample.props).Path
$rid = 'win-arm64'
$output = Join-Path $PWD "artifacts\brand\$rid"
$brand = @("-p:MirrorPulseEditionProfile=$profilePath", "-p:ArtifactsPath=$output")
pwsh ./eng/restore-adapter-sdk.ps1
if ($LASTEXITCODE) { throw 'SDK restore' }
dotnet restore MirrorPulse.sln --locked-mode @brand
if ($LASTEXITCODE) { throw 'restore' }
$msi = ./eng/build-msi.ps1 -Architecture $rid.Substring(4) -Destination "$output/installer" -Version 1.0.1 -BuildProperties $brand -AcceptWix7
if (!(Test-Path $msi.FullName)) { throw 'MSI' }
"OK $($msi.FullName)"
```

تحقق من نجاح العملية في السطر الأخير. تبقى النتائج في مجلد العلامة. عند فشل الاستعادة افحص الشبكة وإصدار SDK. إذا فقدت أيقونة فأعد مجلد الصور كله. عند خطأ الهوية أعد الملف وغيّر حقلًا واحدًا في كل مرة. أبقِ فحوص التوقيع وقفل التبعيات مفعلة.

## 5 · تجربة الإصدارين

استخدم مشغّل Windows ARM64 مستضافًا ونظيفًا في مستودع موثوق مفعّل فيه Actions. افتح Actions ثم Installed edition coexistence ثم Run workflow. اختر الفرع المراجَع. شغّل أول مرة مع signed direct Local وحده ثم مرة ثانية مع standard first use وحده. اترك بقية الخيارات معطلة. يستخدم كل تشغيل المثال المحفوظ في المستودع دون تعديلاتك المحلية. يضيف الأول حزمة Local موقعة واحدة ويفعّل التنقل المباشر.

[Installed edition coexistence](https://github.com/mirrorpulse/MirrorPulse/actions/workflows/edition-coexistence.yml) · `verify_signed_direct_local` / `verify_standard_first_use`

تحقق من استقلال الأوامر والأيقونات والمجلدات. يجب أن تكون قيمة المؤشرين true. قارن الإصدارين بعد الترقية في الوضع المباشر وراجع المرحلة عند الفشل.

`edition-coexistence-arm64/edition-coexistence.json` · `verified` · `cleanedUp` · `directLocal.upgrade` · `standardUpgrade`

## 6 · MirrorPulse + Sample Drive

في البدء السريع اختر Local ومجلدًا مؤقتًا خارج الجذرين. احفظ تسمية فريدة وافتح المجلد في المستكشف. يظل المجلد الفرعي باسمه حتى في الوضع المباشر. أكمل المزامنة وحضّر لإلغاء التثبيت من الإعدادات وافحص الملفات المحلية. أزل الإصدار المطلوب وحده من إعدادات Windows ← التطبيقات ← التطبيقات المثبتة. تحقق من الاسم الآخر وملف الاختبار. استعد اللقطة إن فشل التنظيف.

![MirrorPulse](images/standard-welcome.png)

![MirrorPulse](images/standard-configuration.png)

![Sample Drive](images/custom-welcome.png)

![Sample Drive](images/custom-configuration.png)

[الدليل الهندسي](ar-SA-engineering.md) · [CLI](../cli.md)

## التحديثات والخصوصية

التحقق معطّل في المثال. لنسختك الخاصة أضف هذا السطر إلى `PropertyGroup` واستبدل `owner/repository` بمستودعك العام على GitHub. احذف السطر لتعطيل التحقق. لا تستخدم مستودع النسخة القياسية.

`<MirrorPulseReleaseRepository>owner/repository</MirrorPulseReleaseRepository>`
