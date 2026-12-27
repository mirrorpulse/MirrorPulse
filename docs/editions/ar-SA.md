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

## 2 · .NET SDK + MSIX

ثبّت ذلك الإصدار لنظام Windows ARM64 وثبّت Windows SDK بأدوات حزم MSIX وحزمة تطوير تطبيقات Windows من Visual Studio Installer. أعد فتح PowerShell 7 وتحقق من تطابق الإصدارات. تنشئ الأوامر نسخة للعمل وتنسخ كل الصور.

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
| هوية MSIX · `MirrorPulseEditionPackageName` | `0B72358D-6DC9-479D-8C28-F0232B42A0B3` | `MirrorPulse.SampleDrive` |
| موضوع الشهادة · `MirrorPulseEditionPublisher` | `CN=AppPublisher` | `CN=AppPublisher` |
| اسم الناشر · `MirrorPulseEditionPublisherName` | `AppPublisher` | `MirrorPulse Team` |
| مجلد الصور · `MirrorPulseEditionAssetsDirectory` | `src/MirrorPulse.App/Assets` | `EditionAssets` |
| التنقل المباشر · `MirrorPulseEditionDirectAdapter` | `false` | `false` |
| إصدار الحزمة · `MirrorPulseEditionPackageVersion` | `1.0.0.0` | `1.0.0.0 → 1.0.1.0` |
| المحوّل المضمن · `MirrorPulseEditionDefaultAdapter` | `Local + WebDAV + SMB` | `0 → Local` |

لعلامتك اختر معرفات وأمرًا وناشرًا خاصًا بك. أنشئ معرف الموفر مرة واحدة باستخدام `[guid]::NewGuid()` واحتفظ به عند التحديث. يستخدم المثال ناشرًا تجريبيًا. استبدل الصور التسع مع الحفاظ على الأسماء والتنسيقات والأبعاد. احفظ نسخة من الملف الأصلي.  ابدأ المعرف بحرف لاتيني صغير واستخدم حروفًا صغيرة وأرقامًا تفصل بين مجموعاتها شرطة واحدة بحد أقصى 48 محرفًا. تجنب القيمتين المحجوزتين `standard` و`mp`. يتكون اسم الحزمة من 3 إلى 50 حرفًا من ASCII أو أرقام أو نقاط أو شرطات. طابق Publisher مع موضوع الشهادة. الصفان الأخيران اختياريان. ضع الإصدار في PropertyGroup والمحوّل في ItemGroup وفق الدليل الهندسي. تتطلب الحزمة الثانية التنقل العادي. مرّر لأسفل لحفظ النموذج.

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
dotnet build src/MirrorPulse.App/MirrorPulse.App.csproj -c Release -r $rid --no-restore @brand
if ($LASTEXITCODE) { throw 'build' }
"OK $output"
```

تحقق من نجاح العملية في السطر الأخير. تبقى النتائج في مجلد العلامة. عند فشل الاستعادة افحص الشبكة وإصدار SDK. إذا فقدت أيقونة فأعد مجلد الصور كله. عند خطأ الهوية أعد الملف وغيّر حقلًا واحدًا في كل مرة. أبقِ فحوص التوقيع وقفل التبعيات مفعلة.

## 5 · تجربة الإصدارين

استخدم مشغّل Windows ARM64 مستضافًا ونظيفًا في مستودع موثوق مفعّل فيه Actions. افتح Actions ثم Installed edition coexistence ثم Run workflow. اختر الفرع المراجَع. شغّل أول مرة مع signed direct Local وحده ثم مرة ثانية مع standard first use وحده. اترك بقية الخيارات معطلة. يستخدم كل تشغيل المثال المحفوظ في المستودع دون تعديلاتك المحلية. يضيف الأول حزمة Local موقعة واحدة ويفعّل التنقل المباشر.

[Installed edition coexistence](https://github.com/mirrorpulse/MirrorPulse/actions/workflows/edition-coexistence.yml) · `verify_signed_direct_local` / `verify_standard_first_use`

ينشئ المشغّل شهادة مؤقتة لتوقيع التعليمات البرمجية باسم CN=AppPublisher ويثق بها على جهاز الاختبار ويبني حزمتَي MSIX ويثبتهما ويتحقق من استقلال الأسماء المستعارة والأيقونات والجذور. يحدّث الاختبار الأول الإصدارين ويزيل العادي ثم يعيد تثبيته مع فحص النشر المخصص. تزيل عملية التنظيف الحزم والشهادة. نزّل الملف المذكور وتأكد من أن كلا المؤشرين true وقارن الإصدارات. عند الفشل راجع phase وأصلح السبب ثم أعد التجربة على جهاز نظيف.

`edition-coexistence-arm64/edition-coexistence.json` · `verified` · `cleanedUp` · `directLocal.upgrade` · `standardUpgrade`

## 6 · MirrorPulse + Sample Drive

في البدء السريع اختر Local ومجلدًا مؤقتًا خارج الجذرين. احفظ تسمية فريدة وافتح المجلد في المستكشف. يظل المجلد الفرعي باسمه حتى في الوضع المباشر. أكمل المزامنة وحضّر لإلغاء التثبيت من الإعدادات وافحص الملفات المحلية. أزل الإصدار المطلوب وحده من إعدادات Windows ← التطبيقات ← التطبيقات المثبتة. تحقق من الاسم الآخر وملف الاختبار. استعد اللقطة إن فشل التنظيف.

![MirrorPulse](images/standard-welcome.png)

![MirrorPulse](images/standard-configuration.png)

![Sample Drive](images/custom-welcome.png)

![Sample Drive](images/custom-configuration.png)

[الدليل الهندسي](ar-SA-engineering.md) · [CLI](../cli.md)
