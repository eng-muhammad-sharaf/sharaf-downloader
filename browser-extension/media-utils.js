// Sharaf Downloader — pure media-list helpers shared by popup and
// background (Chrome service worker via importScripts, Firefox via
// background.scripts). No DOM, no chrome.* APIs: unit-testable in Node.
(function (root) {
  "use strict";

  // Identity key for grouping duplicates of the same item. Tracking
  // parameters and fragments do not make a different video; the exact
  // send URL of the richest copy is kept for downloading.
  function normalizeUrlKey(url) {
    try {
      var u = new URL(String(url || ""));
      u.hash = "";
      ["utm_source", "utm_medium", "utm_campaign", "utm_term",
       "utm_content", "fbclid", "gclid", "igshid", "si", "feature",
       "range", "rn", "rbuf", "bytestart", "byteend", "bytenend",
       "sq", "oh", "oe", "token", "expires", "signature", "hdnea"]
        .forEach(function (k) { u.searchParams.delete(k); });
      return (u.protocol + "//" + u.host + u.pathname +
              (u.search ? u.search : "")).toLowerCase();
    } catch (e) {
      return String(url || "").split("#")[0].toLowerCase();
    }
  }

  function itemKey(item) {
    if (!item) return "";
    var kind = item.kind || "file";
    // A video element and a media link to its file are the same item
    // when either the exact send URL or the direct source matches.
    // Exact-element items (e.g. WhatsApp chat blocks sharing the
    // page URL as sendUrl) are distinct per element; never merge
    // two different chat items into one list entry.
    if (item.elementId) return kind + "|el|" + item.elementId;
    var main = normalizeUrlKey(item.sendUrl || item.url || "");
    var src = item.srcUrl ? normalizeUrlKey(item.srcUrl) : "";
    return kind + "|" + main + (src && src !== main ? "|" + src : "");
  }

  function richness(item) {
    var score = 0;
    ["name", "thumb", "quality", "codec", "previewUrl"].forEach(function (k) {
      if (item[k]) score += 2;
    });
    if (item.duration) score += 2;
    if (item.size) score += 2;
    if (item.width && item.height) score += 2;
    if (item.elementId) score += 3; // exact-element route beats a bare link
    score += Math.min((item.formats || []).length, 6);
    return score;
  }

  function mergeFormats(a, b) {
    var seen = {}, out = [];
    (a || []).concat(b || []).forEach(function (f) {
      if (!f || !f.url) return;
      var k = normalizeUrlKey(f.url) + "|" + (f.quality || "") +
              "|" + (f.codec || "");
      if (seen[k]) return;
      seen[k] = 1;
      out.push(f);
    });
    return out;
  }

  // Group duplicates of the same video/audio/image/file, keeping the
  // richest copy and merging known formats/metadata from the rest.
  // Cross-kind matches (video element + its mp4 link) group by URL too.
  function groupMediaItems(items) {
    var byKey = {}, byUrl = {}, out = [];
    (items || []).forEach(function (item) {
      if (!item || !(item.sendUrl || item.url)) return;
      var key = itemKey(item);
      var urls = [normalizeUrlKey(item.sendUrl || item.url || "")];
      if (item.srcUrl) urls.push(normalizeUrlKey(item.srcUrl));
      var existing = byKey[key] || null;
      if (!existing) {
        for (var i = 0; i < urls.length && !existing; i++) {
          var cand = byUrl[urls[i]];
          // Only merge across kinds for video<->file/link of same file.
          if (cand && !(cand.elementId && item.elementId &&
                        cand.elementId !== item.elementId) &&
              (cand.kind === item.kind ||
              (cand.kind === "video" && item.kind !== "image") ||
              (item.kind === "video" && cand.kind !== "image") ||
              cand.kind === "link" || item.kind === "link")) {
            existing = cand;
          }
        }
      }
      if (!existing) {
        var copy = {};
        Object.keys(item).forEach(function (k) { copy[k] = item[k]; });
        copy.formats = mergeFormats(item.formats, []);
        copy.duplicates = 1;
        byKey[key] = copy;
        urls.forEach(function (u) { if (!byUrl[u]) byUrl[u] = copy; });
        out.push(copy);
        return;
      }
      existing.duplicates = (existing.duplicates || 1) + 1;
      var richer = richness(item) > richness(existing) ? item : existing;
      var poorer = richer === item ? existing : item;
      ["name", "thumb", "quality", "codec", "previewUrl", "sendUrl",
       "srcUrl", "pageUrl", "fileName", "elementId", "frameId", "kind"]
        .forEach(function (k) {
          if (richer[k]) existing[k] = richer[k];
          else if (!existing[k] && poorer[k]) existing[k] = poorer[k];
        });
      ["duration", "size", "width", "height"].forEach(function (k) {
        if (!existing[k] && item[k]) existing[k] = item[k];
      });
      existing.formats = mergeFormats(existing.formats, item.formats);
      urls.forEach(function (u) { if (!byUrl[u]) byUrl[u] = existing; });
    });
    return out;
  }

  function filterMediaItems(items, query, kind) {
    var q = String(query || "").trim().toLowerCase();
    return (items || []).filter(function (item) {
      if (kind && kind !== "all" && item.kind !== kind) return false;
      if (!q) return true;
      var hay = [item.name, item.kind, item.quality, item.codec,
                 item.sendUrl || item.url, item.fileName]
        .filter(Boolean).join(" ").toLowerCase();
      return q.split(/\s+/).every(function (word) {
        return hay.indexOf(word) >= 0;
      });
    });
  }

  function formatBytes(bytes) {
    var n = Number(bytes);
    if (!isFinite(n) || n <= 0) return "";
    var units = ["B", "KB", "MB", "GB"];
    var i = 0;
    while (n >= 1024 && i < units.length - 1) { n /= 1024; i++; }
    return (i === 0 ? String(Math.round(n)) : n.toFixed(n >= 100 ? 0 : 1)) +
           " " + units[i];
  }

  function formatDuration(seconds) {
    var n = Number(seconds);
    if (!isFinite(n) || n <= 0) return "";
    n = Math.round(n);
    var h = Math.floor(n / 3600), m = Math.floor((n % 3600) / 60),
        s = n % 60;
    var mm = h ? String(m).padStart(2, "0") : String(m);
    return (h ? h + ":" : "") + mm + ":" + String(s).padStart(2, "0");
  }

  // Capture exception list: one host per line (a leading *. or a full
  // URL is accepted and reduced to its host).
  function parseExceptions(text) {
    var seen = {}, out = [];
    String(text || "").split(/[\n,;]+/).forEach(function (line) {
      var v = line.trim().toLowerCase();
      if (!v) return;
      try {
        if (/^https?:\/\//.test(v)) v = new URL(v).hostname;
      } catch (e) { return; }
      v = v.replace(/^\*\./, "").replace(/^www\./, "").split("/")[0];
      if (!/^[a-z0-9.-]+\.[a-z]{2,}$/.test(v) || seen[v]) return;
      seen[v] = 1;
      out.push(v);
    });
    return out;
  }

  function hostMatchesException(host, exceptions) {
    var h = String(host || "").toLowerCase().replace(/^www\./, "");
    if (!h) return false;
    return (exceptions || []).some(function (ex) {
      var e = String(ex || "").toLowerCase().replace(/^www\./, "");
      return e && (h === e || h.endsWith("." + e));
    });
  }


  // WhatsApp chat message classification (pure, unit-tested).
  // info: {text, testIds:[], hasVideo, hasAudio, hasImg}
  var WA_DOC_EXT = "(?:pdf|zip|rar|7z|tar|gz|xz|docx?|xlsx?|pptx?|csv|txt|epub|apk|exe|msi|dmg|iso|mp3|ogg|oga|wav|flac|m4a|opus|aac)";
  function waFileName(text) {
    var m = String(text || "").match(new RegExp(
      "([^\\n\\r/\\\\:*?\"<>|]{1,160}?\\." + WA_DOC_EXT + ")(?:\\s|$)", "i"));
    return m ? m[1].trim() : "";
  }
  function classifyWhatsAppBlock(info) {
    info = info || {};
    var ids = (info.testIds || []).join(" ").toLowerCase();
    var icons = (info.icons || []).join(" ").toLowerCase();
    var labels = (info.labels || []).join(" ").toLowerCase();
    var text = String(info.text || "");
    if (/document/.test(ids) || waFileName(text)) return "file";
    // Current WhatsApp Web voice notes have NO <audio> in the DOM
    // (detached player) and renamed icons: ptt-status + a seek
    // slider + "Play voice message" labels identify the record.
    if (/audio-(play|pause)|ptt|voice/.test(ids) ||
        /ptt|audio-(play|pause)|voice/.test(icons) ||
        /voice message|audio message|رسالة صوتية|تسجيل صوتي/.test(labels) ||
        (info.hasSlider && /ptt|voice|audio/.test(ids + " " + icons + " " + labels)) ||
        info.hasAudio)
      return "audio";
    if (/video-thumb|video-play/.test(ids) || info.hasVideo)
      return "video";
    return "";
  }
  // "bytes 0-524287/1572864" -> {start,end,total}; total may be null.
  function parseContentRange(v) {
    var m = String(v || "").match(/bytes\s+(\d+)-(\d+)\/(\d+|\*)/i);
    if (!m) return null;
    return { start: +m[1], end: +m[2],
             total: m[3] === "*" ? 0 : +m[3] };
  }


  // ---- Network media classification (webRequest observations) ----
  var SEGMENT_RE = /\.(ts|m4s|cmfv|cmfa)(\?|#|$)|\/(seg|segment|chunk)[-_]?\d+/i;
  var ITAG_QUALITY = { "18":"360","22":"720","37":"1080","38":"2160",
    "43":"360","44":"480","45":"720","46":"1080","133":"240","134":"360",
    "135":"480","136":"720","137":"1080","160":"144","242":"240",
    "243":"360","244":"480","247":"720","248":"1080","271":"1440",
    "272":"2160","278":"144","298":"720","299":"1080","302":"720",
    "303":"1080","308":"1440","313":"2160","315":"2160","394":"144",
    "395":"240","396":"360","397":"480","398":"720","399":"1080",
    "400":"1440","401":"2160","140":"","251":"","139":"","249":"",
    "250":"","141":"" };
  function cleanNetworkUrl(url) {
    try {
      var u = new URL(String(url || ""));
      ["range","rn","rbuf","bytestart","byteend","bytenend","sq"]
        .forEach(function (k) { u.searchParams.delete(k); });
      return u.href;
    } catch (e) { return String(url || ""); }
  }
  function codecLabel(raw) {
    var c = String(raw || "").split(",")[0].trim().toLowerCase();
    if (!c) return "";
    if (/^avc1|^h264/.test(c)) return "H.264";
    if (/^hev1|^hvc1/.test(c)) return "HEVC";
    if (/^vp09|^vp9/.test(c)) return "VP9";
    if (/^vp08|^vp8/.test(c)) return "VP8";
    if (/^av01/.test(c)) return "AV1";
    if (/^mp4a/.test(c)) return "AAC";
    if (/opus/.test(c)) return "Opus";
    if (/vorbis/.test(c)) return "Vorbis";
    return c.toUpperCase();
  }
  // Classify one observed network response. Returns null for segments,
  // scripts, data and anything that is not a downloadable media file.
  function classifyNetworkMedia(url, contentType, resourceType) {
    var u;
    try { u = new URL(String(url || "")); } catch (e) { return null; }
    if (!/^https?:$/.test(u.protocol)) return null;
    if (SEGMENT_RE.test(u.pathname)) return null;
    var ct = String(contentType || "").toLowerCase();
    var mimeParam = (u.searchParams.get("mime") || "").toLowerCase();
    var effective = ct || mimeParam;
    var extM = u.pathname.match(/\.([a-z0-9]{2,5})$/i);
    var ext = extM ? extM[1].toLowerCase() : "";
    var kind = "";
    if (/^video\//.test(effective) ||
        /^(mp4|webm|mov|mkv|m4v|avi|m3u8|mpd)$/.test(ext) ||
        resourceType === "media" && /^video/.test(mimeParam)) kind = "video";
    else if (/^audio\//.test(effective) ||
        /^(mp3|m4a|ogg|oga|wav|flac|opus|aac)$/.test(ext)) kind = "audio";
    else if (/^image\//.test(effective) ||
        /^(jpg|jpeg|png|gif|webp|avif|bmp|svg)$/.test(ext)) kind = "image";
    else if (resourceType === "media") kind = "video";
    else if (resourceType === "image") kind = "image";
    if (!kind) return null;
    if (kind === "image" && ext === "svg") return null; // icons/logos
    var container = ext ||
      (effective.split("/")[1] || "").split(";")[0]
        .replace("x-mpegurl", "m3u8").replace("dash+xml", "mpd")
        .replace("jpeg", "jpg").replace("mpeg", "mp3")
        .replace("mp4", kind === "audio" ? "m4a" : "mp4");
    var codecM = /codecs\s*=\s*"?([^";]+)/i.exec(ct) ||
                 /codecs\s*=\s*"?([^";]+)/i.exec(mimeParam);
    var codec = codecLabel(codecM ? codecM[1] :
      (u.searchParams.get("codecs") || ""));
    if (!codec && container === "mp4" && kind === "video") codec = "";
    var quality = "";
    var hParam = u.searchParams.get("height") ||
                 u.searchParams.get("h") || "";
    if (/^\d{3,4}$/.test(hParam)) quality = hParam;
    if (!quality) {
      var dimM = (u.pathname + u.search).match(/(\d{3,4})x(\d{3,4})/);
      if (dimM) quality = String(Math.min(+dimM[1], +dimM[2]));
    }
    if (!quality) {
      var pM = (u.pathname + u.search).match(/[^0-9](144|240|360|480|540|720|1080|1440|2160)p[^0-9]/i);
      if (pM) quality = pM[1];
    }
    var itag = u.searchParams.get("itag") || "";
    if (!quality && itag && ITAG_QUALITY[itag]) quality = ITAG_QUALITY[itag];
    var size = parseInt(u.searchParams.get("clen") || "0", 10) || 0;
    var dur = parseFloat(u.searchParams.get("dur") || "0") || 0;
    return { kind: kind, container: container, codec: codec,
             quality: quality, size: size, duration: dur,
             url: cleanNetworkUrl(url) };
  }
  function networkItemName(url, kind, container) {
    var host = "";
    try { host = new URL(String(url || "")).hostname
      .replace(/^www\./, ""); } catch (e) {}
    var label = host.split(".").filter(function (p) {
      return p && !/^(cdn|media|video|static|content|scontent.*|.*fbcdn.*|.*googlevideo.*)$/i.test(p);
    })[0] || "Media";
    var site = { instagram: "Instagram", facebook: "Facebook",
      youtube: "YouTube", googlevideo: "YouTube", whatsapp: "WhatsApp",
      telegram: "Telegram", twitter: "X", x: "X", tiktok: "TikTok" };
    var name = (/instagram/.test(host) ? "Instagram"
      : /fbcdn|facebook/.test(host) ? "Facebook"
      : /googlevideo|youtube/.test(host) ? "YouTube"
      : /whatsapp/.test(host) ? "WhatsApp"
      : site[label.toLowerCase()]) ||
      label.charAt(0).toUpperCase() + label.slice(1);
    var ext = container || (kind === "video" ? "mp4" :
      kind === "audio" ? "mp3" : "jpg");
    return name + "." + ext;
  }

  // ---- Original thumbnail selection ----
  // Priority: the element's own poster, an image inside the same
  // post/message block, a captured frame, the page og/twitter image
  // (only when tied to this item), a network image tied to it.
  // The «ش» logo is the popup's last-resort fallback, never a thumb.
  var THUMB_PRIORITY = { poster: 0, block: 1, frame: 2, og: 3,
                         network: 4, youtube: 1 };
  function chooseThumb(candidates) {
    var best = "", bestRank = 99;
    (candidates || []).forEach(function (c) {
      if (!c || !c.url) return;
      var url = String(c.url);
      if (!/^(https?:|data:image\/|blob:)/i.test(url)) return;
      var rank = THUMB_PRIORITY[c.source];
      if (rank == null) rank = 5;
      if (rank < bestRank) { bestRank = rank; best = url; }
    });
    return best;
  }
  // Exact YouTube video id from a watch/shorts/embed/live/youtu.be
  // URL or from the video's own thumbnail URL. A playlist URL alone
  // has no video id and must never be sent as a single video.
  function youtubeVideoId(url) {
    var m = String(url || "").match(
      /(?:youtube\.com\/(?:watch\?[^#]*\bv=|shorts\/|embed\/|live\/)|youtu\.be\/|i\.ytimg\.com\/vi\/)([A-Za-z0-9_-]{6,})/);
    return m ? m[1] : "";
  }
  function canonicalYoutubeUrl(url) {
    var id = youtubeVideoId(url);
    return id ? "https://www.youtube.com/watch?v=" + id : "";
  }
  // YouTube's own thumbnail for a watch/shorts/embed/live URL.
  function youtubeThumb(url) {
    var id = youtubeVideoId(url);
    return id ? "https://i.ytimg.com/vi/" + id + "/hqdefault.jpg" : "";
  }

  // Document signatures the app must accept as a captured file.
  // The stream path used to reject anything that was not media, so
  // a WhatsApp PDF (%PDF) failed upload and the guard resumed the
  // browser download — the exact bug the user retested.
  function fileSignatureOk(bytes) {
    if (!bytes || bytes.length < 4) return false;
    var b = bytes;
    var head = String.fromCharCode(b[0], b[1], b[2], b[3]);
    if (head === "%PDF") return true;
    if (b[0] === 0x50 && b[1] === 0x4b) return true; // zip/docx/xlsx/pptx/apk/epub
    if (head === "Rar!") return true;
    if (b[0] === 0x37 && b[1] === 0x7a && b[2] === 0xbc && b[3] === 0xaf) return true; // 7z
    if (b[0] === 0xd0 && b[1] === 0xcf && b[2] === 0x11 && b[3] === 0xe0) return true; // OLE doc/xls/ppt
    if (b[0] === 0x1f && b[1] === 0x8b) return true; // gzip
    if (b[0] === 0x4d && b[1] === 0x5a) return true; // exe/msi
    return false;
  }
  // WhatsApp guard match: while a mark-initiated document capture is
  // armed, the first blob download is that document. Filename and
  // referrer are unreliable for blob saves (empty referrer, renamed
  // file), which let the real download slip past the old guard.
  function waGuardMatch(item, arm, now) {
    if (!item || !arm) return false;
    if (now != null && now > arm.until) return false;
    var url = item.finalUrl || item.url || "";
    return /^blob:/i.test(url);
  }

  var api = {
    normalizeUrlKey: normalizeUrlKey,
    groupMediaItems: groupMediaItems,
    filterMediaItems: filterMediaItems,
    formatBytes: formatBytes,
    formatDuration: formatDuration,
    parseExceptions: parseExceptions,
    hostMatchesException: hostMatchesException,
    waFileName: waFileName,
    classifyWhatsAppBlock: classifyWhatsAppBlock,
    parseContentRange: parseContentRange,
    classifyNetworkMedia: classifyNetworkMedia,
    cleanNetworkUrl: cleanNetworkUrl,
    networkItemName: networkItemName,
    codecLabel: codecLabel,
    chooseThumb: chooseThumb,
    youtubeThumb: youtubeThumb,
    youtubeVideoId: youtubeVideoId,
    canonicalYoutubeUrl: canonicalYoutubeUrl,
    fileSignatureOk: fileSignatureOk,
    waGuardMatch: waGuardMatch
  };
  root.SharafMediaUtils = api;
  if (typeof module !== "undefined" && module.exports) module.exports = api;
})(typeof self !== "undefined" ? self : this);
