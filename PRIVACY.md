# Privacy policy / سياسة الخصوصية

Sharaf Downloader and its browser extension run locally on your computer.

- No analytics, no tracking, no data is sent to the developer.
- The extension talks only to the local app on `127.0.0.1` using a pairing
  (link) key you paste yourself. Do not share that key.
- For known media sites, the extension may pass your own signed-in session
  cookies to the local app so a download you started can complete; they are
  stored encrypted (Windows DPAPI) on your machine and never leave it.
  Treat cookies like passwords: anyone holding them may act as your
  signed-in session.
- Telegram login data (`api_id` / `api_hash`, session), cookies and the
  pairing key are stored locally (DPAPI) and are never included in the
  repository or the installer. Never send your `api_hash` or login code
  to anyone; enter them only inside the program.
- Downloads go to the folder you choose; temporary files stay in
  `%LocalAppData%\SharafDownloader\temp`.
- The program downloads only content your own accounts can already see.
  It does not bypass DRM, paywalls, or login protection.
- Bug reports: never attach `state.json`, cookies, session files, the
  pairing key, or Telegram credentials. Redact signed download URLs
  before pasting logs.

يعمل Sharaf Downloader وإضافة المتصفح محليًا على جهازك فقط:

- لا تحليلات ولا تتبع ولا بيانات تُرسل للمطوّر.
- تتواصل الإضافة مع البرنامج المحلي على `127.0.0.1` فقط، بمفتاح ربط
  تلصقه بنفسك، فلا تشاركه مع أحد.
- قد تمرّر الإضافة كوكيز جلستك لمواقع وسائط معروفة إلى البرنامج المحلي
  لإتمام تنزيل بدأته أنت؛ تُحفظ مشفّرة (DPAPI) على جهازك ولا تغادره.
  عامل الكوكيز معاملة كلمات السر.
- بيانات Telegram (`api_id` / `api_hash` والجلسة) والكوكيز ومفتاح الربط
  محلية فقط، ولا تدخل المستودع أو المثبّت. لا ترسل `api_hash` أو كود
  الدخول لأي شخص؛ اكتبهما داخل البرنامج فقط.
- التنزيلات تذهب للمجلد الذي تختاره، والملفات المؤقتة في
  `%LocalAppData%\SharafDownloader\temp`.
- البرنامج ينزّل فقط ما تستطيع حساباتك رؤيته أصلًا، ولا يكسر حماية DRM
  أو محتوى مدفوعًا أو حماية تسجيل الدخول.
- في بلاغات الأعطال: لا ترفق أبدًا `state.json` أو كوكيز أو ملفات جلسة
  أو مفتاح الربط أو بيانات Telegram، واحذف روابط التنزيل الموقّعة من
  السجلات قبل لصقها.
