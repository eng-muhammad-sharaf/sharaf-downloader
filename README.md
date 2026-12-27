# Sharaf Downloader

An original download manager for Windows 11 with a pharaonic navy/gold identity,
a full **Arabic (fusha) / English** interface, and dark + light modes.

## Features

- Segmented direct downloads with pause/resume, queues, scheduling, speed limits
- Media downloads from any site: **Video = MP4 with picture+sound, Audio = MP3 audio-only**,
  quality choice (nearest available), subtitles/thumbnail/metadata embedding
- Browser extension (Chrome/Brave/Edge, Firefox variant): exactly one hover gold «ش» mark
  per element — Audio / Video / Image — downloading the exact item clicked
  (posts, reels, stories, statuses, files)
- Telegram via TDLib: public/private `t.me` links, message media and files,
  exact open Story Video/Audio/Image at original quality
- Re-downloads always fetch fresh as `(2)`, `(3)`, …; temp work stays out of Downloads
- Single instance, close-to-tray, hidden tray startup, brief completion toasts
- Secrets (Telegram session, cookies, link key) are DPAPI-stored on the user's machine
  and are never part of this repository

## Build

Run `build.bat` (uses the C# compiler built into Windows; nothing to install).
Source is in `src/`, artwork in `assets/`, strings in `translations.json` /
`arabic_strings.json`.

## Browser extension

Load `browser-extension/` unpacked via Developer mode
(`chrome://extensions`, `brave://extensions`, `edge://extensions`),
then paste the link key from the app's **Settings → Browser** into the extension popup.
Firefox variant: `browser-extension-firefox/`.

## Telegram

Connect inside the app: get your own `api_id` / `api_hash` from
[my.telegram.org](https://my.telegram.org) and enter them only in the program's
Telegram login window. Then download by the «ش» mark in Telegram Web or by
pasting a `t.me` link.

## Third-party tools

Bundled in `program/tools/` and kept current by the in-app tool updater, each
under its own license: yt-dlp (Unlicense), FFmpeg/ffprobe (LGPL/GPL), Deno (MIT),
gallery-dl (GPL-2.0), aria2 (GPL-2.0), AtomicParsley (GPL-2.0),
Streamlink (BSD-2-Clause), TDLib (Boost-1.0).

## License

License choice is pending with the project owner — no license is granted yet.

## Complete program (`program/`)

`program/` is the complete ready-to-run program exactly as used on the
author's device: `SharafDownloader.exe`, assets, browser extension 2.51.0
(Chrome/Brave/Edge + Firefox), and all bundled tools (yt-dlp, gallery-dl,
aria2c, AtomicParsley, deno, TDLib, streamlink).

Three tool binaries exceed GitHub's 100 MiB per-file repository limit and are
published as **Release assets** instead: `ffmpeg.exe`, `ffprobe.exe`, and
streamlink's `ffmpeg/ffmpeg.exe`. Download them from the latest Release and
place them at `program/tools/`, `program/tools/`, and
`program/tools/streamlink/ffmpeg/` respectively.

## Setup (installer)

The clean Windows 11 style installer — English, Light, pharaonic identity,
step-tab pages (Welcome → Location → Install → Finish) — is published as a
**Release asset**: `SharafDownloader-Setup-2.51.0-win11.exe`. It installs the
complete program with all tools and the browser extension into
`%LocalAppData%\Programs\Sharaf Downloader`, with Desktop/Start-menu
shortcuts and an uninstaller, and contains no personal data, sessions, or
cookies. Installer source: `installer/setup.nsi` (NSIS 3.x) with page
artwork in `installer/installer-ui/`.
