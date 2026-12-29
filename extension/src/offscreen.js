// The picture desk of the extension: one hidden document that answers every page. For each picture address:
//
//   1. seen before (memory, kept on disk between restarts) — answered at once;
//   2. a public web address — the FilterPhone server is asked (the same engine as the phones; many pictures in
//      one request, every answer arrives as soon as it is ready), while the page downloads the picture itself;
//   3. the server could not check it, or did not answer within HEDGE_MS — this computer checks it too
//      (checker.js, in a worker), and the first answer counts.
//
// Only addresses are sent, never the picture, the page's address or anything about the person. Without a server
// (or while it does not answer) everything is checked on this computer.

import { Breaker, JsonLines, publicPicture, svgHasPhoto, urlKey } from "./shared.js";

const BATCH = 32; // addresses per request
const REQUESTS = 6; // requests at once
const AHEAD = 16; // pictures further down the page that are asked about at once: they never hold what is on the screen
const GATHER_MS = 8; // the pictures of one screen go out together
const HEDGE_MS = 350;
const REQUEST_MS = 9000;
const LOCAL_AT_ONCE = 4; // pictures being downloaded and checked here at once
const PAINT_WAIT_MS = 2500; // level 2: the server paints a woman precisely, this computer only her face — wait for it
const LOAD_MS = 8000;
const MEMORY = 30_000;
const REST_MS = 60_000; // a checking worker with nothing to do for this long is closed, and its memory is free again
const KEEP_MS = 7 * 86_400_000;

let settings = { level: 1, server: null };
const breaker = new Breaker();
export const stats = {
  asked: 0, remembered: 0, server: 0, local: 0, failed: 0, blocked: 0, painted: 0, serverMs: 0, localMs: 0,
  requests: 0, requestErrors: 0, workerRestarts: 0, loadMs: 0, checkMs: 0,
};
const problems = []; // the last pictures nobody could read (memory only, for diagnostics)

// ------------------------------------------------------------------ what is already known

const known = new Map(); // key -> { v, at } (insertion order = least recently used first)
let disk = null;

function openDisk() {
  return new Promise((resolve, reject) => {
    const open = indexedDB.open("filterphone", 1);
    open.onupgradeneeded = () => open.result.createObjectStore("verdicts");
    open.onsuccess = () => resolve(open.result);
    open.onerror = () => reject(open.error);
  });
}

const loaded = (async () => {
  disk = await openDisk();
  const store = disk.transaction("verdicts").objectStore("verdicts");
  const all = (request) => new Promise((resolve, reject) => {
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(request.error);
  });
  const [keys, values] = await Promise.all([all(store.getAllKeys()), all(store.getAll())]);
  const now = Date.now();
  const old = [];
  keys.forEach((k, i) => {
    if (now - values[i].at < KEEP_MS && keys.length - i <= MEMORY) {
      known.set(k, values[i]);
    } else {
      old.push(k);
    }
  });
  if (old.length > 0) {
    const cleanup = disk.transaction("verdicts", "readwrite").objectStore("verdicts");
    old.forEach((k) => cleanup.delete(k));
  }
})().catch(() => {}); // no disk (private mode, full): memory only

let unsaved = [];
function save() {
  const list = unsaved;
  unsaved = [];
  try {
    const store = disk?.transaction("verdicts", "readwrite").objectStore("verdicts");
    list.forEach(([k, value]) => store?.put(value, k));
  } catch {
    // memory still has them
  }
}

function remember(key, result) {
  if (result.v === "fail") {
    return;
  }
  known.delete(key);
  const value = { v: result.v, src: result.src, at: Date.now() };
  known.set(key, value);
  if (known.size > MEMORY) {
    known.delete(known.keys().next().value);
  }
  if (!result.src) { // painted pictures are large: memory only
    if (unsaved.length === 0) {
      setTimeout(save, 1000);
    }
    unsaved.push([key, value]);
  }
}

// ------------------------------------------------------------------ pictures being checked

const pending = new Map(); // key -> { key, url, level, waiters: Map(port, Set(id)), visible, asked, local, timer }
const toServer = [[], []]; // [visible, the rest]
const toLocal = [[], []]; // [must: only this computer can, maybe: the server is slow]
let gathering = null;
let requests = 0;
let ahead = 0;
let running = 0;

function ask(port, id, url, visible) {
  stats.asked++;
  const { level } = settings;
  if (level <= 0) {
    port.postMessage({ t: "res", id, v: "clean" });
    return;
  }
  const key = `${level}:${url.length > 4000 ? url.length : ""}${urlKey(url)}`;
  const hit = known.get(key);
  if (hit) {
    stats.remembered++;
    known.delete(key);
    known.set(key, hit);
    port.postMessage({ t: "res", id, v: hit.v, src: hit.src });
    return;
  }
  let entry = pending.get(key);
  if (!entry) {
    entry = { key, url, level, waiters: new Map(), visible: false, asked: false, local: "", timer: 0, since: performance.now() };
    pending.set(key, entry);
    if (settings.server && breaker.closed && publicPicture(url)) {
      toServer[visible ? 0 : 1].push(entry);
      sendSoon();
    } else {
      queueLocal(entry, "must");
    }
  } else if (visible && !entry.visible && !entry.asked && !entry.local) {
    toServer[0].push(entry); // it was waiting with the pictures further down: now it is on the screen
    sendSoon();
  }
  if (visible && !entry.visible) {
    entry.visible = true;
    if (entry.asked && !entry.local && performance.now() - entry.askedAt > HEDGE_MS) {
      queueLocal(entry, "maybe");
    }
  }
  if (!entry.waiters.has(port)) {
    entry.waiters.set(port, new Set());
  }
  entry.waiters.get(port).add(id);
}

function leave(port, id) {
  for (const entry of pending.values()) {
    const ids = entry.waiters.get(port);
    if (!ids) {
      continue;
    }
    if (id === undefined) {
      entry.waiters.delete(port);
    } else if (ids.delete(id) && ids.size === 0) {
      entry.waiters.delete(port);
    }
    if (entry.waiters.size === 0 && !entry.asked && entry.local !== "running") {
      pending.delete(entry.key); // scrolled past, or the page was closed, before the check began
    }
  }
}

function settle(entry, result, keep = true) {
  if (pending.get(entry.key) !== entry) {
    return; // the other side answered first
  }
  pending.delete(entry.key);
  clearTimeout(entry.timer);
  if (keep) {
    remember(entry.key, result);
  }
  stats.blocked += result.v === "blocked";
  stats.painted += result.v === "paint";
  stats.failed += result.v === "fail";
  for (const [port, ids] of entry.waiters) {
    for (const id of ids) {
      post(port, { t: "res", id, v: result.v, src: result.src });
    }
  }
}

function post(port, message) {
  try {
    port.postMessage(message);
  } catch {
    // the page is gone
  }
}

// ------------------------------------------------------------------ the server

const ANSWERS = { pass: "clean", block: "blocked", paint: "paint" };

function nextOf(queue) {
  while (queue.length > 0) {
    const entry = queue.shift();
    if (pending.get(entry.key) === entry && !entry.asked) {
      entry.asked = true; // it may be in both queues
      entry.askedAt = performance.now();
      return entry;
    }
  }
  return null;
}

function sendSoon() {
  gathering ??= setTimeout(send, GATHER_MS);
}

function send() {
  gathering = null;
  while (requests < REQUESTS) {
    const batch = [];
    let entry;
    while (batch.length < BATCH && (entry = nextOf(toServer[0]))) {
      batch.push(entry);
    }
    while (batch.length < BATCH && ahead < AHEAD && (entry = nextOf(toServer[1]))) {
      entry.ahead = true;
      ahead++;
      batch.push(entry);
    }
    if (batch.length === 0) {
      return;
    }
    if (!settings.server || !breaker.closed) {
      batch.forEach((e) => {
        landed(e);
        queueLocal(e, "must");
      });
      continue;
    }
    requests++;
    request(batch).finally(() => {
      requests--;
      send();
    });
  }
}

/** The server is done with this picture (answered or not): the next one further down may go. */
function landed(entry) {
  entry.answered = true;
  if (entry.ahead) {
    entry.ahead = false;
    ahead--;
    sendSoon();
  }
}

async function request(batch) {
  const { server, token } = settings.server;
  const started = performance.now();
  stats.requests++;
  for (const entry of batch) {
    entry.timer = setTimeout(() => entry.visible && queueLocal(entry, "maybe"), HEDGE_MS);
  }
  const abort = new AbortController();
  const timeout = setTimeout(() => abort.abort(), REQUEST_MS);
  try {
    const response = await fetch(`${server}/v1/pc/images`, {
      method: "POST",
      headers: { "content-type": "application/json", authorization: `Bearer ${token}` },
      body: JSON.stringify({ urls: batch.map((e) => e.url) }),
      credentials: "omit",
      cache: "no-store",
      signal: abort.signal,
    });
    if (!response.ok) {
      throw new Error(`HTTP ${response.status}`);
    }
    let current = true;
    const lines = new JsonLines((line) => {
      if (line.rev !== undefined) {
        current = line.rev === settings.rev;
        if (!current) { // these answers follow settings that are not here yet: used now, and not kept
          chrome.runtime.sendMessage({ type: "fp:refresh" }).catch(() => {});
        }
        return;
      }
      const entry = batch[line.i];
      if (!entry) {
        return;
      }
      landed(entry);
      const v = ANSWERS[line.a];
      if (!v) {
        queueLocal(entry, "must"); // the server could not read it: this computer can (it is signed in)
        return;
      }
      stats.server++;
      stats.serverMs += performance.now() - started;
      settle(entry, v === "paint" ? { v, src: `data:${line.ct};base64,${line.b}` } : { v }, current);
    });
    const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
    for (;;) {
      const { value, done } = await reader.read();
      if (done) {
        break;
      }
      lines.feed(value);
    }
    breaker.ok();
  } catch {
    stats.requestErrors++;
    breaker.fail();
  } finally {
    clearTimeout(timeout);
    batch.forEach((e) => {
      landed(e);
      queueLocal(e, "must"); // whatever was not answered
    });
  }
}

// ------------------------------------------------------------------ this computer

function queueLocal(entry, kind) {
  if (pending.get(entry.key) !== entry || entry.local === "running" || entry.local === "must") {
    return;
  }
  clearTimeout(entry.timer);
  entry.local = kind;
  toLocal[kind === "must" ? 0 : 1].push(entry);
  pump();
}

function nextForLocal() {
  const [must, maybe] = toLocal;
  for (const pass of [true, false]) { // what is on the screen first
    for (let i = 0; i < must.length; i++) {
      const entry = must[i];
      if (pending.get(entry.key) !== entry || entry.local === "running") {
        must.splice(i--, 1);
      } else if (entry.visible || !pass) {
        must.splice(i, 1);
        return entry;
      }
    }
  }
  while (maybe.length > 0) { // from the end: the server is working on the first ones
    const entry = maybe.pop();
    if (pending.get(entry.key) === entry && entry.local === "maybe") {
      return entry;
    }
  }
  return null;
}

function pump() {
  while (running < LOCAL_AT_ONCE) {
    const entry = nextForLocal();
    if (!entry) {
      return;
    }
    entry.local = "running";
    running++;
    const started = performance.now();
    checkHere(entry)
      .catch((error) => {
        problems.push(`${error?.message ?? error} ${entry.url.slice(0, 160)}`);
        problems.splice(0, problems.length - 20);
        return { v: "fail" };
      })
      .then((result) => {
        if (pending.get(entry.key) === entry) {
          stats.local++;
          stats.localMs += performance.now() - started;
        }
        const wait = PAINT_WAIT_MS - (performance.now() - entry.askedAt);
        if (entry.level === 2 && result.v !== "clean" && entry.asked && !entry.answered && wait > 0) {
          setTimeout(() => settle(entry, result), wait);
        } else {
          settle(entry, result);
        }
        running--;
        pump();
      });
  }
}

async function checkHere({ url, level }) {
  const started = performance.now();
  const response = await fetch(url, { credentials: "include", cache: "force-cache", signal: AbortSignal.timeout(LOAD_MS) });
  if (!response.ok) {
    throw new Error(`HTTP ${response.status}`);
  }
  let image = await response.blob();
  const read = performance.now();
  stats.loadMs += read - started;
  if (image.type.startsWith("image/svg")) {
    if (!svgHasPhoto(await image.text())) {
      return { v: "clean" };
    }
    image = await rasterize(image);
  }
  const result = await pictures.call({ kind: "picture", image, level });
  stats.checkMs += performance.now() - read;
  return result;
}

/** createImageBitmap does not take SVG blobs: drawn through an <img>. */
async function rasterize(blob) {
  const url = URL.createObjectURL(blob);
  try {
    const img = new Image();
    img.src = url;
    await img.decode();
    return pixels(img, img.naturalWidth || 512, img.naturalHeight || 512, 1024);
  } finally {
    URL.revokeObjectURL(url);
  }
}

/**
 * A worker with the models. It exists only while this computer has something to check itself: with the server
 * answering and no video playing, no model is loaded at all. A check that does not come back in time means that the
 * worker is stuck: it is replaced, and only the checks it held fail (and are asked again by the page) — never
 * everything after them.
 */
class Checker {
  constructor(role, limitMs) {
    Object.assign(this, { role, limitMs, worker: null, calls: new Map(), next: 0, info: null, rest: 0 });
  }

  start() {
    this.worker = new Worker(`checker.js?role=${this.role}`, { type: "module" });
    this.worker.onmessage = ({ data }) => {
      if (data.info) {
        this.info = data.info;
        return;
      }
      const call = this.calls.get(data.id);
      if (call) {
        this.calls.delete(data.id);
        clearTimeout(call.timer);
        data.error ? call.reject(new Error(data.error)) : call.resolve(data.result);
        if (this.calls.size === 0) {
          this.rest = setTimeout(() => this.close(), REST_MS);
        }
      }
    };
    this.worker.onerror = () => this.restart();
  }

  close() {
    clearTimeout(this.rest);
    this.worker?.terminate();
    Object.assign(this, { worker: null, info: null });
  }

  restart() {
    stats.workerRestarts++;
    this.close();
    const calls = [...this.calls.values()];
    this.calls.clear();
    for (const call of calls) {
      clearTimeout(call.timer);
      call.reject(new Error("checker restarted"));
    }
  }

  call(message) {
    clearTimeout(this.rest);
    if (!this.worker) {
      this.start();
    }
    return new Promise((resolve, reject) => {
      const id = ++this.next;
      // The first check also waits for the models to load.
      const timer = setTimeout(() => this.restart(), this.info ? this.limitMs : this.limitMs + 60_000);
      this.calls.set(id, { resolve, reject, timer });
      this.worker.postMessage({ ...message, id });
    });
  }
}

const pictures = new Checker("pictures", 30_000);
const video = new Checker("video", 10_000);

const beside = []; // [{ port, url, video, used }]: video files followed beside the page (the latest last)

/** The frame at [time] of a video file the page may not read (this document may: it has access to the sites). */
async function frameOfFile(port, url, time, playing) {
  let entry = beside.find((e) => e.port === port && e.url === url);
  if (!entry) {
    const video = document.createElement("video");
    Object.assign(video, { crossOrigin: "use-credentials", muted: true, preload: "auto", src: url });
    entry = { port, url, video };
    beside.push(entry);
    while (beside.length > 3) {
      close(beside[0]);
    }
  }
  entry.used = performance.now();
  const { video } = entry;
  if (video.error) {
    throw new Error("the video file cannot be read");
  }
  if (Math.abs(video.currentTime - time) > (playing ? 0.8 : 0.05)) {
    video.currentTime = time + (playing ? 0.2 : 0); // a little ahead: by the time of the answer the page is there
  }
  if (playing) {
    video.play().catch(() => {});
  } else {
    video.pause();
  }
  const until = performance.now() + 3000;
  while (video.readyState < 2 || video.seeking) {
    if (video.error || performance.now() > until) {
      throw new Error("the video file is not ready");
    }
    await new Promise((r) => setTimeout(r, 40));
  }
  return pixels(video, video.videoWidth, video.videoHeight, 448);
}

/** What the element shows, at most [side] px, for the worker. (convertToBlob takes a second in a hidden document.) */
function pixels(element, width, height, side) {
  const scale = Math.min(1, side / Math.max(width, height));
  const canvas = new OffscreenCanvas(Math.max(1, Math.round(width * scale)), Math.max(1, Math.round(height * scale)));
  const ctx = canvas.getContext("2d", { willReadFrequently: true });
  ctx.drawImage(element, 0, 0, canvas.width, canvas.height);
  return ctx.getImageData(0, 0, canvas.width, canvas.height);
}

function close(entry) {
  beside.splice(beside.indexOf(entry), 1);
  entry.video.pause();
  entry.video.removeAttribute("src");
  entry.video.load(); // stops the download
}
setInterval(() => beside.filter((e) => performance.now() - e.used > 5000).forEach(close), 2500);

/**
 * One video frame, in a worker of its own, so pictures do not hold a playing video. The faces are answered at once
 * (tens of ms). Women without a visible face and nudity need the whole picture: every few checks ("deep"), as a second
 * answer.
 */
async function checkFrame(port, { id, data, deep, url, time, playing }) {
  const { level } = settings;
  const answer = (v) => post(port, { t: "frame", id, v });
  try {
    const image = data ? await (await fetch(data)).blob() : await frameOfFile(port, url, time, playing);
    if (level < 3) {
      const { v } = await video.call({ kind: "frame", image });
      answer(v);
      if (v !== "clean") {
        return;
      }
    }
    if (deep) {
      answer((await video.call({ kind: "scene", image, level })).v);
    } else if (level >= 3) {
      answer("same"); // nothing was checked: what was decided before stays
    }
  } catch {
    answer("fail");
  }
}

// ------------------------------------------------------------------ the pages

chrome.runtime.onConnect.addListener((port) => {
  if (port.name !== "fp") {
    return;
  }
  port.onMessage.addListener(async (message) => {
    if (message.t === "ask") {
      await prepared;
      for (const { id, url, visible } of message.items) {
        ask(port, id, url, Boolean(visible));
      }
    } else if (message.t === "drop") {
      message.ids.forEach((id) => leave(port, id));
    } else if (message.t === "frame") {
      await checkFrame(port, message);
    }
  });
  port.onDisconnect.addListener(() => {
    leave(port);
    beside.filter((e) => e.port === port).forEach(close);
  });
  post(port, { t: "ready" });
});

chrome.runtime.onMessage.addListener((message, _sender, reply) => {
  if (message?.type === "fp:ping") {
    reply({ ready: true });
  } else if (message?.type === "fp:settings") {
    settings = message.settings;
    reply({ ok: true });
  } else if (message?.type === "fp:stats") {
    reply({
      ...stats, problems, waiting: pending.size, known: known.size, serverOk: Boolean(settings.server) && breaker.closed,
      hasServer: Boolean(settings.server), checker: pictures.info, isolated: self.crossOriginIsolated,
      workers: [pictures, video].filter((c) => c.worker).length,
    });
  }
  return false;
});
const prepared = Promise.all([
  loaded,
  chrome.runtime.sendMessage({ type: "fp:settings?" }).then((s) => (settings = s ?? settings), () => {}),
]);
