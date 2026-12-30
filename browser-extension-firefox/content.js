// Sharaf Downloader: logo button above every video + Audio / Video>quality menu
(function () {
  // Stale-page recovery: after an extension reload/update, pages left
  // open keep an ORPHANED old content script — its button/menu still
  // show, but chrome.runtime is dead, so choosing Audio/Video sent
  // nothing. A newer injection must replace it, not return early.
  if (window.__sharafVersion >= 85) return;
  window.__sharafVersion = 85;
  try {
    document.querySelectorAll("[data-sharaf-overlay]").forEach(function (h) { h.remove(); });
  } catch (e) {}

  var QUALITIES = [
    ["best", "Best quality / أعلى جودة"],
    ["1080", "1080p"], ["720", "720p"], ["480", "480p"], ["360", "360p"]
  ];
  var entries = new Map(); // video -> {host, shadow, menu, sub, open}
  var rafPending = false;
  var lastPointer = null; // {x,y} — hover must survive rescans/focus return
  // Story DASH tracks: performance buffer is small/cleared by SPAs, so
  // record fbcdn/cdninstagram/whatsapp media URLs as they stream.
  var storyResources = [];
  try {
    performance.setResourceTimingBufferSize(2000);
    new PerformanceObserver(function (list) {
      list.getEntries().forEach(function (e) {
        if (/(fbcdn|cdninstagram|whatsapp)/i.test(e.name) &&
            (/\.(mp4|m4v)(\?|$)/i.test(e.name) || /[?&](efg|bytestart|bytenend|byteend)=/.test(e.name) ||
             /\/o1\/v\//.test(e.name))) {
          storyResources.push(e.name);
          if (storyResources.length > 300) storyResources.shift();
        }
      });
    }).observe({ type: "resource", buffered: true });
  } catch (e) {}

  function logoUrl() {
    try { return chrome.runtime.getURL("icons/icon48.png"); } catch (e) { return ""; }
  }

  function cleanMediaUrl(h) {
    try {
      var u = new URL(h, location.href);
      // Tracking params make Facebook permalinks huge and can break extractors.
      ["__cft__", "__tn__", "fbclid", "mibextid", "rdid", "share_url"].forEach(function (k) {
        u.searchParams.delete(k);
      });
      Array.from(u.searchParams.keys()).forEach(function (k) {
        if (k.indexOf("__cft__") === 0) u.searchParams.delete(k);
      });
      return u.href;
    } catch (e) { return h; }
  }

  function mediaLinkScore(h) {
    var s = 0;
    if (/\/reel\/\d+/.test(h)) s = 100;
    else if (/\/videos?\/\d+/.test(h)) s = 98;
    else if (/\/watch\/?\?[^#]*\bv=\d+/.test(h) || /[?&]v=\d+/.test(h)) s = 96;
    else if (/\/share\/(v|r)\//.test(h) || /fb\.watch\//.test(h)) s = 94;
    else if (/[?&](video_id|story_fbid)=\d+/.test(h) || /\/permalink\.php/.test(h)) s = 90;
    else if (/\/(status|p|tv|shorts|clip)\/[\w-]+/.test(h)) s = 88;
    else if (/\/posts\/[\w-]+/.test(h)) s = 70;
    else if (/[?&]fbid=\d+/.test(h)) s = 60;
    return s;
  }

  function youtubeIdForElement(el) {
    var U = (typeof SharafMediaUtils !== "undefined") ? SharafMediaUtils : null;
    var idOf = function (u) {
      if (U && U.youtubeVideoId) return U.youtubeVideoId(u || "");
      var m = String(u || "").match(/(?:youtube\.com\/(?:watch\?[^#]*\bv=|shorts\/|embed\/|live\/)|youtu\.be\/|i\.ytimg\.com\/vi\/)([A-Za-z0-9_-]{6,})/);
      return m ? m[1] : "";
    };
    try {
      // The element itself: thumbnail src / poster carries the id.
      var own = [el.currentSrc, el.src, el.poster,
        el.getAttribute && el.getAttribute("poster")];
      for (var i = 0; i < own.length; i++) {
        var id = idOf(own[i]); if (id) return id;
      }
      // Ancestor link (playlist/feed thumbnail wraps in watch?v=...),
      // then the renderer card's own links/thumbnail.
      var node = el;
      for (var d = 0; d < 14 && node; d++) {
        if (node.tagName === "A" && node.href) {
          var aid = idOf(node.href); if (aid) return aid;
        }
        if (node.querySelectorAll && d > 0) {
          var links = node.querySelectorAll("a[href*='/watch'],a[href*='/shorts/']");
          // Only trust a card with exactly one distinct video id.
          var found = "";
          for (var j = 0; j < links.length; j++) {
            var lid = idOf(links[j].href);
            if (lid && found && lid !== found) { found = ""; break; }
            if (lid) found = lid;
          }
          if (found) return found;
          var imgs = node.querySelectorAll("img[src*='i.ytimg.com/vi/']");
          var ifound = "";
          for (var k = 0; k < imgs.length; k++) {
            var iid = idOf(imgs[k].currentSrc || imgs[k].src);
            if (iid && ifound && iid !== ifound) { ifound = ""; break; }
            if (iid) ifound = iid;
          }
          if (ifound) return ifound;
        }
        node = node.parentElement;
      }
    } catch (e) {}
    return "";
  }

  function pageUrlFor(video) {
    // Exact-video URL resolution: page URL for known media sites / blob players,
    // nearest permalink for multi-video feeds, direct file src otherwise.
    var src = video.currentSrc || video.src || "";
    if (!src) {
      var sourceEl = video.querySelector && video.querySelector("source[src]");
      if (sourceEl) src = sourceEl.src || "";
    }
    var host = location.hostname.replace(/^www\./, "");
    if (/(^|\.)youtube\.com$/.test(host) || host === "youtu.be") {
      // Exact clicked video first: on a playlist/feed page the page
      // URL is the playlist, and sending it made the app download
      // the playlist (or a corrupt merged file) instead of the video.
      var elId = youtubeIdForElement(video);
      if (elId) return "https://www.youtube.com/watch?v=" + elId;
      var m = location.href.match(/[?&]v=([\w-]{6,})/) ||
              location.pathname.match(/\/(?:shorts|live|embed)\/([\w-]{6,})/);
      if (m) return "https://www.youtube.com/watch?v=" + m[1];
      return location.href;
    }
    if (/(^|\.)(x|twitter)\.com$/.test(host)) {
      // The video may belong to a QUOTED post inside a text-only outer
      // post (2026-12-26: outer wrgh_1 status had no video at all, so
      // yt-dlp said "No video could be found in this tweet"). Resolve
      // the innermost owner first:
      // 1) a media wrapper link /status/<id>/video|photo/<n> around it;
      var anc = video;
      for (var ai = 0; ai < 20 && anc; ai++) {
        anc = anc.parentElement;
        if (anc && anc.tagName === "A" && anc.href) {
          var mm = anc.href.match(/^(https:\/\/(?:x|twitter)\.com\/[^/]+\/status\/\d+)\/(?:video|photo)\/\d+/);
          if (mm) return mm[1];
        }
      }
      // 2) a quoted-post card (role=link) containing the video: its own
      //    status links identify the quoted author, not the outer post;
      var card = video.closest ? video.closest("[role='link']") : null;
      if (card && card.querySelectorAll) {
        var cls = card.querySelectorAll("a[href*='/status/']");
        for (var ci = 0; ci < cls.length; ci++) {
          var cm = cls[ci].href.match(/^(https:\/\/(?:x|twitter)\.com\/[^/]+\/status\/\d+)/);
          if (cm && cls[ci].querySelector("time")) return cm[1];
        }
        for (var cj = 0; cj < cls.length; cj++) {
          var cm2 = cls[cj].href.match(/^(https:\/\/(?:x|twitter)\.com\/[^/]+\/status\/\d+)/);
          if (cm2) return cm2[1];
        }
      }
      // 3) feed/status pages: nearest timestamp link above the video,
      //    preferring the smallest container that holds both (quoted
      //    header sits closer than the outer post header).
      {
        // Always resolve inside the video's own ARTICLE first. On a
        // status page, "Discover more" can show a quoted video in a
        // different article below; returning location.href there sent
        // the text-only page post (the exact wrgh_1 failure). The
        // article timestamp is the outer quoting post, and the app's
        // gallery-dl quoted-media fallback extracts its video.
        var vr = video.getBoundingClientRect(), bestX = null, bestXd = 1e18, nodeX = video;
        for (var xi = 0; xi < 30 && nodeX; xi++) {
          nodeX = nodeX.parentElement;
          if (!nodeX || !nodeX.querySelectorAll) continue;
          var tls = nodeX.querySelectorAll("a[href*='/status/']");
          for (var xj = 0; xj < tls.length; xj++) {
            if (!tls[xj].querySelector("time")) continue;
            var lr = tls[xj].getBoundingClientRect();
            var dist = Math.abs(vr.top - lr.bottom) + (lr.bottom > vr.top + 4 ? 100000 : 0);
            if (dist < bestXd) { bestXd = dist; bestX = tls[xj].href; }
          }
          if (bestX && (nodeX.tagName === "ARTICLE" || xi > 14)) break;
        }
        if (bestX) return cleanMediaUrl(bestX);
      }
    }
    var known = /(facebook|instagram|tiktok|twitter|x|vimeo|dailymotion|twitch|reddit|pinterest|snapchat|vk|ok\.ru|bilibili|nicovideo|rumble|odysee)\./;
    if (known.test(host)) {
      var pageIsVideo = /\/(videos?|watch|reel|reels|status|p|tv|shorts|clip)\//.test(location.pathname) ||
                        /[?&]v=/.test(location.search);
      if (pageIsVideo) return cleanMediaUrl(location.href);
      // Feed pages (e.g. facebook.com/ home): the clicked video's own
      // permalink is somewhere in its post container, often many levels up
      // and not always an <a> the old 8-level search reached — that sent
      // the bare facebook.com/ root and the app rejected it as a general
      // page. Walk up to the post/article container, score every link by
      // how video-specific it is, prefer the closest strong permalink,
      // and also read data-video-id style attributes Facebook embeds.
      var best = null, bestScore = 0, node = video;
      for (var i = 0; i < 30 && node; i++) {
        node = node.parentElement;
        if (!node) break;
        var idEls = [];
        if (node.getAttribute && (node.getAttribute("data-video-id") || node.getAttribute("data-videoid")))
          idEls.push(node);
        if (node.querySelectorAll)
          idEls = idEls.concat(Array.from(node.querySelectorAll("[data-video-id],[data-videoid]")).slice(0, 4));
        for (var d = 0; d < idEls.length; d++) {
          var vid = idEls[d].getAttribute("data-video-id") || idEls[d].getAttribute("data-videoid");
          if (vid && /^\d{5,}$/.test(vid) && 97 - i > bestScore) {
            bestScore = 97 - i;
            best = "https://www.facebook.com/watch/?v=" + vid;
          }
        }
        var links = node.querySelectorAll ? node.querySelectorAll("a[href]") : [];
        for (var j = 0; j < links.length; j++) {
          var h = links[j].href || "";
          var sc = mediaLinkScore(h);
          if (!sc) continue;
          sc -= i; // closer container wins ties
          if (sc > bestScore) { bestScore = sc; best = cleanMediaUrl(h); }
        }
        if (bestScore >= 90) break;
        var role = node.getAttribute && node.getAttribute("role");
        if (role === "article" && best) break;
        if (role === "article" && i > 12) break;
      }
      if (best) return best;
      // Facebook sometimes exposes no permalink anchor at all (sent the
      // bare facebook.com/ root at 480p). The video id is embedded in
      // the post container markup/attributes — scan ancestors for it.
      if (/facebook\./.test(host)) {
        var scan = video;
        for (var si2 = 0; si2 < 30 && scan; si2++) {
          scan = scan.parentElement;
          if (!scan) break;
          var html = "";
          try { html = (scan.outerHTML || "").slice(0, 200000); } catch (e) {}
          var idm = html.match(/"(?:video_id|videoID|videoId)"\s*:\s*"?(\d{8,})"?/) ||
                    html.match(/\/videos\/(\d{8,})/) ||
                    html.match(/[?&]v=(\d{8,})/) ||
                    html.match(/"ft_ent_identifier"\s*:\s*"?(\d{8,})"?/);
          if (idm) return "https://www.facebook.com/watch/?v=" + idm[1];
          if (scan.getAttribute && scan.getAttribute("role") === "article") break;
        }
      }
      // No permalink found: a direct CDN stream URL still identifies THIS
      // video (the app routes fbcdn/media CDNs to the media engine), and
      // is far better than sending the feed root.
      if (src && /^https?:\/\//.test(src) && src.indexOf("blob:") !== 0) return src;
      return location.href;
    }
    if (src && src.indexOf("blob:") !== 0 && src.indexOf("data:") !== 0 &&
        /\.(mp4|webm|mov|mkv|m4v|mp3|m4a|ogg|wav)(\?|#|$)/i.test(src)) return src;
    if (src && src.indexOf("blob:") !== 0 && src.indexOf("data:") !== 0 &&
        !/\.m3u8|\.mpd|segment|chunk/i.test(src) && src.indexOf("http") === 0 &&
        document.querySelectorAll("video").length > 1) return src;
    return location.href;
  }


  // ---- Image overlay (same hover logo, click = highest image) ----
  function srcsetBest(srcset) {
    var best = "", bestScore = -1;
    String(srcset || "").split(",").forEach(function (part) {
      var bits = part.trim().split(/\s+/);
      if (!bits[0]) return;
      var score = 1, d = bits[1] || "";
      if (/^\d+w$/.test(d)) score = parseInt(d, 10);
      else if (/^[\d.]+x$/.test(d)) score = parseFloat(d) * 1000;
      if (score > bestScore) { bestScore = score; best = bits[0]; }
    });
    return best;
  }
  function highestImageUrl(img) {
    var candidates = [];
    function add(u) { if (u && candidates.indexOf(u) < 0) candidates.push(u); }
    add(srcsetBest(img.getAttribute && img.getAttribute("srcset")));
    var pic = img.closest ? img.closest("picture") : null;
    if (pic) pic.querySelectorAll("source[srcset]").forEach(function (so) {
      add(srcsetBest(so.getAttribute("srcset")));
    });
    ["data-original", "data-full-src", "data-large-src", "data-src"].forEach(function (a) {
      add(img.getAttribute && img.getAttribute(a));
    });
    add(img.currentSrc); add(img.src);
    var link = img.closest ? img.closest("a[href]") : null;
    if (link && /\.(jpe?g|png|webp|gif|avif|bmp)(\?|#|$)/i.test(link.href)) add(link.href);
    var raw = "";
    for (var i = 0; i < candidates.length; i++) {
      try {
        var abs = new URL(candidates[i], location.href).href;
        if (/^https?:\/\//.test(abs)) { raw = abs; break; }
      } catch (e) {}
    }
    if (!raw) return "";
    try {
      var u = new URL(raw), host = u.hostname.toLowerCase();
      if (host.indexOf("twimg.com") >= 0) {
        u.searchParams.set("name", "orig");
        if (!u.searchParams.get("format")) {
          var fm = u.pathname.match(/\.(jpe?g|png|webp)$/i);
          if (fm) u.searchParams.set("format", fm[1].toLowerCase().replace("jpeg", "jpg"));
        }
      }
      if (host.indexOf("fbcdn.net") >= 0 || host.indexOf("cdninstagram.com") >= 0) {
        // Signed CDN URL: dropping stp/ctp breaks validation
        // (HTTP 400 "Max dimensions cannot be validated", seen live).
        // Largest srcset candidate as-is is the highest signed copy.
      }
      if (host.indexOf("googleusercontent.com") >= 0)
        u.pathname = u.pathname.replace(/=[swh]\d+.*$/, "=s0");
      return u.href;
    } catch (e) { return raw; }
  }
  function imageFileName(img, url) {
    var name = "";
    try {
      var u = new URL(url);
      name = decodeURIComponent(u.pathname.split("/").filter(Boolean).pop() || "");
      if (u.hostname.indexOf("twimg.com") >= 0) {
        var fmt = u.searchParams.get("format");
        if (fmt && !/\.[a-z0-9]+$/i.test(name)) name += "." + fmt;
      }
    } catch (e) {}
    if (!/\.(jpe?g|png|webp|gif|avif|bmp|svg)$/i.test(name)) {
      var alt = (img.alt || img.title || "image").replace(/[\\/:*?"<>|]/g, "-").trim().slice(0, 80);
      name = (alt || "image") + ".jpg";
    }
    return name;
  }

  function isStoryPage() {
    return /(^|\.)(facebook|instagram|whatsapp)\.com$/.test(location.hostname) &&
      (/stor(y|ies)/i.test(location.pathname) || /whatsapp/.test(location.hostname));
  }
  function debugLog(text) {
    try { runtimeSend({ type: "sharaf-debug", text: String(text).slice(0, 7000) }, 8000); } catch (e) {}
  }
  function isWhatsApp() { return /(^|\.)whatsapp\.com$/.test(location.hostname); }
  function isFbStoryPage() {
    return /(^|\.)facebook\.com$/.test(location.hostname) &&
      /^\/stories(\/|$)/.test(location.pathname);
  }
  // FB story viewer: neighbouring preview cards also hold media;
  // only the main viewer card (tall) may carry the mark, like IG.
  function isMainFbStoryMedia(el) {
    if (!isFbStoryPage()) return true;
    try { return el.getBoundingClientRect().height >= innerHeight * 0.5; }
    catch (e) { return false; }
  }
  function waStatusId(src) {
    try {
      var key = new URL(src, location.href).searchParams.get("key") || "";
      var m = key.match(/status[@_](?:broadcast_)?([A-Za-z0-9]+)/) ||
              key.match(/([A-Fa-f0-9]{16,})/);
      return m ? m[1].slice(0, 16) : "";
    } catch (e) { return ""; }
  }
  // WhatsApp status/chat video: the element src is a same-origin
  // /stream/video?key=... URL bound to the signed-in session.
  // Sending that URL to the app routed it to yt-dlp's generic
  // extractor, which failed live (2026-12-26: "(24) WhatsApp.mp4"
  // generic error). Fetch the exact element stream in-page instead
  // and upload it; the key names the exact status, never a pool.
  function sendWhatsApp(video, mediaType, quality, btn) {
    scan();
    var vsrc = video.currentSrc || video.src ||
      (video.querySelector && video.querySelector("source[src]") &&
       video.querySelector("source[src]").src) || "";
    debugLog("wa-video type=" + mediaType + " src=" +
      String(vsrc).split("?")[0].slice(0, 120) +
      " statusId=" + (waStatusId(vsrc) || "-") +
      " dur=" + (video.duration || 0) + " " +
      (video.videoWidth || 0) + "x" + (video.videoHeight || 0));
    if (!/^(blob:|https?:)/.test(vsrc)) {
      btn.classList.add("err");
      btn.title = "Sharaf Downloader \u2014 status_not_identified";
      setTimeout(function () { btn.classList.remove("err"); }, 2500);
      return;
    }
    var id = waStatusId(vsrc);
    var name = "WhatsApp status" + (id ? " " + id : "") +
      (mediaType === "audio" ? ".mp3" : ".mp4");
    return uploadCaptured(vsrc, name, mediaType, quality || "best", btn);
  }
  // ---- WhatsApp chat messages (video / voice / document) ----
  // In chat, a video message is a thumbnail (no <video> src until
  // the viewer opens), a voice message's <audio> src is blob:, and
  // a document has no media element at all — so only images got a
  // working mark. Classify the exact message block and capture
  // that item itself, never its thumbnail.
  function waBlockInfo(blk) {
    var testIds = [];
    try {
      blk.querySelectorAll("[data-testid]").forEach(function (el) {
        testIds.push(el.getAttribute("data-testid") || "");
      });
      if (blk.getAttribute && blk.getAttribute("data-testid"))
        testIds.push(blk.getAttribute("data-testid"));
    } catch (e) {}
    var icons = [], labels = [], hasSlider = false;
    try {
      blk.querySelectorAll("[data-icon]").forEach(function (el) {
        icons.push(el.getAttribute("data-icon") || "");
      });
      blk.querySelectorAll("[aria-label]").forEach(function (el) {
        labels.push(el.getAttribute("aria-label") || "");
      });
      blk.querySelectorAll("svg title").forEach(function (el) {
        icons.push(el.textContent || "");
      });
      hasSlider = !!blk.querySelector("[role='slider']");
    } catch (e) {}
    return { text: blk.innerText || blk.textContent || "",
      testIds: testIds, icons: icons, labels: labels,
      hasSlider: hasSlider,
      hasVideo: !!(blk.querySelector && blk.querySelector("video")),
      hasAudio: !!(blk.querySelector && blk.querySelector("audio")),
      hasImg: !!(blk.querySelector && blk.querySelector("img")) };
  }
  function waBlockKind(blk) {
    if (!blk || !isWhatsApp()) return "";
    var info = waBlockInfo(blk);
    if (typeof SharafMediaUtils !== "undefined" &&
        SharafMediaUtils.classifyWhatsAppBlock)
      return SharafMediaUtils.classifyWhatsAppBlock(info);
    return "";
  }
  function waMessageBlock(el) {
    if (!el || !el.closest) return null;
    return el.closest("[data-id]");
  }
  function waWaitFor(fn, timeoutMs) {
    return new Promise(function (resolve) {
      var t0 = Date.now();
      (function poll() {
        var v = null;
        try { v = fn(); } catch (e) {}
        if (v) return resolve(v);
        if (Date.now() - t0 > timeoutMs) return resolve(null);
        setTimeout(poll, 250);
      })();
    });
  }
  async function sendWhatsAppBlock(blk, mediaType, quality, btn) {
    // Video message in chat: open ITS viewer, capture the exact
    // viewer stream, then close the viewer again.
    var inner = blk.querySelector && blk.querySelector("video");
    var innerSrc = inner && (inner.currentSrc || inner.src || "");
    if (inner && /^(blob:|https?:)/.test(innerSrc || "")) {
      sendWhatsApp(inner, mediaType, quality, btn); return;
    }
    btn.classList.add("busy");
    var thumb = blk.querySelector &&
      (blk.querySelector("[data-testid='video-thumb']") ||
       blk.querySelector("img"));
    if (thumb) thumb.click();
    var viewer = await waWaitFor(function () {
      var vids = Array.prototype.slice.call(
        document.querySelectorAll("video"));
      var best = null, bestArea = 0;
      vids.forEach(function (v) {
        if (blk.contains(v)) return;
        var src = v.currentSrc || v.src || "";
        if (!/^(blob:|https?:)/.test(src)) return;
        var r = v.getBoundingClientRect();
        if (r.width * r.height > bestArea) {
          bestArea = r.width * r.height; best = v;
        }
      });
      return best;
    }, 10000);
    btn.classList.remove("busy");
    if (!viewer) {
      btn.classList.add("err");
      btn.title = "Sharaf Downloader \u2014 whatsapp_video_not_opened";
      setTimeout(function () { btn.classList.remove("err"); }, 2500);
      return;
    }
    await sendWhatsApp(viewer, mediaType, quality, btn);
    try {
      document.dispatchEvent(new KeyboardEvent("keydown",
        { key: "Escape", bubbles: true }));
    } catch (e) {}
  }
  function waArmBlobCapture() {
    // Arm the MAIN-world hook, then resolve with the exact blob
    // WhatsApp creates for THIS document download click.
    return new Promise(function (resolve) {
      var id = "wa" + Date.now() + Math.random().toString(36).slice(2, 10);
      var timer = setTimeout(function () {
        window.removeEventListener("message", onMsg); resolve(null);
      }, 20000);
      function onMsg(e) {
        if (e.source !== window) return;
        var d = e.data;
        if (!d || d.__sharafWa !== "blob" || d.id !== id) return;
        clearTimeout(timer);
        window.removeEventListener("message", onMsg);
        resolve(d);
      }
      window.addEventListener("message", onMsg);
      window.postMessage({ __sharafWa: "arm", id: id }, "*");
      // Expose the ack wait so the click happens only after the
      // MAIN-world hook is actually armed (postMessage is async;
      // clicking first raced the hook on fast decrypts).
      waArmAck = new Promise(function (res) {
        var t = setTimeout(function () { res(false); }, 2500);
        function onAck(e) {
          if (e.source !== window) return;
          var d = e.data;
          if (d && d.__sharafWa === "armed" && d.id === id) {
            clearTimeout(t);
            window.removeEventListener("message", onAck);
            res(true);
          }
        }
        window.addEventListener("message", onAck);
      });
    });
  }
  var waArmAck = null;
  function waVoicePlayButton(blk) {
    if (!blk || !blk.querySelector) return null;
    var btn = blk.querySelector(
      "[data-testid='audio-play'], [data-testid='ptt-play'], " +
      "[data-testid='audio-pause'], [data-testid='ptt-pause']");
    if (btn) return btn.closest ? (btn.closest("button,[role='button']") || btn) : btn;
    var icons = blk.querySelectorAll(
      "[data-icon='audio-play'], [data-icon='ptt-play'], " +
      "[data-icon='audio-pause'], [data-icon='ptt-pause']");
    for (var i = 0; i < icons.length; i++) {
      var host = icons[i].closest &&
        icons[i].closest("button,[role='button']");
      if (host) return host;
    }
    var labelled = blk.querySelectorAll("button[aria-label], [role='button'][aria-label]");
    for (var j = 0; j < labelled.length; j++) {
      var lab = labelled[j].getAttribute("aria-label") || "";
      if (/play|pause|voice|audio|تشغيل|إيقاف|صوت/i.test(lab) &&
          !/download|تنزيل|menu|قائمة/i.test(lab))
        return labelled[j];
    }
    // Fallback: the button beside the seek slider is the play control.
    var slider = blk.querySelector("[role='slider']");
    if (slider) {
      var node = slider;
      for (var k = 0; k < 6 && node; k++) {
        node = node.parentElement;
        if (!node || !node.querySelector) continue;
        var cand = node.querySelector("button, [role='button']");
        if (cand && !slider.contains(cand)) return cand;
      }
    }
    return null;
  }
  function waVoiceIsPause(btn) {
    if (!btn) return false;
    var hay = ((btn.getAttribute && btn.getAttribute("aria-label")) || "") +
      " " + ((btn.getAttribute && btn.getAttribute("data-testid")) || "") +
      " " + (btn.innerHTML || "");
    return /pause|إيقاف مؤقت|audio-pause|ptt-pause/i.test(hay);
  }
  function waArmVoiceCapture() {
    return new Promise(function (resolve) {
      var id = "wav" + Date.now() + Math.random().toString(36).slice(2, 10);
      var timer = setTimeout(function () {
        window.removeEventListener("message", onMsg); resolve(null);
      }, 25000);
      function onMsg(e) {
        if (e.source !== window) return;
        var d = e.data;
        if (!d || d.__sharafWaVoice !== "blob" || d.id !== id) return;
        clearTimeout(timer);
        window.removeEventListener("message", onMsg);
        resolve(d);
      }
      window.addEventListener("message", onMsg);
      window.postMessage({ __sharafWaVoice: "arm", id: id }, "*");
      waVoiceAck = new Promise(function (res) {
        var t = setTimeout(function () { res(false); }, 2500);
        function onAck(e) {
          if (e.source !== window) return;
          var d = e.data;
          if (d && d.__sharafWaVoice === "armed" && d.id === id) {
            clearTimeout(t);
            window.removeEventListener("message", onAck);
            res(true);
          }
        }
        window.addEventListener("message", onAck);
      });
    });
  }
  var waVoiceAck = null;
  async function sendWhatsAppFile(blk, btn) {
    var kind = waBlockKind(blk);
    var text = blk.innerText || blk.textContent || "";
    if (kind === "audio" || blk.tagName === "AUDIO") {
      var au = blk.tagName === "AUDIO" ? blk
        : (blk.querySelector && blk.querySelector("audio"));
      var src = au && (au.currentSrc || au.src || "");
      if (!/^(blob:|https?:)/.test(src || "")) {
        // Voice notes have no <audio> in the DOM: WhatsApp decrypts
        // in a worker and plays through a detached Audio(). Arm the
        // MAIN-world play() hook, click THIS record's play control,
        // and capture the exact detached source it plays.
        if (!(await ensureMainHelper()))
          throw new Error("main_helper_missing");
        var voiceP = waArmVoiceCapture();
        if (waVoiceAck) await waVoiceAck;
        var play = waVoicePlayButton(blk);
        debugLog("wa-voice arm play=" + !!play +
          " pause=" + waVoiceIsPause(play));
        if (play && waVoiceIsPause(play)) {
          play.click(); // pause, then play again under the arm
          await new Promise(function (r) { setTimeout(r, 350); });
          play = waVoicePlayButton(blk) || play;
        }
        if (play) play.click();
        var captured = await Promise.race([voiceP, (async function () {
          var domSrc = await waWaitFor(function () {
            var a2 = blk.querySelector && blk.querySelector("audio");
            var s2 = a2 && (a2.currentSrc || a2.src || "");
            return /^(blob:|https?:)/.test(s2 || "") ? s2 : null;
          }, 20000);
          return domSrc ? { url: domSrc } : null;
        })()]);
        src = captured && captured.url || "";
        debugLog("wa-voice captured=" + !!src + " scheme=" +
          String(src).split(":")[0]);
        var au2 = blk.querySelector && blk.querySelector("audio");
        if (au2) { try { au2.pause(); } catch (e) {} }
      }
      if (!/^(blob:|https?:)/.test(src || ""))
        throw new Error("whatsapp_audio_not_found");
      var okA = await uploadCaptured(src, "WhatsApp audio.mp3",
        "audio", "best", btn);
      if (!okA) throw new Error("whatsapp_audio_capture_failed");
      return;
    }
    if (kind === "file") {
      var name = (typeof SharafMediaUtils !== "undefined" &&
                  SharafMediaUtils.waFileName)
        ? SharafMediaUtils.waFileName(text) : "";
      if (!name) throw new Error("whatsapp_file_not_identified");
      if (!(await ensureMainHelper()))
        throw new Error("main_helper_missing");
      // Arm the background download guard too: if WhatsApp still
      // starts a browser blob download, it is PAUSED (not lost)
      // until the app confirms, then cancelled; on failure resumed.
      try { await runtimeSend({ type: "sharaf-wa-file-arm",
        fileName: name }, 5000); } catch (e) {}
      var waDone = async function (ok) {
        try { await runtimeSend({ type: "sharaf-wa-file-done",
          ok: !!ok }, 5000); } catch (e) {}
      };
      var blobP = waArmBlobCapture();
      if (waArmAck) await waArmAck;
      var dl = blk.querySelector &&
        blk.querySelector("[data-testid='document-download'], " +
          "[data-testid='document-thumb'], " +
          "button[aria-label*='ownload'], [role='button'][aria-label*='ownload']");
      if (dl) dl.click();
      var blob = await Promise.race([blobP, (async function () {
        // document-thumb opens the PDF viewer instead of saving;
        // its own download control is the real save trigger.
        for (var i = 0; i < 16; i++) {
          await new Promise(function (r) { setTimeout(r, 500); });
          var vb = document.querySelector(
            "[data-testid='media-viewer'] [data-testid='document-download'], " +
            "[data-testid='media-viewer'] button[aria-label*='ownload'], " +
            "button[aria-label='Download'], [role='button'][aria-label='Download']");
          if (vb && !blk.contains(vb)) { vb.click(); break; }
        }
        return blobP;
      })()]);
      if (!blob || !/^blob:/.test(blob.url || "")) {
        await waDone(false);
        throw new Error("whatsapp_file_not_captured");
      }
      var okF = await uploadCaptured(blob.url, blob.name || name,
        "file", "best", btn);
      await waDone(okF);
      if (!okF) throw new Error("whatsapp_file_capture_failed");
      return;
    }
    throw new Error("unsupported_file_block");
  }

  // ---- Instagram Story: exact item only ----
  // The story viewer streams DASH tracks for the current story AND
  // preloaded neighbours into one performance-resource pool. Picking
  // the highest-bitrate candidate from that pool downloaded the SAME
  // wrong story for four different stories (2026-12-26 evidence:
  // mohamedabdulhamed7 / mohamedshokry_3 / karimzakaria25 /
  // maaloul_ali_ all saved the identical 7,212,316-byte file).
  // The viewer URL carries the exact story media id, so resolve
  // THAT id through Instagram's own media-info endpoint in the
  // user's signed-in session and verify id + username match before
  // sending anything. No match -> error on the mark, never a
  // different story.
  function igStoryInfo() {
    if (!/(^|\.)instagram\.com$/.test(location.hostname)) return null;
    var m = location.pathname.match(/^\/stories\/([^\/]+)\/(\d+)\/?/);
    if (!m) return null;
    return { user: decodeURIComponent(m[1]), id: m[2],
             url: location.origin + "/stories/" + m[1] + "/" + m[2] + "/" };
  }
  function igStoryPageNoId() {
    return /(^|\.)instagram\.com$/.test(location.hostname) &&
      /^\/stories(\/|$)/.test(location.pathname) && !igStoryInfo();
  }
  async function igStoryMedia(info) {
    var r = await fetch(location.origin + "/api/v1/media/" + info.id + "/info/",
      { credentials: "include",
        headers: { "x-ig-app-id": "936619743392459",
                   "x-requested-with": "XMLHttpRequest" } });
    if (!r.ok) throw new Error("story_info_http_" + r.status);
    var d = await r.json();
    var it = d && d.items && d.items[0];
    if (!it) throw new Error("story_not_found");
    var pk = String(it.pk || String(it.id || "").split("_")[0] || "");
    if (pk && pk !== info.id) throw new Error("story_mismatch");
    var un = it.user && it.user.username;
    if (un && un.toLowerCase() !== info.user.toLowerCase())
      throw new Error("story_mismatch");
    return it;
  }
  function pickIgVideoVersion(it, quality) {
    var vs = (it.video_versions || []).filter(function (v) { return v && v.url; });
    if (!vs.length) return null;
    vs.sort(function (a, b) {
      return ((b.width || 0) * (b.height || 0)) - ((a.width || 0) * (a.height || 0));
    });
    if (quality && quality !== "best") {
      var q = parseInt(quality, 10);
      var under = vs.filter(function (v) {
        return Math.min(v.width || 99999, v.height || 99999) <= q;
      });
      if (under.length) return under[0];
      return vs[vs.length - 1];
    }
    return vs[0];
  }
  function pickIgImageCandidate(it) {
    var cs = (((it.image_versions2 || {}).candidates) || [])
      .filter(function (c) { return c && c.url; });
    cs.sort(function (a, b) {
      return ((b.width || 0) * (b.height || 0)) - ((a.width || 0) * (a.height || 0));
    });
    return cs[0] || null;
  }
  function igStoryFail(btn, e) {
    btn.classList.remove("busy"); btn.classList.add("err");
    btn.title = "Sharaf Downloader \u2014 " + String((e && e.message) || e);
    setTimeout(function () { btn.classList.remove("err"); }, 2500);
  }
  async function sendIgStory(mediaType, quality, btn) {
    var info = igStoryInfo();
    btn.classList.add("busy");
    try {
      if (!info) throw new Error("story_not_identified");
      var it = await igStoryMedia(info);
      var v = pickIgVideoVersion(it, quality);
      if (!v) throw new Error("story_has_no_video");
      var name = info.user + " story " + info.id +
        (mediaType === "audio" ? ".mp3" : ".mp4");
      var resp = await runtimeSend({ type: "sharaf-download", url: v.url,
        referer: info.url, pageUrl: info.url, srcUrl: "",
        fileName: name, mediaType: mediaType,
        quality: quality || "best" }, 30000);
      if (!resp || !resp.ok) throw new Error((resp && resp.error) || "app_not_reachable");
      btn.classList.remove("busy"); btn.classList.add("ok");
      setTimeout(function () { btn.classList.remove("ok"); }, 1800);
    } catch (e) { igStoryFail(btn, e); }
  }
  async function sendIgStoryImage(btn) {
    var info = igStoryInfo();
    btn.classList.add("busy");
    try {
      if (!info) throw new Error("story_not_identified");
      var it = await igStoryMedia(info);
      var c = pickIgImageCandidate(it);
      if (!c) throw new Error("story_has_no_image");
      var resp = await runtimeSend({ type: "sharaf-download", url: c.url,
        referer: info.url, pageUrl: info.url, srcUrl: "",
        fileName: info.user + " story " + info.id + ".jpg",
        mediaType: "image", quality: "best" }, 30000);
      if (!resp || !resp.ok) throw new Error((resp && resp.error) || "app_not_reachable");
      btn.classList.remove("busy"); btn.classList.add("ok");
      setTimeout(function () { btn.classList.remove("ok"); }, 1800);
    } catch (e) { igStoryFail(btn, e); }
  }

  // On the IG story viewer the neighbouring users' preview cards
  // also contain <video>/<img> elements and got marks; clicking a
  // preview mark while the URL names the open story is exactly how
  // "another account's story" downloaded. Only the main viewer
  // media (tall, ~full height) may carry the mark there.
  function isMainIgStoryMedia(el) {
    if (!igStoryInfo() && !igStoryPageNoId()) return true;
    try {
      var r = el.getBoundingClientRect();
      return r.height >= innerHeight * 0.6;
    } catch (e) { return false; }
  }
  async function ensureMainHelper() {
    for (var i = 0; i < 10; i++) {
      var pong = await mainRequest({ __sharafTg: "ping" }, 700);
      if (pong) return true;
      await runtimeSend({ type: "sharaf-inject-telegram-main" }, 8000);
      await new Promise(function (res) { setTimeout(res, 500); });
    }
    return false;
  }
  async function uploadCaptured(src, name, mediaType, quality, btn) {
    // Blob/MSE media (Facebook/Instagram/WhatsApp stories) can only
    // be fetched in the page (MAIN) world where the blob was made.
    if (/^blob:/.test(src) || isStoryPage()) {
      btn.classList.add("busy");
      try {
        if (!(await ensureMainHelper())) throw new Error("main_helper_missing");
        await streamDownloadViaMain(src, name, mediaType, quality || "best",
          { itemId: "", url: location.href, trimSeconds: 0 }, { url: location.href });
        btn.classList.remove("busy"); btn.classList.add("ok");
        setTimeout(function () { btn.classList.remove("ok", "err"); }, 1800);
        return true;
      } catch (e) {
        btn.classList.remove("busy"); btn.classList.add("err");
        btn.title = "Sharaf Downloader — " + String((e && e.message) || e);
        debugLog("capture-fail " + location.hostname + " " + mediaType +
          " src=" + String(src).split("?")[0].slice(0, 110) +
          " err=" + String((e && e.message) || e));
        setTimeout(function () { btn.classList.remove("ok", "err"); }, 1800);
        return false;
      }
    }
    btn.classList.add("busy");
    var uploadId = "cap" + Date.now() + Math.random().toString(36).slice(2, 10);
    try {
      var r = await fetch(src, { credentials: "include" });
      if (!r.ok && r.status !== 206) throw new Error("http_" + r.status);
      var buf = await r.arrayBuffer();
      if (!buf.byteLength) throw new Error("empty");
      var start = await runtimeSend({ type: "sharaf-upload-start", uploadId: uploadId,
        itemId: "", url: location.href, fileName: name, mediaType: mediaType,
        quality: quality || "best", totalBytes: buf.byteLength }, 30000);
      if (!start.ok) throw new Error(start.error || "upload_start_failed");
      var index = 0;
      for (var off = 0; off < buf.byteLength; off += 262144) {
        var part = buf.slice(off, off + 262144);
        var cr = await runtimeSend({ type: "sharaf-upload-chunk", uploadId: uploadId,
          itemId: "", index: index++, data: bufToBase64(part) }, 60000);
        if (!cr.ok) throw new Error(cr.error || "upload_chunk_failed");
      }
      var fin = await runtimeSend({ type: "sharaf-upload-finish", uploadId: uploadId,
        itemId: "" }, 180000);
      if (!fin.ok) throw new Error(fin.error || "upload_finish_failed");
      btn.classList.remove("busy"); btn.classList.add("ok");
      setTimeout(function () { btn.classList.remove("ok", "err"); }, 1800);
      return true;
    } catch (e) {
      btn.classList.remove("busy"); btn.classList.add("err");
      btn.title = "Sharaf Downloader — " + String((e && e.message) || e);
      try { runtimeSend({ type: "sharaf-upload-abort", uploadId: uploadId, itemId: "",
        error: String((e && e.message) || e) }, 10000); } catch (_) {}
      setTimeout(function () { btn.classList.remove("ok", "err"); }, 1800);
      return false;
    }
  }
  // File/document/audio/voice message overlay (Telegram Web): the
  // block has no <video>/<img> for the mark to sit on, so the mark
  // sits on the message block itself and the app fetches the exact
  // message file through TDLib (original file, fresh copy).
  async function sendFile(block, btn) {
    btn.classList.add("busy");
    try {
      var text = (block.innerText || block.textContent || "");
      if (isWhatsApp()) {
        await sendWhatsAppFile(block, btn);
        btn.classList.remove("busy"); btn.classList.add("ok");
        setTimeout(function () { btn.classList.remove("ok"); }, 1800);
        return;
      }
      var isAudio = block.tagName === "AUDIO" ||
        /\.(mp3|ogg|oga|wav|flac|m4a|opus|aac)(\s|$)/i.test(text) ||
        !!(block.querySelector && block.querySelector("audio"));
      if (/(^|\.)telegram\.org$/.test(location.hostname)) {
        var info = telegramInfo(block);
        if (!info.messageId || (!info.chatId && !info.username))
          throw new Error("message_not_identified");
        var st = await runtimeSend({ type: "sharaf-telegram-status" }, 8000);
        if (!st || !st.configured) throw new Error("telegram_login_needed");
        var r = await runtimeSend({ type: "sharaf-download", url: info.url,
          referer: location.href, pageUrl: location.href, srcUrl: "",
          mediaType: isAudio ? "audio" : "video", quality: "best" }, 30000);
        if (!r || !r.ok) throw new Error((r && r.error) || "app_not_reachable");
      } else if (block.tagName === "AUDIO" && /^blob:/.test(block.currentSrc || block.src || "")) {
        var okA = await uploadCaptured(block.currentSrc || block.src,
          "Audio.mp3", "audio", "best", btn);
        if (!okA) throw new Error("audio_capture_failed");
        btn.classList.remove("busy"); btn.classList.add("ok");
        setTimeout(function () { btn.classList.remove("ok"); }, 1800);
        return;
      } else if (block.tagName === "AUDIO" && /^https?:\/\//.test(block.currentSrc || block.src || "")) {
        var r2 = await runtimeSend({ type: "sharaf-download",
          url: block.currentSrc || block.src, referer: location.href,
          pageUrl: location.href, srcUrl: "", mediaType: "audio",
          quality: "best" }, 30000);
        if (!r2 || !r2.ok) throw new Error((r2 && r2.error) || "app_not_reachable");
      } else throw new Error("unsupported_file_block");
      btn.classList.remove("busy"); btn.classList.add("ok");
      btn.title = "Sharaf Downloader";
      setTimeout(function () { btn.classList.remove("ok"); }, 1800);
    } catch (e) {
      btn.classList.remove("busy"); btn.classList.add("err");
      btn.title = "Sharaf Downloader — " + String((e && e.message) || e);
      setTimeout(function () { btn.classList.remove("err"); }, 2500);
    }
  }
  async function sendImage(img, btn) {
    scan();
    if (isFbStoryPage() && !isMainFbStoryMedia(img)) {
      igStoryFail(btn, new Error("story_not_identified")); return;
    }
    if (igStoryInfo() || igStoryPageNoId()) {
      if (!isMainIgStoryMedia(img)) { igStoryFail(btn, new Error("story_not_identified")); return; }
      sendIgStoryImage(btn); return;
    }
    // Telegram Web photo: the page only holds a blob thumbnail; the
    // original largest size comes from the app's TDLib login via the
    // exact message link (same route as Telegram video/audio).
    if (/(^|\.)telegram\.org$/.test(location.hostname)) {
      var info = telegramInfo(img);
      if (info.messageId && (info.chatId || info.username)) {
        btn.classList.add("busy");
        try {
          var st = await runtimeSend({ type: "sharaf-telegram-status" }, 8000);
          if (st && st.configured) {
            var r = await runtimeSend({ type: "sharaf-download", url: info.url,
              referer: location.href, pageUrl: location.href, srcUrl: "",
              mediaType: "image", quality: "best" }, 30000);
            if (!r || !r.ok) throw new Error((r && r.error) || "app_not_reachable");
            btn.classList.remove("busy"); btn.classList.add("ok");
            setTimeout(function () { btn.classList.remove("ok"); }, 1800);
            return;
          }
        } catch (e) {
          btn.classList.remove("busy"); btn.classList.add("err");
          btn.title = "Sharaf Downloader — " + String((e && e.message) || e);
          setTimeout(function () { btn.classList.remove("err"); }, 2500);
          return;
        }
      }
      // No message id (e.g. story viewer): capture the blob itself.
    }
    var direct = img.currentSrc || img.src || "";
    if (isWhatsApp() || isFbStoryPage())
      debugLog((isWhatsApp() ? "wa" : "fb-story") + "-image src=" +
        String(direct).split("?")[0].slice(0, 140) + " " +
        (img.naturalWidth || 0) + "x" + (img.naturalHeight || 0));
    if (/^blob:/.test(direct) || (isStoryPage() && /^https?:\/\//.test(direct))) {
      var imgName = isWhatsApp()
        ? "WhatsApp status" + (waStatusId(direct) ? " " + waStatusId(direct) : "") + ".jpg"
        : isFbStoryPage() ? "Facebook story.jpg"
        : imageFileName(img, direct);
      uploadCaptured(direct, imgName, "image", "best", btn).then(function (ok) {
        if (!ok && /^https?:\/\//.test(direct)) {
          // Signed CDN image: app segmented engine as fallback.
          runtimeSend({ type: "sharaf-download", url: direct,
            referer: location.href, pageUrl: location.href, srcUrl: direct,
            fileName: imgName, mediaType: "image", quality: "best" }, 30000);
        }
      });
      return;
    }
    var url = highestImageUrl(img);
    if (!url) { btn.classList.add("err"); return; }
    btn.classList.add("busy");
    runtimeSend({ type: "sharaf-download", url: url, referer: location.href,
      pageUrl: location.href, srcUrl: img.currentSrc || img.src || "",
      fileName: imageFileName(img, url), mediaType: "image", quality: "best" })
      .then(function (resp) {
        btn.classList.remove("busy");
        btn.classList.add(resp && resp.ok ? "ok" : "err");
        setTimeout(function () { btn.classList.remove("ok", "err"); }, 1800);
      });
  }
  async function sendThumbnail(video, btn) {
    // Third menu choice on videos: the video's image/thumbnail at
    // the highest available quality, as a real image file.
    scan();
    if (isFbStoryPage() && !isMainFbStoryMedia(video)) {
      igStoryFail(btn, new Error("story_not_identified")); return;
    }
    if (igStoryInfo() || igStoryPageNoId()) {
      if (!isMainIgStoryMedia(video)) { igStoryFail(btn, new Error("story_not_identified")); return; }
      sendIgStoryImage(btn); return;
    }
    if (/(^|\.)telegram\.org$/.test(location.hostname)) {
      var info = telegramInfo(video);
      var storyT = telegramStoryInfo(video);
      if (storyT && (storyT.peer || storyT.name)) {
        btn.classList.add("busy");
        try {
          var stT = await runtimeSend({ type: "sharaf-telegram-status" }, 8000);
          if (!stT || !stT.configured) throw new Error("telegram_login_needed");
          var rT = await runtimeSend({ type: "sharaf-download", url: storyT.url,
            referer: location.href, pageUrl: location.href, srcUrl: "",
            mediaType: "image", quality: "best" }, 30000);
          if (!rT || !rT.ok) throw new Error((rT && rT.error) || "app_not_reachable");
          btn.classList.remove("busy"); btn.classList.add("ok");
          setTimeout(function () { btn.classList.remove("ok"); }, 1800);
          return;
        } catch (e) {
          btn.classList.remove("busy"); btn.classList.add("err");
          btn.title = "Sharaf Downloader \u2014 " + String((e && e.message) || e);
          setTimeout(function () { btn.classList.remove("err"); }, 2500);
          return;
        }
      }
      if (info.messageId && (info.chatId || info.username)) {
        btn.classList.add("busy");
        try {
          var st = await runtimeSend({ type: "sharaf-telegram-status" }, 8000);
          if (!st || !st.configured) throw new Error("telegram_login_needed");
          var r = await runtimeSend({ type: "sharaf-download", url: info.url,
            referer: location.href, pageUrl: location.href, srcUrl: "",
            mediaType: "image", quality: "best" }, 30000);
          if (!r || !r.ok) throw new Error((r && r.error) || "app_not_reachable");
          btn.classList.remove("busy"); btn.classList.add("ok");
          setTimeout(function () { btn.classList.remove("ok"); }, 1800);
          return;
        } catch (e) {
          btn.classList.remove("busy"); btn.classList.add("err");
          btn.title = "Sharaf Downloader \u2014 " + String((e && e.message) || e);
          setTimeout(function () { btn.classList.remove("err"); }, 2500);
          return;
        }
      }
    }
    var vr = video.getBoundingClientRect();
    var bestImg = null, bestArea = 0;
    document.querySelectorAll("img").forEach(function (im) {
      var r = im.getBoundingClientRect();
      if (r.width >= 90 && r.height >= 55 && rectOverlapRatio(r, vr) > 0.5 &&
          r.width * r.height > bestArea) { bestArea = r.width * r.height; bestImg = im; }
    });
    var url = bestImg ? highestImageUrl(bestImg) : "";
    var direct = bestImg ? (bestImg.currentSrc || bestImg.src || "") : "";
    if (!url && video.poster) {
      try { url = new URL(video.poster, location.href).href; } catch (e) {}
      if (!/^https?:\/\//.test(url)) { direct = url; url = ""; }
    }
    if (!url && !/^blob:/.test(direct)) {
      var yt = (pageUrlFor(video) + " " + location.href)
        .match(/(?:youtube\.com\/(?:watch\?[^#]*v=|shorts\/|embed\/)|youtu\.be\/)([A-Za-z0-9_-]{6,})/);
      if (yt) url = "https://i.ytimg.com/vi/" + yt[1] + "/maxresdefault.jpg";
    }
    if (!url && !/^blob:/.test(direct) && !isFbStoryPage()) {
      var og = document.querySelector("meta[property='og:image']");
      if (og && /^https?:\/\//.test(og.content || "")) url = og.content;
    }
    if (isWhatsApp() && (/^blob:/.test(direct) || /^https?:\/\//.test(direct || url))) {
      uploadCaptured(/^blob:/.test(direct) ? direct : (url || direct),
        "WhatsApp status.jpg", "image", "best", btn); return;
    }
    if (/^blob:/.test(direct) && !url) {
      uploadCaptured(direct, "thumbnail.jpg", "image", "best", btn); return;
    }

    if (!url && isFbStoryPage()) {
      // No poster in DOM (live thumbnail_not_found): capture the
      // exact frame the user is looking at; if the canvas is
      // tainted, send the card permalink as image and the app
      // extracts a frame from the downloaded video.
      try {
        var cv = document.createElement("canvas");
        cv.width = video.videoWidth || 720;
        cv.height = video.videoHeight || 1280;
        cv.getContext("2d").drawImage(video, 0, 0, cv.width, cv.height);
        var cblob = await new Promise(function (res) {
          cv.toBlob(res, "image/jpeg", 0.92); });
        if (cblob && cblob.size > 0) {
          uploadCaptured(URL.createObjectURL(cblob),
            "Facebook story.jpg", "image", "best", btn);
          return;
        }
        throw new Error("canvas_empty");
      } catch (e) {
        debugLog("fb-story-thumb canvas err=" +
          String((e && e.message) || e));
      }
    }
    if (!url) {
      btn.classList.add("err");
      btn.title = "Sharaf Downloader \u2014 thumbnail_not_found";
      setTimeout(function () { btn.classList.remove("err"); }, 2500);
      return;
    }
    btn.classList.add("busy");
    runtimeSend({ type: "sharaf-download", url: url, referer: location.href,
      pageUrl: location.href, srcUrl: direct,
      fileName: imageFileName(bestImg || { alt: "thumbnail" }, url),
      mediaType: "image", quality: "best" })
      .then(function (resp) {
        btn.classList.remove("busy");
        btn.classList.add(resp && resp.ok ? "ok" : "err");
        if (!(resp && resp.ok))
          btn.title = "Sharaf Downloader \u2014 " + ((resp && resp.error) || "app_not_reachable");
        setTimeout(function () { btn.classList.remove("ok", "err"); }, 1800);
      });
  }
  function rectOverlapRatio(a, b) {
    var w = Math.min(a.right, b.right) - Math.max(a.left, b.left);
    var h = Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top);
    if (w <= 0 || h <= 0) return 0;
    var minArea = Math.min(a.width * a.height, b.width * b.height);
    return minArea > 0 ? (w * h) / minArea : 0;
  }
  function overlapsVideo(img) {
    // A video's poster/thumbnail <img> sits on the same rect as the
    // <video>: it must NOT get its own mark (two stacked marks).
    // The video mark's menu offers the image as a third choice.
    try {
      var r = img.getBoundingClientRect();
      var vids = document.querySelectorAll("video");
      for (var i = 0; i < vids.length; i++) {
        var vr = vids[i].getBoundingClientRect();
        if (vr.width >= 120 && vr.height >= 68 && rectOverlapRatio(r, vr) > 0.6)
          return true;
      }
    } catch (e) {}
    return false;
  }
  function isTelegramFileBlock(blk) {
    if (!blk) return false;
    var text = blk.innerText || blk.textContent || "";
    return /\.(pdf|zip|rar|7z|docx?|xlsx?|pptx?|mp3|ogg|oga|wav|flac|m4a|opus|aac|apk|exe|msi|txt|csv|epub)(\s|$)/i.test(text) ||
      !!(blk.querySelector && blk.querySelector(".Document, .Audio, .Voice, [class*='document' i], [class*='audio' i], [class*='voice' i]"));
  }
  function eligibleImage(img) {
    try {
      var r = img.getBoundingClientRect();
      if (r.width < 110 || r.height < 70) return false;
      if (overlapsVideo(img)) return false;
      // A document/audio message's thumbnail image must not steal
      // the mark: the file block gets the single mark instead.
      if (/(^|\.)telegram\.org$/.test(location.hostname) && img.closest &&
          isTelegramFileBlock(img.closest("[data-message-id]"))) return false;
      if (isWhatsApp() && img.closest) {
        var waBlk = waMessageBlock(img);
        if (waBlk && waBlockKind(waBlk)) return false;
      }
      if (r.bottom < -1200 || r.top > innerHeight + 1200) return false;
      var src = img.currentSrc || img.src || "";
      if (!/^(https?:|blob:)/.test(src) && !img.getAttribute("srcset")) return false;
      var cs = getComputedStyle(img);
      return cs.display !== "none" && cs.visibility !== "hidden" && Number(cs.opacity) > 0.05;
    } catch (e) { return false; }
  }

  // ---- Telegram Web capture ----
  // Telegram Web serves media through its service worker at
  // /a|k/progressive/document... URLs. fetch() from this isolated
  // content-script world BYPASSES that service worker and receives
  // the SPA HTML — that is why overlay capture kept failing. Ranges
  // are therefore fetched by the MAIN-world helper (telegram-main),
  // which runs in the page world inside the user's signed-in
  // session, and streamed chunk-by-chunk to the app (the item and
  // its progress appear immediately; nothing waits for the whole
  // file to sit in page memory first).
  function telegramInfo(video) {
    var chatId = null, m = location.hash.match(/-100(\d+)/);
    if (m) chatId = m[1];
    var username = null, um = location.hash.match(/@([A-Za-z0-9_]{4,})/);
    if (um) username = um[1];
    var messageId = null, title = "", node = video;
    for (var i = 0; i < 25 && node; i++) {
      // File/document entries ARE the [data-message-id] block itself,
      // so check the element before walking to its parents.
      if (!messageId && node.getAttribute) {
        var mid = node.getAttribute("data-message-id") || node.getAttribute("data-mid") ||
                  node.getAttribute("data-messageid");
        if (!mid && node.id) { var im = node.id.match(/message[-_]?(\d+)/i); if (im) mid = im[1]; }
        if (mid && /^\d+$/.test(mid)) messageId = mid;
      }
      if (!title && node.innerText && node.innerText.length > 3 && node.innerText.length < 400 &&
          node.querySelector && node.querySelector("video") === video)
        title = node.innerText.split("\n").filter(Boolean)[0] || "";
      if (messageId && title) break;
      node = node.parentElement;
    }
    if (!title) title = (document.title || "Telegram video").trim();
    var url = chatId && messageId ? "https://t.me/c/" + chatId + "/" + messageId
      : (username && messageId ? "https://t.me/" + username + "/" + messageId
      : location.href);
    return { url: url, title: title.slice(0, 80), chatId: chatId,
      messageId: messageId, username: username };
  }

  function bufToBase64(buf) {
    var bytes = new Uint8Array(buf), bin = "", step = 32768;
    for (var i = 0; i < bytes.length; i += step)
      bin += String.fromCharCode.apply(null, bytes.subarray(i, i + step));
    return btoa(bin);
  }

  function runtimeSendOnce(msg, timeoutMs) {
    return new Promise(function (resolve) {
      var settled = false;
      var timer = setTimeout(function () {
        if (!settled) { settled = true; resolve({ ok: false, error: "timeout" }); }
      }, timeoutMs || 8000);
      try {
        chrome.runtime.sendMessage(msg, function (r) {
          if (settled) return; settled = true; clearTimeout(timer);
          var err = null;
          try { err = chrome.runtime.lastError; } catch (e) { err = e; }
          if (err) resolve({ ok: false, error: String(err.message || err) });
          else resolve(r || { ok: false, error: "no_response" });
        });
      } catch (e) {
        if (!settled) { settled = true; clearTimeout(timer); resolve({ ok: false, error: String(e) }); }
      }
    });
  }
  async function runtimeSend(msg, timeoutMs) {
    // Service worker may be asleep on a long-open page: first message
    // wakes it; retry once. Upload chunks are idempotent in the app,
    // so a retry after a lost response cannot corrupt the file.
    var r = await runtimeSendOnce(msg, timeoutMs);
    if (!r.ok && /timeout|no_response|Receiving end|Could not establish|port closed/i.test(r.error || "")) {
      await new Promise(function (res) { setTimeout(res, 500); });
      r = await runtimeSendOnce(msg, timeoutMs);
    }
    return r;
  }

  function looksLikeMediaStart(buf) {
    if (!buf || buf.byteLength < 16) return false;
    var b = new Uint8Array(buf.slice(0, 16));
    var tag = String.fromCharCode(b[4], b[5], b[6], b[7]);
    return String.fromCharCode(b[0],b[1],b[2],b[3]) === "SHAR" || tag === "ftyp" || tag === "moov" || tag === "mdat" || tag === "free" ||
      tag === "skip" || tag === "wide" ||
      (b[0] === 0x1a && b[1] === 0x45) || // webm/mkv
      (b[0] === 0x4f && b[1] === 0x67 && b[2] === 0x67) || // ogg
      (b[0] === 0x49 && b[1] === 0x44 && b[2] === 0x33) || // mp3 id3
      (b[0] === 0xff && (b[1] & 0xe0) === 0xe0) || // mp3/aac frame sync
      (b[0] === 0xff && b[1] === 0xd8 && b[2] === 0xff) || // jpeg (Telegram photos/stories)
      (b[0] === 0x89 && b[1] === 0x50 && b[2] === 0x4e && b[3] === 0x47) || // png
      (b[0] === 0x47 && b[1] === 0x49 && b[2] === 0x46) || // gif
      (b[0] === 0x52 && b[1] === 0x49 && b[2] === 0x46 && b[3] === 0x46 &&
       b[8] === 0x57 && b[9] === 0x45 && b[10] === 0x42 && b[11] === 0x50) || // webp
      (b[0] === 0x42 && b[1] === 0x4d); // bmp
  }

  // ---- MAIN-world range bridge ----
  var tgPending = new Map();
  var tgStreamHandlers = new Map();
  window.addEventListener("message", function (e) {
    if (e.source !== window) return;
    var d = e.data;
    if (!d || typeof d !== "object" || !d.id) return;
    if (d.__sharafTg === "stream-meta" || d.__sharafTg === "stream-chunk" ||
        d.__sharafTg === "stream-end") {
      if (d.version !== 16) return;
      var h = tgStreamHandlers.get(d.id);
      if (h) h(d);
      return;
    }
    if (d.__sharafTg !== "range-result" && d.__sharafTg !== "pong") return;
    if (d.version !== 16) return; // stale helper from before a reload
    var p = tgPending.get(d.id);
    if (p) { tgPending.delete(d.id); p(d); }
  });
  function mainRequest(msg, timeoutMs) {
    return new Promise(function (resolve) {
      var id = "tg" + Date.now() + Math.random().toString(36).slice(2, 10);
      msg.id = id;
      var timer = setTimeout(function () {
        if (tgPending.delete(id)) resolve(null);
      }, timeoutMs || 90000);
      tgPending.set(id, function (d) { clearTimeout(timer); resolve(d); });
      window.postMessage(msg, "*");
    });
  }
  async function ensureTelegramMain() {
    // Helper present AND Telegram's service worker controlling the
    // page: without the controller, progressive fetches reach the
    // real server and return 302/HTML instead of media ranges.
    for (var i = 0; i < 25; i++) {
      var pong = await mainRequest({ __sharafTg: "ping" }, 700);
      if (pong && pong.controller) return true;
      if (!pong)
        await runtimeSend({ type: "sharaf-inject-telegram-main" }, 8000);
      await new Promise(function (res) { setTimeout(res, 1000); });
    }
    var last = await mainRequest({ __sharafTg: "ping" }, 700);
    return !!(last && last.controller);
  }
  async function fetchRangeAny(src, start, end) {
    if (/(fbcdn\.net|cdninstagram\.com|whatsapp\.net)\//.test(src)) {
      var resp = await runtimeSend(
        { type: "sharaf-fetch-range", url: src, start: start, end: end }, 60000);
      if (!resp || !resp.ok) throw new Error((resp && resp.error) || ("http_" + (resp && resp.status)));
      var bin = atob(resp.b64 || ""), bytes = new Uint8Array(bin.length);
      for (var i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
      return { ok: true, status: resp.status, type: resp.type,
               contentRange: resp.contentRange, contentLength: resp.contentLength,
               buf: bytes.buffer };
    }
    var isTgStream = /web\\.telegram\\.org\/[ak]\/progressive\//.test(src) ||
                     src.indexOf("blob:") === 0;
    if (isTgStream) {
      var d = await mainRequest(
        { __sharafTg: "fetch-range", url: src, start: start, end: end }, 120000);
      if (!d) throw new Error("main_helper_timeout");
      if (!d.ok) throw new Error((d.error || ("http_" + d.status)) +
        (d.controller ? "" : "_no_sw_controller") +
        (d.location ? "_to_" + String(d.location).split("?")[0].slice(-60) : ""));
      return d;
    }
    var r = await fetch(src, { credentials: "include",
      headers: { Range: "bytes=" + start + "-" + end } });
    if (!r.ok && r.status !== 206) throw new Error("http_" + r.status);
    return { ok: true, status: r.status, type: r.headers.get("content-type") || "",
             contentRange: r.headers.get("content-range") || "",
             contentLength: r.headers.get("content-length") || "",
             buf: await r.arrayBuffer() };
  }

  function progressiveEntries() {
    var out = [];
    try {
      performance.getEntriesByType("resource").forEach(function (e) {
        if (/web\\.telegram\\.org\/[ak]\/progressive\//.test(e.name) &&
            out.indexOf(e.name) < 0) out.push(e.name);
      });
    } catch (e) {}
    return out;
  }

  async function telegramCandidates(video) {
    var before = progressiveEntries();
    var wasMuted = video.muted, wasPaused = video.paused;
    try {
      video.muted = true; video.preload = "auto";
      try { await video.play(); } catch (e) {}
      // Wait for the player to mint/refresh its progressive stream.
      for (var i = 0; i < 16; i++) {
        var cur = video.currentSrc || video.src || "";
        var now = progressiveEntries();
        var fresh = now.filter(function (u) { return before.indexOf(u) < 0; });
        if (/\/progressive\//.test(cur) || fresh.length) break;
        await new Promise(function (res) { setTimeout(res, 400); });
      }
    } catch (e) {}
    if (wasPaused) { try { video.pause(); } catch (e) {} }
    video.muted = wasMuted;
    var after = progressiveEntries();
    var freshEntries = after.filter(function (u) { return before.indexOf(u) < 0; }).reverse();
    var oldEntries = after.filter(function (u) { return before.indexOf(u) >= 0; }).reverse();
    var ordered = [];
    [video.currentSrc, video.src].forEach(function (u) {
      if (u && /\/progressive\//.test(u) && ordered.indexOf(u) < 0) ordered.push(u);
    });
    var sourceEl = video.querySelector && video.querySelector("source[src]");
    if (sourceEl && sourceEl.src && /\/progressive\//.test(sourceEl.src) &&
        ordered.indexOf(sourceEl.src) < 0) ordered.push(sourceEl.src);
    freshEntries.concat(oldEntries).forEach(function (u) {
      if (ordered.indexOf(u) < 0) ordered.push(u);
    });
    [video.currentSrc, video.src].forEach(function (u) {
      if (u && ordered.indexOf(u) < 0) ordered.push(u);
    });
    // Only streams belonging to THIS video may be imported: its own
    // src, or progressive entries minted while it was playing.
    ordered.trusted = ordered.filter(function (u) {
      return u === video.currentSrc || u === video.src ||
             freshEntries.indexOf(u) >= 0;
    });
    return ordered;
  }

  // Stream one Telegram video to the app. opts.itemId attaches to an
  // existing pasted-link item instead of creating a new card.
  async function streamTelegram(video, mediaType, quality, btn, opts) {
    opts = opts || {};
    if (!(await ensureTelegramMain())) throw new Error("main_helper_missing");
    var info = telegramInfo(video);
    var title = (opts.title || info.title || "Telegram video").trim();
    var ext = mediaType === "audio" ? ".mp3" : ".mp4";
    var name = (title.replace(/[\/:*?"<>|]/g, "-").trim() || "Telegram video") + ext;
    var candidates = await telegramCandidates(video);
    if (!candidates.length) throw new Error("no_src");
    var RANGE = 524288, UPLOAD_CHUNK = 262144, lastErr = null, candErrors = [];
    for (var ci = 0; ci < candidates.length; ci++) {
      var src = candidates[ci], uploadId = null, index = 0;
      try {
        var first = null;
        for (var attempt = 0; attempt < 3 && !first; attempt++) {
          try { first = await fetchRangeAny(src, 0, RANGE - 1); }
          catch (e) { lastErr = e; }
        }
        if (!first) throw lastErr || new Error("first_range_failed");
        if (/text\/html/.test(first.type || "")) throw new Error("html_not_media");
        if (!looksLikeMediaStart(first.buf)) throw new Error("not_media");
        var total = 0;
        var crM = String(first.contentRange || "").match(/\/(\d+)\\s*$/);
        if (crM) total = parseInt(crM[1], 10);
        else if (first.status === 200) {
          var cl = parseInt(first.contentLength || "0", 10) || 0;
          if (cl && first.buf.byteLength < cl) throw new Error("range_ignored");
          total = first.buf.byteLength;
        }
        if (!total) total = first.buf.byteLength;
        uploadId = "tg" + Date.now() + Math.random().toString(36).slice(2, 10);
        var start = await runtimeSend({ type: "sharaf-upload-start", uploadId: uploadId,
          itemId: opts.itemId || "", url: opts.url || info.url, fileName: name,
          mediaType: mediaType, quality: quality || "best", totalBytes: total, trimSeconds: opts.trimSeconds || 0 }, 30000);
        if (!start.ok) throw new Error(start.error || "upload_start_failed");
        var uploadBuf = async function (buf) {
          for (var off = 0; off < buf.byteLength; off += UPLOAD_CHUNK) {
            var part = buf.slice(off, off + UPLOAD_CHUNK);
            var r = await runtimeSend({ type: "sharaf-upload-chunk", uploadId: uploadId,
              itemId: opts.itemId || "", index: index++, data: bufToBase64(part) }, 60000);
            if (!r.ok) throw new Error(r.error || "upload_chunk_failed");
          }
        };
        await uploadBuf(first.buf);
        var done = first.buf.byteLength;
        while (done < total) {
          var end = Math.min(done + RANGE - 1, total - 1), part = null;
          for (var a2 = 0; a2 < 3 && !part; a2++) {
            try {
              var got = await fetchRangeAny(src, done, end);
              if (!got.buf || !got.buf.byteLength) throw new Error("empty_chunk");
              part = got;
            } catch (e) { lastErr = e; }
          }
          if (!part) throw lastErr || new Error("chunk_failed");
          await uploadBuf(part.buf);
          done += part.buf.byteLength;
          if (btn) btn.title = "Sharaf Downloader — " +
            Math.min(100, Math.round(done * 100 / total)) + "%";
        }
        var fin = await runtimeSend({ type: "sharaf-upload-finish", uploadId: uploadId,
          itemId: opts.itemId || "" }, 180000);
        if (!fin.ok) throw new Error(fin.error || "upload_finish_failed");
        return { fileName: fin.fileName || name, totalBytes: total };
      } catch (e) {
        lastErr = e;
        if (uploadId) {
          // A started upload belongs to a visible app item: fail it
          // with the real reason instead of silently trying the next
          // candidate and creating duplicates.
          await runtimeSend({ type: "sharaf-upload-abort", uploadId: uploadId,
            itemId: opts.itemId || "",
            error: "تعذر إكمال التقاط وسائط تيليجرام من جلسة المتصفح (" +
                   String((e && e.message) || e) + "). شغّل الفيديو في Telegram Web وحاول مجددًا." },
            30000);
          throw e;
        }
        var desc = src;
        try { var du = new URL(src); desc = du.protocol + "//" + du.host + du.pathname.slice(0, 70); } catch (e2) {}
        candErrors.push(desc + " => " + String((e && e.message) || e));
        // Nothing uploaded yet: this candidate was wrong/stale, try next.
      }
    }
    // Fallback: Telegram's own /download/ stream read sequentially
    // in the page world and uploaded to the app. (A browser-download
    // import was tried and removed: Brave prompts Save As and the
    // extension-initiated request bypasses Telegram's worker.)
    var prog = (candidates.trusted || candidates)
      .filter(function (u) { return /\/progressive\//.test(u); })[0];
    if (prog) {
      var dlMain = new URL(prog);
      dlMain.pathname = dlMain.pathname.replace("/progressive/", "/download/");
      try {
        return await streamDownloadViaMain(dlMain.href, name, mediaType,
          quality, opts, info);
      } catch (e) {
        candErrors.push("download-stream => " +
          String((e && e.message) || e));
        // A started upload already failed its app item with the
        // real reason; do not also start a browser import.
        if (opts.itemId && /upload_|empty_stream/.test(String((e && e.message) || e)))
          throw e;
      }
    }
    throw new Error(candErrors.length ? candErrors.join(" | ") : "no_src");
  }


  // Sequential /download/ stream through the page (MAIN) world:
  // Telegram's service worker serves it for the signed-in tab, and
  // bytes go straight to the app — no browser save dialog.
  async function streamDownloadViaMain(dlUrl, name, mediaType, quality, opts, info) {
    return await new Promise(function (resolve, reject) {
      var id = "tgs" + Date.now() + Math.random().toString(36).slice(2, 10);
      var uploadId = null, index = 0, received = 0, total = 0;
      var firstChecked = false, settled = false, queue = Promise.resolve();
      var timer = setTimeout(function () {
        fail(new Error("telegram_stream_timeout"));
      }, 15 * 60 * 1000);
      function cleanup() { clearTimeout(timer); tgStreamHandlers.delete(id); }
      function fail(err) {
        if (settled) return; settled = true; cleanup();
        if (uploadId) {
          runtimeSend({ type: "sharaf-upload-abort", uploadId: uploadId,
            itemId: opts.itemId || "",
            error: String(dlUrl).indexOf("sharaf-fb-record:") === 0
              ? "تعذر إكمال تنزيل الستوري كاملة (" +
                String((err && err.message) || err) +
                "). افتح الستوري وسيبها شغالة لحد ما تخلص وحاول مجددًا."
              : "تعذر إكمال التقاط وسائط تيليجرام من جلسة المتصفح (" +
                String((err && err.message) || err) + "). شغّل الفيديو في Telegram Web وحاول مجددًا." },
            30000).then(function () { reject(err); });
        } else reject(err);
      }
      function ack() {
        window.postMessage({ __sharafTg: "stream-ack", id: id }, "*");
      }
      tgStreamHandlers.set(id, function (d) {
        queue = queue.then(async function () {
          if (settled) { ack(); return; }
          try {
            if (String(dlUrl).indexOf("sharaf-fb-record:") === 0)
              debugLog("fb-record-event " + d.__sharafTg + " ok=" + d.ok +
                " type=" + (d.type || "-") + " err=" + (d.error || "-"));
            if (d.__sharafTg === "stream-meta") {
              if (!d.ok) throw new Error((d.error || ("http_" + d.status)) +
                "_type_" + (d.type || "-") + "_sw_" + (d.controller ? "yes" : "no"));
              if (/text\/html/.test(d.type || ""))
                throw new Error("html_not_media_status_" + d.status +
                  "_sw_" + (d.controller ? "yes" : "no"));
              total = d.total || 0;
            } else if (d.__sharafTg === "stream-chunk") {
              var buf = d.buf;
              if (!firstChecked) {
                firstChecked = true;
                var sigOk = looksLikeMediaStart(buf) ||
                  (mediaType === "file" &&
                   typeof SharafMediaUtils !== "undefined" &&
                   SharafMediaUtils.fileSignatureOk &&
                   SharafMediaUtils.fileSignatureOk(
                     new Uint8Array(buf.slice(0, 16))));
                if (!sigOk) throw new Error("not_media");
                uploadId = "tg" + Date.now() + Math.random().toString(36).slice(2, 10);
                var start = await runtimeSend({ type: "sharaf-upload-start",
                  uploadId: uploadId, itemId: opts.itemId || "",
                  url: opts.url || info.url, fileName: name,
                  mediaType: mediaType, quality: quality || "best",
                  totalBytes: total, trimSeconds: opts.trimSeconds || 0 }, 30000);
                if (!start.ok) throw new Error(start.error || "upload_start_failed");
              }
              for (var off = 0; off < buf.byteLength; off += 262144) {
                var part = buf.slice(off, off + 262144);
                var r = await runtimeSend({ type: "sharaf-upload-chunk",
                  uploadId: uploadId, itemId: opts.itemId || "",
                  index: index++, data: bufToBase64(part) }, 60000);
                if (!r.ok) throw new Error(r.error || "upload_chunk_failed");
              }
              received += buf.byteLength;
              ack();
            } else if (d.__sharafTg === "stream-end") {
              if (!uploadId || !received) throw new Error("empty_stream");
              var fin = await runtimeSend({ type: "sharaf-upload-finish",
                uploadId: uploadId, itemId: opts.itemId || "" }, 180000);
              if (!fin.ok) throw new Error(fin.error || "upload_finish_failed");
              settled = true; cleanup();
              resolve({ fileName: fin.fileName || name, totalBytes: received });
            }
          } catch (e) { ack(); fail(e); }
        });
      });
      if (String(dlUrl).indexOf("sharaf-fb-record:") === 0)
        window.postMessage({ __sharafFb: "record", id: id,
          cardId: String(dlUrl).slice(17), mediaType: mediaType }, "*");
      else
        window.postMessage({ __sharafTg: "fetch-stream", id: id, url: dlUrl }, "*");
    });
  }


  // ---- Telegram Story identity ----
  // The story viewer has no message id, so Video/Audio used to fall
  // into stream capture (MSE blob + service-worker ranges) and fail,
  // while Image worked as a plain blob upload. Instead identify the
  // exact open story (owner name/peer + segment index/count +
  // duration) and let the app resolve it via TDLib active stories,
  // verifying count/duration before downloading anything.
  function telegramStoryInfo(video) {
    var viewer = null;
    try {
      viewer = (video.closest && video.closest("#StoryViewer, #stories-viewer")) ||
        document.querySelector("#StoryViewer, #stories-viewer");
    } catch (e) {}
    if (!viewer || !viewer.contains(video)) return null;
    var vr = video.getBoundingClientRect();
    // Owner name: avatar img alt in the viewer header (above media).
    var name = "", peer = "";
    viewer.querySelectorAll("img[alt]").forEach(function (im) {
      var alt = (im.getAttribute("alt") || "").trim();
      if (!alt || alt.length > 80) return;
      var r = im.getBoundingClientRect();
      if (r.width > 0 && r.width <= 90 && r.top < vr.top + 120 && !name) name = alt;
    });
    // Peer id candidates anywhere in the viewer.
    var peerEls = viewer.querySelectorAll(
      "[data-peer-id],[data-user-id],[data-chat-id],[data-peerid]");
    for (var i = 0; i < peerEls.length && !peer; i++) {
      var v = peerEls[i].getAttribute("data-peer-id") ||
        peerEls[i].getAttribute("data-user-id") ||
        peerEls[i].getAttribute("data-chat-id") ||
        peerEls[i].getAttribute("data-peerid") || "";
      if (/^-?\d+$/.test(v)) peer = v;
    }
    if (!peer) {
      var idEls = viewer.querySelectorAll("[id]");
      for (var j = 0; j < idEls.length && !peer; j++) {
        var m = String(idEls[j].id || "").match(/story[-_]?(\d{5,})/i);
        if (m) peer = m[1];
      }
    }
    // Progress segments: container whose class mentions indicators;
    // active segment is the one whose fill is partial/full-width
    // while later segments are empty. Fallback: count only.
    var index = -1, count = 0;
    var containers = viewer.querySelectorAll("[class*='ndicator'],[class*='rogress']");
    for (var c = 0; c < containers.length; c++) {
      var kids = Array.prototype.filter.call(containers[c].children,
        function (k) { return k.getBoundingClientRect().width > 4; });
      if (kids.length >= 1 && kids.length <= 100 &&
          kids[0].getBoundingClientRect().top < vr.top + 60) {
        count = kids.length;
        // Active = segment containing a child fill with 0<w<full,
        // or the last segment whose fill is full-width.
        var lastFull = -1;
        kids.forEach(function (k, ki) {
          var kw = k.getBoundingClientRect().width;
          var fill = 0;
          k.querySelectorAll("*").forEach(function (f) {
            var fw = f.getBoundingClientRect().width;
            if (fw > fill && fw <= kw + 2) fill = fw;
          });
          if (fill > 1 && fill < kw - 2) index = ki;
          else if (fill >= kw - 2) lastFull = ki;
        });
        if (index < 0 && lastFull >= 0 && lastFull < count - 1) index = lastFull + 1;
        if (index < 0 && count === 1) index = 0;
        break;
      }
    }
    var duration = (video.duration && isFinite(video.duration)) ? video.duration : 0;
    var info = { name: name, peer: peer, index: index, count: count,
      duration: duration, width: video.videoWidth || 0,
      height: video.videoHeight || 0 };
    info.url = "https://t.me/sharaf-story?peer=" + encodeURIComponent(peer) +
      "&name=" + encodeURIComponent(name) +
      "&index=" + index + "&count=" + count +
      "&duration=" + duration.toFixed(2) +
      "&w=" + info.width + "&h=" + info.height;
    // DOM summary for diagnosis if resolution ever fails.
    try {
      var summary = [];
      viewer.querySelectorAll("*").forEach(function (el) {
        if (summary.length >= 60) return;
        var cls = String(el.className || "");
        if (/ndicator|rogress|sender|Avatar|story/i.test(cls) || el.id) {
          summary.push(el.tagName + "#" + (el.id || "") + "." +
            cls.slice(0, 60) + " kids=" + el.children.length);
        }
      });
      runtimeSend({ type: "sharaf-debug",
        text: "tg-story " + JSON.stringify(info) + " dom=" + summary.join(" | ") }, 8000);
    } catch (e) {}
    return info;
  }

  async function sendTelegram(video, mediaType, quality, btn) {
    btn.classList.add("busy");
    try {
      // Signed in inside the app (TDLib): send the exact message
      // link and let the app download it with the user's account.
      // Telegram Web's service worker refuses extension-context
      // stream fetches (302/403), so capture is only the fallback
      // when no in-app Telegram login is configured.
      var info = telegramInfo(video);
      var story = telegramStoryInfo(video);
      var st = await runtimeSend({ type: "sharaf-telegram-status" }, 8000);
      if (st && st.configured && story && (story.peer || story.name)) {
        // Exact open story via TDLib active stories (app verifies
        // segment count + duration; never a different story).
        var rs = await runtimeSend({ type: "sharaf-download", url: story.url,
          referer: location.href, pageUrl: location.href, srcUrl: "",
          mediaType: mediaType, quality: quality || "best" }, 30000);
        if (!rs || !rs.ok) throw new Error((rs && rs.error) || "app_not_reachable");
      } else if (st && st.configured && info.messageId &&
          (info.chatId || info.username)) {
        var r = await runtimeSend({ type: "sharaf-download", url: info.url,
          referer: location.href, pageUrl: location.href, srcUrl: "",
          mediaType: mediaType, quality: quality || "best" }, 30000);
        if (!r || !r.ok) throw new Error((r && r.error) || "app_not_reachable");
      } else {
        await streamTelegram(video, mediaType, quality, btn, {});
      }
      btn.classList.remove("busy"); btn.classList.add("ok");
      btn.title = "Sharaf Downloader";
      setTimeout(function () { btn.classList.remove("ok"); }, 1800);
    } catch (e) {
      btn.classList.remove("busy"); btn.classList.add("err");
      btn.title = "Sharaf Downloader — تعذر التقاط فيديو تيليجرام (" +
        String((e && e.message) || e) + ")، شغّل الفيديو وحاول مجددًا";
      setTimeout(function () { btn.classList.remove("err"); }, 2500);
    }
  }

  // ---- Pasted-link handoff (app -> extension -> this tab) ----
  function findMessageElement(messageId) {
    if (!messageId) return null;
    var sels = ['[data-message-id="' + messageId + '"]',
                '[data-mid="' + messageId + '"]',
                '[data-messageid="' + messageId + '"]',
                "#message-" + messageId, "#message_" + messageId];
    for (var i = 0; i < sels.length; i++) {
      var el = document.querySelector(sels[i]);
      if (el) return el;
    }
    return null;
  }
  function messageIdsInDom() {
    var ids = [];
    document.querySelectorAll("[data-message-id],[data-mid],[data-messageid]")
      .forEach(function (el) {
        var v = el.getAttribute("data-message-id") || el.getAttribute("data-mid") ||
                el.getAttribute("data-messageid");
        if (v && /^\d+$/.test(v)) ids.push(parseInt(v, 10));
      });
    return ids;
  }
  function scrollableChat() {
    var el = document.querySelector(
      ".messages-container, .MessageList, .messages-layout .scrollable, [class*='messages-container']");
    if (el) return el;
    var v = document.querySelector("video");
    var node = v;
    while (node && node !== document.body) {
      node = node.parentElement;
      if (node && node.scrollHeight > node.clientHeight + 200) return node;
    }
    return document.scrollingElement;
  }
  async function waitForMessageVideo(job, wantHash) {
    var target = parseInt(job.messageId || "0", 10);
    for (var i = 0; i < 70; i++) {
      if (wantHash && location.hash !== wantHash && i % 6 === 5) {
        // Router did not follow the first hash change (or the chat
        // was switched): re-assert the target message route.
        try { location.hash = wantHash; } catch (e) {}
        await new Promise(function (res) { setTimeout(res, 1500); });
      }
      var msg = findMessageElement(job.messageId);
      if (msg) {
        try { msg.scrollIntoView({ block: "center" }); } catch (e) {}
        await new Promise(function (res) { setTimeout(res, 600); });
        var v = msg.querySelector("video");
        if (v) return { video: v, message: msg };
        // Media may need a click to open the viewer/player.
        var clickEl = msg.querySelector(
          "[class*='media'], [class*='Media'], img, button");
        if (clickEl) {
          try { clickEl.click(); } catch (e) {}
          await new Promise(function (res) { setTimeout(res, 1800); });
          var modalVideo = document.querySelector(
            "[class*='Modal'] video, [class*='media-viewer'] video, [class*='MediaViewer'] video");
          if (modalVideo) return { video: modalVideo, message: msg };
          v = msg.querySelector("video");
          if (v) return { video: v, message: msg };
        }
        if (i > 12) break;
      } else {
        var ids = messageIdsInDom();
        var box = scrollableChat();
        if (box && ids.length && target) {
          var min = Math.min.apply(null, ids), max = Math.max.apply(null, ids);
          if (target < min) box.scrollTop = Math.max(0, box.scrollTop - box.clientHeight * 0.85);
          else if (target > max) box.scrollTop = box.scrollTop + box.clientHeight * 0.85;
          else box.scrollTop = Math.max(0, box.scrollTop - box.clientHeight * 0.4);
        }
      }
      await new Promise(function (res) { setTimeout(res, 700); });
    }
    return null;
  }

  async function openChatViaSearch(job) {
    // Hash routing only opens chats already in the chat list. For a
    // public channel the user has not joined, resolve it through
    // Telegram's own search UI in his signed-in session.
    var query = job.username || "";
    if (!query) return false;
    var input = document.querySelector(
      "input[placeholder*='Search'], input[aria-label*='Search'], .search-input input");
    if (!input) return false;
    try { input.focus(); input.click(); } catch (e) {}
    await new Promise(function (res) { setTimeout(res, 500); });
    try {
      var setter = Object.getOwnPropertyDescriptor(
        window.HTMLInputElement.prototype, "value").set;
      setter.call(input, query);
      input.dispatchEvent(new Event("input", { bubbles: true }));
      input.dispatchEvent(new Event("change", { bubbles: true }));
    } catch (e) { return false; }
    for (var i = 0; i < 20; i++) {
      await new Promise(function (res) { setTimeout(res, 600); });
      var els = document.querySelectorAll(
        "[class*='search'] [class*='ListItem'], [class*='Search'] button, " +
        "[class*='search-result'], .ListItem-button, [role='button']");
      var firstPlausible = null;
      for (var j = 0; j < els.length; j++) {
        var t = (els[j].innerText || "").trim();
        if (!t || t.length > 200) continue;
        if (t.indexOf(query) >= 0) { firstPlausible = els[j]; break; }
        if (!firstPlausible && /subscriber|member/i.test(t))
          firstPlausible = els[j];
      }
      if (firstPlausible && i > 2) {
        // Exact message-id verification afterwards protects against
        // opening a wrong chat: a wrong chat simply finds no message.
        try { firstPlausible.click(); } catch (e) {}
        await new Promise(function (res) { setTimeout(res, 2500); });
        return true;
      }
    }
    return false;
  }
  var tgJobsRunning = new Set();
  async function runTelegramJob(job) {
    if (!job || !job.itemId || tgJobsRunning.has(job.itemId)) return;
    tgJobsRunning.add(job.itemId);
    try {
      var wantHash = job.chatId ? "#-100" + job.chatId +
                       (job.messageId ? "_" + job.messageId : "")
                     : (job.username ? "#@" + job.username : "");
      if (wantHash && location.hash !== wantHash) {
        location.hash = wantHash;
        await new Promise(function (res) { setTimeout(res, 2200); });
      }
      var found = null;
      // Give the hash route a short chance, then resolve a public
      // channel through search (unjoined channels are not routable).
      for (var w = 0; w < 8 && !found; w++) {
        if (findMessageElement(job.messageId)) break;
        await new Promise(function (res) { setTimeout(res, 600); });
      }
      if (!findMessageElement(job.messageId) && job.username) {
        if (await openChatViaSearch(job)) {
          if (wantHash) {
            try { location.hash = wantHash; } catch (e) {}
            await new Promise(function (res) { setTimeout(res, 1800); });
          }
        }
      }
      found = await waitForMessageVideo(job, wantHash);
      if (!found || !found.video) {
        throw new Error("message_not_found");
      }
      var title = job.title || "";
      if (!title && found.message && found.message.innerText)
        title = found.message.innerText.split("\n").filter(Boolean)[0] || "";
      await streamTelegram(found.video, job.mediaType || "video",
        job.quality || "best", null,
        { itemId: job.itemId, title: title, url: job.url || location.href });
    } catch (e) {
      var code = String((e && e.message) || e);
      var diag = "";
      if (code === "message_not_found") {
        var ids = messageIdsInDom();
        diag = " [hash=" + (location.hash || "-") + ", msgs=" +
          (ids.length ? Math.min.apply(null, ids) + "-" +
                        Math.max.apply(null, ids) : "none") + "]";
      }
      var text = code === "message_not_found"
        ? "لم يتم العثور على رسالة تيليجرام المطلوبة في جلستك. تأكد أنك مسجل دخولك في Telegram Web وأن لديك حق الوصول إلى القناة أو المحادثة، ثم افتح الرسالة وحاول مجددًا أو استخدم زر شعار البرنامج فوق الفيديو." + diag
        : "تعذر التقاط وسائط تيليجرام من جلسة المتصفح (" + code + "). افتح الرسالة في Telegram Web وشغّل الفيديو ثم حاول مجددًا.";
      await runtimeSend({ type: "sharaf-telegram-job-result",
        itemId: job.itemId, error: text }, 30000);
    } finally {
      tgJobsRunning.delete(job.itemId);
    }
  }
  try {
    chrome.runtime.onMessage.addListener(function (msg, sender, sendResponse) {
      if (msg && msg.type === "sharaf-telegram-job" && msg.job) {
        runTelegramJob(msg.job);
        sendResponse({ ok: true });
        return false;
      }
      return false;
    });
  } catch (e) {}

  function fbCardId(video) {
    var node = video;
    for (var i = 0; i < 16 && node; i++) {
      var raw = node.getAttribute && node.getAttribute("data-id");
      if (raw) {
        try {
          var m = atob(raw).match(/(\d{8,})/);
          if (m) return m[1];
        } catch (e) {}
      }
      node = node.parentElement;
    }
    return "";
  }
  window.addEventListener("message", function (e) {
    if (e.source !== window) return;
    var d = e.data;
    if (d && d.__sharafFb === "debug" && d.text)
      debugLog("fb-story-" + String(d.text).slice(0, 200));
  });
  function fbMainQuery(cardId) {
    return new Promise(function (resolve) {
      var id = "fb" + Date.now() + Math.random().toString(36).slice(2, 8);
      var done = false;
      function onMsg(e) {
        if (e.source !== window) return;
        var d = e.data;
        if (!d || d.__sharafFb !== "result" || d.id !== id) return;
        done = true;
        window.removeEventListener("message", onMsg);
        resolve(d);
      }
      window.addEventListener("message", onMsg);
      window.postMessage({ __sharafFb: "query", id: id, cardId: cardId }, "*");
      setTimeout(function () {
        if (!done) { window.removeEventListener("message", onMsg);
          resolve(null); }
      }, 4000);
    });
  }
  // Facebook Story: EXACT opened card only (2026-12-26 wrong-item
  // report: the card permalink downloaded the full linked reel/watch
  // video, not the story). Sources, in order: the element's own
  // currentSrc; the GraphQL playable_url recorded for THIS card id;
  // an fbcdn mp4 in page JSON near THIS card id. Never the permalink,
  // never a pooled/preloaded candidate. The app trims the file to the
  // story element duration. No exact source -> error on the mark.

  function mp4Duration(buf) {
    try {
      var b = new Uint8Array(buf);
      for (var i = 0; i + 32 < b.length; i++) {
        if (b[i] === 109 && b[i+1] === 118 && b[i+2] === 104 && b[i+3] === 100) {
          var dv = new DataView(buf, i + 4);
          var ver = dv.getUint8(0);
          var timescale, duration;
          if (ver === 1) {
            timescale = dv.getUint32(20);
            duration = Number(dv.getBigUint64(24));
          } else {
            timescale = dv.getUint32(12);
            duration = dv.getUint32(16);
          }
          if (timescale > 0 && duration > 0) return duration / timescale;
        }
      }
    } catch (e) {}
    return 0;
  }
  async function probeCandidate(url) {
    var head = await fetchRangeAny(url, 0, 262143);
    var dur = mp4Duration(head.buf);
    var total = 0;
    var cr = /\/(\d+)\s*$/.exec(head.contentRange || "");
    if (cr) total = parseInt(cr[1], 10);
    if (!dur && total > 262144) {
      var tail = await fetchRangeAny(url, total - 262144, total - 1);
      dur = mp4Duration(tail.buf);
    }
    return { dur: dur, total: total, type: head.type || "" };
  }
  async function sendFbStory(video, mediaType, quality, btn) {
    scan();
    var cardId = fbCardId(video);
    var vsrc = video.currentSrc || video.src ||
      (video.querySelector && video.querySelector("source[src]") &&
       video.querySelector("source[src]").src) || "";
    var dur = video.duration && isFinite(video.duration) ? video.duration : 0;
    debugLog("fb-story-exact type=" + mediaType + " card=" + (cardId || "-") +
      " vsrc=" + String(vsrc).split("?")[0].slice(0, 100) +
      " dur=" + dur + " " + (video.videoWidth || 0) + "x" +
      (video.videoHeight || 0));
    var exact = "";
    if (/^https?:\/\//.test(vsrc)) exact = vsrc;
    if (!exact && cardId) {
      // Fast direct route (2026-12-26 23:51: realtime recording was
      // too slow and failed when he flipped away): GraphQL media
      // URLs recorded near THIS card id, each probed for MP4
      // duration; only a complete file (>= story duration) is sent
      // to the app, which trims it to the story duration. Flipping
      // away after the click cannot fail it.
      btn.classList.add("busy");
      try {
        if (await ensureMainHelper()) {
          var q = await fbMainQuery(cardId);
          var cands = (q && q.cands) || [];
          debugLog("fb-story-cands card=" + cardId + " n=" + cands.length +
            " texts=" + ((q && q.texts) || 0) + " " + cands.slice(0, 8).map(
              function (c) { return c.field + "@" + c.dist; }).join(","));
          var probed = [];
          for (var ci = 0; ci < Math.min(cands.length, 8); ci++) {
            try {
              var pr = await probeCandidate(cands[ci].url);
              debugLog("fb-story-probe card=" + cardId + " field=" +
                cands[ci].field + " dist=" + cands[ci].dist +
                " dur=" + pr.dur.toFixed(3) + " size=" + pr.total +
                " type=" + pr.type);
              if (pr.dur > 0) probed.push({ c: cands[ci], dur: pr.dur,
                                            total: pr.total });
            } catch (pe) {
              debugLog("fb-story-probe FAIL field=" + cands[ci].field +
                " err=" + String((pe && pe.message) || pe));
            }
          }
          var okCands = probed.filter(function (x) {
            return !dur || x.dur >= dur - 0.75; });
          okCands.sort(function (a, b) {
            var ea = dur ? Math.abs(a.dur - dur) : a.c.dist;
            var eb = dur ? Math.abs(b.dur - dur) : b.c.dist;
            return (ea - eb) || (b.c.hd - a.c.hd) ||
                   (a.c.dist - b.c.dist); });
          if (okCands.length) {
            exact = okCands[0].c.url;
            debugLog("fb-story-direct card=" + cardId + " field=" +
              okCands[0].c.field + " fileDur=" +
              okCands[0].dur.toFixed(3) + " storyDur=" + dur);
          }
        }
      } catch (qe) {
        debugLog("fb-story-direct FAIL card=" + cardId + " err=" +
          String((qe && qe.message) || qe));
      }
      btn.classList.remove("busy");
    }
    if (!exact && cardId) {
      // MSE story with no exact URL: record the exact element the
      // user opened (captureStream) — identity by construction,
      // never a neighbour. Real-time for the story duration.
      debugLog("fb-story-record card=" + cardId + " dur=" + dur);
      btn.classList.add("busy");
      try {
        if (!(await ensureMainHelper())) throw new Error("main_helper_missing");
        await streamDownloadViaMain("sharaf-fb-record:" + cardId,
          "Facebook story " + cardId +
            (mediaType === "audio" ? ".mp3" : ".mp4"),
          mediaType, quality || "best",
          { itemId: "", url: location.href, trimSeconds: dur }, { url: location.href });
        btn.classList.remove("busy"); btn.classList.add("ok");
        setTimeout(function () { btn.classList.remove("ok", "err"); }, 1800);
      } catch (e) {
        debugLog("fb-story-record FAIL card=" + cardId + " err=" +
          String((e && e.message) || e));
        igStoryFail(btn, e);
      }
      return;
    }
    if (!exact) {
      debugLog("fb-story-exact FAIL card=" + (cardId || "-"));
      igStoryFail(btn, new Error("story_not_identified"));
      return;
    }
    try {
      var x = new URL(exact);
      x.searchParams.delete("bytestart");
      x.searchParams.delete("bytenend");
      x.searchParams.delete("byteend");
      exact = x.href;
    } catch (e) {}
    var name = "Facebook story" + (cardId ? " " + cardId : "") +
      (mediaType === "audio" ? ".mp3" : ".mp4");
    btn.classList.add("busy");
    runtimeSend({ type: "sharaf-download", url: exact,
      referer: location.href, pageUrl: location.href, srcUrl: "",
      fileName: name, mediaType: mediaType, quality: quality || "best",
      trimSeconds: dur }, 30000)
      .then(function (resp) {
        btn.classList.remove("busy");
        btn.classList.add(resp && resp.ok ? "ok" : "err");
        if (!(resp && resp.ok))
          btn.title = "Sharaf Downloader \u2014 " +
            ((resp && resp.error) || "app_not_reachable");
        setTimeout(function () { btn.classList.remove("ok", "err"); }, 1800);
      });
  }
  function send(video, mediaType, quality, btn) {
    if (isWhatsApp()) { sendWhatsApp(video, mediaType, quality, btn); return; }
    if (isFbStoryPage()) {
      if (!isMainFbStoryMedia(video)) {
        igStoryFail(btn, new Error("story_not_identified")); return;
      }
      sendFbStory(video, mediaType, quality, btn); return;
    }
    if (/(^|\.)telegram\.org$/.test(location.hostname)) {
      sendTelegram(video, mediaType, quality, btn);
      return;
    }
    if (igStoryInfo() || igStoryPageNoId()) {
      if (!isMainIgStoryMedia(video)) { igStoryFail(btn, new Error("story_not_identified")); return; }
      sendIgStory(mediaType, quality, btn); return;
    }
    // Resolve at CLICK time from the live DOM (never a URL captured
    // when the button was created): permalinks stay valid on stale
    // pages while signed CDN URLs expire. Fresh src + page URL go
    // along so the app can fall back / refresh with session cookies.
    scan();
    var vsrc = video.currentSrc || video.src ||
      (video.querySelector && video.querySelector("source[src]") &&
       video.querySelector("source[src]").src) || "";
    if (isStoryPage() && !/^(blob:|https?:)/.test(vsrc)) {
      try {
        var res = performance.getEntriesByType("resource").map(function (e) { return e.name; })
          .filter(function (u) { return (/\.(mp4|m4v)(\?|$)/i.test(u) || u === vsrc) &&
            /(fbcdn|cdninstagram|whatsapp)/i.test(u); });
        if (res.length) vsrc = res[res.length - 1];
      } catch (e) {}
    }
    if (/^blob:/.test(vsrc) && !isStoryPage()) {
      var permalink = pageUrlFor(video);
      // YouTube canonical permalink is watch?v=<alphanumeric id>:
      // /watch/ and v=<digits> both miss it, so Shorts/watch fell
      // through to impossible MSE-blob capture (2026-12-28 live:
      // capture-fail blob:youtube, while digit-start ids worked).
      if (/\/(p|reel|reels|tv|videos?|watch|status|shorts|live|embed)\//.test(permalink) ||
          /[?&]v=\d+/.test(permalink) ||
          /youtube\.com\/watch\?[^#]*\bv=[\w-]{6,}/.test(permalink) ||
          /youtu\.be\/[\w-]{6,}/.test(permalink)) {
        btn.classList.add("busy");
        runtimeSend({ type: "sharaf-download",
          url: permalink + "#sharaf-media=" + mediaType + ":" + (quality || "best"),
          referer: location.href, pageUrl: location.href, srcUrl: "",
          mediaType: mediaType, quality: quality || "best" }, 30000)
          .then(function (resp) {
            btn.classList.remove("busy");
            btn.classList.add(resp && resp.ok ? "ok" : "err");
            if (!(resp && resp.ok))
              btn.title = "Sharaf Downloader \u2014 " + ((resp && resp.error) || "app_not_reachable");
            setTimeout(function () { btn.classList.remove("ok", "err"); }, 1800);
          });
        return;
      }
    }
    if (/^blob:/.test(vsrc) || isStoryPage()) {
      var base = (document.title || "Story").replace(/[\\/:*?"<>|]/g, "-").trim().slice(0, 80) || "Story";
      // MSE blob: cannot be fetched. The real signed CDN file the
      // player streamed is in performance resources; stripping the
      // DASH byte-range params yields the full file for the app.
      if (isStoryPage()) {
        try {
          var cands = (/^https?:\/\//.test(vsrc) ? [vsrc] : [])
            .concat(storyResources)
            .concat(performance.getEntriesByType("resource")
            .map(function (e) { return e.name; })
            .filter(function (u) { return /(fbcdn|cdninstagram|whatsapp)/i.test(u) &&
              (/\.(mp4|m4v)(\?|$)/i.test(u) || /[?&](efg|bytestart|bytenend|byteend)=/.test(u) ||
               /\/o1\/v\//.test(u) ||
               /video\.[^/]+\.(fbcdn|cdninstagram)/i.test(u)); })
            .map(function (u) { try { var x = new URL(u);
              x.searchParams.delete("bytestart");
              x.searchParams.delete("bytenend");
              x.searchParams.delete("byteend"); return x.href;
            } catch (e) { return u; } }));
          cands = cands.map(function (u) { try { var x = new URL(u);
            x.searchParams.delete("bytestart");
            x.searchParams.delete("bytenend");
            x.searchParams.delete("byteend"); return x.href;
          } catch (e) { return u; } });
          var uniq = cands.filter(function (u, i) {
            return cands.indexOf(u) === i; });
          // DASH story = separate video/audio track files; efg tag
          // says which. Pick matching track, highest bitrate.
          function trackScore(u) {
            var tag = "";
            try { tag = atob(new URL(u).searchParams.get("efg") || ""); }
            catch (e) {}
            var want = mediaType === "audio" ? "dash_audio" : "dash_video";
            var br = /"bitrate":(\d+)/.exec(tag);
            return (tag.indexOf(want) >= 0 ? 1e12 : 0) +
              (br ? parseInt(br[1], 10) : 0);
          }
          uniq.sort(function (a, b) { return trackScore(a) - trackScore(b); });
          if (isFbStoryPage()) {
            var tagOf = function (u) {
              try { return atob(new URL(u).searchParams.get("efg") || "")
                .replace(/[^A-Za-z0-9_":,{}.-]/g, "").slice(0, 120); }
              catch (e) { return "-"; }
            };
            debugLog("fb-story type=" + mediaType + " vsrc=" +
              String(vsrc).split("?")[0].slice(0, 100) +
              " dur=" + (video.duration || 0) + " " +
              (video.videoWidth || 0) + "x" + (video.videoHeight || 0) +
              " pool=" + storyResources.length + " cands=" + uniq.length +
              " top=" + uniq.slice(-4).map(function (u) {
                return u.split("?")[0].slice(-70) + " efg=" + tagOf(u);
              }).join(" | "));
            var dom = [], node = video;
            for (var di = 0; di < 14 && node; di++) {
              var attrs = "";
              try {
                for (var ai = 0; ai < node.attributes.length; ai++) {
                  var at = node.attributes[ai];
                  if (/^(data-|aria-label|role|id)/.test(at.name))
                    attrs += " " + at.name + "=" + String(at.value).slice(0, 60);
                }
              } catch (e) {}
              dom.push(node.tagName + "." +
                String(node.className || "").slice(0, 50) + attrs);
              node = node.parentElement;
            }
            debugLog("fb-story-dom " + dom.join(" < "));
          }

          if (isFbStoryPage()) {
            // Live 2026-12-26: pool=0, vsrc empty (MSE srcObject) —
            // performance pool never saw the DASH files. Diagnose
            // what resources exist, scan embedded page JSON for
            // fbcdn mp4s near this card's id, and fall back to the
            // card's own reel/video permalink for the app engine.
            try {
              var allRes = performance.getEntriesByType("resource");
              debugLog("fb-story-res total=" + allRes.length + " sample=" +
                allRes.slice(-12).map(function (e) {
                  try { var x = new URL(e.name);
                    return x.hostname + x.pathname.slice(-45) +
                      (x.searchParams.get("efg") ? " efg" : "");
                  } catch (e2) { return String(e.name).slice(0, 60); }
                }).join(" | "));
              var cardRaw = "", node2 = video;
              for (var ci2 = 0; ci2 < 14 && node2; ci2++) {
                if (node2.getAttribute && node2.getAttribute("data-id")) {
                  cardRaw = node2.getAttribute("data-id"); break;
                }
                node2 = node2.parentElement;
              }
              var cardId = "";
              try { cardId = (atob(cardRaw).match(/(\d{8,})/) || [])[1] || ""; }
              catch (e3) {}
              var html = document.documentElement.innerHTML || "";
              var mp4re = /https?:\\?\/\\?\/[^\s"'<>\\]+?\.mp4[^\s"'<>\\]*/g;
              var found = [], mm2;
              while ((mm2 = mp4re.exec(html)) !== null) {
                var u2 = mm2[0].replace(/\\\//g, "/")
                  .replace(/\\u0026/g, "&").replace(/&amp;/g, "&");
                if (/fbcdn/.test(u2)) found.push({ u: u2, at: mm2.index });
                if (found.length > 400) break;
              }
              var anchors = [];
              [cardId, cardRaw].forEach(function (needle) {
                if (!needle) return;
                var at = html.indexOf(needle);
                while (at >= 0 && anchors.length < 20) {
                  anchors.push(at);
                  at = html.indexOf(needle, at + needle.length);
                }
              });
              var near = found.filter(function (f) {
                return anchors.some(function (a) {
                  return Math.abs(f.at - a) < 40000;
                });
              }).map(function (f) { return f.u; });
              debugLog("fb-story-html card=" + (cardId || "-") +
                " mp4s=" + found.length + " anchors=" + anchors.length +
                " near=" + near.length + " permalink=" + pageUrlFor(video));
              if (near.length) {
                uniq = uniq.concat(near.map(function (u) {
                  try { var x = new URL(u);
                    x.searchParams.delete("bytestart");
                    x.searchParams.delete("bytenend");
                    x.searchParams.delete("byteend"); return x.href;
                  } catch (e4) { return u; }
                })).filter(function (u, i, a) { return a.indexOf(u) === i; });
                uniq.sort(function (a, b) {
                  return trackScore(a) - trackScore(b); });
              }
            } catch (e5) {
              debugLog("fb-story-html err=" + String((e5 && e5.message) || e5));
            }
            {
              var permalink2 = pageUrlFor(video);
              if (/\/(reel|reels|videos?|watch)\//.test(permalink2) ||
                  /[?&]v=\d+/.test(permalink2)) {
                btn.classList.add("busy");
                runtimeSend({ type: "sharaf-download",
                  url: permalink2 + "#sharaf-media=" + mediaType + ":" +
                    (quality || "best"),
                  referer: location.href, pageUrl: location.href,
                  srcUrl: "", mediaType: mediaType,
                  quality: quality || "best" }, 30000)
                  .then(function (resp) {
                    btn.classList.remove("busy");
                    btn.classList.add(resp && resp.ok ? "ok" : "err");
                    if (!(resp && resp.ok))
                      btn.title = "Sharaf Downloader — " +
                        ((resp && resp.error) || "app_not_reachable");
                    setTimeout(function () {
                      btn.classList.remove("ok", "err"); }, 1800);
                  });
                return;
              }
            }
          }
          if (uniq.length) {
            var direct = uniq[uniq.length - 1];
            var audioCand = "";
            if (mediaType !== "audio") {
              var auds = uniq.filter(function (u) {
                try { return atob(new URL(u).searchParams.get("efg") || "")
                  .indexOf("dash_audio") >= 0; } catch (e) { return false; }
              });
              if (auds.length) audioCand = auds[auds.length - 1];
            }
            btn.classList.add("busy");
            runtimeSend({ type: "sharaf-download", url: direct,
              referer: location.href, pageUrl: location.href,
              srcUrl: audioCand || direct, fileName: base + ".mp4",
              mediaType: mediaType, quality: quality || "best" })
              .then(function (resp) {
                btn.classList.remove("busy");
                btn.classList.add(resp && resp.ok ? "ok" : "err");
                setTimeout(function () {
                  btn.classList.remove("ok", "err"); }, 1800);
              });
            return;
          }
        } catch (e) {}
      }
      if (isStoryPage() && !/^https?:\/\//.test(vsrc) &&
          /instagram\.com\/stories\//.test(location.href)) {
        btn.classList.add("busy");
        runtimeSend({ type: "sharaf-download", url: location.href,
          referer: location.href, pageUrl: location.href, srcUrl: "",
          fileName: base + (mediaType === "audio" ? ".mp3" : ".mp4"),
          mediaType: mediaType, quality: quality || "best" }, 30000)
          .then(function (resp) {
            btn.classList.remove("busy");
            btn.classList.add(resp && resp.ok ? "ok" : "err");
            setTimeout(function () { btn.classList.remove("ok", "err"); }, 1800);
          });
        return;
      }
      uploadCaptured(vsrc, base + (mediaType === "audio" ? ".mp3" : ".mp4"),
        mediaType, quality || "best", btn);
      return;
    }
    var fresh = pageUrlFor(video);
    var src = video.currentSrc || video.src || "";
    var url = fresh + "#sharaf-media=" + mediaType + ":" + (quality || "best");
    btn.classList.add("busy");
    runtimeSend({ type: "sharaf-download", url: url, referer: location.href,
      pageUrl: location.href, srcUrl: /^https?:\/\//.test(src) ? src : "",
      mediaType: mediaType, quality: quality || "best" }).then(function (resp) {
        btn.classList.remove("busy");
        btn.classList.add(resp && resp.ok ? "ok" : "err");
        if (!(resp && resp.ok))
          btn.title = "Sharaf Downloader — تعذر الإرسال، حاول مجددًا";
        setTimeout(function () { btn.classList.remove("ok", "err"); }, 1800);
      });
  }

  function setHover(entry, inside) {
    // Hysteresis: appear instantly, disappear only after the pointer
    // has stayed away briefly — no flicker at edges / player layers.
    if (inside) {
      if (entry.leaveTimer) { clearTimeout(entry.leaveTimer); entry.leaveTimer = null; }
      if (!entry.hover) { entry.hover = true; schedulePlace(); }
    } else if (entry.hover && !entry.leaveTimer) {
      entry.leaveTimer = setTimeout(function () {
        entry.leaveTimer = null; entry.hover = false; schedulePlace();
      }, 400);
    }
  }
  function makeEntry(video, kind) {
    var host = document.createElement("div");
    host.setAttribute("data-sharaf-overlay", "1");
    host.setAttribute("data-sharaf-v58", "1"); // keep: older orphan scripts must not delete this host
    host.setAttribute("data-sharaf-v59", "1");
    host.setAttribute("data-sharaf-v60", "1");
    host.setAttribute("data-sharaf-v61", "1");
    host.setAttribute("data-sharaf-v62", "1");
    host.setAttribute("data-sharaf-v63", "1");
    host.setAttribute("data-sharaf-v64", "1");
    host.setAttribute("data-sharaf-v65", "1");
    host.setAttribute("data-sharaf-v66", "1");
    host.setAttribute("data-sharaf-v67", "1");
    host.setAttribute("data-sharaf-v68", "1");
    host.setAttribute("data-sharaf-v69", "1");
    host.setAttribute("data-sharaf-v70", "1");
    host.setAttribute("data-sharaf-v71", "1");
    host.setAttribute("data-sharaf-v72", "1");
    host.setAttribute("data-sharaf-v73", "1");
    host.style.cssText = "position:fixed;z-index:2147483647;left:0;top:0;width:0;height:0;" +
      "pointer-events:none;margin:0;padding:0;border:0;background:transparent";
    var shadow = host.attachShadow({ mode: "open" });
    shadow.innerHTML =
      "<style>" +
      ":host{all:initial}" +
      ".wrap{position:absolute;left:0;top:0;pointer-events:auto;font-family:Segoe UI,Arial,sans-serif}" +
      ".btn{width:38px;height:38px;border-radius:10px;border:1.5px solid #C9A227;background:#0A1A33;" +
      "padding:2px;cursor:pointer;box-shadow:0 2px 10px rgba(0,0,0,.55);display:block}" +
      ".btn img{width:100%;height:100%;display:block;border-radius:7px;pointer-events:none}" +
      ".btn:hover{border-color:#E3C565;transform:scale(1.06)}" +
      ".btn.busy{opacity:.55}.btn.ok{border-color:#2ecc71}.btn.err{border-color:#e74c3c}" +
      ".menu{position:absolute;left:0;top:44px;min-width:150px;background:#0A1A33;color:#F5E9C8;" +
      "border:1px solid #C9A227;border-radius:10px;padding:5px;display:none;" +
      "box-shadow:0 8px 28px rgba(0,0,0,.6);font-size:14px}" +
      ".menu.open{display:block}" +
      ".item{position:relative;padding:8px 12px;border-radius:7px;cursor:pointer;white-space:nowrap;" +
      "display:flex;justify-content:space-between;gap:18px;align-items:center}" +
      ".item:hover{background:rgba(201,162,39,.22)}" +
      ".sub{position:absolute;left:calc(100% + 4px);top:-5px;min-width:170px;background:#0A1A33;" +
      "border:1px solid #C9A227;border-radius:10px;padding:5px;display:none;" +
      "box-shadow:0 8px 28px rgba(0,0,0,.6)}" +
      ".item.has-sub:hover .sub,.item.has-sub.open .sub{display:block}" +
      ".arrow{color:#E3C565;font-size:12px}" +
      "</style>" +
      "<div class='wrap'>" +
      "<button class='btn' title='Sharaf Downloader — " + (kind === "image" ? "تنزيل الصورة" : kind === "file" ? "تنزيل الملف" : "تنزيل الفيديو") + "' aria-label='Download with Sharaf Downloader'>" +
      "<img alt='Sharaf'></button>" +
      "<div class='menu'>" +
      "<div class='item' data-act='audio'><span>🎵 Audio</span><span class='arrow'>MP3</span></div>" +
      "<div class='item has-sub' data-act='video'><span>🎬 Video</span><span class='arrow'>▶</span>" +
      "<div class='sub'>" +
      QUALITIES.map(function (q) {
        return "<div class='item' data-quality='" + q[0] + "'><span>" + q[1] + "</span></div>";
      }).join("") +
      "</div></div>" +
      ((kind || "video") === "video" || kind === "wa-video"
        ? "<div class='item' data-act='thumb'><span>🖼 Image / صورة</span><span class='arrow'>JPG</span></div>"
        : "") +
      "</div></div>";
    var img = shadow.querySelector("img");
    img.src = logoUrl();
    var btn = shadow.querySelector(".btn");
    var menu = shadow.querySelector(".menu");
    var videoItem = shadow.querySelector("[data-act='video']");
    var entry = { host: host, btn: btn, menu: menu, kind: kind || "video", open: false, hover: false, hostHover: false, leaveTimer: null, lastX: -9999, lastY: -9999, lastVisible: null };

    btn.addEventListener("click", function (e) {
      e.preventDefault(); e.stopPropagation();
      if (entry.kind === "image") { sendImage(video, btn); return; }
      if (entry.kind === "file") { sendFile(video, btn); return; }
      entry.open = !entry.open;
      menu.classList.toggle("open", entry.open);
      entries.forEach(function (other, v) {
        if (v !== video && other.open) { other.open = false; other.menu.classList.remove("open"); }
      });
      schedulePlace();
    });
    shadow.querySelector("[data-act='audio']").addEventListener("click", function (e) {
      e.preventDefault(); e.stopPropagation();
      entry.open = false; menu.classList.remove("open");
      if (entry.kind === "wa-video")
        sendWhatsAppBlock(video, "audio", "best", btn);
      else send(video, "audio", "best", btn);
    });
    var thumbItem = shadow.querySelector("[data-act='thumb']");
    if (thumbItem) thumbItem.addEventListener("click", function (e) {
      e.preventDefault(); e.stopPropagation();
      entry.open = false; menu.classList.remove("open");
      if (entry.kind === "wa-video") {
        var waImg = video.querySelector && video.querySelector("img");
        if (waImg) sendImage(waImg, btn);
        else { btn.classList.add("err");
          setTimeout(function () { btn.classList.remove("err"); }, 1800); }
      } else sendThumbnail(video, btn);
    });
    videoItem.addEventListener("click", function (e) {
      // Tap/click toggles quality submenu (hover also opens it)
      if (e.target.closest && e.target.closest("[data-quality]")) return;
      e.preventDefault(); e.stopPropagation();
      videoItem.classList.toggle("open");
    });
    shadow.querySelectorAll("[data-quality]").forEach(function (el) {
      el.addEventListener("click", function (e) {
        e.preventDefault(); e.stopPropagation();
        entry.open = false; menu.classList.remove("open");
        if (entry.kind === "wa-video")
        sendWhatsAppBlock(video, "video",
          el.getAttribute("data-quality"), btn);
      else send(video, "video", el.getAttribute("data-quality"), btn);
      });
    });
    // Logo appears ONLY while the mouse is over the video (top-left),
    // and stays while interacting with the logo/menu itself.
    ["mouseenter", "pointerenter", "mousemove"].forEach(function (ev) {
      video.addEventListener(ev, function () { setHover(entry, true); }, { passive: true });
    });
    ["mouseleave", "pointerleave"].forEach(function (ev) {
      video.addEventListener(ev, function () { setHover(entry, false); }, { passive: true });
    });
    host.addEventListener("mouseenter", function () { entry.hostHover = true; schedulePlace(); });
    host.addEventListener("mouseleave", function () {
      setTimeout(function () {
        entry.hostHover = false;
        if (!entry.hover && entry.open) { entry.open = false; menu.classList.remove("open"); }
        schedulePlace();
      }, 250);
    });
    ["mousedown", "mouseup", "pointerdown", "dblclick"].forEach(function (ev) {
      host.addEventListener(ev, function (e) { e.stopPropagation(); }, true);
    });
    (document.fullscreenElement || document.body || document.documentElement).appendChild(host);
    entries.set(video, entry);
    return entry;
  }

  function placeAll() {
    rafPending = false;
    var fs = document.fullscreenElement;
    // Exactly ONE mark per element: when entries overlap (video +
    // its poster image, or a preloaded duplicate video), keep the
    // highest-priority one and hide the rest.
    var suppressed = new Set();
    try {
      var infos = [];
      entries.forEach(function (entry, el) {
        if (!el.isConnected) return;
        var r = el.getBoundingClientRect();
        if (r.width < 90 || r.height < 36) return;
        infos.push({ el: el, entry: entry, r: r,
          rank: (entry.open || entry.btn.classList.contains("busy")) ? 100
            : (entry.kind === "video" || entry.kind === "wa-video") ? 30
            : entry.kind === "file" ? 20 : 10,
          area: r.width * r.height });
      });
      infos.sort(function (a, b) {
        return (b.rank - a.rank) || (b.area - a.area);
      });
      var kept = [];
      infos.forEach(function (info) {
        for (var i = 0; i < kept.length; i++) {
          if (rectOverlapRatio(info.r, kept[i].r) > 0.6) {
            suppressed.add(info.el); return;
          }
        }
        kept.push(info);
      });
    } catch (e) {}
    entries.forEach(function (entry, video) {
      if (!video.isConnected) { entry.host.remove(); entries.delete(video); return; }
      var parent = fs && fs.contains(video) ? fs : (document.body || document.documentElement);
      if (entry.host.parentNode !== parent) parent.appendChild(entry.host);
      var r = video.getBoundingClientRect();
      // Clip to ancestors (players often let <video> overflow above the frame)
      var clip = { left: r.left, top: r.top, right: r.right, bottom: r.bottom };
      var anc = video.parentElement;
      while (anc && anc !== document.body) {
        var cs = getComputedStyle(anc);
        if (/(hidden|clip|auto|scroll)/.test(cs.overflow + cs.overflowX + cs.overflowY)) {
          var ar = anc.getBoundingClientRect();
          clip.left = Math.max(clip.left, ar.left); clip.top = Math.max(clip.top, ar.top);
          clip.right = Math.min(clip.right, ar.right); clip.bottom = Math.min(clip.bottom, ar.bottom);
        }
        anc = anc.parentElement;
      }
      r = { left: clip.left, top: clip.top, right: clip.right, bottom: clip.bottom,
            width: clip.right - clip.left, height: clip.bottom - clip.top };
      var style = getComputedStyle(video);
      var visible = isMainIgStoryMedia(video) && isMainFbStoryMedia(video) && !suppressed.has(video) && (entry.hover || entry.hostHover || entry.open ||
          entry.btn.classList.contains("busy")) &&
        r.width >= (entry.kind === "video" ? 120 : 90) && r.height >= (entry.kind === "video" ? 68 : (entry.kind === "file" || entry.kind === "wa-video") ? 36 : 55) &&
        r.bottom > 0 && r.right > 0 && r.top < innerHeight && r.left < innerWidth &&
        style.visibility !== "hidden" && style.display !== "none" && Number(style.opacity) > 0.05;
      if (entry.lastVisible !== visible) {
        entry.lastVisible = visible;
        entry.host.style.display = visible ? "block" : "none";
      }
      if (!visible) return;
      // Above the video: top-left inside its frame (clamped to viewport)
      var x = Math.max(4, Math.min(r.left + 8, innerWidth - 46));
      var y = Math.max(4, Math.min(r.top + 8, innerHeight - 46));
      if (Math.abs(x - entry.lastX) > 1 || Math.abs(y - entry.lastY) > 1) {
        entry.lastX = x; entry.lastY = y;
        entry.host.style.left = x + "px";
        entry.host.style.top = y + "px";
      }
      // Keep menu/submenu on screen
      var menu = entry.menu;
      menu.style.left = (x + 330 > innerWidth) ? "auto" : "0";
      menu.style.right = (x + 330 > innerWidth) ? "0" : "auto";
      menu.style.top = (y + 240 > innerHeight) ? "auto" : "44px";
      menu.style.bottom = (y + 240 > innerHeight) ? "44px" : "auto";
    });
  }
  function schedulePlace() {
    if (rafPending) return;
    rafPending = true;
    requestAnimationFrame(placeAll);
  }

  function scan() {
    // Orphaned older scripts keep re-appending their overlay host on
    // their own timers; remove any host that is not ours, every scan.
    try {
      document.querySelectorAll("[data-sharaf-overlay]:not([data-sharaf-v73])")
        .forEach(function (h) { h.remove(); });
    } catch (e) {}
    document.querySelectorAll("video").forEach(function (v) {
      if (!entries.has(v)) makeEntry(v, "video");
    });
    document.querySelectorAll("img").forEach(function (im) {
      if (entries.has(im) || !eligibleImage(im)) return;
      // A YouTube video thumbnail is that video, not a loose image:
      // its mark offers Audio/Video/Image for the exact video.
      var ytThumb = /(^|\.)youtube\.com$/.test(location.hostname) &&
        youtubeIdForElement(im);
      makeEntry(im, ytThumb ? "video" : "image");
    });
    document.querySelectorAll("audio").forEach(function (au) {
      var r = au.getBoundingClientRect();
      if (!entries.has(au) && r.width >= 90 && r.height >= 30) makeEntry(au, "file");
    });
    // WhatsApp chat video/voice/document messages: mark the exact
    // message block (its thumbnail image is suppressed above).
    if (isWhatsApp()) {
      document.querySelectorAll("[data-id]").forEach(function (blk) {
        if (entries.has(blk)) return;
        var kind = waBlockKind(blk);
        if (!kind) return;
        var r = blk.getBoundingClientRect();
        if (r.width >= 90 && r.height >= 36 &&
            r.bottom > -1200 && r.top < innerHeight + 1200)
          makeEntry(blk, kind === "video" ? "wa-video" : "file");
      });
    }
    // Telegram Web file/document/audio/voice messages: no video/img
    // element carries them, so mark the message block itself.
    if (/(^|\.)telegram\.org$/.test(location.hostname)) {
      document.querySelectorAll("[data-message-id]").forEach(function (blk) {
        if (entries.has(blk)) return;
        if (blk.querySelector("video")) return;
        var hasImg = false;
        blk.querySelectorAll("img").forEach(function (im) { if (eligibleImage(im)) hasImg = true; });
        if (hasImg) return;
        var isFile = isTelegramFileBlock(blk);
        if (!isFile) return;
        var r = blk.getBoundingClientRect();
        if (r.width >= 90 && r.height >= 36 &&
            r.bottom > -1200 && r.top < innerHeight + 1200)
          makeEntry(blk, "file");
      });
    }
    entries.forEach(function (entry, el) {
      if (!el.isConnected) { entry.host.remove(); entries.delete(el); }
    });
    // Video may have been replaced / page refocused while the mouse
    // already sits over it: recompute hover from the last pointer.
    if (lastPointer) {
      entries.forEach(function (entry, video) {
        var r = video.getBoundingClientRect();
        setHover(entry, lastPointer.x >= r.left - 6 && lastPointer.x <= r.right + 6 &&
                      lastPointer.y >= r.top - 6 && lastPointer.y <= r.bottom + 6);
      });
    }
    schedulePlace();
  }
  function wakeScan() { scan(); }
  document.addEventListener("visibilitychange", function () {
    if (!document.hidden) wakeScan();
  });
  addEventListener("focus", wakeScan);
  addEventListener("pageshow", wakeScan);
  addEventListener("online", wakeScan);
  document.addEventListener("resume", wakeScan);

  // Player control layers often cover the <video>, so mouseenter on the
  // video itself never fires. Hit-test the pointer against video rects.
  ["pointermove", "pointerover", "mouseover"].forEach(function (ev) {
    document.addEventListener(ev, function (e) {
    lastPointer = { x: e.clientX, y: e.clientY };
    var changed = false;
    entries.forEach(function (entry, video) {
      var r = video.getBoundingClientRect();
      var inside = e.clientX >= r.left - 6 && e.clientX <= r.right + 6 &&
                   e.clientY >= r.top - 6 && e.clientY <= r.bottom + 6;
      setHover(entry, inside);
    });
    if (changed) schedulePlace();
    }, { passive: true, capture: true });
  });
  document.addEventListener("click", function (e) {
    entries.forEach(function (entry) {
      if (entry.open && !e.composedPath().includes(entry.host)) {
        entry.open = false; entry.menu.classList.remove("open");
      }
    });
  }, true);
  ["scroll", "resize"].forEach(function (ev) {
    addEventListener(ev, schedulePlace, { passive: true, capture: true });
  });
  document.addEventListener("fullscreenchange", function () { scan(); schedulePlace(); });
  if (window.ResizeObserver) {
    var ro = new ResizeObserver(schedulePlace);
    ro.observe(document.documentElement);
  }
  // SPA / dynamic videos + periodic reposition for animated layouts
  var scanQueued = false;
  new MutationObserver(function () {
    // Kill orphan overlays the instant they re-append themselves.
    try {
      document.querySelectorAll("[data-sharaf-overlay]:not([data-sharaf-v73])")
        .forEach(function (h) { h.remove(); });
    } catch (e) {}
    if (scanQueued) return; scanQueued = true;
    setTimeout(function () { scanQueued = false; scan(); }, 600);
  }).observe(document.documentElement,
    { childList: true, subtree: true, attributes: true, attributeFilter: ["src"] });
  setInterval(function () { scan(); }, 2000);
  // Heartbeat keeps the service worker reachable from long-open pages
  // and detects a dead context early.
  setInterval(function () { runtimeSendOnce({ type: "sharaf-ping" }); }, 20000);
  // ---- Discovered-media list for the popup (XDM-like) ----
  // Additive only: this reads the page and reports to the background;
  // it never creates overlays and never changes the «ش» mark or its
  // send path. A popup download of an element item is forwarded back
  // here and runs the very same send/sendImage/sendFile as the mark,
  // so exact-item resolution (stories, Telegram, WhatsApp, YouTube)
  // is identical. Unknown metadata stays empty — the popup shows "—",
  // never an invented number.
  var mediaRegistry = new Map(); // elementId -> {el, kind}
  var mediaIds = new WeakMap();
  var mediaSeq = 0;
  var mediaIncludeLinks = false;
  var mediaSignature = "";
  var mediaSendUrlCache = new WeakMap(); // video -> {src,url,at}

  function mediaElementId(el, kind) {
    var id = mediaIds.get(el);
    if (!id) { id = "m" + (++mediaSeq); mediaIds.set(el, id); }
    mediaRegistry.set(id, { el: el, kind: kind });
    return id;
  }
  function urlFileName(u) {
    try {
      var last = new URL(u, location.href).pathname.split("/")
        .filter(Boolean).pop();
      return last ? decodeURIComponent(last) : "";
    } catch (e) { return ""; }
  }
  function extOf(u) {
    var m = String(u || "").split(/[?#]/)[0]
      .match(/\.([a-z0-9]{2,5})$/i);
    return m ? m[1].toLowerCase() : "";
  }
  function codecOf(typeAttr) {
    var m = /codecs\s*=\s*"?([^";]+)/i.exec(String(typeAttr || ""));
    return m ? m[1].trim() : "";
  }
  function elementName(el, fallback) {
    var name = (el.getAttribute && (el.getAttribute("aria-label") ||
                el.getAttribute("title"))) || el.alt || "";
    if (!name && el.closest) {
      var fig = el.closest("figure");
      var cap = fig && fig.querySelector("figcaption");
      if (cap) name = cap.textContent || "";
    }
    name = String(name || "").trim().slice(0, 160);
    return name || fallback || "";
  }
  function sourceFormats(el) {
    var out = [];
    try {
      el.querySelectorAll("source[src]").forEach(function (so) {
        var u = so.src || "";
        if (!/^https?:\/\//i.test(u)) return;
        var h = so.getAttribute("data-height") ||
                so.getAttribute("height") || "";
        var label = so.getAttribute("data-quality") ||
                    so.getAttribute("label") ||
                    (h ? h + "p" : "") || extOf(u).toUpperCase();
        out.push({ url: u, label: label,
                   quality: /^\d+$/.test(h) ? h : "",
                   codec: codecOf(so.getAttribute("type")),
                   container: extOf(u) });
      });
    } catch (e) {}
    return out;
  }

  // Open shadow roots hide media from document.querySelectorAll
  // (web-component players/galleries). Walk them recursively.
  function deepQueryAll(selector) {
    var out = [], seen = new Set();
    function walk(rootEl, depth) {
      if (!rootEl || depth > 6) return;
      try {
        rootEl.querySelectorAll(selector).forEach(function (el) {
          if (!seen.has(el)) { seen.add(el); out.push(el); }
        });
        rootEl.querySelectorAll("*").forEach(function (el) {
          if (el.shadowRoot) walk(el.shadowRoot, depth + 1);
        });
      } catch (e) {}
    }
    walk(document, 0);
    return out;
  }
  function srcsetFormats(srcset, kind) {
    var out = [];
    String(srcset || "").split(",").forEach(function (part) {
      var bits = part.trim().split(/\s+/);
      var u = bits[0] || "";
      try { u = new URL(u, location.href).href; } catch (e) { return; }
      if (!/^https?:\/\//i.test(u)) return;
      var desc = bits[1] || "";
      out.push({ url: u, label: desc || extOf(u).toUpperCase(),
        quality: "", codec: "", container: extOf(u) });
    });
    return out;
  }


  // ---- Original thumbnail for a listed video ----
  // Facebook/Instagram players rarely set poster; the real picture
  // is an <img> overlay inside the same post block, or a frame of
  // the element itself. Never borrow a neighbouring post's image:
  // candidates must overlap the video or sit in its own block.
  var frameThumbCache = new WeakMap(); // video -> {src,url}
  function absUrl(u) {
    try { return u ? new URL(u, location.href).href : ""; }
    catch (e) { return ""; }
  }
  function imgUrlOf(im) {
    var u = im.currentSrc || im.src || "";
    if (!/^https?:\/\//i.test(u) && im.getAttribute) {
      u = im.getAttribute("data-src") ||
          im.getAttribute("data-original") ||
          im.getAttribute("data-lazy-src") || u;
    }
    u = absUrl(u);
    return /^https?:\/\//i.test(u) ? u : "";
  }
  function blockThumb(el) {
    try {
      var vr = el.getBoundingClientRect && el.getBoundingClientRect();
      var node = el;
      for (var depth = 0; depth < 8 && node; depth++) {
        node = node.parentElement;
        if (!node || !node.querySelectorAll) break;
        var imgs = node.querySelectorAll("img");
        if (imgs.length > 40) continue; // feed container, not a block
        var best = "", bestScore = 0;
        imgs.forEach(function (im) {
          if (im === el) return;
          var u = imgUrlOf(im);
          if (!u) return;
          var r = im.getBoundingClientRect && im.getBoundingClientRect();
          var w = (r && r.width) || im.naturalWidth || im.width || 0;
          var h = (r && r.height) || im.naturalHeight || im.height || 0;
          if (w < 100 || h < 60) return; // avatars/icons
          var score = w * h;
          if (vr && r && vr.width && vr.height) {
            var ox = Math.max(0, Math.min(vr.right, r.right) -
                                  Math.max(vr.left, r.left));
            var oy = Math.max(0, Math.min(vr.bottom, r.bottom) -
                                  Math.max(vr.top, r.top));
            var overlap = ox * oy;
            if (overlap > 0) score += overlap * 4;
            else if (depth > 2) return; // far block, no overlap: neighbour risk
          }
          if (score > bestScore) { bestScore = score; best = u; }
        });
        if (best) return best;
      }
    } catch (e) {}
    return "";
  }
  function frameThumb(v, src) {
    try {
      var cached = frameThumbCache.get(v);
      if (cached && cached.src === src) return cached.url;
      if (!v.videoWidth || !v.videoHeight || v.readyState < 2)
        return "";
      var c = document.createElement("canvas");
      var scale = Math.min(1, 320 / v.videoWidth);
      c.width = Math.max(1, Math.round(v.videoWidth * scale));
      c.height = Math.max(1, Math.round(v.videoHeight * scale));
      c.getContext("2d").drawImage(v, 0, 0, c.width, c.height);
      var url = c.toDataURL("image/jpeg", 0.72); // throws if tainted
      if (url && url.length > 200)
        frameThumbCache.set(v, { src: src, url: url });
      return url && url.length > 200 ? url : "";
    } catch (e) { return ""; }
  }
  function pageOgImage() {
    var m = document.querySelector(
      "meta[property='og:image'],meta[name='twitter:image']," +
      "meta[property='twitter:image']");
    return absUrl(m && m.getAttribute("content"));
  }
  function videoThumb(v, src, sendUrl, onlyVideo) {
    var U = (typeof SharafMediaUtils !== "undefined")
      ? SharafMediaUtils : null;
    var poster = absUrl(v.poster || (v.getAttribute &&
      (v.getAttribute("poster") || v.getAttribute("data-poster") ||
       v.getAttribute("data-thumbnail"))));
    var cands = [
      { source: "poster", url: poster },
      { source: "block", url: blockThumb(v) },
      { source: "youtube", url: U && U.youtubeThumb
          ? U.youtubeThumb(sendUrl) || U.youtubeThumb(location.href)
          : "" },
      { source: "frame", url: frameThumb(v, src) }
    ];
    // og:image belongs to the page's main video only; on a feed it
    // would be another post's picture.
    if (onlyVideo) cands.push({ source: "og", url: pageOgImage() });
    return U && U.chooseThumb ? U.chooseThumb(cands)
      : (poster || cands[1].url || cands[3].url || "");
  }

  function collectMedia(includeLinks) {
    var items = [];
    var pageTitle = (document.title || "").trim().slice(0, 160);
    try {
      var videos = deepQueryAll("video")
        .slice(0, 50);
      videos.forEach(function (v, i) {
        var src = v.currentSrc || v.src || "";
        if (!src) {
          var so = v.querySelector && v.querySelector("source[src]");
          if (so) src = so.src || "";
        }
        var sendUrl = "";
        // pageUrlFor can scan ancestors (Facebook feeds); cache it
        // per element+src so periodic discovery stays cheap. A new
        // src (SPA reusing the element) or 15s expiry recomputes.
        var cached = mediaSendUrlCache.get(v);
        if (cached && cached.src === src &&
            Date.now() - cached.at < 15000) {
          sendUrl = cached.url;
        } else {
          try { sendUrl = pageUrlFor(v); } catch (e) {}
          if (sendUrl)
            mediaSendUrlCache.set(v, { src: src, url: sendUrl,
                                       at: Date.now() });
        }
        if (!sendUrl && /^https?:\/\//i.test(src)) sendUrl = src;
        // MSE/blob player with no permalink: still list the exact
        // element; its download runs the mark send path.
        if (!sendUrl) sendUrl = location.href;
        var formats = sourceFormats(v);
        if (/^https?:\/\//i.test(src) &&
            !formats.some(function (f) { return f.url === src; })) {
          formats.unshift({ url: src,
            label: v.videoHeight ? v.videoHeight + "p"
                                 : extOf(src).toUpperCase(),
            quality: v.videoHeight ? String(v.videoHeight) : "",
            codec: codecOf(v.getAttribute && v.getAttribute("type")),
            container: extOf(src) });
        }
        items.push({
          elementId: mediaElementId(v, "video"), kind: "video",
          sendUrl: sendUrl,
          srcUrl: /^https?:\/\//i.test(src) ? src : "",
          pageUrl: location.href,
          name: elementName(v, videos.length === 1 ? pageTitle
                                                   : urlFileName(src)) ||
                pageTitle || ("Video " + (i + 1)),
          thumb: videoThumb(v, src, sendUrl, videos.length === 1),
          previewUrl: /^https?:\/\//i.test(src) &&
                      /\.(mp4|webm|m4v)(\?|#|$)/i.test(src) ? src : "",
          quality: v.videoHeight ? v.videoHeight + "p" : "",
          width: v.videoWidth || 0, height: v.videoHeight || 0,
          codec: (formats[0] && formats[0].codec) || "",
          duration: isFinite(v.duration) && v.duration > 0
                    ? v.duration : 0,
          size: 0, formats: formats
        });
      });
      deepQueryAll("audio").slice(0, 50)
        .forEach(function (au, i) {
          var src = au.currentSrc || au.src || "";
          if (!/^https?:\/\//i.test(src)) {
            var so = au.querySelector && au.querySelector("source[src]");
            if (so && /^https?:\/\//i.test(so.src || "")) src = so.src;
          }
          if (!/^https?:\/\//i.test(src) && !/^blob:/.test(src)) {
            var lazy = au.getAttribute && (au.getAttribute("data-src") ||
              au.getAttribute("data-original"));
            if (lazy) { try { src = new URL(lazy, location.href).href; }
                        catch (e) {} }
          }
          if (!/^https?:\/\//i.test(src) && !/^blob:/.test(src)) return;
          var formats = sourceFormats(au);
          items.push({
            elementId: mediaElementId(au, "audio"), kind: "audio",
            sendUrl: /^blob:/.test(src) ? location.href : src,
            srcUrl: /^blob:/.test(src) ? "" : src,
            pageUrl: location.href,
            name: elementName(au, urlFileName(src)) ||
                  ("Audio " + (i + 1)),
            thumb: "", previewUrl: "",
            quality: "", width: 0, height: 0,
            codec: (formats[0] && formats[0].codec) || "",
            duration: isFinite(au.duration) && au.duration > 0
                      ? au.duration : 0,
            size: 0, fileName: urlFileName(src), formats: formats
          });
        });
      deepQueryAll("img").slice(0, 400)
        .forEach(function (im) {
          if (items.length >= 250) return;
          var src = im.currentSrc || im.src || "";
          if (!/^https?:\/\//i.test(src) && im.getAttribute) {
            var lazyImg = im.getAttribute("data-src") ||
              im.getAttribute("data-original") ||
              im.getAttribute("data-lazy-src") || "";
            if (lazyImg) { try { src = new URL(lazyImg, location.href).href; }
                           catch (e) {} }
          }
          if (!/^https?:\/\//i.test(src)) return;
          var w = im.naturalWidth || im.width || 0;
          var h = im.naturalHeight || im.height || 0;
          if (w && h && (w < 120 || h < 80)) return; // icons/sprites
          var url = "";
          try { url = highestImageUrl(im) || src; } catch (e) { url = src; }
          items.push({
            elementId: mediaElementId(im, "image"), kind: "image",
            sendUrl: url, srcUrl: src, pageUrl: location.href,
            name: elementName(im, urlFileName(url)) || "Image",
            thumb: src, previewUrl: src,
            quality: w && h ? w + "×" + h : "",
            width: w, height: h, codec: "", duration: 0, size: 0,
            fileName: imageFileName(im, url),
            formats: [{ url: url, label: w && h ? w + "×" + h
                                                : extOf(url).toUpperCase(),
                        quality: "", codec: "", container: extOf(url) }]
              .concat(srcsetFormats(im.getAttribute &&
                im.getAttribute("srcset"), "image"))
              .concat(im.closest && im.closest("picture")
                ? Array.from(im.closest("picture")
                    .querySelectorAll("source[srcset]"))
                    .flatMap(function (so) {
                      return srcsetFormats(so.getAttribute("srcset"),
                                           "image"); })
                : [])
          });
        });
      // WhatsApp chat blocks (video/voice/document): exact-element
      // items routed through the same send path as the mark.
      if (isWhatsApp()) {
        document.querySelectorAll("[data-id]").forEach(function (blk) {
          if (items.length >= 250) return;
          var kind = waBlockKind(blk);
          if (!kind) return;
          var text = (blk.innerText || blk.textContent || "").trim();
          var fname = kind === "file" &&
            typeof SharafMediaUtils !== "undefined" &&
            SharafMediaUtils.waFileName
            ? SharafMediaUtils.waFileName(text) : "";
          items.push({
            elementId: mediaElementId(blk, kind), kind: kind,
            sendUrl: location.href, srcUrl: "", pageUrl: location.href,
            name: fname || (kind === "video" ? "WhatsApp video"
              : kind === "audio" ? "WhatsApp audio" : "WhatsApp file"),
            thumb: blockThumb(blk), previewUrl: "", quality: "",
            width: 0, height: 0, codec: "", duration: 0, size: 0,
            fileName: fname, formats: [] });
        });
      }
      // Open Graph / Twitter stream metas (exact page media).
      [["og:video:secure_url"], ["og:video:url"], ["og:video"],
       ["twitter:player:stream"]].forEach(function (pair) {
        var meta = document.querySelector(
          "meta[property='" + pair[0] + "'],meta[name='" + pair[0] + "']");
        var u = meta && meta.getAttribute("content");
        if (u && /^https?:\/\//i.test(u)) {
          var ogImg = document.querySelector(
            "meta[property='og:image']");
          items.push({ kind: "video", sendUrl: u, srcUrl: u,
            pageUrl: location.href, name: pageTitle || urlFileName(u),
            thumb: (ogImg && ogImg.getAttribute("content")) || "",
            previewUrl: /\.(mp4|webm|m4v)(\?|#|$)/i.test(u) ? u : "",
            quality: "", width: 0, height: 0, codec: "",
            duration: 0, size: 0,
            formats: [{ url: u, label: extOf(u).toUpperCase(),
                        quality: "", codec: "", container: extOf(u) }] });
        }
      });
      // YouTube playlist/feed: each watch link is a video item with
      // its exact id (the playlist URL itself is never an item).
      if (/(^|\.)youtube\.com$/.test(location.hostname)) {
        var seenYt = {};
        items.forEach(function (it) {
          var U0 = (typeof SharafMediaUtils !== "undefined") ? SharafMediaUtils : null;
          var id0 = U0 && U0.youtubeVideoId ? U0.youtubeVideoId(it.sendUrl) : "";
          if (id0) seenYt[id0] = 1;
        });
        deepQueryAll("a[href*='/watch'],a[href*='/shorts/']").slice(0, 300)
          .forEach(function (a) {
            if (items.length >= 300) return;
            var U = (typeof SharafMediaUtils !== "undefined") ? SharafMediaUtils : null;
            var id = U && U.youtubeVideoId ? U.youtubeVideoId(a.href) : "";
            if (!id || seenYt[id]) return;
            seenYt[id] = 1;
            var card = a.closest && a.closest(
              "ytd-playlist-video-renderer,ytd-video-renderer," +
              "ytd-rich-item-renderer,ytd-compact-video-renderer");
            var titleEl = card && card.querySelector(
              "#video-title,yt-formatted-string#video-title");
            var name = ((titleEl && (titleEl.getAttribute("title") ||
                        titleEl.textContent)) ||
                        a.getAttribute("title") ||
                        a.getAttribute("aria-label") || "").trim().slice(0, 160);
            items.push({ kind: "video",
              sendUrl: "https://www.youtube.com/watch?v=" + id,
              srcUrl: "", pageUrl: location.href,
              name: name || "YouTube video",
              thumb: "https://i.ytimg.com/vi/" + id + "/hqdefault.jpg",
              previewUrl: "", quality: "", width: 0, height: 0,
              codec: "", duration: 0, size: 0, formats: [] });
          });
      }
      // Media links always; file links too after «اجمع كل روابط الصفحة».
      var mediaExt = /^(mp4|webm|mov|mkv|m4v|avi|mp3|m4a|ogg|oga|wav|flac|opus|aac|jpg|jpeg|png|gif|webp|avif|m3u8|mpd)$/;
      var fileExt = /^(pdf|zip|rar|7z|tar|gz|xz|exe|msi|dmg|iso|apk|doc|docx|xls|xlsx|ppt|pptx|txt|epub|torrent)$/;
      deepQueryAll("a[href]").slice(0, 3000)
        .forEach(function (a) {
          if (items.length >= 300) return;
          var href = a.href || "";
          if (!/^https?:\/\//i.test(href)) return;
          var ext = extOf(href);
          var isMedia = mediaExt.test(ext);
          if (!isMedia && !(includeLinks &&
              (fileExt.test(ext) || a.hasAttribute("download")))) return;
          var kind = /^(mp3|m4a|ogg|oga|wav|flac|opus|aac)$/.test(ext)
                     ? "audio"
                     : /^(jpg|jpeg|png|gif|webp|avif)$/.test(ext)
                     ? "image"
                     : isMedia ? "video" : "file";
          items.push({ kind: kind, sendUrl: href, srcUrl: href,
            pageUrl: location.href,
            name: (a.textContent || "").trim().slice(0, 160) ||
                  urlFileName(href),
            thumb: kind === "image" ? href : blockThumb(a),
            previewUrl: kind === "video" &&
                        /^(mp4|webm|m4v)$/.test(ext) ? href : "",
            quality: "", width: 0, height: 0, codec: "",
            duration: 0, size: 0, fileName: urlFileName(href),
            formats: [{ url: href, label: ext.toUpperCase(),
                        quality: "", codec: "", container: ext }] });
        });
      // CSS background images (hero/gallery art with no <img>).
      var bgEls = deepQueryAll("[style*='background'],div,section," +
        "header,article,a,span,li").slice(0, 2500);
      bgEls.forEach(function (el) {
        if (items.length >= 300) return;
        try {
          var bg = "";
          if (el.style && el.style.backgroundImage)
            bg = el.style.backgroundImage;
          if (!bg || bg === "none") {
            var r = el.getBoundingClientRect &&
                    el.getBoundingClientRect();
            if (!r || r.width < 160 || r.height < 100) return;
            bg = getComputedStyle(el).backgroundImage || "";
          }
          var m = /url\(["']?([^"')]+)["']?\)/.exec(bg || "");
          if (!m) return;
          var bu = new URL(m[1], location.href).href;
          if (!/^https?:\/\//i.test(bu) ||
              !/\.(jpg|jpeg|png|webp|avif|gif)(\?|#|$)/i.test(bu)) return;
          items.push({ kind: "image", sendUrl: bu, srcUrl: bu,
            pageUrl: location.href,
            name: elementName(el, urlFileName(bu)) || "Image",
            thumb: bu, previewUrl: bu, quality: "", width: 0,
            height: 0, codec: "", duration: 0, size: 0,
            fileName: urlFileName(bu),
            formats: [{ url: bu, label: extOf(bu).toUpperCase(),
                        quality: "", codec: "", container: extOf(bu) }] });
        } catch (e) {}
      });
      // Resources the page already fetched (network truth in-page):
      // catches lazy/MSE media whose element src is a blob.
      try {
        performance.getEntriesByType("resource").slice(-600)
          .forEach(function (e) {
            if (items.length >= 300) return;
            var U = (typeof SharafMediaUtils !== "undefined")
              ? SharafMediaUtils : null;
            if (!U || !U.classifyNetworkMedia) return;
            var info = U.classifyNetworkMedia(e.name, "",
              e.initiatorType === "img" ? "image"
              : e.initiatorType === "video" ||
                e.initiatorType === "audio" ? "media" : "");
            if (!info) return;
            var sz = e.encodedBodySize || e.transferSize || 0;
            if (info.kind === "image" && sz && sz < 8192) return;
            var nm = U.networkItemName(info.url, info.kind,
                                       info.container);
            items.push({ kind: info.kind, sendUrl: info.url,
              srcUrl: info.url, pageUrl: location.href, name: nm,
              fileName: nm,
              thumb: info.kind === "image" ? info.url : "",
              previewUrl: info.kind === "video" &&
                /^(mp4|webm|m4v)$/.test(info.container) ? info.url : "",
              quality: info.quality ? info.quality + "p" : "",
              width: 0, height: info.quality ? +info.quality : 0,
              codec: info.codec || "", container: info.container || "",
              duration: info.duration || 0,
              size: info.size || sz || 0,
              formats: [{ url: info.url,
                label: info.quality ? info.quality + "p"
                  : (info.container || "").toUpperCase(),
                quality: info.quality || "", codec: info.codec || "",
                container: info.container || "",
                size: info.size || sz || 0 }] });
          });
      } catch (e) {}
    } catch (e) {}
    mediaRegistry.forEach(function (entry, id) {
      if (!entry.el.isConnected) mediaRegistry.delete(id);
    });
    return items.slice(0, 300);
  }

  function reportMedia(explicit) {
    try {
      var items = collectMedia(mediaIncludeLinks);
      var sig = items.map(function (it) {
        return it.kind + ":" + (it.sendUrl || "") + ":" +
               (it.quality || "") + ":" +
               String(it.thumb || "").slice(0, 80);
      }).join("\n");
      if (!explicit && sig === mediaSignature) return;
      mediaSignature = sig;
      runtimeSendOnce({ type: "sharaf-media-found", items: items,
                        explicit: !!explicit,
                        pageUrl: location.href }, 8000);
    } catch (e) {}
  }

  try {
    chrome.runtime.onMessage.addListener(function (msg, sender,
                                                    sendResponse) {
      if (!msg) return false;
      if (msg.type === "sharaf-wa-file-retry") {
        var dl2 = document.querySelector(
          "[data-testid='document-download'], " +
          "button[aria-label*='ownload']");
        if (dl2) dl2.click();
        sendResponse({ ok: !!dl2 });
        return false;
      }
      if (msg.type === "sharaf-media-scan") {
        if (msg.includeLinks) mediaIncludeLinks = true;
        reportMedia(true);
        sendResponse({ ok: true });
        return false;
      }
      if (msg.type === "sharaf-media-download-element") {
        var entry = mediaRegistry.get(msg.elementId);
        if (!entry || !entry.el.isConnected) {
          collectMedia(mediaIncludeLinks);
          entry = mediaRegistry.get(msg.elementId);
        }
        if (!entry || !entry.el.isConnected) {
          sendResponse({ ok: false, error: "element_gone" });
          return false;
        }
        var done = false;
        var timer = setTimeout(function () {
          if (!done) { done = true;
            sendResponse({ ok: false, error: "not_confirmed" }); }
        }, 45000);
        // The mark's send functions report through btn classes
        // (busy/ok/err); mirror that into this reply honestly.
        var fakeBtn = { title: "", classList: {
          add: function (c) {
            if (done) return;
            if (c === "ok" || c === "err") {
              done = true; clearTimeout(timer);
              sendResponse({ ok: c === "ok",
                             error: c === "ok" ? "" : "send_failed" });
            }
          },
          remove: function () {}, contains: function () { return false; }
        } };
        try {
          if (entry.kind === "image") sendImage(entry.el, fakeBtn);
          else if (entry.kind === "audio" || entry.kind === "file")
            sendFile(entry.el, fakeBtn);
          else if (entry.kind === "video" && isWhatsApp() &&
                   entry.el.tagName !== "VIDEO")
            sendWhatsAppBlock(entry.el,
              msg.mediaType === "audio" ? "audio" : "video",
              msg.quality || "best", fakeBtn);
          else send(entry.el,
                    msg.mediaType === "audio" ? "audio" : "video",
                    msg.quality || "best", fakeBtn);
        } catch (e) {
          if (!done) { done = true; clearTimeout(timer);
            sendResponse({ ok: false,
                           error: String((e && e.message) || e) }); }
        }
        return true; // async sendResponse
      }
      return false;
    });
  } catch (e) {}
  setTimeout(function () { reportMedia(false); }, 800);
  setInterval(function () { reportMedia(false); }, 5000);
  try {
    var mediaQueued = false;
    new MutationObserver(function () {
      if (mediaQueued) return; mediaQueued = true;
      setTimeout(function () {
        mediaQueued = false; reportMedia(false);
      }, 2500);
    }).observe(document.documentElement,
      { childList: true, subtree: true });
  } catch (e) {}

  scan();
})();
