// The on-device image filter. Runs in the extension's offscreen document: images are fetched with the
// extension's host permission and checked in the server's order (decide.js): the server's own SigLIP2 model with
// its heads looks at the whole picture (a woman — also without a visible face?), and only when it is unsure the
// faces decide (YuNet, our small gender model, the ViT as second opinion). Nothing leaves the computer.
// Requests are de-duplicated, cached and served visible-first; several pictures are prepared at once and the
// server's model scores them in one batch (about half the time per picture).

import * as ort from "./lib/ort.bundle.min.mjs";
import { INPUT, decode, inputSize, toYunetInput } from "./yunet.js";
import {
  SETTINGS, countedFaces, faceCrop, femaleProbabilities, femaleScore, firstOpinion, letterbox, parseHeads,
  pictureOpinion, pictureViews, toClassifierInput, verdict, withoutFaces,
} from "./decide.js";

ort.env.wasm.wasmPaths = chrome.runtime.getURL("lib/");
// One core is always left free for the page and the rest of the computer (a dual-core PC gets one thread).
ort.env.wasm.numThreads = self.crossOriginIsolated ? Math.max(1, Math.min(4, (navigator.hardwareConcurrency || 2) - 1)) : 1;

const MAX_FACES = 8;
const CACHE_SIZE = 4000;
const WORKERS = 8; // pictures being fetched and prepared at once
const MAX_BATCH = 8; // views per run of the server's model
const BATCH_WAIT = 30; // ms the first waiting picture waits for others that are still loading
const MAX_DECODE = 1024; // px, longer side: larger pictures are scaled down first, as on the server

// CPU (WASM, multi-threaded) for every model: the tested path on every computer.
function createSession(file) {
  return ort.InferenceSession.create(chrome.runtime.getURL(`models/${file}`), {
    executionProviders: ["wasm"],
    graphOptimizationLevel: "all",
  });
}

let lastRun = Promise.resolve();
/**
 * One model run at a time: pictures are prepared concurrently, but ONNX Runtime Web runs are not meant to overlap
 * (and they share the CPU threads anyway). Adds the run's own time to stats[key].
 */
function run(session, feeds, fetches, key) {
  const result = lastRun.then(async () => {
    const t = performance.now();
    try {
      return await session.run(feeds, fetches);
    } finally {
      stats[key] += performance.now() - t;
    }
  });
  lastRun = result.catch(() => {});
  return result;
}

async function loadHeads() {
  const response = await fetch(chrome.runtime.getURL("models/heads.json"));
  return parseHeads(await response.json());
}

const models = Promise.all([createSession("siglip.onnx"), loadHeads(), createSession("yunet.onnx"), createSession("gender.onnx")])
  .then(([picture, heads, detector, classifier]) => ({ picture, heads, detector, classifier }));
let headsVersion = null; // the server heads this build carries (diagnostics)
models.then((m) => (headsVersion = m.heads.version)).catch(() => {});

// ------------------------------------------------------------------ the server's model on the GPU, when it helps

/** A software "GPU" (an emulation on the CPU) is never faster than the CPU path. */
function softwareAdapter(adapter) {
  const info = adapter.info ?? {};
  const name = `${info.vendor ?? ""} ${info.architecture ?? ""} ${info.description ?? ""}`.toLowerCase();
  return Boolean(info.isFallbackAdapter ?? adapter.isFallbackAdapter) || /swiftshader|llvmpipe|basic render|warp/.test(name);
}

/** A fixed check batch for the server's model: smooth patterns with some noise, the same on every computer. */
function checkInput(views = 4) {
  const size = SETTINGS.pictureSize;
  const data = new Float32Array(views * 3 * size * size);
  let seed = 12345;
  for (let i = 0; i < data.length; i++) {
    seed = (seed * 1103515245 + 12345) >>> 0;
    const p = i % (size * size);
    data[i] = 0.6 * Math.sin((p % size) / (7 + (i % 5)) + Math.floor(p / size) / 11) + 0.4 * (seed / 2 ** 32 - 0.5);
  }
  return new ort.Tensor("float32", data, [views, 3, size, size]);
}

/** The same embeddings (cosine similarity of each view at least 0.999)? */
function sameEmbeddings(a, b, views) {
  const dim = a.length / views;
  for (let v = 0; v < views; v++) {
    let ab = 0;
    let aa = 0;
    let bb = 0;
    for (let i = v * dim; i < (v + 1) * dim; i++) {
      ab += a[i] * b[i];
      aa += a[i] * a[i];
      bb += b[i] * b[i];
    }
    if (!(ab / Math.sqrt(aa * bb) >= 0.999)) {
      return false;
    }
  }
  return true;
}

// Tests only: a machine without a GPU checks this path on an emulated one (taken even when slower).
const GPU_TEST = false;

/**
 * Once at start: the server's model on the GPU (WebGPU) instead of the CPU, only when the computer has a real
 * GPU, the GPU gives the same embeddings as the CPU on the check batch, and it is faster. Otherwise (and after
 * any GPU error later) the CPU — the path every computer has.
 */
async function tryGpu(m) {
  const adapter = await navigator.gpu?.requestAdapter?.();
  if (!adapter || (softwareAdapter(adapter) && !GPU_TEST)) {
    return;
  }
  const gpu = await ort.InferenceSession.create(chrome.runtime.getURL("models/siglip.onnx"), {
    executionProviders: ["webgpu"],
    graphOptimizationLevel: "all",
  });
  try {
    const x = checkInput();
    const timedRun = async (session) => {
      const t = performance.now();
      const out = await run(session, { pixel_values: x }, ["pooler_output"], "check");
      return { emb: out.pooler_output.data, ms: performance.now() - t };
    };
    const cpu = await timedRun(m.picture);
    await timedRun(gpu); // the first GPU run compiles its shaders
    const g = await timedRun(gpu);
    stats.gpuCheck = `cpu ${cpu.ms.toFixed(0)} ms, gpu ${g.ms.toFixed(0)} ms`;
    if (sameEmbeddings(cpu.emb, g.emb, 4) && (g.ms < cpu.ms || GPU_TEST)) {
      m.cpu = m.picture;
      m.picture = gpu;
      stats.device = "gpu";
      return;
    }
    stats.gpuCheck += sameEmbeddings(cpu.emb, g.emb, 4) ? " (slower)" : " (different results)";
  } catch (error) {
    stats.gpuCheck = `failed: ${error?.message ?? error}`;
  }
  gpu.release().catch(() => {});
}

// The ViT is large (~90 MB) and rarely needed: loaded once the other models are up.
let vitSession = null;
function vit() {
  vitSession ??= createSession("gender_vit_int8.onnx").catch((error) => {
    vitSession = null; // try again next time
    throw error;
  });
  return vitSession;
}
models
  .then(async (m) => {
    await vit();
    await tryGpu(m);
  })
  .catch(() => {});

function canvas(width, height = width) {
  const ctx = new OffscreenCanvas(width, height).getContext("2d", { willReadFrequently: true });
  // Pictures are scaled down a lot: smooth (area-like) resampling, as in training and on the server.
  ctx.imageSmoothingQuality = "high";
  return ctx;
}

const detectorCanvas = canvas(INPUT);
const pictureCanvas = canvas(SETTINGS.pictureSize);
const cropCanvases = new Map(); // size -> 2d context

/** The picture (and, for a banner, its parts) as the server's model sees it: stretched to a square, on white. */
function pictureInput(image) {
  const size = SETTINGS.pictureSize;
  const views = pictureViews(image.width, image.height);
  const stride = 3 * size * size;
  const data = new Float32Array(views.length * stride);
  views.forEach((v, i) => {
    pictureCanvas.fillStyle = "#fff"; // transparency on white, as the browser shows it (and the server reads it)
    pictureCanvas.fillRect(0, 0, size, size);
    pictureCanvas.drawImage(image.source, v.x, v.y, v.w, v.h, 0, 0, size, size);
    toClassifierInput(pictureCanvas.getImageData(0, 0, size, size).data, size, data, i * stride);
  });
  return { data, views: views.length };
}

/** The face crops as one classifier batch at size x size. */
function cropBatch(image, rects, size) {
  let ctx = cropCanvases.get(size);
  if (!ctx) {
    ctx = canvas(size);
    cropCanvases.set(size, ctx);
  }
  const stride = 3 * size * size;
  const batch = new Float32Array(rects.length * stride);
  rects.forEach((c, i) => {
    ctx.clearRect(0, 0, size, size); // transparent images must not show the previous crop
    ctx.drawImage(image.source, c.x, c.y, c.w, c.h, 0, 0, size, size);
    toClassifierInput(ctx.getImageData(0, 0, size, size).data, size, batch, i * stride);
  });
  return new ort.Tensor("float32", batch, [rects.length, 3, size, size]);
}

async function loadImage(url) {
  const response = await fetch(url, { credentials: "include", cache: "force-cache" });
  if (!response.ok) {
    throw new Error(`HTTP ${response.status}`);
  }
  const blob = await response.blob();
  if (blob.type === "image/svg+xml") {
    // createImageBitmap does not take SVG blobs: rasterise through an <img>.
    const img = new Image();
    const objectUrl = URL.createObjectURL(blob);
    try {
      img.src = objectUrl;
      await img.decode();
      return { source: img, width: img.naturalWidth, height: img.naturalHeight, close() {} };
    } finally {
      URL.revokeObjectURL(objectUrl);
    }
  }
  let bitmap = await createImageBitmap(blob);
  const scale = MAX_DECODE / Math.max(bitmap.width, bitmap.height);
  if (scale < 1) {
    const full = bitmap;
    try {
      bitmap = await createImageBitmap(full, {
        resizeWidth: Math.max(1, Math.round(full.width * scale)),
        resizeHeight: Math.max(1, Math.round(full.height * scale)),
        resizeQuality: "high",
      });
    } finally {
      full.close();
    }
  }
  return { source: bitmap, width: bitmap.width, height: bitmap.height, close: () => bitmap.close() };
}

// Running totals, for diagnostics ("fp:stats"): time per stage (ms) and how each picture was decided.
export const stats = {
  images: 0, load: 0, picture: 0, batches: 0, views: 0, detect: 0, classify: 0, second: 0, faces: 0, unsure: 0,
  icon: 0, woman: 0, clean: 0, looked: 0, noFace: 0, check: 0, device: "cpu", gpuCheck: "",
};

// ------------------------------------------------------------------ the server's model, in batches

const waiting = []; // pictures waiting for the model: { data, views, since, resolve, reject }
let loading = 0; // pictures being fetched and decoded
let preparing = 0; // pictures loaded and not yet scored: each one joins the batch or leaves
let scoring = false;
let timer = null;

/** The SigLIP2 embeddings of one picture's views, scored together with the other pictures being prepared. */
function embeddings(input) {
  return new Promise((resolve, reject) => {
    waiting.push({ ...input, since: performance.now(), resolve, reject });
    runBatch();
  });
}

/**
 * Runs the model on the waiting pictures once the batch is full, or nobody else is about to join (all loaded
 * pictures are waiting and none is loading), or the first one has waited BATCH_WAIT ms.
 */
async function runBatch() {
  if (scoring || waiting.length === 0) {
    return;
  }
  const queued = waiting.reduce((n, w) => n + w.views, 0);
  const coming = preparing + loading - waiting.length;
  const age = performance.now() - waiting[0].since;
  if (queued < MAX_BATCH && coming > 0 && age < BATCH_WAIT) {
    timer ??= setTimeout(() => {
      timer = null;
      runBatch();
    }, BATCH_WAIT - age);
    return;
  }
  clearTimeout(timer);
  timer = null;
  scoring = true;
  const take = [];
  let n = 0;
  while (waiting.length > 0 && (take.length === 0 || n + waiting[0].views <= MAX_BATCH)) {
    const w = waiting.shift();
    take.push(w);
    n += w.views;
  }
  try {
    const m = await models;
    const size = SETTINGS.pictureSize;
    const batch = new Float32Array(n * 3 * size * size);
    let offset = 0;
    for (const w of take) {
      batch.set(w.data, offset);
      offset += w.data.length;
    }
    const feeds = () => ({ pixel_values: new ort.Tensor("float32", batch, [n, 3, size, size]) });
    let out;
    try {
      out = await run(m.picture, feeds(), ["pooler_output"], "picture");
    } catch (error) {
      if (!m.cpu) {
        throw error;
      }
      // The GPU failed (driver reset, device lost): back to the CPU for good, and this batch again.
      const gpu = m.picture;
      m.picture = m.cpu;
      m.cpu = null;
      stats.device = "cpu";
      stats.gpuCheck += `; gpu failed later: ${error?.message ?? error}`;
      gpu.release().catch(() => {});
      out = await run(m.picture, feeds(), ["pooler_output"], "picture");
    }
    stats.batches++;
    stats.views += n;
    const all = out.pooler_output.data;
    const dim = all.length / n;
    let v = 0;
    for (const w of take) {
      w.resolve(all.subarray(v * dim, (v + w.views) * dim));
      v += w.views;
    }
  } catch (error) {
    take.forEach((w) => w.reject(error));
  } finally {
    scoring = false;
    runBatch();
  }
}

// ------------------------------------------------------------------ one picture

/** The faces decide (the server's score was in between): "clean" or "blocked". */
async function byFaces(image, female, { heads, detector, classifier }) {
  stats.looked++;
  const box = letterbox(image.width, image.height);
  const { width, height } = inputSize(box.width, box.height);
  detectorCanvas.fillStyle = "#000";
  detectorCanvas.fillRect(0, 0, width, height);
  detectorCanvas.drawImage(image.source, 0, 0, box.width, box.height);
  const pixels = detectorCanvas.getImageData(0, 0, width, height).data;
  const raw = await run(detector, { input: new ort.Tensor("float32", toYunetInput(pixels, width, height), [1, 3, height, width]) }, undefined, "detect");
  const outputs = Object.fromEntries(Object.entries(raw).map(([name, tensor]) => [name, tensor.data]));
  const faces = countedFaces(decode(outputs, { width })).slice(0, MAX_FACES);
  const rects = faces.map((face) => faceCrop(face, box.scale, image.width, image.height)).filter(Boolean);
  if (rects.length === 0) {
    stats.noFace++;
    return withoutFaces(female, heads.thresholds);
  }
  const out = await run(classifier, { pixel_values: cropBatch(image, rects, SETTINGS.classifierSize) }, undefined, "classify");
  const first = femaleProbabilities(out.logits.data);
  stats.faces += rects.length;
  const opinions = first.map((p) => firstOpinion(p));
  if (opinions.includes("woman")) {
    return "blocked";
  }
  const unsure = rects.filter((_, i) => opinions[i] === "unsure");
  if (unsure.length === 0) {
    return "clean";
  }
  const second = await vit();
  const out2 = await run(second, { pixel_values: cropBatch(image, unsure, SETTINGS.vitSize) }, undefined, "second");
  stats.unsure += unsure.length;
  return verdict(first, femaleProbabilities(out2.logits.data));
}

/** "clean" or "blocked" for one image URL; throws when the image cannot be read. */
export async function analyze(url) {
  const t = performance.now();
  let image;
  loading++;
  try {
    image = await loadImage(url);
  } catch (error) {
    loading--;
    runBatch(); // the others need not wait for this picture
    throw error;
  }
  stats.load += performance.now() - t;
  stats.images++;
  const icon = Math.min(image.width, image.height) < SETTINGS.minSide;
  if (!icon) {
    preparing++; // before it stops "loading": the batch keeps waiting for it
  }
  loading--;
  try {
    if (icon) {
      stats.icon++;
      runBatch();
      return "clean";
    }
    let female;
    try {
      const input = pictureInput(image);
      const m = await models;
      female = femaleScore(await embeddings(input), m.heads);
    } finally {
      preparing--;
      runBatch(); // the others may have been waiting for this picture
    }
    const m = await models;
    const opinion = pictureOpinion(female, m.heads.thresholds);
    if (opinion !== "look") {
      stats[opinion]++;
      return opinion === "woman" ? "blocked" : "clean";
    }
    return await byFaces(image, female, m);
  } finally {
    image.close();
  }
}

// ------------------------------------------------------------------ queue: de-duplicated, cached, visible first

const cache = new Map(); // url -> verdict (insertion order = LRU)
const pending = new Map(); // url -> { promise, resolve, urgent }
const queues = [[], []]; // [visible, the rest]
let active = 0;

function remember(url, v) {
  cache.delete(url);
  cache.set(url, v);
  if (cache.size > CACHE_SIZE) {
    cache.delete(cache.keys().next().value);
  }
}

function request(url, visible) {
  if (cache.has(url)) {
    const v = cache.get(url);
    remember(url, v);
    return Promise.resolve(v);
  }
  const existing = pending.get(url);
  if (existing) {
    if (visible && !existing.urgent) {
      existing.urgent = true;
      queues[0].push(url);
    }
    return existing.promise;
  }
  let resolve;
  const promise = new Promise((r) => (resolve = r));
  pending.set(url, { promise, resolve, urgent: visible });
  queues[visible ? 0 : 1].push(url);
  pump();
  return promise;
}

function pump() {
  while (active < WORKERS) {
    const url = queues[0].shift() ?? queues[1].shift();
    if (url === undefined) {
      return;
    }
    const entry = pending.get(url);
    if (!entry) {
      continue; // already served through the other queue
    }
    active++;
    analyze(url)
      .then((v) => {
        remember(url, v);
        return v;
      }, () => "error") // not cached: a later visit tries again
      .then((v) => {
        pending.delete(url);
        entry.resolve(v);
        active--;
        pump();
      });
  }
}

chrome.runtime.onMessage.addListener((message, _sender, reply) => {
  if (message?.type === "fp:ping") {
    reply({ ready: true });
    return false;
  }
  if (message?.type === "fp:stats") {
    reply({ ...stats, threads: ort.env.wasm.numThreads, isolated: self.crossOriginIsolated, heads: headsVersion });
    return false;
  }
  if (message?.type !== "fp:analyze" || typeof message.url !== "string") {
    return false;
  }
  request(message.url, Boolean(message.visible)).then((v) => reply({ verdict: v }));
  return true;
});
