// WhatsApp regression tests: chat classification + MAIN-world
// range-completion stream + armed document blob capture.
import assert from "node:assert";
import fs from "node:fs";
import vm from "node:vm";
import { createRequire } from "node:module";
const require = createRequire(import.meta.url);
const u = require("../browser-extension/media-utils.js");

let n = 0;
const eq = (a, b, m) => { assert.strictEqual(a, b, m); n++; };

// Classification: exact chat item kinds, image/text unmarked.
eq(u.classifyWhatsAppBlock({ text: "report final.pdf\n2.1 MB" }), "file");
eq(u.waFileName("x\nreport final.pdf 2 MB"), "report final.pdf");
eq(u.classifyWhatsAppBlock({ testIds: ["document-thumb"] }), "file");
eq(u.classifyWhatsAppBlock({ testIds: ["audio-play"] }), "audio");
eq(u.classifyWhatsAppBlock({ hasAudio: true }), "audio");
eq(u.classifyWhatsAppBlock({ testIds: ["video-thumb"], hasImg: true }), "video");
eq(u.classifyWhatsAppBlock({ hasVideo: true }), "video");
eq(u.classifyWhatsAppBlock({ text: "hello", hasImg: true }), "");
eq(u.classifyWhatsAppBlock({ text: "12:30" }), "");
// Current voice-note DOM: no <audio>, ptt-status icon + seek slider
// + play label. Sent (true_ data-id) and received classify alike.
for (const side of ["sent", "received"]) {
  eq(u.classifyWhatsAppBlock({ text: "0:42", icons: ["ptt-status"],
    labels: ["Play voice message"], hasSlider: true }), "audio", side);
  eq(u.classifyWhatsAppBlock({ text: "0:42", icons: ["ptt-status"],
    labels: ["تشغيل الرسالة الصوتية"], hasSlider: true }), "audio", side+" ar");
}
assert.deepStrictEqual(u.parseContentRange("bytes 0-524287/1572864"),
  { start: 0, end: 524287, total: 1572864 }); n++;

// MAIN helper simulation on web.whatsapp.com.
const TOTAL = 1572864 + 700000; // longer than one 206 range
const sent = [];
const listeners = [];
const sandbox = {
  console, setTimeout: (fn,ms,...a)=>{const t=setTimeout(fn,ms,...a); if(t.unref)t.unref(); return t;}, clearTimeout, Promise, Date, Math, JSON,
  URL, TextEncoder, Uint8Array, ArrayBuffer, WeakMap, Map,
  Blob,
  HTMLAnchorElement: class HTMLAnchorElement { click() {} },
  EventTarget: class EventTarget { dispatchEvent() { return true; } },
  location: { hostname: "web.whatsapp.com", href: "https://web.whatsapp.com/",
              origin: "https://web.whatsapp.com" },
  navigator: { serviceWorker: { controller: {}, ready: Promise.resolve() } },
  document: { addEventListener() {}, querySelectorAll: () => [],
              documentElement: { innerHTML: "" } },
  fetch: async (url, opts) => {
    const range = opts && opts.headers && opts.headers.Range;
    const start = range ? parseInt(range.match(/bytes=(\d+)-/)[1], 10) : 0;
    const end = Math.min(TOTAL - 1, start + 1572864 - 1);
    const len = end - start + 1;
    let delivered = false;
    return {
      ok: false, status: 206,
      headers: { get: (h) => h === "content-range"
          ? `bytes ${start}-${end}/${TOTAL}`
          : h === "content-length" ? String(len)
          : h === "content-type" ? "video/mp4" : null },
      body: { getReader: () => ({ read: async () => {
        if (delivered) return { done: true };
        delivered = true;
        const buf = new Uint8Array(len);
        buf.set([0, 0, 0, 24, 102, 116, 121, 112]); // ftyp
        return { done: false, value: buf };
      } }) }
    };
  }
};
sandbox.window = sandbox;
sandbox.self = sandbox;
sandbox.addEventListener = (ev, fn) => { if (ev === "message") listeners.push(fn); };
sandbox.postMessage = (msg) => {
  sent.push(msg);
  if (msg.__sharafTg === "stream-chunk") {
    // content script ack
    listeners.forEach((fn) => fn({ source: vm.runInContext("window", sandbox),
      data: { __sharafTg: "stream-ack", id: msg.id } }));
  }
};
class FakeMediaElement {
  constructor() { this.tagName = "AUDIO"; this.src = ""; this.currentSrc = "";
    this.muted = false; this.paused = true; this.currentTime = 5; }
  play() { this.paused = false; return Promise.resolve(); }
  pause() { this.paused = true; }
}
sandbox.HTMLMediaElement = FakeMediaElement;
vm.createContext(sandbox);
vm.runInContext(fs.readFileSync(
  new URL("../browser-extension/telegram-main.js", import.meta.url), "utf8"),
  sandbox);

const innerWindow = vm.runInContext("window", sandbox);
const fire = (data) => listeners.forEach((fn) =>
  fn({ source: innerWindow, data }));

// Range completion: two 206 rounds must deliver the real total.
fire({ __sharafTg: "fetch-stream", id: "t1",
       url: "https://web.whatsapp.com/stream/video?key=status_x" });
await new Promise((r) => setTimeout(r, 300));
const meta = sent.find((m) => m.__sharafTg === "stream-meta");
const chunks = sent.filter((m) => m.__sharafTg === "stream-chunk");
const end = sent.find((m) => m.__sharafTg === "stream-end");
eq(meta.total, TOTAL, "meta carries real total");
eq(chunks.reduce((a, c) => a + c.buf.byteLength, 0), TOTAL,
   "all ranges delivered");
eq(end.totalBytes, TOTAL, "stream-end total");

// Armed document blob capture.
sent.length = 0;
fire({ __sharafWa: "arm", id: "wa1" });
const blobUrl = sandbox.URL.createObjectURL(
  new Blob(["hello"], { type: "application/pdf" }));
await new Promise((r) => setTimeout(r, 50));
const blobMsg = sent.find((m) => m.__sharafWa === "blob");
eq(blobMsg && blobMsg.url, blobUrl, "armed blob reported");
eq(blobMsg && blobMsg.size, 5, "blob size reported");

// Detached voice playback: arm, then WhatsApp plays a new Audio()
// that never enters the DOM. The play() hook must report its exact
// blob source, mute+pause it, and restore mute afterwards.
sent.length = 0;
fire({ __sharafWaVoice: "arm", id: "wav1" });
const ackMsg = sent.find((m) => m.__sharafWaVoice === "armed");
eq(ackMsg && ackMsg.id, "wav1", "voice arm ack");
const detached = new FakeMediaElement();
detached.src = "blob:https://web.whatsapp.com/voice-123";
detached.currentSrc = detached.src;
await detached.play();
await new Promise((r) => setTimeout(r, 50));
const voiceMsg = sent.find((m) => m.__sharafWaVoice === "blob");
eq(voiceMsg && voiceMsg.url, detached.src, "detached voice blob captured");
eq(detached.paused, true, "detached voice paused after capture");
eq(detached.muted, false, "mute restored after capture");
// Unarmed playback is untouched.
const free = new FakeMediaElement();
free.src = "blob:https://web.whatsapp.com/other";
await free.play();
eq(free.paused, false, "unarmed playback untouched");
eq(free.muted, false, "unarmed playback not muted");

console.log(`whatsapp tests: ${n}/${n} passed`);
