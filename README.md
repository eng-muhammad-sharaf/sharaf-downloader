# Sharaf Downloader

![Sharaf Downloader icon](assets/icon-256.png)

An original download manager for Windows 11 with a pharaonic navy/gold
identity, a full **Arabic (fusha) / English** interface, and dark + light
modes.

مدير تنزيلات أصلي لويندوز 11 بهوية فرعونية كحلي/ذهبي، وواجهة كاملة
**بالعربية الفصحى والإنجليزية**، ووضعين داكن وفاتح.

Current development version: **2.51.7** (see [`VERSION`](VERSION) and
[`CHANGELOG.md`](CHANGELOG.md)). This version is in development and has
not been published as a Release yet; the latest published Release may
carry an older number.

إصدار التطوير الحالي: **2.51.7** (انظر [`VERSION`](VERSION) و
[`CHANGELOG.md`](CHANGELOG.md)). هذا الإصدار قيد التطوير ولم يُنشر
كـRelease بعد، وقد يحمل أحدث Release منشور رقمًا أقدم.

## Features / المزايا

- Segmented direct downloads with pause/resume, queues, scheduling, speed
  limits.
- Media downloads: **Video = MP4 with picture+sound, Audio = MP3
  audio-only**, quality choice (nearest available),
  subtitles/thumbnail/metadata embedding.
- Browser extension (Chrome/Brave/Edge, Firefox variant): exactly one
  hover gold «ش» mark per element — Audio / Video / Image — downloading
  the exact item clicked (posts, reels, stories, statuses, files).
- Telegram via TDLib: public/private `t.me` links, message media and
  files, exact open Story Video/Audio/Image at original quality.
- Re-downloads always fetch fresh as `(2)`, `(3)`, …; temp work stays
  out of Downloads.
- Single instance, close-to-tray, hidden tray startup, brief completion
  toasts.
- Secrets (Telegram session, cookies, link key) are DPAPI-stored on the
  user's machine and are never part of this repository.

## Install / التثبيت

Download the Setup from the project's Releases page. Its file name looks
like `SharafDownloader-Setup-<version>-win11-light.exe` (for this
development version: `SharafDownloader-Setup-2.51.7-win11-light.exe`,
not yet published). It installs into
`%LocalAppData%\Programs\Sharaf Downloader` with Desktop/Start-menu
shortcuts and an uninstaller, and contains no personal data, sessions,
or cookies. On the final page, tick **Run Sharaf Downloader** if you
want it to start immediately; otherwise start it from its shortcut.
Closing the window hides it in the tray; quit fully from the tray icon.

Verify your download: each Release should list the SHA-256 hash of every
asset. Compare it with `certutil -hashfile <file> SHA256` before running.

نزّل ملف الـSetup من صفحة Releases؛ اسمه على شكل
`SharafDownloader-Setup-<version>-win11-light.exe` (لهذا الإصدار:
`SharafDownloader-Setup-2.51.7-win11-light.exe`، غير منشور بعد).
يثبّت في `%LocalAppData%\Programs\Sharaf Downloader` مع اختصارات سطح
المكتب وقائمة Start وبرنامج إلغاء تثبيت، ولا يحتوي أي بيانات شخصية أو
جلسات أو كوكيز. في الصفحة الأخيرة فعّل **Run Sharaf Downloader** إن
أردت تشغيله فورًا، وإلا شغّله من اختصاره. إغلاق النافذة يخفيه جنب
الساعة، والخروج الكامل من أيقونة الساعة. تحقّق من بصمة SHA-256
المنشورة مع كل ملف في الـRelease قبل التشغيل:
`certutil -hashfile <file> SHA256`.

Full illustrated steps (Arabic): [`docs/guide.html`](docs/guide.html).

## Browser extension / إضافة المتصفح

Chrome/Brave/Edge: load `browser-extension/` unpacked via Developer mode
(`chrome://extensions`, `brave://extensions`, `edge://extensions`),
then paste the link key from the app's **Settings → Browser** into the
extension popup and save/test the link. After any extension update,
press Reload on the extensions page and refresh the site page.

Firefox: use `browser-extension-firefox/` via `about:debugging` →
**Load Temporary Add-on**. ⚠️ Until a Mozilla-signed package is
published, this Firefox install is **temporary: Firefox removes it when
the browser restarts**, and you must load it again after each restart.

Chrome/Brave/Edge: حمّل مجلد `browser-extension/` غير مضغوط بوضع
المطوّر، ثم الصق مفتاح الربط من **Settings → Browser** في البرنامج داخل
نافذة الإضافة واحفظ واختبر الربط. بعد أي تحديث للإضافة اعمل Reload من
صفحة الإضافات وحدّث صفحة الموقع. أما Firefox فمن
`browser-extension-firefox/` عبر `about:debugging` ثم **Load Temporary
Add-on**، و⚠️ هذا التثبيت **مؤقت: يحذفه Firefox عند إعادة تشغيل
المتصفح** ويلزم تحميله من جديد، حتى تُنشر نسخة موقّعة من Mozilla.

## Telegram

Connect inside the app: get your own `api_id` / `api_hash` from
[my.telegram.org](https://my.telegram.org) and enter them **only** in
the program's Telegram login window — never send them to anyone. Then
download by the «ش» mark in Telegram Web or by pasting a `t.me` link.
Each user logs in with their own account; the session stays on their
machine.

اربط من داخل البرنامج: احصل على `api_id` / `api_hash` الخاصين بك من
[my.telegram.org](https://my.telegram.org) واكتبهما **فقط** في نافذة
دخول Telegram بالبرنامج، ولا ترسلهما لأي شخص. بعدها نزّل بعلامة «ش»
في Telegram Web أو بلصق رابط `t.me`. كل مستخدم يسجّل بحسابه هو،
والجلسة تبقى على جهازه.

## Privacy / الخصوصية

Everything runs locally; no analytics or tracking. See
[`PRIVACY.md`](PRIVACY.md).

كل شيء يعمل محليًا؛ لا تحليلات ولا تتبع. انظر [`PRIVACY.md`](PRIVACY.md).

## Honest limits / حدود صريحة

- Windows only (Windows 11 target); no macOS/Linux build.
- The program and Setup are **not code-signed** (no signing certificate
  has been bought), so Windows SmartScreen may warn on first run. Only
  run files whose SHA-256 matches the published Release hash.
- The Firefox extension is a temporary add-on until Mozilla signing is
  published (see above); Chrome-family installs are unpacked/developer
  installs, not Web Store installs.
- It downloads only content your own accounts can already see. It does
  not bypass DRM, paywalls, login protection, or captchas, and some
  sites will still block or break downloads when they change.
- Quality choice picks the nearest available quality; a source without
  audio cannot yield real audio.

- ويندوز فقط (هدف Windows 11)؛ لا نسخة macOS/Linux.
- البرنامج والـSetup **غير موقّعين رقميًا** (لم تُشترَ شهادة توقيع)،
  فقد يحذّر SmartScreen عند أول تشغيل. لا تشغّل إلا ملفًا تطابق بصمته
  SHA-256 البصمة المنشورة في الـRelease.
- إضافة Firefox مؤقتة حتى يُنشر توقيع Mozilla، وتثبيت عائلة Chrome
  بوضع المطوّر لا من متجر الويب.
- ينزّل فقط ما تستطيع حساباتك رؤيته أصلًا؛ لا يكسر DRM أو محتوى
  مدفوعًا أو حماية دخول أو كابتشا، وبعض المواقع قد تحجب التنزيل أو
  تكسره عند تغييرها.
- اختيار الجودة يأخذ أقرب جودة متاحة؛ والمصدر بلا صوت لا يعطي صوتًا
  حقيقيًا.

## Build from source / البناء من المصدر

Run `build.bat` on Windows (uses the C# compiler built into Windows;
nothing to install). It fails clearly if `assets\sharaf-downloader.ico`
is missing, and writes `SharafDownloader.exe.sha256` next to the built
exe. Source is in `src/`, artwork in `assets/`, strings in
`translations.json` / `arabic_strings.json`. CI
(`.github/workflows/ci.yml`) checks the extension manifests and version
consistency, syntax-checks the extension JavaScript, builds on
`windows-latest`, and prints the exe SHA-256 in the job summary.
Installer source: `installer/setup.nsi` (NSIS 3.x).

شغّل `build.bat` على ويندوز (يستخدم مترجم C# المدمج؛ لا شيء يُثبّت).
يفشل بوضوح إن غابت الأيقونة، ويكتب بصمة SHA-256 بجوار الملف المبني.
الـCI يفحص المانيفستات واتساق الإصدار وصياغة JavaScript ويبني على
`windows-latest` وينشر بصمة الـexe في ملخص المهمة.

## Complete program (`program/`) / البرنامج الكامل

`program/` is the complete ready-to-run program exactly as used on the
author's device: `SharafDownloader.exe`, assets, the browser extension
(Chrome/Brave/Edge + Firefox, same version as `VERSION`), and all
bundled tools (yt-dlp, gallery-dl, aria2c, AtomicParsley, deno, TDLib,
streamlink). Three tool binaries exceed GitHub's 100 MiB per-file
repository limit and are published as **Release assets** instead:
`ffmpeg.exe`, `ffprobe.exe`, and streamlink's `ffmpeg/ffmpeg.exe`.
Download them from the latest Release and place them at
`program/tools/`, `program/tools/`, and
`program/tools/streamlink/ffmpeg/` respectively.

## Third-party tools / أدوات الطرف الثالث

Bundled in `program/tools/` and kept current by the in-app tool
updater, each under its own license: yt-dlp (Unlicense), FFmpeg/ffprobe
(LGPL/GPL, build-dependent), Deno (MIT), gallery-dl (GPL-2.0), aria2
(GPL-2.0), AtomicParsley (GPL-2.0), Streamlink (BSD-2-Clause), TDLib
(Boost-1.0). Sources and redistribution obligations:
[`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).

## License / الترخيص

**No license is granted yet.** The license choice for Sharaf
Downloader's own code is still pending with the project owner; until a
`LICENSE` file is added, all rights are reserved and no permission to
copy, modify, or redistribute the project's own code is granted.
Third-party tools remain under their own licenses (see
[`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)).

**لم يُمنح أي ترخيص بعد.** اختيار ترخيص كود Sharaf Downloader نفسه ما
زال بانتظار قرار المالك؛ وحتى يُضاف ملف `LICENSE` فكل الحقوق محفوظة
ولا إذن بنسخ كود المشروع أو تعديله أو إعادة توزيعه. أدوات الطرف
الثالث باقية تحت تراخيصها الخاصة.
