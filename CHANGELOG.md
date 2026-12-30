# Changelog / سجل التغييرات

Single source of truth for the version number: the `VERSION` file.
Extension manifests, the installer and the README must match it
(checked in CI by `scripts/check-manifests.py`).

مصدر رقم الإصدار الوحيد هو ملف `VERSION`، ويجب أن تطابقه مانيفستات
الإضافة والمثبّت والـREADME (يُفحص ذلك في CI).

## 2.51.7 — 2026-12-30

- Repository, documentation and CI hardening: one version number
  (`VERSION`), manifest/file consistency checks in CI, Windows build in
  CI with a published SHA-256 hash of the built exe, `build.bat` fails
  clearly when the icon is missing and writes a SHA-256 checksum file,
  bilingual README, `PRIVACY.md`, `THIRD_PARTY_NOTICES.md`, issue
  templates, corrected install guide.
- Installer safety: uninstall only deletes a folder carrying the
  install ownership marker, quoted `UninstallString`, warning when the
  program is running during install/uninstall, compile-time checks for
  essential files.
- Extension media list: reads all page media (video/image/audio) from
  the page and the network, deduplicated, with thumbnail (the video's
  own picture), quality/codec/size/duration when known, MP4/MP3
  download through the program, more formats, clear list, grab all
  links and video previews — in the program's navy/gold identity,
  Arabic RTL and English.
- WhatsApp: chat video/audio/voice records/documents and statuses
  download through the program (complete streamed files, exact item),
  documents keep their name/extension and are not downloaded by the
  browser instead.
- Capture choice and site exclusions persist across updates; a
  captured download is only removed from the browser after the
  program accepts it.
- قائمة وسائط الصفحة في الإضافة، وتنزيل WhatsApp كاملًا بالبرنامج
  (شات وستوريات وريكوردات ومستندات)، وحفظ اختيار الالتقاط
  واستثناءات المواقع عبر التحديثات.

## 2.51.6

- Fix Queues & scheduling logical-parent error.

## 2.51.5

- Middle-mouse autoscroll, Delete all, browser detection prompt.

## 2.51.4

- Firefox downloads fixed (moz-extension origin, YouTube link routing).

## 2.51.1

- GitHub release-link downloads fixed; all-Light Setup (no black pages).

## 2.51.0

- Complete program with all bundled tools; Windows 11 style Setup.
