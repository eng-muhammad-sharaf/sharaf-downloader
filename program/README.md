# Sharaf Downloader — مدير التنزيلات (v2.1)

برنامج أصلي لإدارة التنزيلات على ويندوز 11، بواجهة **عربي / English** (تبديل فوري RTL/LTR من الإعدادات) ووضع ليلي ونهاري، من غير أي نسخ من اسم أو كود أو أيقونات أو شكل Internet Download Manager.

An original download manager for Windows 11 with a full **Arabic / English** interface (instant RTL/LTR switching in Settings), dark and light modes, and no copying of Internet Download Manager's name, code, icons or interface.

---

## التشغيل / Run

- دبل كليك على **`SharafDownloader.exe`** أو **`تشغيل_Sharaf.bat`**.
- Double-click **`SharafDownloader.exe`** or **`تشغيل_Sharaf.bat`**.
- إعادة البناء من الكود: شغّل **`build.bat`** (بيستخدم مترجم C# المدمج في ويندوز، من غير تثبيت أي حاجة).
- Rebuild from source: run **`build.bat`** (uses the C# compiler built into Windows; nothing to install).

الحالة والسجل في `%LocalAppData%\SharafDownloader\state.json`. لو كنت بتستخدم النسخة القديمة (Masar)، الحالة بتتنقل تلقائيًا من `%LocalAppData%\Masar\state.json` من غير حذف أو تعديل الأصل.

State and history live in `%LocalAppData%\SharafDownloader\state.json`. If you used the old version (Masar), state is copied automatically from `%LocalAppData%\Masar\state.json` without deleting or modifying the original.

## المميزات / Features

- **تنزيل مقسم ديناميكي ذكي** 1–16 اتصال مع إعادة توزيع الأجزاء البطيئة، وبديل اتصال واحد لو السيرفر مش بيدعم `Range`.
  **Smart dynamic segmented downloading**, 1–16 connections with slow-part redistribution, single-connection fallback when the server has no `Range` support.
- **إيقاف مؤقت واستكمال** حتى بعد قفل البرنامج، واستئناف من رابط جديد لو الرابط انتهى.
  **Pause and resume** even after closing the app, and resume from a fresh URL when a link expires.
- **إعادة محاولة تلقائية ذكية** مع احترام `Retry-After`، ومحدد سرعة كلي.
  **Smart automatic retries** honoring `Retry-After`, plus a global speed limiter.
- **قوائم انتظار متعددة وجدولة وأولويات**، وإجراء اختياري بعد اكتمال قائمة (نوم/إيقاف تشغيل مع عدّاد إلغاء 60 ثانية).
  **Multiple queues, scheduling and priorities**, with an optional post-queue action (sleep/shutdown with a 60-second cancel countdown).
- **تنزيلات جماعية واستيراد روابط**، تصنيفات ومجلدات تلقائية، كشف تكرار، بحث وفرز وفلترة، مراقبة حافظة اختيارية.
  **Batch downloads and link import**, automatic categories/folders, duplicate detection, search/sort/filter, optional clipboard monitoring.
- **أمان:** كلمات السر والتوكينات والـ Headers مشفرة بـ Windows DPAPI، دعم بروكسي ومصادقة، تحقق SHA-256، فحص Windows Defender اختياري من غير حذف تلقائي، ومفيش أي حذف لملفاتك أبدًا.
  **Security:** passwords, tokens and headers encrypted with Windows DPAPI, proxy and auth support, SHA-256 verification, optional Windows Defender scan with no automatic deletion, and your files are never deleted.
- **واجهة عربي/English**، وضع ليلي، أيقونة System Tray وإشعارات، اختصارات: `Ctrl+N` تنزيل جديد، `Ctrl+B` استيراد جماعي، `Ctrl+F` بحث، `Ctrl+D` ليلي/نهاري، `Ctrl+,` الإعدادات.
  **Arabic/English UI**, dark mode, System Tray icon and notifications, shortcuts: `Ctrl+N` new download, `Ctrl+B` batch import, `Ctrl+F` search, `Ctrl+D` dark/light, `Ctrl+,` settings.

## إضافة المتصفح / Browser extension

الإضافة في فولدر **`browser-extension`** وتشتغل على **Brave وChrome وEdge**.

The extension is in the **`browser-extension`** folder and works on **Brave, Chrome and Edge**.

### التثبيت / Install

1. افتح البرنامج، ومن **الإعدادات ← المتصفح** اتأكد إن الربط مفعّل وانسخ **مفتاح الربط**.
   Open the app, and in **Settings → Browser** make sure the link is enabled and copy the **link key**.
2. في المتصفح افتح صفحة الإضافات: Brave ‏`brave://extensions` — Chrome ‏`chrome://extensions` — Edge ‏`edge://extensions`.
   In the browser open the extensions page: Brave `brave://extensions`, Chrome `chrome://extensions`, Edge `edge://extensions`.
3. فعّل **Developer mode / وضع المطوّر**، وبعدين **Load unpacked / تحميل غير مضغوطة** واختار فولدر `browser-extension`.
   Enable **Developer mode**, then **Load unpacked** and choose the `browser-extension` folder.
4. افتح الإضافة من شريط الأدوات، الصق مفتاح الربط، واضغط **حفظ واختبار الربط** لحد ما يظهر «متصل بالبرنامج ✓».
   Open the extension from the toolbar, paste the link key, and press **Save and test link** until it shows “Connected to the app ✓”.

### الاستخدام / Use

- **كليك يمين** على أي رابط أو صورة أو فيديو أو صوت ← **تنزيل بـ Sharaf Downloader**.
  **Right-click** any link, image, video or audio → **Download with Sharaf Downloader**.
- من نافذة الإضافة تقدر تلصق رابط وتنزّله، وتفعّل **التقاط تنزيلات المتصفح** عشان أي تنزيل يتحول للبرنامج تلقائيًا.
  From the popup you can paste a URL to download, and enable **capture browser downloads** so every download goes to the app automatically.
- خلي البرنامج مفتوح وانت بتستخدم الإضافة. الربط على جهازك بس (`127.0.0.1`) وبمفتاح سري، فمفيش موقع يقدر يبعت أوامر للبرنامج.
  Keep the app open while using the extension. The link is local-only (`127.0.0.1`) with a secret key, so no website can command the app.

## الحدود الحالية / Current limits

- السيرفرات اللي مش بتدعم `Range` مش ممكن استكمالها تقنيًا؛ عند الاستكمال بتبدأ من الأول بأمان.
  Servers without `Range` support cannot technically resume; resuming safely restarts from the beginning.
- مفيش Torrent ولا التقاط فيديو من صفحات البث ولا FTP في النسخة دي.
  No Torrent, streaming-video capture, or FTP in this version.
- الإضافة بتتثبت يدويًا بوضع المطوّر (مش من متجر الإضافات).
  The extension installs manually via Developer mode (not from an extension store).

## YouTube / يوتيوب
- الصق لينك يوتيوب في «تنزيل جديد»: لو اسم الملف آخره `.m4a` أو `.mp3` ينزّل صوت بس، ولو من غير اسم أو آخره `.mp4` ينزّل فيديو. يحتاج `tools\yt-dlp.exe` جنب البرنامج.
- Paste a YouTube link in "New download": a file name ending in `.m4a`/`.mp3` downloads audio only; no name or `.mp4` downloads video. Requires `tools\yt-dlp.exe` next to the program.
