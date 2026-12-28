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
      "tiktok.com": ["https://www.tiktok.com/"],
      "whatsapp.com": ["https://web.whatsapp.com/"],
      "youtube.com": ["https://www.youtube.com/"],
      "youtu.be": ["https://www.youtube.com/"]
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

async function sendToApp(url, fileName, referer, mediaType, quality, pageUrl, srcUrl, trimSeconds) {
  const s = await getSettings();
  if (!s.token) {
    return { ok: false, error: "no_token", lang: s.lang };
  }
  const body = { url: url, referer: referer || "" };
  if (mediaType) body.mediaType = mediaType;
  if (quality) body.quality = quality;
  if (fileName) body.fileName = fileName;
  if (pageUrl) body.pageUrl = pageUrl;
  if (srcUrl) body.srcUrl = srcUrl;
  if (trimSeconds) body.trimSeconds = trimSeconds;
  // Fresh session cookies at click time (stale signed URLs refresh
  // through the permalink + these cookies in the app).
  let cookies = await exportCookies(url);
  if (!cookies && referer) cookies = await exportCookies(referer);
  if (!cookies && pageUrl) cookies = await exportCookies(pageUrl);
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

async function handleSend(url, fileName, referer, mediaType, quality, pageUrl, srcUrl, trimSeconds) {
  const r = await sendToApp(url, fileName, referer, mediaType, quality, pageUrl, srcUrl, trimSeconds);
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

// Capture browser downloads and hand them to the app exactly once.
// The decision must be SYNCHRONOUS in onDeterminingFilename: awaiting
// storage first let Brave show its "where to save" dialog before the
// cancel arrived, so both Brave and the app downloaded the file.
// Cache the toggle in memory (kept fresh via storage.onChanged).
let captureEnabled = true;
getSettings().then((s) => { captureEnabled = !!s.captureDownloads; }).catch(() => {});
try {
  chrome.storage.onChanged.addListener((changes, area) => {
    if (area === "local" && changes.captureDownloads)
      captureEnabled = !!changes.captureDownloads.newValue;
  });
} catch (e) {}
const capturing = new Set();
const fallbackUrls = new Map();
function captureDownload(item) {
  if (!captureEnabled) return false;
  // GitHub release/archive: send the original link, not the redirected
  // signed asset URL (no extension in its path, expires) — the app
  // routes the original to its direct segmented engine (2026-12-28).
  const url = /^https:\/\/github\.com\/[^/]+\/[^/]+\/(releases\/download|archive)\//i.test(item.url || "")
    ? item.url : (item.finalUrl || item.url);
  // Telegram's own /download/ stream must save through the browser;
  // the import watcher below hands the finished file to the app.
  if (/^https:\/\/web\.telegram\.org\/[ak]\/(download|progressive)\//i.test(url || ""))
    return false;
  if (!url || !/^https?:\/\//i.test(url)) return false;
  // Ignore old downloads the browser restores/replays; fresh clicks only.
  const started = item.startTime ? Date.parse(item.startTime) : Date.now();
  if (Date.now() - started > 15000) return false;
  const fb = fallbackUrls.get(url);
  if (fb && Date.now() - fb < 60000) return false;
  if (capturing.has(item.id)) return true;
  capturing.add(item.id);
  const fileName = item.filename ? item.filename.split(/[\\/]/).pop() : fileNameFromUrl(url);
  // Cancel + erase immediately, before any save-as dialog can appear.
  try { chrome.downloads.cancel(item.id).catch(() => {}); } catch (e) {}
  try { chrome.downloads.erase({ id: item.id }).catch(() => {}); } catch (e) {}
  handleSend(url, fileName, item.referrer || "").then(async (r) => {
    if (!r.ok) {
      // Give the download back to the browser so nothing is lost.
      fallbackUrls.set(url, Date.now());
      try { await chrome.downloads.download({ url: url }); } catch (e) {}
    }
    capturing.delete(item.id);
  });
  return true;
}
// Earliest interception point: fires before the save dialog.
// Firefox has NO downloads.onDeterminingFilename (Mozilla bug 1245652);
// touching it throws and kills every listener registered below, which
// broke all Firefox downloads. Guard it: Firefox captures via
// onCreated below instead.
if (chrome.downloads.onDeterminingFilename) {
  chrome.downloads.onDeterminingFilename.addListener((item, suggest) => {
    if (!captureDownload(item)) suggest();
    // When captured, the download is already cancelled; never suggest,
    // so Brave has nothing to prompt for.
  });
}
// Backup for downloads that skip filename determination.
chrome.downloads.onCreated.addListener((item) => { captureDownload(item); });

// Range probe for CDN media (fbcdn etc.): service worker host
// permissions bypass page CORS that blocks content/MAIN fetches.
chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  if (msg && msg.type === "sharaf-fetch-range" && msg.url) {
    (async () => {
      try {
        const r = await fetch(msg.url, { headers: { Range: "bytes=" + msg.start + "-" + msg.end } });
        const buf = new Uint8Array(await r.arrayBuffer());
        let bin = "";
        for (let i = 0; i < buf.length; i += 32768)
          bin += String.fromCharCode.apply(null, buf.subarray(i, i + 32768));
        sendResponse({ ok: r.ok || r.status === 206, status: r.status,
          type: r.headers.get("content-type") || "",
          contentRange: r.headers.get("content-range") || "",
          contentLength: r.headers.get("content-length") || "",
          b64: btoa(bin) });
      } catch (e) { sendResponse({ ok: false, error: String(e && e.message || e) }); }
    })();
    return true;
  }
  return false;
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
    return resp.ok && data.ok ? { ok: true, fileName: data.fileName, id: data.id }
                               : { ok: false, error: data.error || ("http_" + resp.status) };
  } catch (e) { return { ok: false, error: "app_not_reachable" }; }
}

chrome.runtime.onMessage.addListener(function (msg, sender, sendResponse) {
  if (msg && (msg.type === "sharaf-upload-start" || msg.type === "sharaf-upload-chunk" ||
              msg.type === "sharaf-upload-finish" || msg.type === "sharaf-upload-abort" ||
              msg.type === "sharaf-telegram-job-result")) {
    const path = "/api/v1/" + msg.type.replace("sharaf-", "");
    if ((msg.type === "sharaf-telegram-job-result" ||
         msg.type === "sharaf-upload-finish" ||
         msg.type === "sharaf-upload-abort") && msg.itemId)
      tgActiveJobs.delete(msg.itemId);
    const body = { uploadId: msg.uploadId || "job" };
    if (msg.itemId) body.itemId = msg.itemId;
    if (msg.error) body.error = msg.error;
    if (msg.url) body.url = msg.url;
    if (msg.fileName) body.fileName = msg.fileName;
    if (msg.mediaType) body.mediaType = msg.mediaType;
    if (msg.quality) body.quality = msg.quality;
    if (msg.totalBytes) body.totalBytes = msg.totalBytes;
    if (msg.trimSeconds) body.trimSeconds = msg.trimSeconds;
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
  if (msg && msg.type === "sharaf-debug" && msg.text) {
    forwardUpload("/api/v1/debug-log", { error: String(msg.text).slice(0, 8000) })
      .then(sendResponse);
    return true;
  }
  if (msg && msg.type === "sharaf-download" && msg.url) {
    handleSend(msg.url, msg.fileName || "", msg.referer || "", msg.mediaType || "", msg.quality || "", msg.pageUrl || "", msg.srcUrl || "", msg.trimSeconds || 0)
      .then(sendResponse);
    return true;
  }
  if (msg && msg.type === "sharaf-telegram-status") {
    (async () => {
      const s = await getSettings();
      if (!s.token) { sendResponse({ ok: false, configured: false }); return; }
      try {
        const resp = await fetch("http://127.0.0.1:" + s.port + "/api/v1/telegram-status", {
          headers: { "X-Sharaf-Token": s.token }
        });
        const data = await resp.json().catch(() => ({}));
        sendResponse({ ok: !!(resp.ok && data.ok),
          configured: !!data.configured, authorized: !!data.authorized });
      } catch (e) { sendResponse({ ok: false, configured: false }); }
    })();
    return true;
  }
  return false;
});

// ---- Stale-page recovery ----
// Pages left open across an extension reload/update keep an orphaned
// content script whose button shows but cannot send. Reinject the
// current script into every open tab (its version guard replaces the
// orphan's overlay); repeat on startup, tab activation and a 1-minute
// alarm so long-open pages heal without a refresh.
async function reinjectTab(tabId, tabUrl) {
  try {
    await chrome.scripting.executeScript({
      target: { tabId: tabId, allFrames: true },
      files: ["content.js"]
    });
  } catch (e) { /* restricted page (brave://, web store, PDF...) */ }
  try {
    let url = tabUrl || "";
    if (!url) { const tab = await chrome.tabs.get(tabId); url = (tab && tab.url) || ""; }
    if (/^https:\/\/web\.telegram\.org\//i.test(url)) {
      await chrome.scripting.executeScript({
        target: { tabId: tabId },
        world: "MAIN",
        files: ["telegram-main.js"]
      });
    }
  } catch (e) {}
}
async function reinjectAll() {
  try {
    const tabs = await chrome.tabs.query({});
    for (const tab of tabs) {
      if (tab.id != null && tab.url && /^https?:/i.test(tab.url)) await reinjectTab(tab.id, tab.url);
    }
  } catch (e) {}
}
chrome.runtime.onInstalled.addListener(() => { reinjectAll(); });
chrome.runtime.onStartup.addListener(() => { reinjectAll(); });
try {
  chrome.alarms.create("sharaf-reinject", { periodInMinutes: 1 });
  chrome.alarms.onAlarm.addListener((a) => {
    if (a.name === "sharaf-reinject") { reinjectAll(); pollTelegramJobs(); }
  });
} catch (e) {}
try {
  chrome.tabs.onActivated.addListener((info) => { reinjectTab(info.tabId); });
  chrome.tabs.onUpdated.addListener((tabId, change, tab) => {
    if (change.status === "complete") reinjectTab(tabId, tab && tab.url);
  });
} catch (e) {}
chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  if (msg && msg.type === "sharaf-ping") {
    pollTelegramJobs();
    sendResponse({ ok: true }); return false;
  }
  if (msg && msg.type === "sharaf-inject-telegram-main" && sender.tab && sender.tab.id != null) {
    chrome.scripting.executeScript({
      target: { tabId: sender.tab.id },
      world: "MAIN",
      files: ["telegram-main.js"]
    }).then(() => sendResponse({ ok: true }))
      .catch((e) => sendResponse({ ok: false, error: String(e) }));
    return true;
  }
  return false;
});

// ---- Telegram browser-download import ----
// Range fetch from extension contexts bypasses Telegram's service
// worker (302 from the real server), so as a fallback the content
// script clicks Telegram's own /download/ stream link, the browser
// saves it, and this watcher hands the finished file to the app.
const tgPendingImports = new Map(); // downloadUrl -> info
const tgImportByDownloadId = new Map();
async function registerTelegramImport(msg) {
  const start = await forwardUpload("/api/v1/telegram-import-start", {
    uploadId: "import", itemId: msg.itemId || "", url: msg.url || "",
    fileName: msg.fileName || "", mediaType: msg.mediaType || "video",
    quality: msg.quality || "best", totalBytes: msg.totalBytes || 0
  });
  if (!start.ok) return start;
  const info = { appItemId: start.id || msg.itemId || "",
                 downloadUrl: msg.downloadUrl || "",
                 fileName: msg.fileName || "", mediaType: msg.mediaType || "video" };
  tgPendingImports.set(info.downloadUrl, info);
  // Start it ourselves with saveAs:false: an anchor click obeyed
  // Brave's "ask where to save" setting and blocked on a dialog.
  // Telegram's worker serves /download/ for any client and finds
  // the signed-in Telegram tab itself (getClientForRequest).
  try {
    const downloadId = await chrome.downloads.download({
      url: info.downloadUrl, filename: info.fileName,
      saveAs: false, conflictAction: "uniquify"
    });
    tgImportByDownloadId.set(downloadId, info);
    tgPendingImports.delete(info.downloadUrl);
  } catch (e) {
    await finishTelegramImport(info, null,
      "تعذر بدء تنزيل ملف تيليجرام داخل المتصفح (" + String((e && e.message) || e) + ").");
    return { ok: false, error: "telegram_download_start_failed" };
  }
  try {
    const stored = await chrome.storage.local.get({ tgPendingImports: [] });
    const list = (stored.tgPendingImports || []).filter((x) => x.downloadUrl !== info.downloadUrl);
    list.push(info);
    await chrome.storage.local.set({ tgPendingImports: list.slice(-10) });
  } catch (e) {}
  return { ok: true, id: info.appItemId };
}
async function finishTelegramImport(info, downloadItem, error) {
  tgActiveJobs.delete(info.appItemId);
  const jobTab = tgJobTabs.get(info.appItemId);
  if (jobTab != null) {
    tgJobTabs.delete(info.appItemId);
    try { await chrome.tabs.remove(jobTab); } catch (e) {}
  }
  try {
    const stored = await chrome.storage.local.get({ tgPendingImports: [] });
    await chrome.storage.local.set({ tgPendingImports:
      (stored.tgPendingImports || []).filter((x) => x.downloadUrl !== info.downloadUrl) });
  } catch (e) {}
  await forwardUpload("/api/v1/telegram-import-complete", {
    uploadId: "import", itemId: info.appItemId,
    path: downloadItem && downloadItem.filename ? downloadItem.filename : "",
    error: error || ""
  });
}
try {
  chrome.downloads.onCreated.addListener(async (item) => {
    const url = item.finalUrl || item.url || "";
    if (!/^https:\/\/web\.telegram\.org\/[ak]\/download\//i.test(url)) return;
    let info = tgPendingImports.get(url);
    if (!info) {
      try {
        const stored = await chrome.storage.local.get({ tgPendingImports: [] });
        info = (stored.tgPendingImports || []).find((x) => x.downloadUrl === url);
      } catch (e) {}
    }
    if (info) {
      tgPendingImports.delete(url);
      tgImportByDownloadId.set(item.id, info);
    }
  });
  chrome.downloads.onChanged.addListener(async (delta) => {
    const info = tgImportByDownloadId.get(delta.id);
    if (!info) return;
    if (delta.bytesReceived && delta.bytesReceived.current) {
      forwardUpload("/api/v1/telegram-import-progress", {
        uploadId: "import", itemId: info.appItemId,
        totalBytes: delta.bytesReceived.current
      });
    }
    if (delta.state && delta.state.current === "complete") {
      tgImportByDownloadId.delete(delta.id);
      let item = null;
      try {
        const found = await chrome.downloads.search({ id: delta.id });
        item = found && found[0];
      } catch (e) {}
      await finishTelegramImport(info, item, "");
    } else if (delta.state && delta.state.current === "interrupted") {
      tgImportByDownloadId.delete(delta.id);
      await finishTelegramImport(info, null,
        "توقف تنزيل ملف تيليجرام داخل المتصفح. افتح الرسالة في Telegram Web وحاول مجددًا.");
    }
  });
} catch (e) {}
chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  if (msg && msg.type === "sharaf-telegram-import" && msg.downloadUrl) {
    registerTelegramImport(msg).then(sendResponse);
    return true;
  }
  return false;
});

// ---- Telegram pasted-link handoff ----
// The app registers a job for t.me posts whose media the embed page
// withholds ("Media is too big") and for private t.me/c links. Poll
// the bridge, open the exact message in the user's signed-in
// Telegram Web tab, and let the content script capture + upload it
// to that same app item.
const tgDispatching = new Set();
const tgActiveJobs = new Set();
const tgJobTabs = new Map();
let tgLastPoll = 0;
async function waitTabComplete(tabId, timeoutMs) {
  const start = Date.now();
  while (Date.now() - start < timeoutMs) {
    try {
      const tab = await chrome.tabs.get(tabId);
      if (tab && tab.status === "complete") return tab;
    } catch (e) { return null; }
    await new Promise((r) => setTimeout(r, 500));
  }
  try { return await chrome.tabs.get(tabId); } catch (e) { return null; }
}
async function dispatchTelegramJob(job) {
  if (!job || !job.itemId || tgDispatching.has(job.itemId) ||
      tgActiveJobs.has(job.itemId)) return;
  tgDispatching.add(job.itemId);
  tgActiveJobs.add(job.itemId);
  try {
    const hash = job.chatId ? "#-100" + job.chatId +
                   (job.messageId ? "_" + job.messageId : "")
               : (job.username ? "#@" + job.username : "");
    const targetUrl = "https://web.telegram.org/a/" + hash;
    // A dedicated tab: fresh load lets Telegram's router resolve
    // the chat from the initial hash, and the user's own Telegram
    // tab/chat is never hijacked.
    let tab = await chrome.tabs.create({ url: targetUrl, active: true });
    tgJobTabs.set(job.itemId, tab.id);
    await waitTabComplete(tab.id, 30000);
    await new Promise((r) => setTimeout(r, 3000));
    await reinjectTab(tab.id, targetUrl);
    try {
      await chrome.tabs.sendMessage(tab.id, { type: "sharaf-telegram-job", job: job });
    } catch (e) {
      await new Promise((r) => setTimeout(r, 1200));
      await reinjectTab(tab.id, targetUrl);
      await chrome.tabs.sendMessage(tab.id, { type: "sharaf-telegram-job", job: job });
    }
  } catch (e) {
    // Report back so the app item fails with a clear reason instead
    // of waiting for the full timeout.
    try {
      await forwardUpload("/api/v1/telegram-job-result", {
        uploadId: "job", itemId: job.itemId,
        error: "تعذر فتح رسالة تيليجرام في المتصفح (" + String((e && e.message) || e) +
               "). افتح Telegram Web في Brave وأنت مسجل دخولك وحاول مجددًا."
      });
    } catch (e2) {}
  } finally {
    tgDispatching.delete(job.itemId);
    // tgActiveJobs keeps the item until its result/import finishes,
    // so the 2s poll can never open duplicate Telegram tabs.
  }
}
async function pollTelegramJobs() {
  const now = Date.now();
  if (now - tgLastPoll < 1500) return;
  tgLastPoll = now;
  try {
    const s = await getSettings();
    if (!s.token) return;
    const resp = await fetch("http://127.0.0.1:" + s.port + "/api/v1/telegram-jobs", {
      headers: { "X-Sharaf-Token": s.token }
    });
    const data = await resp.json().catch(() => ({}));
    if (resp.ok && data.ok && data.job) dispatchTelegramJob(data.job);
  } catch (e) { /* app not running */ }
}
try { setInterval(pollTelegramJobs, 2000); } catch (e) {}
pollTelegramJobs();
