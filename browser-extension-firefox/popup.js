// Sharaf Downloader extension popup — Arabic / English.
const DEFAULTS = { port: 47832, token: "", captureDownloads: true, lang: "ar" };
let lang = "ar";

const STRINGS = {
  ar: {
    dir: "rtl", langBtn: "EN",
    urlLabel: "رابط للتنزيل:", addBtn: "نزّل",
    captureLabel: "التقط تنزيلات المتصفح وحوّلها للبرنامج تلقائيًا",
    settingsTitle: "إعدادات الربط",
    tokenLabel: "مفتاح الربط (من إعدادات البرنامج ← المتصفح):",
    portLabel: "المنفذ (Port):",
    saveBtn: "حفظ واختبار الربط",
    helpText: "خلي برنامج Sharaf Downloader مفتوح وانت بتستخدم الإضافة. كليك يمين على أي رابط أو صورة أو فيديو واختار «تنزيل بـ Sharaf Downloader».",
    checking: "جاري فحص الربط…",
    connected: "متصل بالبرنامج ✓",
    noToken: "لسه مفيش مفتاح ربط — الصقه تحت واحفظ.",
    unreachable: "البرنامج مش شغال أو الربط مقفول.",
    unauthorized: "مفتاح الربط غلط.",
    saved: "اتحفظ ✓",
    added: "اتضاف للبرنامج ✓",
    addFailed: "معرفناش نبعت الرابط. اتأكد إن البرنامج مفتوح والمفتاح صح.",
    badUrl: "اكتب رابط صحيح يبدأ بـ http:// أو https://"
  },
  en: {
    dir: "ltr", langBtn: "عربي",
    urlLabel: "URL to download:", addBtn: "Download",
    captureLabel: "Capture browser downloads and send them to the app automatically",
    settingsTitle: "Link settings",
    tokenLabel: "Link key (from the app Settings → Browser):",
    portLabel: "Port:",
    saveBtn: "Save and test link",
    helpText: "Keep Sharaf Downloader open while using the extension. Right-click any link, image or video and choose “Download with Sharaf Downloader”.",
    checking: "Checking link…",
    connected: "Connected to the app ✓",
    noToken: "No link key yet — paste it below and save.",
    unreachable: "The app is not running or the link is off.",
    unauthorized: "Wrong link key.",
    saved: "Saved ✓",
    added: "Added to the app ✓",
    addFailed: "Could not send the link. Make sure the app is open and the key is correct.",
    badUrl: "Enter a valid URL starting with http:// or https://"
  }
};

function applyLang() {
  const s = STRINGS[lang];
  document.documentElement.lang = lang;
  document.documentElement.dir = s.dir;
  document.getElementById("langBtn").textContent = s.langBtn;
  document.getElementById("urlLabel").textContent = s.urlLabel;
  document.getElementById("addBtn").textContent = s.addBtn;
  document.getElementById("captureLabel").textContent = s.captureLabel;
  document.getElementById("settingsTitle").textContent = s.settingsTitle;
  document.getElementById("tokenLabel").textContent = s.tokenLabel;
  document.getElementById("portLabel").textContent = s.portLabel;
  document.getElementById("saveBtn").textContent = s.saveBtn;
  document.getElementById("helpText").textContent = s.helpText;
}

async function checkStatus() {
  const s = STRINGS[lang];
  const el = document.getElementById("status");
  el.textContent = s.checking;
  el.className = "status";
  const r = await chrome.runtime.sendMessage({ type: "sharaf-status" });
  if (r && r.ok) {
    el.textContent = s.connected;
    el.className = "status ok";
  } else {
    el.textContent = r && r.error === "no_token" ? s.noToken
      : r && r.error === "unauthorized" ? s.unauthorized
      : s.unreachable;
    el.className = "status bad";
  }
  return r;
}

async function init() {
  const stored = await chrome.storage.local.get(DEFAULTS);
  lang = stored.lang === "en" ? "en" : "ar";
  document.getElementById("tokenInput").value = stored.token || "";
  document.getElementById("portInput").value = stored.port || 47832;
  document.getElementById("captureCheck").checked = !!stored.captureDownloads;
  applyLang();
  checkStatus();

  // Prefill with the current tab URL when it looks downloadable.
  try {
    const tabs = await chrome.tabs.query({ active: true, currentWindow: true });
    if (tabs && tabs[0] && /^https?:\/\//.test(tabs[0].url || "")) {
      document.getElementById("urlInput").value = tabs[0].url;
    }
  } catch (e) { /* tabs permission not granted for URL in some browsers */ }
}

document.getElementById("langBtn").addEventListener("click", async () => {
  lang = lang === "ar" ? "en" : "ar";
  await chrome.storage.local.set({ lang: lang });
  applyLang();
  checkStatus();
});

document.getElementById("captureCheck").addEventListener("change", async (e) => {
  await chrome.storage.local.set({ captureDownloads: e.target.checked });
});

document.getElementById("saveBtn").addEventListener("click", async () => {
  const token = document.getElementById("tokenInput").value.trim();
  let port = parseInt(document.getElementById("portInput").value, 10);
  if (!port || port < 1 || port > 65535) port = 47832;
  await chrome.storage.local.set({ token: token, port: port });
  // Firefox MV3: host permissions are opt-in and not granted at
  // install; without them background fetch/cookies/scripting fail.
  // Ask on this user click (no-op where already granted, e.g. Brave).
  try {
    if (chrome.permissions && chrome.permissions.request)
      await chrome.permissions.request({ origins: ["<all_urls>", "http://127.0.0.1/*"] });
  } catch (e) {}
  document.getElementById("saveResult").textContent = STRINGS[lang].saved;
  checkStatus();
});

document.getElementById("addBtn").addEventListener("click", async () => {
  const url = document.getElementById("urlInput").value.trim();
  const result = document.getElementById("addResult");
  if (!/^https?:\/\/\S+$/i.test(url)) {
    result.textContent = STRINGS[lang].badUrl;
    return;
  }
  const r = await chrome.runtime.sendMessage({ type: "sharaf-add", url: url });
  result.textContent = r && r.ok ? STRINGS[lang].added : STRINGS[lang].addFailed;
  checkStatus();
});

init();
