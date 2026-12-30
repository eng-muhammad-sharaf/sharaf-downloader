# Third-party notices / إشعارات الطرف الثالث

Sharaf Downloader bundles or downloads the following third-party tools.
Each remains under its own license. This file does **not** grant any
license to Sharaf Downloader itself: the project's own license has not
been chosen yet and remains the owner's decision — until a `LICENSE`
file is added, no license to the project's own code is granted.

يضمّن Sharaf Downloader أو ينزّل الأدوات التالية، وكل أداة باقية تحت
ترخيصها الخاص. هذا الملف لا يمنح أي ترخيص لبرنامج Sharaf Downloader
نفسه: ترخيص المشروع لم يُختر بعد وهو قرار المالك، وحتى يُضاف ملف
`LICENSE` فلا ترخيص ممنوحًا لكود المشروع.

| Tool | License | Source |
| --- | --- | --- |
| yt-dlp | Unlicense | https://github.com/yt-dlp/yt-dlp |
| FFmpeg / ffprobe | LGPL-2.1-or-later / GPL (build-dependent) | https://ffmpeg.org |
| Deno | MIT | https://deno.com |
| gallery-dl | GPL-2.0 | https://github.com/mikf/gallery-dl |
| aria2 | GPL-2.0 | https://aria2.github.io |
| AtomicParsley | GPL-2.0 | https://github.com/wez/atomicparsley |
| Streamlink | BSD-2-Clause | https://streamlink.github.io |
| TDLib | Boost Software License 1.0 | https://core.telegram.org/tdlib |

## Redistribution obligations / التزامات إعادة التوزيع

- **GPL-licensed binaries** (gallery-dl, aria2, AtomicParsley, and any
  GPL build of FFmpeg): distributing them triggers the GPL's
  source-availability obligations. With each release that ships these
  binaries, keep the corresponding source code available, or include a
  valid written offer for it, exactly as the applicable GPL version
  requires; preserve copyright and license notices; do not add further
  restrictions on recipients' GPL rights.
- **LGPL FFmpeg builds** (if the shipped build is LGPL rather than GPL):
  keep the LGPL notices and source availability for the FFmpeg parts,
  and allow relinking/replacement as the LGPL requires. Which of LGPL
  or GPL applies depends on how the shipped FFmpeg build was configured
  — record the exact build and its license with each release.
- **MIT (Deno), BSD-2-Clause (Streamlink), Boost-1.0 (TDLib),
  Unlicense (yt-dlp)**: keep each tool's copyright/license text next to
  its binary (e.g. in `program/tools/`) and reproduce the notices in
  any redistribution, as each license requires.
- Keep every tool's license text beside its binary, and list the exact
  tool versions shipped in each release so the corresponding sources
  can be identified.
- These obligations concern the third-party tools only. They do not
  choose or imply a license for Sharaf Downloader's own code.

ملخص عربي: توزيع ملفات GPL الثنائية (gallery-dl وaria2 وAtomicParsley
وأي بناء GPL من FFmpeg) يفرض إتاحة الكود المصدري المقابل أو عرضًا
مكتوبًا صالحًا مع كل إصدار، مع الحفاظ على إشعارات الحقوق والترخيص.
وبناء LGPL من FFmpeg يفرض إشعاراته وإتاحة مصدره وإمكان الاستبدال،
ويعتمد ذلك على إعدادات البناء الموزّع فعلًا فيجب توثيقه مع كل إصدار.
أما أدوات MIT وBSD وBoost وUnlicense فيجب إبقاء نص ترخيص كل منها بجوار
ملفها الثنائي. كل ذلك يخص أدوات الطرف الثالث فقط ولا يختار ترخيصًا
لكود Sharaf Downloader نفسه.
