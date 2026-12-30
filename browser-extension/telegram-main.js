// Sharaf Downloader — Telegram MAIN-world helper.
// Runs in the page's own world on web.telegram.org so fetch() goes
// through Telegram's service worker (the isolated content-script
// world bypasses it and gets a 302/SPA HTML instead of media).
// Only same-origin progressive/download stream URLs (or blob:) are
// fetched. Range slices serve the progressive player stream; the
// /download/ stream is read sequentially and handed to the isolated
// content script chunk by chunk (ack flow control), so no browser
// save dialog is ever involved.
(function () {
  if (window.__sharafTelegramMainV16) return;
  window.__sharafTelegramMainV16 = true;

  // Facebook Stories exact identity: the viewer streams MSE/DASH and
  // the element src is empty; the card's own playable_url arrives in
  // GraphQL responses keyed by the story card id (data-id S:_ISC:<id>).
  // Record ONLY urls found near that id in the same response, so a
  // neighbouring/preloaded story can never be substituted.
  var fbMedia = [];
  var fbTexts = [];
  function fbScan(text) {
    try {
      if (!text || (text.indexOf("playable_url") < 0 && text.indexOf("fbcdn") < 0)) return;
      fbTexts.push(text.slice(0, 2000000));
      if (fbTexts.length > 24) fbTexts.splice(0, fbTexts.length - 24);
      var urlRe = /"([a-zA-Z_]*(?:playable_url|browser_native_(?:hd|sd)_url|progressive_url|dash_manifest[a-zA-Z_]*|video_url|url))"\s*:\s*"((?:\\.|[^"\\])*)"/g;
      var urls = [], m;
      while ((m = urlRe.exec(text)) !== null && urls.length < 60) {
        var u = m[2].replace(/\\\//g, "/").replace(/\\u0026/g, "&")
          .replace(/\\u0025/g, "%").replace(/&amp;/g, "&");
        if (/fbcdn/.test(u)) urls.push({ u: u, hd: /hd/.test(m[1]), at: m.index });
      }
      if (!urls.length) return;
      var idRe = /"(?:id|story_id|card_id)"\s*:\s*"(\d{8,})"|S:_ISC:(\d{8,})/g, ids = [];
      while ((m = idRe.exec(text)) !== null && ids.length < 400)
        ids.push({ id: m[1] || m[2], at: m.index });
      urls.forEach(function (x) {
        var best = "", bestDist = 1e9;
        ids.forEach(function (y) {
          var d = Math.abs(y.at - x.at);
          if (d < bestDist) { bestDist = d; best = y.id; }
        });
        if (best && bestDist < 6000) {
          fbMedia.push({ id: best, url: x.u, hd: x.hd, dist: bestDist,
                         at: Date.now() });
          if (fbMedia.length > 200) fbMedia.splice(0, fbMedia.length - 200);
        }
      });
    } catch (e) {}
  }
  if (/(^|\.)facebook\.com$/.test(location.hostname) && !window.__sharafFbHook) {
    window.__sharafFbHook = true;
    var origFetch = window.fetch;
    window.fetch = function () {
      var p = origFetch.apply(this, arguments);
      try {
        var a0 = arguments[0];
        var u0 = typeof a0 === "string" ? a0 : (a0 && a0.url) || "";
        if (/graphql|ajax/.test(u0)) {
          p.then(function (r) {
            try { r.clone().text().then(fbScan).catch(function () {}); }
            catch (e) {}
          }).catch(function () {});
        }
      } catch (e) {}
      return p;
    };

    var origOpen = XMLHttpRequest.prototype.open;
    var origSend = XMLHttpRequest.prototype.send;
    XMLHttpRequest.prototype.open = function (method, url) {
      this.__sharafUrl = String(url || "");
      return origOpen.apply(this, arguments);
    };
    XMLHttpRequest.prototype.send = function () {
      try {
        if (/graphql|ajax/.test(this.__sharafUrl || "")) {
          var xhr = this;
          xhr.addEventListener("load", function () {
            try { fbScan(String(xhr.responseText || "")); } catch (e) {}
          });
        }
      } catch (e) {}
      return origSend.apply(this, arguments);
    };
  }

  // Exact MSE segment capture (Facebook Stories): copy every
  // appendBuffer chunk per SourceBuffer of the exact element the
  // user opened. Identity by construction; no neighbour segments.
  var fbMse = new WeakMap();
  var fbCaptureChain = Promise.resolve();
  var fbRecordCache = null; // {cardId, chunks:[ArrayBuffer], bytes}
  if (/(^|\.)facebook\.com$/.test(location.hostname) &&
      window.MediaSource && window.SourceBuffer &&
      !window.__sharafMseHook) {
    window.__sharafMseHook = true;
    var origAddSb = MediaSource.prototype.addSourceBuffer;
    var addSbFn = function (mime) {
      var sb = origAddSb.apply(this, arguments);
      try {
        var rec = fbMse.get(this);
        if (!rec) { rec = { buffers: [] }; fbMse.set(this, rec); }
        var entry = { mime: String(mime || ""), chunks: [], bytes: 0 };
        rec.buffers.push(entry);
        sb.__sharafEntry = entry;
      } catch (e) {}
      return sb;
    };
    MediaSource.prototype.addSourceBuffer = addSbFn;
    if (window.ManagedMediaSource)
      ManagedMediaSource.prototype.addSourceBuffer = addSbFn;
    var origAppend = SourceBuffer.prototype.appendBuffer;
    SourceBuffer.prototype.appendBuffer = function (data) {
      try {
        var entry = this.__sharafEntry;
        if (entry && entry.bytes < 268435456) {
          var copy = null;
          if (data instanceof ArrayBuffer) copy = data.slice(0);
          else if (ArrayBuffer.isView(data))
            copy = data.buffer.slice(data.byteOffset,
              data.byteOffset + data.byteLength);
          if (copy && copy.byteLength) {
            entry.chunks.push(copy); entry.bytes += copy.byteLength;
          }
        }
      } catch (e) {}
      return origAppend.apply(this, arguments);
    };
  }
  function fbTrackBytes(entry) {
    // Dedupe exact re-appended init/media segments (seeks replay
    // them); preserve first-append order (init first).
    var seen = {}, parts = [], total = 0;
    (entry ? entry.chunks : []).forEach(function (c) {
      var b = new Uint8Array(c);
      var key = c.byteLength + ":";
      for (var i = 0; i < Math.min(48, b.length); i++) key += b[i] + ",";
      key += "|";
      for (var j = Math.max(0, b.length - 48); j < b.length; j++)
        key += b[j] + ",";
      if (seen[key]) return;
      seen[key] = true; parts.push(c); total += c.byteLength;
    });
    var out = new Uint8Array(total), off = 0;
    parts.forEach(function (c) { out.set(new Uint8Array(c), off); off += c.byteLength; });
    return out;
  }

  // WhatsApp document capture: WA decrypts a document only when its
  // download control is clicked, then saves a blob: anchor. Record
  // blob URLs (metadata only here) and, ONLY while a capture is
  // armed by our mark, intercept that one anchor download so the
  // exact file goes to the app instead of a duplicate browser save.
  var waBlobs = [];
  var waArm = null; // {id, until}
  var waVoiceArm = null; // {id, until} voice-note capture
  function waVoiceReport(url, type, size) {
    if (!waVoiceArm || Date.now() >= waVoiceArm.until) return false;
    if (!/^(blob:|https?:)/.test(String(url || ""))) return false;
    var id = waVoiceArm.id; waVoiceArm = null;
    window.postMessage({ __sharafWaVoice: "blob", id: id,
      url: String(url), type: type || "", size: size || 0 }, "*");
    return true;
  }
  if (/(^|\.)whatsapp\.com$/.test(location.hostname) &&
      window.HTMLMediaElement && !window.__sharafWaVoiceHook) {
    window.__sharafWaVoiceHook = true;
    // WhatsApp Web voice notes are NOT in the DOM: decryption runs
    // in a worker and playback uses a detached new Audio(), so the
    // old code waited forever for an <audio> inside the message
    // block (mark shown, nothing downloaded, sent or received).
    // The choke point is HTMLMediaElement.play(): while our mark
    // has armed a capture, read that exact element's source, mute
    // and pause it, and hand the blob to the content script.
    var origPlay = HTMLMediaElement.prototype.play;
    HTMLMediaElement.prototype.play = function () {
      var el = this;
      var armed = waVoiceArm && Date.now() < waVoiceArm.until &&
        el.tagName === "AUDIO";
      if (!armed) return origPlay.apply(el, arguments);
      var wasMuted = el.muted;
      try { el.muted = true; } catch (e) {}
      var result;
      try { result = origPlay.apply(el, arguments); }
      catch (e) { result = Promise.reject(e); }
      var tries = 0;
      (function capture() {
        var src = el.currentSrc || el.src || "";
        if (/^(blob:|https?:)/.test(src || "")) {
          waVoiceReport(src, "", 0);
          try { el.pause(); el.currentTime = 0; } catch (e) {}
          try { el.muted = wasMuted; } catch (e) {}
          return;
        }
        if (++tries < 40 && waVoiceArm) {
          setTimeout(capture, 250); return;
        }
        try { el.pause(); } catch (e) {}
        try { el.muted = wasMuted; } catch (e) {}
      })();
      return result;
    };
  }
  if (/(^|\.)whatsapp\.com$/.test(location.hostname) &&
      !window.__sharafWaBlobHook) {
    window.__sharafWaBlobHook = true;
    var origCreate = URL.createObjectURL.bind(URL);
    URL.createObjectURL = function (obj) {
      var url = origCreate(obj);
      try {
        waBlobs.push({ url: url, type: (obj && obj.type) || "",
          size: (obj && obj.size) || 0, at: Date.now() });
        if (waVoiceArm && /^audio\//i.test((obj && obj.type) || ""))
          waVoiceReport(url, obj.type || "", obj.size || 0);
        if (waBlobs.length > 60) waBlobs.shift();
        if (waArm && Date.now() < waArm.until)
          window.postMessage({ __sharafWa: "blob", id: waArm.id,
            url: url, type: (obj && obj.type) || "",
            size: (obj && obj.size) || 0, name: "" }, "*");
      } catch (e) {}
      return url;
    };
    // WhatsApp may save via a detached anchor's .click() — that
    // synthetic click can bypass document listeners in some builds.
    var origAnchorClick = HTMLAnchorElement.prototype.click;
    HTMLAnchorElement.prototype.click = function () {
      try {
        if (waArm && Date.now() < waArm.until &&
            /^blob:/.test(this.href || "")) {
          var id2 = waArm.id; waArm = null;
          window.postMessage({ __sharafWa: "blob", id: id2,
            url: this.href, type: "", size: 0,
            name: this.getAttribute("download") || "" }, "*");
          return; // app downloads it; browser never starts
        }
      } catch (e) {}
      return origAnchorClick.apply(this, arguments);
    };
    var origOpen = window.open;
    window.open = function (url) {
      try {
        if (waArm && Date.now() < waArm.until &&
            /^blob:/.test(String(url || ""))) {
          var id3 = waArm.id; waArm = null;
          window.postMessage({ __sharafWa: "blob", id: id3,
            url: String(url), type: "", size: 0, name: "" }, "*");
          return null;
        }
      } catch (e) {}
      return origOpen.apply(window, arguments);
    };
    // WhatsApp may dispatchEvent a synthetic click on a detached
    // anchor: neither .click() override nor document listeners see
    // it. Intercept that dispatch while armed.
    var origDispatch = EventTarget.prototype.dispatchEvent;
    EventTarget.prototype.dispatchEvent = function (ev) {
      try {
        if (waArm && Date.now() < waArm.until && ev &&
            ev.type === "click" && this instanceof HTMLAnchorElement &&
            /^blob:/.test(this.href || "")) {
          var id4 = waArm.id; waArm = null;
          window.postMessage({ __sharafWa: "blob", id: id4,
            url: this.href, type: "", size: 0,
            name: this.getAttribute("download") || "" }, "*");
          return true;
        }
      } catch (e) {}
      return origDispatch.apply(this, arguments);
    };
    document.addEventListener("click", function (e) {
      try {
        if (!waArm || Date.now() >= waArm.until) return;
        var a = e.target && e.target.closest &&
          e.target.closest("a[href^='blob:']");
        if (!a) return;
        e.preventDefault(); e.stopPropagation();
        var id = waArm.id; waArm = null;
        window.postMessage({ __sharafWa: "blob", id: id,
          url: a.href, type: "", size: 0,
          name: a.getAttribute("download") || "" }, "*");
      } catch (err) {}
    }, true);
  }
  var ackWaiters = {};
  window.addEventListener("message", async function (e) {
    if (e.source !== window) return;
    var d = e.data;
    if (!d || typeof d !== "object") return;
    if (d.__sharafWa === "arm" && d.id) {
      waArm = { id: d.id, until: Date.now() + 20000 };
      window.postMessage({ __sharafWa: "armed", id: d.id }, "*");
      return;
    }
    if (d.__sharafWaVoice === "arm" && d.id) {
      waVoiceArm = { id: d.id, until: Date.now() + 25000 };
      window.postMessage({ __sharafWaVoice: "armed", id: d.id }, "*");
      return;
    }
    if (d.__sharafTg === "stream-ack" && d.id) {
      var w = ackWaiters[d.id];
      if (w) { delete ackWaiters[d.id]; w(); }
      return;
    }

    if (d.__sharafFb === "query" && d.id && d.cardId) {
      try { fbScan(document.documentElement.innerHTML || ""); } catch (e) {}
      // Card-proximity candidates: every fbcdn media URL field near
      // THIS card id in the same GraphQL/HTML payload, with field
      // name + distance. The content script probes each candidate's
      // MP4 duration and only accepts a complete file for this card;
      // proximity alone once delivered a shorter/wrong file.
      var prox = [], seenU = {};
      function addCand(u, field, dist) {
        u = String(u || "").replace(/\\\//g, "/").replace(/\\u0026/g, "&")
          .replace(/\\u0025/g, "%").replace(/&amp;/g, "&")
          .replace(/\\u003d/g, "=").replace(/\\u003f/g, "?");
        if (!/fbcdn/.test(u) || seenU[u]) return;
        if (/\.(jpg|jpeg|png|webp)(\?|$)/i.test(u)) return;
        seenU[u] = 1;
        prox.push({ url: u, field: field, hd: /hd/i.test(field),
                    dist: dist });
      }
      fbTexts.forEach(function (text) {
        var anchors = [], at = text.indexOf(String(d.cardId));
        while (at >= 0 && anchors.length < 30) {
          anchors.push(at);
          at = text.indexOf(String(d.cardId), at + String(d.cardId).length);
        }
        if (!anchors.length) return;
        function distTo(idx) {
          var best = 1e9;
          anchors.forEach(function (a) {
            var dd = Math.abs(idx - a);
            if (dd < best) best = dd;
          });
          return best;
        }
        var urlRe = /"([a-zA-Z_]*(?:playable_url|browser_native_(?:hd|sd)_url|progressive_url|video_url|sd_src|hd_src|url))"\s*:\s*"((?:\\.|[^"\\])*)"/g, m;
        while ((m = urlRe.exec(text)) !== null) {
          var dist = distTo(m.index);
          if (dist < 60000) addCand(m[2], m[1], dist);
        }
        // Raw fbcdn URLs inside dash manifests / escaped JSON.
        var rawRe = /https?:(?:\\?\/){2}[^"'\\ ]*fbcdn[^"'\\ ]*/g;
        while ((m = rawRe.exec(text)) !== null) {
          var dist2 = distTo(m.index);
          if (dist2 < 60000) addCand(m[0], "raw", dist2);
        }
      });
      fbMedia.filter(function (x) { return x.id === String(d.cardId); })
        .forEach(function (x) { addCand(x.url, "playable_url", x.dist); });
      prox.sort(function (a, b) {
        return (a.dist - b.dist) || (b.hd - a.hd); });
      window.postMessage({ __sharafFb: "result", id: d.id,
        cands: prox.slice(0, 16),
        urls: prox.slice(0, 6).map(function (x) { return x.url; }),
        total: fbMedia.length, texts: fbTexts.length }, "*");
      return;
    }
    if (d.__sharafFb === "record" && d.id && d.cardId) {
      var rid = d.id, rCard = String(d.cardId),
        rType = d.mediaType === "audio" ? "audio" : "video";
      // Serialize captures: concurrent Video+Audio on one element
      // used to seek-fight and corrupt both files.
      fbCaptureChain = fbCaptureChain.then(async function () {
        try {
          if (fbRecordCache && fbRecordCache.cardId !== rCard)
            fbRecordCache = null; // never repeat previous story
          var vids = Array.prototype.slice.call(
            document.querySelectorAll("video"));
          var video = null;
          vids.forEach(function (v) {
            var node = v;
            for (var i = 0; i < 16 && node; i++) {
              var raw = node.getAttribute && node.getAttribute("data-id");
              if (raw) {
                try {
                  var m = atob(raw).match(/(\d{8,})/);
                  if (m && m[1] === rCard) video = v;
                } catch (e) {}
                break;
              }
              node = node.parentElement;
            }
          });
          if (!video) throw new Error("story_element_not_found");
          var dur = video.duration && isFinite(video.duration)
            ? video.duration : 0;
          function dbg(t) {
            window.postMessage({ __sharafFb: "debug", text: t }, "*");
          }
          async function sendBytes(bytes, type) {
            window.postMessage({ __sharafTg: "stream-meta", id: rid,
              version: 16, ok: true, status: 200, type: type,
              total: bytes.byteLength }, "*");
            for (var off = 0; off < bytes.byteLength; off += 524288) {
              var part = bytes.buffer.slice(
                bytes.byteOffset + off,
                bytes.byteOffset + Math.min(bytes.byteLength, off + 524288));
              var ack = new Promise(function (res) {
                ackWaiters[rid] = res; setTimeout(res, 180000); });
              window.postMessage({ __sharafTg: "stream-chunk", id: rid,
                version: 16, index: 0, buf: part }, "*", [part]);
              await ack;
            }
            window.postMessage({ __sharafTg: "stream-end", id: rid,
              version: 16, totalBytes: bytes.byteLength }, "*");
          }
          async function playThrough(noSeek, mseMode) {
            // Drive the exact element 0 -> end so every MSE segment
            // is appended (or the recording is complete). Fail if
            // the user leaves the card instead of delivering a
            // truncated file.
            if (!noSeek) {
              try { video.currentTime = 0; } catch (e) {}
              await new Promise(function (res) {
                var t = setTimeout(res, 4000);
                video.addEventListener("seeked", function () {
                  clearTimeout(t); res(); }, { once: true });
              });
            }
            video.muted = false;
            try { await video.play(); } catch (e) {}
            var deadline = Date.now() + ((dur || 60) + 25) * 1000;
            for (;;) {
              if (!video.isConnected)
                throw new Error("story_left_before_complete");
              var bufferedEnd = 0;
              try {
                for (var bi = 0; bi < video.buffered.length; bi++)
                  bufferedEnd = Math.max(bufferedEnd,
                    video.buffered.end(bi));
              } catch (e) {}
              if (video.ended ||
                  (dur && video.currentTime >= dur - 0.35) ||
                  (mseMode && dur && bufferedEnd >= dur - 0.5)) break;
              if (Date.now() > deadline)
                throw new Error("story_capture_incomplete");
              if (video.paused) { try { await video.play(); } catch (e) {} }
              await new Promise(function (res) { setTimeout(res, 700); });
            }
            try { video.pause(); } catch (e) {}
          }
          if (fbRecordCache && fbRecordCache.cardId === rCard &&
              fbRecordCache.bytes > 0) {
            dbg("record-cache-hit card=" + rCard + " bytes=" +
              fbRecordCache.bytes + " type=" + rType);
            var cached = new Uint8Array(fbRecordCache.bytes), coff = 0;
            fbRecordCache.chunks.forEach(function (c) {
              cached.set(new Uint8Array(c), coff); coff += c.byteLength; });
            await sendBytes(cached, "video/webm");
            return;
          }
          var msRec = null;
          try {
            if (video.srcObject)
              msRec = fbMse.get(video.srcObject);
          } catch (e) {}
          var buffers = msRec ? msRec.buffers.filter(function (b) {
            return b.bytes > 0; }) : [];
          dbg("mse-info card=" + rCard + " srcObj=" +
            (video.srcObject && video.srcObject.constructor
              ? video.srcObject.constructor.name : "-") +
            " buffers=" + buffers.length +
            " " + buffers.map(function (b) {
              return b.mime.split(";")[0] + ":" + b.bytes; }).join(",") +
            " dur=" + dur);
          if (buffers.length) {
            var bufferedEnd0 = 0;
            try {
              for (var bj = 0; bj < video.buffered.length; bj++)
                bufferedEnd0 = Math.max(bufferedEnd0, video.buffered.end(bj));
            } catch (e) {}
            if (!dur || bufferedEnd0 < dur - 0.5) await playThrough(false, true);
            var vEntry = null, aEntry = null;
            buffers.forEach(function (b) {
              if (/^video\//.test(b.mime) &&
                  (!vEntry || b.bytes > vEntry.bytes)) vEntry = b;
              if (/^audio\//.test(b.mime) &&
                  (!aEntry || b.bytes > aEntry.bytes)) aEntry = b;
            });
            var vBytes = fbTrackBytes(vEntry);
            var aBytes = fbTrackBytes(aEntry);
            dbg("mse-tracks card=" + rCard + " v=" + vBytes.byteLength +
              " a=" + aBytes.byteLength + " type=" + rType);
            if (rType === "audio") {
              if (!aBytes.byteLength) throw new Error("story_no_audio_track");
              await sendBytes(aBytes, "audio/mp4");
              return;
            }
            if (!vBytes.byteLength) throw new Error("story_no_video_track");
            var header = new TextEncoder().encode(
              "SHARAFMSE1\n" + vBytes.byteLength + "\n" +
              aBytes.byteLength + "\n");
            var all = new Uint8Array(header.byteLength +
              vBytes.byteLength + aBytes.byteLength);
            all.set(header, 0);
            all.set(vBytes, header.byteLength);
            all.set(aBytes, header.byteLength + vBytes.byteLength);
            await sendBytes(all, "application/x-sharaf-mse");
            return;
          }
          // Fallback: record the exact element (no MSE segments
          // captured, e.g. helper installed after playback started).
          if (!video.captureStream) throw new Error("capture_unsupported");
          var stream = video.captureStream();
          var mime = "";
          ["video/webm;codecs=vp9,opus", "video/webm;codecs=vp8,opus",
           "video/webm"].forEach(function (t) {
            if (!mime && window.MediaRecorder &&
                MediaRecorder.isTypeSupported(t)) mime = t;
          });
          var rec = new MediaRecorder(stream,
            mime ? { mimeType: mime, videoBitsPerSecond: 12000000,
                     audioBitsPerSecond: 192000 } : undefined);
          var sent = 0, chain = Promise.resolve(), cacheChunks = [];
          window.postMessage({ __sharafTg: "stream-meta", id: rid,
            version: 16, ok: true, status: 200,
            type: mime || "video/webm", total: 0 }, "*");
          rec.ondataavailable = function (ev) {
            if (!ev.data || !ev.data.size) return;
            chain = chain.then(async function () {
              var buf = await ev.data.arrayBuffer();
              cacheChunks.push(buf.slice(0));
              sent += buf.byteLength;
              var ack = new Promise(function (res) {
                ackWaiters[rid] = res; setTimeout(res, 180000); });
              window.postMessage({ __sharafTg: "stream-chunk", id: rid,
                version: 16, index: 0, buf: buf }, "*", [buf]);
              await ack;
            });
          };
          var stopped = new Promise(function (res) { rec.onstop = res; });
          try { video.currentTime = 0; } catch (e) {}
          await new Promise(function (res) {
            var t = setTimeout(res, 4000);
            video.addEventListener("seeked", function () {
              clearTimeout(t); res(); }, { once: true });
          });
          video.muted = false;
          rec.start(1000);
          dbg("record-playing mime=" + mime + " dur=" + dur);
          await playThrough(true);
          rec.stop();
          await stopped;
          await chain;
          fbRecordCache = { cardId: rCard, chunks: cacheChunks, bytes: sent };
          dbg("record-stopped sent=" + sent);
          window.postMessage({ __sharafTg: "stream-end", id: rid,
            version: 16, totalBytes: sent }, "*");
        } catch (err) {
          window.postMessage({ __sharafTg: "stream-meta", id: rid,
            version: 16, ok: false, status: 0,
            error: String((err && err.message) || err) }, "*");
        }
      });
      return;
    }
    if (d.__sharafTg === "ping") {
      window.postMessage({ __sharafTg: "pong", id: d.id, version: 16,
        controller: !!(navigator.serviceWorker && navigator.serviceWorker.controller) }, "*");
      return;
    }
    if (d.__sharafTg === "fetch-stream" && d.id && d.url) {
      var id = d.id;
      try {
        var u = new URL(d.url, location.href);
        var allowed = u.protocol === "blob:" ||
          (u.origin === location.origin &&
           /\/(a|k)\/(download|progressive)\//.test(u.pathname)) ||
          (u.origin === location.origin &&
           /(^|\.)whatsapp\.com$/.test(u.hostname) &&
           /^\/stream\//.test(u.pathname)) ||
          (u.protocol === "https:" &&
           /(^|\.)(fbcdn\.net|cdninstagram\.com|whatsapp\.net)$/.test(u.hostname));
        if (!allowed) throw new Error("url_not_allowed");
        if (navigator.serviceWorker && !navigator.serviceWorker.controller) {
          await Promise.race([
            navigator.serviceWorker.ready,
            new Promise(function (res) { setTimeout(res, 10000); })
          ]);
        }
        // WhatsApp /stream/ answers a plain fetch with ONE 206
        // range (observed: exactly 1,572,864 bytes for a longer
        // status video), so a single read silently truncated the
        // file while looking complete. Follow Content-Range with
        // sequential range fetches until the real total arrives.
        var index = 0, sent = 0, realTotal = 0, metaSent = false;
        var nextStart = 0;
        for (var round = 0; round < 4096; round++) {
          var headers = nextStart > 0
            ? { Range: "bytes=" + nextStart + "-" } : undefined;
          var r = await fetch(u.href,
            { credentials: "include", headers: headers });
          var cr = (r.headers.get("content-range") || "")
            .match(/bytes\s+(\d+)-(\d+)\/(\d+|\*)/i);
          var clen = parseInt(r.headers.get("content-length") || "0", 10) || 0;
          if (cr && cr[3] !== "*") realTotal = parseInt(cr[3], 10) || 0;
          else if (!realTotal && r.status === 200) realTotal = clen;
          if (!metaSent) {
            metaSent = true;
            window.postMessage({ __sharafTg: "stream-meta", id: id,
              version: 16, ok: r.ok || r.status === 206,
              status: r.status,
              type: r.headers.get("content-type") || "",
              total: realTotal,
              controller: !!(navigator.serviceWorker &&
                navigator.serviceWorker.controller) }, "*");
          }
          if ((!r.ok && r.status !== 206) || !r.body) {
            if (round === 0) return;
            throw new Error("http_" + r.status + "_at_" + sent);
          }
          var reader = r.body.getReader();
          for (;;) {
            var part = await reader.read();
            if (part.done) break;
            var buf = part.value.buffer.slice(
              part.value.byteOffset,
              part.value.byteOffset + part.value.byteLength);
            sent += buf.byteLength;
            var ack = new Promise(function (res) {
              ackWaiters[id] = res;
              setTimeout(res, 180000);
            });
            window.postMessage({ __sharafTg: "stream-chunk", id: id,
              version: 16, index: index++, buf: buf }, "*", [buf]);
            await ack;
          }
          if (!realTotal || sent >= realTotal) break;
          if (sent <= nextStart) throw new Error("stream_stalled_at_" + sent);
          nextStart = sent;
        }
        if (realTotal && sent < realTotal)
          throw new Error("stream_incomplete_" + sent + "_of_" + realTotal);
        window.postMessage({ __sharafTg: "stream-end", id: id,
          version: 16, totalBytes: sent }, "*");
      } catch (err) {
        window.postMessage({ __sharafTg: "stream-meta", id: id, version: 16,
          ok: false, status: 0,
          error: String((err && err.message) || err) }, "*");
      }
      return;
    }
    if (d.__sharafTg !== "fetch-range" || !d.id || !d.url) return;
    var reply = { __sharafTg: "range-result", id: d.id, version: 16 };
    try {
      var u2 = new URL(d.url, location.href);
      var isBlob = u2.protocol === "blob:";
      var isProgressive = u2.origin === location.origin &&
        /\/(a|k)\/progressive\//.test(u2.pathname);
      var isWaStream = u2.origin === location.origin &&
        /(^|\.)whatsapp\.com$/.test(u2.hostname) &&
        /^\/stream\//.test(u2.pathname);
      var isCdn = u2.protocol === "https:" &&
        /(^|\.)(fbcdn\.net|cdninstagram\.com|whatsapp\.net)$/.test(u2.hostname);
      if (!isBlob && !isProgressive && !isWaStream && !isCdn)
        throw new Error("url_not_allowed");
      if (navigator.serviceWorker && !navigator.serviceWorker.controller) {
        await Promise.race([
          navigator.serviceWorker.ready,
          new Promise(function (res) { setTimeout(res, 10000); })
        ]);
      }
      var start = Math.max(0, d.start | 0);
      var end = Math.max(start, d.end | 0);
      var r2 = await fetch(u2.href, {
        credentials: "include",
        headers: { Range: "bytes=" + start + "-" + end }
      });
      var buf2 = await r2.arrayBuffer();
      reply.ok = r2.ok || r2.status === 206;
      reply.status = r2.status;
      reply.type = r2.headers.get("content-type") || "";
      reply.contentRange = r2.headers.get("content-range") || "";
      reply.contentLength = r2.headers.get("content-length") || "";
      reply.location = r2.headers.get("location") || "";
      reply.controller = !!(navigator.serviceWorker && navigator.serviceWorker.controller);
      reply.buf = buf2;
      window.postMessage(reply, "*", [buf2]);
    } catch (err2) {
      reply.ok = false;
      reply.error = String((err2 && err2.message) || err2);
      window.postMessage(reply, "*");
    }
  });
})();
