// Sharaf Downloader: logo button above every video + Audio / Video>quality menu
(function () {
  if (window.__sharafInjectedV26) return;
  window.__sharafInjectedV26 = true;

  var QUALITIES = [
    ["best", "Best quality / أعلى جودة"],
    ["1080", "1080p"], ["720", "720p"], ["480", "480p"], ["360", "360p"]
  ];
  var entries = new Map(); // video -> {host, shadow, menu, sub, open}
  var rafPending = false;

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
      var m = location.href.match(/[?&]v=([\w-]{6,})/) ||
              location.pathname.match(/\/(?:shorts|live|embed)\/([\w-]{6,})/);
      if (m) return "https://www.youtube.com/watch?v=" + m[1];
      return location.href;
    }
    if (/(^|\.)(x|twitter)\.com$/.test(host) && !/\/status\/\d+/.test(location.pathname)) {
      // Feed: the video may sit in a post quoting another post. The old
      // link scoring picked the quoted author's status link inside the
      // video card ("No video could be found in this tweet"). The post's
      // own timestamp link (contains <time>) above the video is the owner.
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

  // ---- Telegram Web capture ----
  // Telegram Web plays media from a progressive/blob stream inside the
  // signed-in session; the chat URL alone identifies no file. Fetch the
  // stream here (page context, user's own session) and upload the bytes
  // to the app through the background worker in base64 chunks.
  function telegramInfo(video) {
    var chatId = null, m = location.hash.match(/-100(\d+)/);
    if (m) chatId = m[1];
    var messageId = null, title = "", node = video;
    for (var i = 0; i < 25 && node; i++) {
      node = node.parentElement;
      if (!node) break;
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
    }
    if (!title) title = (document.title || "Telegram video").trim();
    var url = chatId && messageId ? "https://t.me/c/" + chatId + "/" + messageId : location.href;
    return { url: url, title: title.slice(0, 80) };
  }

  function bufToBase64(buf) {
    var bytes = new Uint8Array(buf), bin = "", step = 32768;
    for (var i = 0; i < bytes.length; i += step)
      bin += String.fromCharCode.apply(null, bytes.subarray(i, i + step));
    return btoa(bin);
  }

  function runtimeSend(msg) {
    return new Promise(function (resolve) {
      try { chrome.runtime.sendMessage(msg, function (r) { resolve(r || { ok: false }); }); }
      catch (e) { resolve({ ok: false, error: String(e) }); }
    });
  }

  function looksLikeMedia(buf) {
    if (!buf || buf.byteLength < 10000) return false;
    var b = new Uint8Array(buf.slice(0, 16));
    var tag = String.fromCharCode(b[4], b[5], b[6], b[7]);
    return tag === "ftyp" || tag === "moov" || tag === "mdat" || tag === "free" ||
      (b[0] === 0x1a && b[1] === 0x45) || // webm/mkv
      (b[0] === 0x4f && b[1] === 0x67 && b[2] === 0x67) || // ogg
      (b[0] === 0x49 && b[1] === 0x44 && b[2] === 0x33); // mp3 id3
  }

  async function fetchWhole(src) {
    // No Range header: Telegram's service worker streams the whole file.
    var r = await fetch(src, { credentials: "include" });
    if (!r.ok && r.status !== 206) throw new Error("http_" + r.status);
    var type = r.headers.get("content-type") || "";
    if (/text\/html/.test(type)) throw new Error("html_not_media");
    var total = parseInt(r.headers.get("content-length") || "0", 10) || 0;
    if (!r.body || !r.body.getReader) {
      var buf = await r.arrayBuffer();
      if (!looksLikeMedia(buf)) throw new Error("not_media");
      return { buf: buf, type: type };
    }
    var reader = r.body.getReader(), parts = [], done = 0;
    while (true) {
      var step = await reader.read();
      if (step.done) break;
      parts.push(step.value); done += step.value.byteLength;
    }
    if (total && done < total) throw new Error("short_" + done + "_" + total);
    var out = new Uint8Array(done), off = 0;
    parts.forEach(function (part) { out.set(part, off); off += part.byteLength; });
    if (!looksLikeMedia(out.buffer)) throw new Error("not_media");
    return { buf: out.buffer, type: type };
  }

  async function fetchRanged(src) {
    var first = await fetch(src, { credentials: "include", headers: { Range: "bytes=0-524287" } });
    if (!first.ok && first.status !== 206) throw new Error("http_" + first.status);
    var type = first.headers.get("content-type") || "";
    if (/text\/html/.test(type)) throw new Error("html_not_media");
    var cr = first.headers.get("content-range") || "";
    var totalM = cr.match(/\/(\d+)\s*$/);
    var firstBuf = await first.arrayBuffer();
    if (first.status !== 206 || !totalM) {
      if (!looksLikeMedia(firstBuf)) throw new Error("not_media");
      return { buf: firstBuf, type: type };
    }
    var total = parseInt(totalM[1], 10);
    var out = new Uint8Array(total);
    out.set(new Uint8Array(firstBuf), 0);
    var done = firstBuf.byteLength;
    while (done < total) {
      var end = Math.min(done + 524287, total - 1), got = null, lastErr = null;
      for (var attempt = 0; attempt < 3 && !got; attempt++) {
        try {
          var r = await fetch(src, { credentials: "include", headers: { Range: "bytes=" + done + "-" + end } });
          if (!r.ok && r.status !== 206) throw new Error("http_" + r.status);
          var b = await r.arrayBuffer();
          if (!b.byteLength) throw new Error("empty_chunk");
          got = b;
        } catch (e) { lastErr = e; }
      }
      if (!got) throw lastErr || new Error("chunk_failed");
      out.set(new Uint8Array(got), done);
      done += got.byteLength;
    }
    if (!looksLikeMedia(out.buffer)) throw new Error("not_media");
    return { buf: out.buffer, type: type };
  }

  async function fetchTelegramMedia(video) {
    // Make sure the stream exists: Telegram loads src lazily on play.
    try {
      if (!video.currentSrc && !video.src) {
        video.preload = "auto";
        var wasMuted = video.muted, wasPaused = video.paused;
        video.muted = true;
        try { await video.play(); } catch (e) {}
        await new Promise(function (res) { setTimeout(res, 2500); });
        if (wasPaused) { try { video.pause(); } catch (e) {} }
        video.muted = wasMuted;
      }
    } catch (e) {}
    var candidates = [];
    [video.currentSrc, video.src].forEach(function (u) { if (u && candidates.indexOf(u) < 0) candidates.push(u); });
    var sourceEl = video.querySelector && video.querySelector("source[src]");
    if (sourceEl && sourceEl.src && candidates.indexOf(sourceEl.src) < 0) candidates.push(sourceEl.src);
    try {
      performance.getEntriesByType("resource").forEach(function (e) {
        if (/web\.telegram\.org\/[ak]\/progressive\//.test(e.name) && candidates.indexOf(e.name) < 0)
          candidates.push(e.name);
      });
    } catch (e) {}
    // Prefer the progressive URL of THIS video (currentSrc) first, then
    // the most recent progressive entries.
    var ordered = candidates.slice(0, 2).concat(candidates.slice(2).reverse());
    var lastErr = null;
    for (var i = 0; i < ordered.length; i++) {
      try { return await fetchWhole(ordered[i]); } catch (e) { lastErr = e; }
      try { return await fetchRanged(ordered[i]); } catch (e) { lastErr = e; }
    }
    throw lastErr || new Error("no_src");
  }

  async function sendTelegram(video, mediaType, quality, btn) {
    btn.classList.add("busy");
    try {
      var media = await fetchTelegramMedia(video);
      var info = telegramInfo(video);
      var ext = mediaType === "audio" ? ".mp3" : ".mp4";
      var name = info.title.replace(/[\\/:*?"<>|]/g, "-").trim() || "Telegram video";
      var uploadId = "tg" + Date.now() + Math.random().toString(36).slice(2, 10);
      var start = await runtimeSend({ type: "sharaf-upload-start", uploadId: uploadId,
        url: info.url, fileName: name + ext, mediaType: mediaType,
        quality: quality || "best", totalBytes: media.buf.byteLength });
      if (!start.ok) throw new Error(start.error || "upload_start_failed");
      var CHUNK = 786432, index = 0;
      for (var off = 0; off < media.buf.byteLength; off += CHUNK) {
        var part = media.buf.slice(off, off + CHUNK);
        var r = await runtimeSend({ type: "sharaf-upload-chunk", uploadId: uploadId,
          index: index++, data: bufToBase64(part) });
        if (!r.ok) throw new Error(r.error || "upload_chunk_failed");
      }
      var fin = await runtimeSend({ type: "sharaf-upload-finish", uploadId: uploadId });
      if (!fin.ok) throw new Error(fin.error || "upload_finish_failed");
      btn.classList.remove("busy"); btn.classList.add("ok");
      setTimeout(function () { btn.classList.remove("ok"); }, 1800);
    } catch (e) {
      btn.classList.remove("busy"); btn.classList.add("err");
      btn.title = "Sharaf Downloader — تعذر التقاط فيديو تيليجرام، شغّل الفيديو وحاول مجددًا";
      setTimeout(function () { btn.classList.remove("err"); }, 2500);
      // No fallback item: a private t.me/c link alone cannot download
      // and only created a doomed failed entry in the app.
    }
  }

  function send(video, mediaType, quality, btn) {
    if (/(^|\.)telegram\.org$/.test(location.hostname)) {
      sendTelegram(video, mediaType, quality, btn);
      return;
    }
    var url = pageUrlFor(video) + "#sharaf-media=" + mediaType + ":" + (quality || "best");
    btn.classList.add("busy");
    try {
      chrome.runtime.sendMessage(
        { type: "sharaf-download", url: url, referer: location.href,
          mediaType: mediaType, quality: quality || "best" },
        function (resp) {
          btn.classList.remove("busy");
          btn.classList.add(resp && resp.ok ? "ok" : "err");
          setTimeout(function () { btn.classList.remove("ok", "err"); }, 1800);
        });
    } catch (e) { btn.classList.remove("busy"); }
  }

  function makeEntry(video) {
    var host = document.createElement("div");
    host.setAttribute("data-sharaf-overlay", "1");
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
      "<button class='btn' title='Sharaf Downloader — تنزيل الفيديو' aria-label='Download with Sharaf Downloader'>" +
      "<img alt='Sharaf'></button>" +
      "<div class='menu'>" +
      "<div class='item' data-act='audio'><span>🎵 Audio</span><span class='arrow'>MP3</span></div>" +
      "<div class='item has-sub' data-act='video'><span>🎬 Video</span><span class='arrow'>▶</span>" +
      "<div class='sub'>" +
      QUALITIES.map(function (q) {
        return "<div class='item' data-quality='" + q[0] + "'><span>" + q[1] + "</span></div>";
      }).join("") +
      "</div></div></div></div>";
    var img = shadow.querySelector("img");
    img.src = logoUrl();
    var btn = shadow.querySelector(".btn");
    var menu = shadow.querySelector(".menu");
    var videoItem = shadow.querySelector("[data-act='video']");
    var entry = { host: host, btn: btn, menu: menu, open: false, hover: false, hostHover: false };

    btn.addEventListener("click", function (e) {
      e.preventDefault(); e.stopPropagation();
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
      send(video, "audio", "best", btn);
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
        send(video, "video", el.getAttribute("data-quality"), btn);
      });
    });
    // Logo appears ONLY while the mouse is over the video (top-left),
    // and stays while interacting with the logo/menu itself.
    ["mouseenter", "pointerenter", "mousemove"].forEach(function (ev) {
      video.addEventListener(ev, function () { entry.hover = true; schedulePlace(); }, { passive: true });
    });
    ["mouseleave", "pointerleave"].forEach(function (ev) {
      video.addEventListener(ev, function () { entry.hover = false; schedulePlace(); }, { passive: true });
    });
    host.addEventListener("mouseenter", function () { entry.hostHover = true; schedulePlace(); });
    host.addEventListener("mouseleave", function () {
      entry.hostHover = false;
      if (!entry.hover && entry.open) { entry.open = false; menu.classList.remove("open"); }
      schedulePlace();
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
      var visible = (entry.hover || entry.hostHover || entry.open ||
          entry.btn.classList.contains("busy")) &&
        r.width >= 120 && r.height >= 68 &&
        r.bottom > 0 && r.right > 0 && r.top < innerHeight && r.left < innerWidth &&
        style.visibility !== "hidden" && style.display !== "none" && Number(style.opacity) > 0.05;
      entry.host.style.display = visible ? "block" : "none";
      if (!visible) return;
      // Above the video: top-left inside its frame (clamped to viewport)
      var x = Math.max(4, Math.min(r.left + 8, innerWidth - 46));
      var y = Math.max(4, Math.min(r.top + 8, innerHeight - 46));
      entry.host.style.left = x + "px";
      entry.host.style.top = y + "px";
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
    document.querySelectorAll("video").forEach(function (v) {
      if (!entries.has(v)) makeEntry(v);
    });
    schedulePlace();
  }

  // Player control layers often cover the <video>, so mouseenter on the
  // video itself never fires. Hit-test the pointer against video rects.
  document.addEventListener("pointermove", function (e) {
    var changed = false;
    entries.forEach(function (entry, video) {
      var r = video.getBoundingClientRect();
      var inside = e.clientX >= r.left && e.clientX <= r.right &&
                   e.clientY >= r.top && e.clientY <= r.bottom;
      if (inside !== entry.hover) { entry.hover = inside; changed = true; }
    });
    if (changed) schedulePlace();
  }, { passive: true, capture: true });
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
  new MutationObserver(function () { scan(); })
    .observe(document.documentElement, { childList: true, subtree: true });
  setInterval(function () { scan(); }, 1500);
  scan();
})();
