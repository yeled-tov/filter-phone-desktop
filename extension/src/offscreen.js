// The on-device image filter. Runs in the extension's offscreen document: images are fetched with the
// extension's host permission, faces are found with YuNet and each face is classified by our small gender
// model; the faces it is unsure about get a second opinion from the large ViT (decide.js). Nothing leaves the
// computer. Requests are de-duplicated, cached and served visible-first.

import * as ort from "./lib/ort.bundle.min.mjs";
import { INPUT, decode, inputSize, toYunetInput } from "./yunet.js";
import { SETTINGS, countedFaces, faceCrop, femaleProbabilities, firstOpinion, letterbox, toClassifierInput, verdict } from "./decide.js";

ort.env.wasm.wasmPaths = chrome.runtime.getURL("lib/");
ort.env.wasm.numThreads = self.crossOriginIsolated ? Math.min(4, navigator.hardwareConcurrency || 2) : 1;

const MAX_FACES = 8;
const CACHE_SIZE = 4000;

// CPU (WASM, multi-threaded) for every model: the tested path on every computer.
function createSession(file) {
  return ort.InferenceSession.create(chrome.runtime.getURL(`models/${file}`), {
    executionProviders: ["wasm"],
    graphOptimizationLevel: "all",
  });
}

const models = Promise.all([createSession("yunet.onnx"), createSession("gender.onnx")])
  .then(([detector, classifier]) => ({ detector, classifier }));

// The ViT is large (~90 MB): loaded once the fast models are up, so it is ready for the first unsure face.
let vitSession = null;
function vit() {
  vitSession ??= createSession("gender_vit_int8.onnx").catch((error) => {
    vitSession = null; // try again next time
    throw error;
  });
  return vitSession;
}
models.then(() => vit()).catch(() => {});

const detectorCanvas = new OffscreenCanvas(INPUT, INPUT).getContext("2d", { willReadFrequently: true });
const cropCanvases = new Map(); // size -> 2d context

/** The face crops as one classifier batch at size x size. */
function cropBatch(image, rects, size) {
  let ctx = cropCanvases.get(size);
  if (!ctx) {
    ctx = new OffscreenCanvas(size, size).getContext("2d", { willReadFrequently: true });
    // Large faces are scaled down a lot: smooth (area-like) resampling, as in training.
    ctx.imageSmoothingQuality = "high";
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
  const bitmap = await createImageBitmap(blob);
  return { source: bitmap, width: bitmap.width, height: bitmap.height, close: () => bitmap.close() };
}

// Running totals per stage (ms), for diagnostics: "fp:stats" returns them.
export const stats = { images: 0, faces: 0, load: 0, detect: 0, classify: 0, unsure: 0, second: 0 };

/** "clean" or "blocked" for one image URL; throws when the image cannot be read. */
export async function analyze(url) {
  let t = performance.now();
  const image = await loadImage(url);
  stats.load += performance.now() - t;
  stats.images++;
  try {
    if (Math.max(image.width, image.height) < SETTINGS.minImage) {
      return "clean";
    }
    const { detector, classifier } = await models;
    t = performance.now();
    const box = letterbox(image.width, image.height);
    const { width, height } = inputSize(box.width, box.height);
    detectorCanvas.fillStyle = "#000";
    detectorCanvas.fillRect(0, 0, width, height);
    detectorCanvas.drawImage(image.source, 0, 0, box.width, box.height);
    const pixels = detectorCanvas.getImageData(0, 0, width, height).data;
    const raw = await detector.run({ input: new ort.Tensor("float32", toYunetInput(pixels, width, height), [1, 3, height, width]) });
    const outputs = Object.fromEntries(Object.entries(raw).map(([name, tensor]) => [name, tensor.data]));
    const faces = countedFaces(decode(outputs, { width })).slice(0, MAX_FACES);
    stats.detect += performance.now() - t;
    const rects = faces.map((face) => faceCrop(face, box.scale, image.width, image.height)).filter(Boolean);
    if (rects.length === 0) {
      return "clean";
    }
    t = performance.now();
    const out = await classifier.run({ pixel_values: cropBatch(image, rects, SETTINGS.classifierSize) });
    const first = femaleProbabilities(out.logits.data);
    stats.classify += performance.now() - t;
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
    t = performance.now();
    const out2 = await second.run({ pixel_values: cropBatch(image, unsure, SETTINGS.vitSize) });
    stats.second += performance.now() - t;
    stats.unsure += unsure.length;
    return verdict(first, femaleProbabilities(out2.logits.data));
  } finally {
    image.close();
  }
}

// ------------------------------------------------------------------ queue: de-duplicated, cached, visible first

const cache = new Map(); // url -> verdict (insertion order = LRU)
const pending = new Map(); // url -> { promise, resolve, urgent }
const queues = [[], []]; // [visible, the rest]
let running = false;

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

async function pump() {
  if (running) {
    return;
  }
  running = true;
  try {
    for (;;) {
      const url = queues[0].shift() ?? queues[1].shift();
      if (url === undefined) {
        break;
      }
      const entry = pending.get(url);
      if (!entry) {
        continue; // already served through the other queue
      }
      let v;
      try {
        v = await analyze(url);
        remember(url, v);
      } catch {
        v = "error"; // not cached: a later visit tries again
      }
      pending.delete(url);
      entry.resolve(v);
    }
  } finally {
    running = false;
  }
}

chrome.runtime.onMessage.addListener((message, _sender, reply) => {
  if (message?.type === "fp:ping") {
    reply({ ready: true });
    return false;
  }
  if (message?.type === "fp:stats") {
    reply({ ...stats, threads: ort.env.wasm.numThreads, isolated: self.crossOriginIsolated });
    return false;
  }
  if (message?.type !== "fp:analyze" || typeof message.url !== "string") {
    return false;
  }
  request(message.url, Boolean(message.visible)).then((v) => reply({ verdict: v }));
  return true;
});
