// Sharaf Downloader extension popup — Arabic / English, XDM-like
// discovered-media list. Downloads reuse the existing send path:
// element items go back to the content script (same code as the «ش»
// mark), bare links go through the background bridge sender.
const DEFAULTS = { port: 47832, token: "", captureDownloads: true,
                   lang: "ar", captureExceptions: [], previewMedia: false };
const U = (typeof SharafMediaUtils !== "undefined") ? SharafMediaUtils : null;
let lang = "ar";
let tabId = null;
let tabUrl = "";
let items = [];
let previewOn = false;
const busy = new Set();

const STRINGS = {
  ar: {
    dir: "rtl", langBtn: "EN",
    linkSwitch: "الربط",
    linkSwitchTitle: "التقط تنزيلات المتصفح وحوّلها للبرنامج تلقائيًا",
    search: "ابحث في الوسائط…",
    all: "الكل", video: "فيديو", audio: "صوت", image: "صورة", file: "ملف",
    collect: "اجمع كل روابط الصفحة", clear: "مسح القائمة",
    preview: "معاينة الفيديو",
    count: (n) => n + " عنصر",
    empty: "مفيش وسائط مكتشفة في الصفحة دي لسه. شغّل الفيديو أو اضغط «اجمع كل روابط الصفحة».",
    noMatch: "مفيش نتائج مطابقة للبحث/الفلترة.",
    moreFormats: "صيغ أكثر",
    knownOnly: "دي الصيغ المعروفة من الصفحة بس — البرنامج مفيهوش فحص صيغ إضافي.",
    noFormats: "مفيش صيغ إضافية معروفة من الصفحة.",
    download: "نزّل", downloadImage: "نزّل الصورة",
    best: "أعلى جودة",
    sending: "جاري الإرسال للبرنامج…",
    added: "اتضاف للبرنامج ✓",
    notConfirmed: "اتبعت الطلب لكن مفيش تأكيد من الصفحة — بص على البرنامج قبل ما تعيد المحاولة.",
    elementGone: "العنصر مبقاش في الصفحة. اضغط «اجمع كل روابط الصفحة» وجرّب تاني.",
    addFailed: "معرفناش نبعت الرابط. اتأكد إن البرنامج مفتوح والمفتاح صح.",
    pageUnreachable: "معرفناش نوصل للصفحة (صفحة داخلية في المتصفح؟). حدّث الصفحة وجرّب تاني.",
    cleared: "اتمسحت القائمة. هتتجمع تاني مع تغيير الصفحة أو بزر «اجمع كل روابط الصفحة».",
    collected: (n) => "اتجمعت روابط الصفحة: " + n + " عنصر.",
    urlLabel: "رابط للتنزيل:", addBtn: "نزّل",
    settingsTitle: "إعدادات الربط والاستثناءات",
    tokenLabel: "مفتاح الربط (من إعدادات البرنامج ← المتصفح):",
    show: "إظهار", hide: "إخفاء",
    portLabel: "المنفذ (Port):",
    exceptionsLabel: "مواقع مستثناة من الالتقاط (موقع في كل سطر):",
    exceptionsHint: "المواقع دي هتنزّل بالمتصفح نفسه ومش هتتحوّل للبرنامج. مثال: example.com",
    saveBtn: "حفظ واختبار الربط",
    helpText: "خلي برنامج Sharaf Downloader مفتوح وانت بتستخدم الإضافة. كليك يمين على أي رابط أو صورة أو فيديو واختار «تنزيل بـ Sharaf Downloader»، أو استخدم علامة «ش» على الفيديو.",
    checking: "جاري فحص الربط…",
    connected: "متصل بالبرنامج ✓",
    noToken: "لسه مفيش مفتاح ربط — افتح الإعدادات تحت والصقه واحفظ.",
    unreachable: "البرنامج مش شغال أو الربط مقفول.",
    unauthorized: "مفتاح الربط غلط.",
    saved: "اتحفظ ✓",
    saveFailed: "معرفناش نحفظ الإعدادات.",
    badUrl: "اكتب رابط صحيح يبدأ بـ http:// أو https://",
    recovery: (name) => "تنزيل اتلقط ومعرفناش نبعته للبرنامج ولا نرجّعه للمتصفح: " + name,
    recoveryBtn: "نزّله بالمتصفح",
    recoveryDone: "بدأ التنزيل بالمتصفح ✓",
    dup: (n) => "×" + n + " مكرر"
  },
  en: {
    dir: "ltr", langBtn: "عربي",
    linkSwitch: "Link",
    linkSwitchTitle: "Capture browser downloads and send them to the app automatically",
    search: "Search media…",
    all: "All", video: "Video", audio: "Audio", image: "Image", file: "File",
    collect: "Collect all page links", clear: "Clear list",
    preview: "Video preview",
    count: (n) => n + (n === 1 ? " item" : " items"),
    empty: "No media discovered on this page yet. Play the video or press “Collect all page links”.",
    noMatch: "Nothing matches the search/filter.",
    moreFormats: "More formats",
    knownOnly: "These are only the formats known from the page — the app has no extra format probe.",
    noFormats: "No additional formats are known from the page.",
    download: "Download", downloadImage: "Download image",
    best: "Best quality",
    sending: "Sending to the app…",
    added: "Added to the app ✓",
    notConfirmed: "The request was sent but the page did not confirm — check the app before retrying.",
    elementGone: "That element is no longer on the page. Press “Collect all page links” and try again.",
    addFailed: "Could not send the link. Make sure the app is open and the key is correct.",
    pageUnreachable: "Could not reach the page (a browser-internal page?). Reload it and try again.",
    cleared: "List cleared. It refills when the page changes or with “Collect all page links”.",
    collected: (n) => "Collected page links: " + n + " items.",
    urlLabel: "URL to download:", addBtn: "Download",
    settingsTitle: "Link settings & exceptions",
    tokenLabel: "Link key (from the app Settings → Browser):",
    show: "Show", hide: "Hide",
    portLabel: "Port:",
    exceptionsLabel: "Sites excluded from capture (one per line):",
    exceptionsHint: "These sites download in the browser itself and are not sent to the app. Example: example.com",
    saveBtn: "Save and test link",
    helpText: "Keep Sharaf Downloader open while using the extension. Right-click any link, image or video and choose “Download with Sharaf Downloader”, or use the «ش» mark on the video.",
    checking: "Checking link…",
    connected: "Connected to the app ✓",
    noToken: "No link key yet — open the settings below, paste it and save.",
    unreachable: "The app is not running or the link is off.",
    unauthorized: "Wrong link key.",
    saved: "Saved ✓",
    saveFailed: "Could not save the settings.",
    badUrl: "Enter a valid URL starting with http:// or https://",
    recovery: (name) => "A captured download could not be sent to the app or handed back to the browser: " + name,
    recoveryBtn: "Download in browser",
    recoveryDone: "Browser download started ✓",
    dup: (n) => "×" + n + " duplicates"
  }
};

function $(id) { return document.getElementById(id); }
function S() { return STRINGS[lang]; }

function applyLang() {
  const s = S();
  document.documentElement.lang = lang;
  document.documentElement.dir = s.dir;
  $("langBtn").textContent = s.langBtn;
  $("linkSwitchLabel").textContent = s.linkSwitch;
  document.querySelector(".switch-wrap").title = s.linkSwitchTitle;
  $("searchInput").placeholder = s.search;
  const kinds = { all: s.all, video: s.video, audio: s.audio,
                  image: s.image, file: s.file };
  Array.from($("kindFilter").options).forEach((o) => {
    o.textContent = kinds[o.value] || o.value;
  });
  $("collectBtn").textContent = s.collect;
  $("clearBtn").textContent = s.clear;
  $("previewLabel").textContent = s.preview;
  $("urlLabel").textContent = s.urlLabel;
  $("addBtn").textContent = s.addBtn;
  $("settingsTitle").textContent = s.settingsTitle;
  $("tokenLabel").textContent = s.tokenLabel;
  $("showTokenBtn").textContent =
    $("tokenInput").type === "password" ? s.show : s.hide;
  $("portLabel").textContent = s.portLabel;
  $("exceptionsLabel").textContent = s.exceptionsLabel;
  $("exceptionsHint").textContent = s.exceptionsHint;
  $("saveBtn").textContent = s.saveBtn;
  $("helpText").textContent = s.helpText;
  $("recoveryBtn").textContent = s.recoveryBtn;
  renderList();
}

async function checkStatus() {
  const s = S(), el = $("status");
  el.textContent = s.checking;
  el.className = "status";
  try {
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
  } catch (e) {
    el.textContent = s.unreachable;
    el.className = "status bad";
    return null;
  }
}

function metaLine(item) {
  const parts = [
    item.quality || "—",
    item.codec || "—",
    (U && U.formatBytes(item.size)) || "—",
    (U && U.formatDuration(item.duration)) || "—"
  ];
  return parts.join("  •  ");
}

function qualityOptions(item) {
  const seen = new Set(["best"]);
  const opts = [["best", S().best]];
  (item.formats || []).forEach((f) => {
    if (f.quality && !seen.has(f.quality)) {
      seen.add(f.quality);
      opts.push([f.quality, f.quality + "p"]);
    }
  });
  ["1080", "720", "480", "360"].forEach((q) => {
    if (!seen.has(q)) { seen.add(q); opts.push([q, q + "p"]); }
  });
  return opts;
}

function renderList() {
  const s = S();
  const list = $("mediaList");
  list.textContent = "";
  const shown = U
    ? U.filterMediaItems(items, $("searchInput").value,
                         $("kindFilter").value)
    : items;
  $("countLabel").textContent = s.count(items.length);
  const empty = $("emptyLabel");
  empty.hidden = shown.length > 0;
  empty.textContent = items.length ? s.noMatch : s.empty;

  shown.forEach((item, idx) => {
    const row = document.createElement("div");
    row.className = "item";

    const thumb = document.createElement("div");
    thumb.className = "thumb";
    if (previewOn && item.kind === "video" && item.previewUrl) {
      const v = document.createElement("video");
      v.src = item.previewUrl;
      v.muted = true;
      v.controls = true;
      v.preload = "metadata";
      if (item.thumb) v.poster = item.thumb;
      thumb.appendChild(v);
    } else if (item.thumb) {
      const img = document.createElement("img");
      img.src = item.thumb;
      img.alt = "";
      img.loading = "lazy";
      img.referrerPolicy = "no-referrer";
      img.onerror = () => { img.remove(); thumb.textContent = "ش"; };
      thumb.appendChild(img);
    } else {
      thumb.textContent = "ش";
    }
    row.appendChild(thumb);

    const main = document.createElement("div");
    main.className = "item-main";
    const name = document.createElement("div");
    name.className = "item-name";
    const kind = document.createElement("span");
    kind.className = "kind";
    kind.textContent = s[item.kind] || item.kind;
    name.appendChild(kind);
    name.appendChild(document.createTextNode(
      item.name || item.fileName || item.sendUrl || ""));
    name.title = item.sendUrl || item.url || "";
    main.appendChild(name);

    const meta = document.createElement("div");
    meta.className = "item-meta";
    meta.textContent = metaLine(item) +
      (item.duplicates > 1 ? "  •  " + s.dup(item.duplicates) : "");
    main.appendChild(meta);

    const actions = document.createElement("div");
    actions.className = "item-actions";
    let qualitySel = null;
    if (item.kind === "video") {
      qualitySel = document.createElement("select");
      qualityOptions(item).forEach(([value, label]) => {
        const o = document.createElement("option");
        o.value = value; o.textContent = label;
        qualitySel.appendChild(o);
      });
      actions.appendChild(qualitySel);
      const vBtn = document.createElement("button");
      vBtn.type = "button";
      vBtn.className = "primary";
      vBtn.textContent = s.video + " MP4";
      vBtn.addEventListener("click", () =>
        downloadItem(item, "video", qualitySel.value, vBtn));
      actions.appendChild(vBtn);
      const aBtn = document.createElement("button");
      aBtn.type = "button";
      aBtn.textContent = "MP3";
      aBtn.addEventListener("click", () =>
        downloadItem(item, "audio", "best", aBtn));
      actions.appendChild(aBtn);
    } else if (item.kind === "audio") {
      const aBtn = document.createElement("button");
      aBtn.type = "button";
      aBtn.className = "primary";
      aBtn.textContent = "MP3";
      aBtn.addEventListener("click", () =>
        downloadItem(item, "audio", "best", aBtn));
      actions.appendChild(aBtn);
    } else if (item.kind === "image") {
      const iBtn = document.createElement("button");
      iBtn.type = "button";
      iBtn.className = "primary";
      iBtn.textContent = s.downloadImage;
      iBtn.addEventListener("click", () =>
        downloadItem(item, "image", "best", iBtn));
      actions.appendChild(iBtn);
    } else {
      const fBtn = document.createElement("button");
      fBtn.type = "button";
      fBtn.className = "primary";
      fBtn.textContent = s.download;
      fBtn.addEventListener("click", () =>
        downloadItem(item, item.kind || "file", "best", fBtn));
      actions.appendChild(fBtn);
    }

    const moreBtn = document.createElement("button");
    moreBtn.type = "button";
    moreBtn.textContent = s.moreFormats;
    const formatsBox = document.createElement("div");
    formatsBox.className = "formats";
    formatsBox.hidden = true;
    moreBtn.addEventListener("click", () => {
      formatsBox.hidden = !formatsBox.hidden;
      if (!formatsBox.hidden && !formatsBox.childElementCount)
        renderFormats(item, formatsBox);
    });
    actions.appendChild(moreBtn);
    main.appendChild(actions);
    main.appendChild(formatsBox);
    row.appendChild(main);
    list.appendChild(row);
  });
}

function renderFormats(item, box) {
  const s = S();
  const formats = item.formats || [];
  if (!formats.length) {
    const p = document.createElement("div");
    p.textContent = s.noFormats;
    box.appendChild(p);
  }
  formats.forEach((f) => {
    const row = document.createElement("div");
    row.className = "format-row";
    const label = document.createElement("span");
    label.className = "f-label";
    label.textContent = [f.label || "—", f.codec || "—",
                         (f.container || "").toUpperCase() || "—"]
      .join("  •  ");
    label.title = f.url;
    row.appendChild(label);
    const btn = document.createElement("button");
    btn.type = "button";
    btn.textContent = s.download;
    btn.addEventListener("click", () => downloadFormat(item, f, btn));
    row.appendChild(btn);
    box.appendChild(row);
  });
  const note = document.createElement("div");
  note.className = "hint";
  note.textContent = s.knownOnly;
  box.appendChild(note);
}

async function downloadItem(item, mediaType, quality, btn) {
  const key = "dl:" + (item.elementId || item.sendUrl) + ":" + mediaType;
  if (busy.has(key)) return;
  busy.add(key);
  btn.disabled = true;
  const result = $("listResult");
  result.textContent = S().sending;
  try {
    const r = await chrome.runtime.sendMessage({
      type: "sharaf-media-download", tabId: tabId, item: item,
      mediaType: mediaType, quality: quality
    });
    result.textContent = r && r.ok ? S().added
      : r && r.error === "not_confirmed" ? S().notConfirmed
      : r && r.error === "element_gone" ? S().elementGone
      : r && r.error === "page_not_reachable" ? S().pageUnreachable
      : S().addFailed;
    if (r && r.ok) checkStatus();
  } catch (e) {
    result.textContent = S().addFailed;
  } finally {
    busy.delete(key);
    btn.disabled = false;
  }
}

async function downloadFormat(item, format, btn) {
  const key = "fmt:" + format.url;
  if (busy.has(key)) return;
  busy.add(key);
  btn.disabled = true;
  const result = $("listResult");
  result.textContent = S().sending;
  try {
    // A specific known format file: send its exact URL through the
    // same bridge path, keeping the page as referer.
    const mediaType = ["audio", "image", "file"].includes(item.kind)
      ? item.kind : "video";
    const r = await chrome.runtime.sendMessage({
      type: "sharaf-add", url: format.url, referer: tabUrl,
      pageUrl: item.pageUrl || tabUrl, srcUrl: format.url,
      mediaType: mediaType,
      quality: format.quality || "best",
      fileName: item.fileName || ""
    });
    result.textContent = r && r.ok ? S().added : S().addFailed;
    if (r && r.ok) checkStatus();
  } catch (e) {
    result.textContent = S().addFailed;
  } finally {
    busy.delete(key);
    btn.disabled = false;
  }
}

async function loadList() {
  if (tabId == null) return;
  try {
    const r = await chrome.runtime.sendMessage(
      { type: "sharaf-media-list", tabId: tabId });
    items = (r && r.items) || [];
  } catch (e) {
    items = [];
  }
  renderList();
}

async function init() {
  try {
    const stored = await chrome.storage.local.get(DEFAULTS);
    lang = stored.lang === "en" ? "en" : "ar";
    $("tokenInput").value = stored.token || "";
    $("portInput").value = stored.port || 47832;
    $("linkSwitch").checked = !!stored.captureDownloads;
    previewOn = !!stored.previewMedia;
    $("previewCheck").checked = previewOn;
    $("exceptionsInput").value =
      (Array.isArray(stored.captureExceptions)
        ? stored.captureExceptions : []).join("\n");
    if (!stored.token) $("settingsBox").open = true;
    const rec = await chrome.storage.local.get("captureRecovery");
    if (rec.captureRecovery && rec.captureRecovery.url) {
      $("recovery").hidden = false;
      $("recoveryText").textContent = S().recovery(
        rec.captureRecovery.fileName || rec.captureRecovery.url);
      $("recoveryBtn").dataset.url = rec.captureRecovery.url;
      $("recoveryBtn").dataset.name = rec.captureRecovery.fileName || "";
    }
  } catch (e) { /* defaults stay */ }
  applyLang();
  checkStatus();
  try {
    const tabs = await chrome.tabs.query(
      { active: true, currentWindow: true });
    if (tabs && tabs[0]) {
      tabId = tabs[0].id;
      tabUrl = tabs[0].url || "";
      if (/^https?:\/\//.test(tabUrl)) $("urlInput").value = tabUrl;
    }
  } catch (e) {}
  await loadList();
}

$("langBtn").addEventListener("click", async () => {
  try {
    lang = lang === "ar" ? "en" : "ar";
    await chrome.storage.local.set({ lang: lang });
  } catch (e) {}
  applyLang();
  checkStatus();
});

$("linkSwitch").addEventListener("change", async (e) => {
  try {
    await chrome.storage.local.set(
      { captureDownloads: e.target.checked });
  } catch (err) {
    e.target.checked = !e.target.checked;
    $("listResult").textContent = S().saveFailed;
  }
});

$("previewCheck").addEventListener("change", async (e) => {
  previewOn = e.target.checked;
  renderList();
  try {
    await chrome.storage.local.set({ previewMedia: previewOn });
  } catch (err) {}
});

$("searchInput").addEventListener("input", renderList);
$("kindFilter").addEventListener("change", renderList);

$("collectBtn").addEventListener("click", async () => {
  if (busy.has("collect") || tabId == null) return;
  busy.add("collect");
  $("collectBtn").disabled = true;
  try {
    const r = await chrome.runtime.sendMessage(
      { type: "sharaf-media-collect", tabId: tabId });
    items = (r && r.items) || items;
    $("listResult").textContent = r && r.ok
      ? S().collected(items.length) : S().pageUnreachable;
    renderList();
  } catch (e) {
    $("listResult").textContent = S().pageUnreachable;
  } finally {
    busy.delete("collect");
    $("collectBtn").disabled = false;
  }
});

$("clearBtn").addEventListener("click", async () => {
  if (busy.has("clear") || tabId == null) return;
  busy.add("clear");
  $("clearBtn").disabled = true;
  try {
    await chrome.runtime.sendMessage(
      { type: "sharaf-media-clear", tabId: tabId });
    items = [];
    $("listResult").textContent = S().cleared;
    renderList();
  } catch (e) {
    $("listResult").textContent = S().addFailed;
  } finally {
    busy.delete("clear");
    $("clearBtn").disabled = false;
  }
});

$("showTokenBtn").addEventListener("click", () => {
  const input = $("tokenInput");
  input.type = input.type === "password" ? "text" : "password";
  $("showTokenBtn").textContent =
    input.type === "password" ? S().show : S().hide;
  $("showTokenBtn").setAttribute("aria-pressed",
    input.type === "text" ? "true" : "false");
});

$("saveBtn").addEventListener("click", async () => {
  if (busy.has("save")) return;
  busy.add("save");
  $("saveBtn").disabled = true;
  try {
    const token = $("tokenInput").value.trim();
    let port = parseInt($("portInput").value, 10);
    if (!port || port < 1 || port > 65535) port = 47832;
    const exceptions = U
      ? U.parseExceptions($("exceptionsInput").value) : [];
    $("exceptionsInput").value = exceptions.join("\n");
    await chrome.storage.local.set(
      { token: token, port: port, captureExceptions: exceptions });
    // Firefox MV3: host permissions are opt-in and not granted at
    // install; without them background fetch/cookies/scripting fail.
    // Ask on this user click only when not already granted, so
    // Chrome/Brave (already granted) see no prompt.
    try {
      if (chrome.permissions && chrome.permissions.request &&
          chrome.permissions.contains) {
        const granted = await chrome.permissions.contains(
          { origins: ["<all_urls>", "http://127.0.0.1/*"] });
        if (!granted)
          await chrome.permissions.request(
            { origins: ["<all_urls>", "http://127.0.0.1/*"] });
      }
    } catch (e) {}
    $("saveResult").textContent = S().saved;
    await checkStatus();
  } catch (e) {
    $("saveResult").textContent = S().saveFailed;
  } finally {
    busy.delete("save");
    $("saveBtn").disabled = false;
  }
});

$("addBtn").addEventListener("click", async () => {
  if (busy.has("add")) return;
  const url = $("urlInput").value.trim();
  const result = $("addResult");
  if (!/^https?:\/\/\S+$/i.test(url)) {
    result.textContent = S().badUrl;
    return;
  }
  busy.add("add");
  $("addBtn").disabled = true;
  result.textContent = S().sending;
  try {
    const r = await chrome.runtime.sendMessage(
      { type: "sharaf-add", url: url, referer: tabUrl });
    result.textContent = r && r.ok ? S().added : S().addFailed;
    if (r && r.ok) checkStatus();
  } catch (e) {
    result.textContent = S().addFailed;
  } finally {
    busy.delete("add");
    $("addBtn").disabled = false;
  }
});

$("recoveryBtn").addEventListener("click", async (e) => {
  if (busy.has("recovery")) return;
  busy.add("recovery");
  e.target.disabled = true;
  try {
    await chrome.downloads.download({
      url: e.target.dataset.url,
      filename: e.target.dataset.name || undefined,
      saveAs: false, conflictAction: "uniquify"
    });
    await chrome.storage.local.remove("captureRecovery");
    $("listResult").textContent = S().recoveryDone;
    $("recovery").hidden = true;
  } catch (err) {
    $("listResult").textContent = S().addFailed;
  } finally {
    busy.delete("recovery");
    e.target.disabled = false;
  }
});

$("recoveryDismiss").addEventListener("click", async () => {
  try { await chrome.storage.local.remove("captureRecovery"); } catch (e) {}
  $("recovery").hidden = true;
});

init();
