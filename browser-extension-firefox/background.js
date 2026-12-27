// Sharaf Downloader extension — background service worker (Manifest V3)
// Talks ONLY to the desktop app on 127.0.0.1 with a secret link key.

const DEFAULTS = { port: 47832, token: "", captureDownloads: true, lang: "ar" };

async function getSettings() {
  const s = await chrome.storage.local.get(DEFAULTS);
  return { ...DEFAULTS, ...s };
}

function t(lang, ar, en) { return lang === "en" ? en : ar; }

async function notify(title, message) {
  // Suppressed by user request: notifications ONLY when a download
  // completes or fails (sent by the desktop app). Extension events
  // (added / captured / link errors) stay silent; the popup and the
  // overlay button still show their state.
  return;
}

// Export cookies for known media sites from the user's own signed-in
// session. yt-dlp cannot copy Brave/Edge cookie DBs while the browser
// runs, which broke login-required X/Facebook downloads.
async function exportCookies(url) {
  try {
    const host = new URL(url).hostname.replace(/^www\./, "");
    const sites = {
      "x.com": ["https://x.com/", "https://twitter.com/"],
      "twitter.com": ["https://twitter.com/", "https://x.com/"],
      "facebook.com": ["https://www.facebook.com/"],
      "instagram.com": ["https://www.instagram.com/"],
      "tiktok.com": ["https://www.tiktok.com/"]
    };
    let urls = null;
    for (const k of Object.keys(sites)) if (host === k || host.endsWith("." + k)) urls = sites[k];
    if (!urls || !chrome.cookies || !chrome.cookies.getAll) return "";
    const seen = new Set(), lines = ["# Netscape HTTP Cookie File"];
    for (const u of urls) {
      const cookies = await chrome.cookies.getAll({ url: u }).catch(() => []);
      for (const c of cookies || []) {
        const key = c.domain + "|" + c.path + "|" + c.name;
        if (seen.has(key)) continue;
        seen.add(key);
        const domain = (c.httpOnly ? "#HttpOnly_" : "") + c.domain;
        lines.push([domain, c.domain.startsWith(".") ? "TRUE" : "FALSE", c.path || "/",
          c.secure ? "TRUE" : "FALSE",
          c.expirationDate ? Math.floor(c.expirationDate) : 0,
          c.name, c.value].join("\t"));
      }
    }
    return lines.length > 1 ? lines.join("\n") : "";
  } catch (e) { return ""; }
}

async function sendToApp(url, fileName, referer, mediaType, quality) {
  const s = await getSettings();
  if (!s.token) {
    return { ok: false, error: "no_token", lang: s.lang };
  }
  const body = { url: url, referer: referer || "" };
  if (mediaType) body.mediaType = mediaType;
  if (quality) body.quality = quality;
  if (fileName) body.fileName = fileName;
  const cookies = await exportCookies(url);
  if (cookies) body.cookies = cookies;
  try {
    const resp = await fetch("http://127.0.0.1:" + s.port + "/api/v1/add", {
      method: "POST",
      headers: { "Content-Type": "application/json", "X-Sharaf-Token": s.token },
      body: JSON.stringify(body)
    });
    const data = await resp.json().catch(() => ({}));
    if (resp.ok && data.ok) return { ok: true, fileName: data.fileName, lang: s.lang };
    return { ok: false, error: data.error || ("http_" + resp.status), lang: s.lang };
  } catch (e) {
    return { ok: false, error: "app_not_reachable", lang: s.lang };
  }
}

async function handleSend(url, fileName, referer, mediaType, quality) {
  const r = await sendToApp(url, fileName, referer, mediaType, quality);
  if (r.ok) {
    notify("Sharaf Downloader",
      t(r.lang, "اتضاف للتنزيل: ", "Added for download: ") + (r.fileName || url));
  } else if (r.error === "no_token") {
    notify("Sharaf Downloader",
      t(r.lang,
        "حط مفتاح الربط الأول: افتح الإضافة والصق المفتاح من إعدادات البرنامج ← المتصفح.",
        "Set the link key first: open the extension and paste the key from the app Settings → Browser."));
    chrome.runtime.openOptionsPage();
  } else if (r.error === "app_not_reachable") {
    notify("Sharaf Downloader",
      t(r.lang,
        "البرنامج مش شغال أو الربط مقفول. افتح Sharaf Downloader واتأكد إن ربط المتصفح مفعّل في الإعدادات.",
        "The app is not running or the link is off. Open Sharaf Downloader and check the browser link is enabled in Settings."));
  } else if (r.error === "unauthorized") {
    notify("Sharaf Downloader",
      t(r.lang,
        "مفتاح الربط غلط. انسخه من جديد من إعدادات البرنامج ← المتصفح.",
        "Wrong link key. Copy it again from the app Settings → Browser."));
  } else {
    notify("Sharaf Downloader",
      t(r.lang, "معرفناش نبعت الرابط للبرنامج (", "Could not send the link to the app (") + r.error + ").");
  }
  return r;
}

function fileNameFromUrl(url) {
  try {
    const u = new URL(url);
    const last = u.pathname.split("/").filter(Boolean).pop();
    return last ? decodeURIComponent(last) : "";
  } catch (e) { return ""; }
}

chrome.runtime.onInstalled.addListener(async () => {
  await chrome.storage.local.set({ captureDownloads: true });
  const s = await getSettings();
  const lang = s.lang;
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({
      id: "sharaf-link",
      title: t(lang, "تنزيل بـ Sharaf Downloader", "Download with Sharaf Downloader"),
      contexts: ["link"]
    });
    chrome.contextMenus.create({
      id: "sharaf-media",
      title: t(lang, "تنزيل بـ Sharaf Downloader", "Download with Sharaf Downloader"),
      contexts: ["image", "video", "audio"]
    });
    chrome.contextMenus.create({
      id: "sharaf-page",
      title: t(lang, "تنزيل الصفحة بـ Sharaf Downloader", "Download page with Sharaf Downloader"),
      contexts: ["page"]
    });
    chrome.contextMenus.create({
      id: "sharaf-selection",
      title: t(lang, "تنزيل الرابط المحدد بـ Sharaf Downloader", "Download selected link with Sharaf Downloader"),
      contexts: ["selection"]
    });
  });
});

chrome.contextMenus.onClicked.addListener((info, tab) => {
  const referer = (tab && tab.url) || info.pageUrl || "";
  if (info.menuItemId === "sharaf-link" && info.linkUrl) {
    handleSend(info.linkUrl, fileNameFromUrl(info.linkUrl), referer);
  } else if (info.menuItemId === "sharaf-media" && info.srcUrl) {
    handleSend(info.srcUrl, fileNameFromUrl(info.srcUrl), referer, info.mediaType === "audio" ? "audio" : info.mediaType === "video" ? "video" : "", "best");
  } else if (info.menuItemId === "sharaf-page" && info.pageUrl) {
    handleSend(info.pageUrl, fileNameFromUrl(info.pageUrl), "");
  } else if (info.menuItemId === "sharaf-selection" && info.selectionText) {
    const m = info.selectionText.trim().match(/https?:\/\/[^\s"'<>]+/);
    if (m) handleSend(m[0], fileNameFromUrl(m[0]), referer);
  }
});

// Optional: capture browser downloads and hand them to the app.
const capturing = new Set();
const fallbackUrls = new Map();
chrome.downloads.onCreated.addListener(async (item) => {
  const s = await getSettings();
  if (!s.captureDownloads) return;
  const url = item.finalUrl || item.url;
  if (!url || !/^https?:\/\//i.test(url)) return;
  // Ignore old downloads Edge restores/replays; only capture fresh clicks.
  const started = item.startTime ? Date.parse(item.startTime) : Date.now();
  if (Date.now() - started > 15000) return;
  const fb = fallbackUrls.get(url);
  if (fb && Date.now() - fb < 60000) return;
  if (capturing.has(item.id)) return;
  capturing.add(item.id);
  const fileName = item.filename ? item.filename.split(/[\\/]/).pop() : fileNameFromUrl(url);
  try { await chrome.downloads.cancel(item.id); } catch (e) {}
  try { await chrome.downloads.erase({ id: item.id }); } catch (e) {}
  const r = await handleSend(url, fileName, item.referrer || "");
  if (!r.ok) {
    // Give the download back to the browser so nothing is lost.
    fallbackUrls.set(url, Date.now());
    try { await chrome.downloads.download({ url: url }); } catch (e) {}
  }
  capturing.delete(item.id);
});

// Messages from the popup.
chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  if (msg && msg.type === "sharaf-add" && msg.url) {
    handleSend(msg.url, fileNameFromUrl(msg.url), msg.referer || "")
      .then(sendResponse);
    return true;
  }
  if (msg && msg.type === "sharaf-status") {
    (async () => {
      const s = await getSettings();
      if (!s.token) { sendResponse({ ok: false, error: "no_token" }); return; }
      try {
        const resp = await fetch("http://127.0.0.1:" + s.port + "/api/v1/status", {
          headers: { "X-Sharaf-Token": s.token }
        });
        const data = await resp.json().catch(() => ({}));
        sendResponse(resp.ok && data.ok ? { ok: true, data: data } : { ok: false, error: data.error || ("http_" + resp.status) });
      } catch (e) {
        sendResponse({ ok: false, error: "app_not_reachable" });
      }
    })();
    return true;
  }
  return false;
});

// Telegram Web stream capture: content script uploads media bytes in
// base64 chunks; forward each to the app bridge with the link key.
async function forwardUpload(path, body) {
  const s = await getSettings();
  if (!s.token) return { ok: false, error: "no_token" };
  try {
    const resp = await fetch("http://127.0.0.1:" + s.port + path, {
      method: "POST",
      headers: { "Content-Type": "application/json", "X-Sharaf-Token": s.token },
      body: JSON.stringify(body)
    });
    const data = await resp.json().catch(() => ({}));
    return resp.ok && data.ok ? { ok: true, fileName: data.fileName }
                               : { ok: false, error: data.error || ("http_" + resp.status) };
  } catch (e) { return { ok: false, error: "app_not_reachable" }; }
}

chrome.runtime.onMessage.addListener(function (msg, sender, sendResponse) {
  if (msg && (msg.type === "sharaf-upload-start" || msg.type === "sharaf-upload-chunk" ||
              msg.type === "sharaf-upload-finish")) {
    const path = "/api/v1/" + msg.type.replace("sharaf-", "");
    const body = { uploadId: msg.uploadId };
    if (msg.url) body.url = msg.url;
    if (msg.fileName) body.fileName = msg.fileName;
    if (msg.mediaType) body.mediaType = msg.mediaType;
    if (msg.quality) body.quality = msg.quality;
    if (msg.totalBytes) body.totalBytes = msg.totalBytes;
    if (typeof msg.index === "number") body.index = msg.index;
    if (msg.data) body.data = msg.data;
    forwardUpload(path, body).then(function (r) {
      if (msg.type === "sharaf-upload-finish") {
        notify("Sharaf Downloader", r.ok
          ? "اتضاف للتنزيل: " + (r.fileName || "Telegram")
          : "معرفناش نبعت فيديو تيليجرام للبرنامج (" + r.error + ").");
      }
      sendResponse(r);
    });
    return true;
  }
  if (msg && msg.type === "sharaf-download" && msg.url) {
    handleSend(msg.url, "", msg.referer || "", msg.mediaType || "", msg.quality || "")
      .then(sendResponse);
    return true;
  }
  return false;
});
