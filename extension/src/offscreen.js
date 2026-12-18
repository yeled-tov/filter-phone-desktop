// The on-device image filter. Runs in the extension's offscreen document: images are fetched with the
// extension's host permission, faces are found with YuNet and each face is classified by the gender model.
// Nothing leaves the computer. Requests are de-duplicated, cached and served visible-first.

import * as ort from "./lib/ort.bundle.min.mjs";
import { INPUT, decode, toYunetInput } from "./yunet.js";
import { SETTINGS, countedFaces, faceCrop, femaleProbabilities, letterbox, toClassifierInput, verdict } from "./decide.js";

ort.env.wasm.wasmPaths = chrome.runtime.getURL("lib/");
ort.env.wasm.numThreads = self.crossOriginIsolated ? Math.min(4, navigator.hardwareConcurrency || 2) : 1;

const MAX_FACES = 8;
const CACHE_SIZE = 4000;

async function createSession(file) {
  const url = chrome.runtime.getURL(`models/${file}`);
  const options = (eps) => ({ executionProviders: eps, graphOptimizationLevel: "all" });
  if ("gpu" in navigator) {
    try {
      return await ort.InferenceSession.create(url, options(["webgpu", "wasm"]));
    } catch {
      // No usable GPU: the CPU path below.
    }
  }
  return ort.InferenceSession.create(url, options(["wasm"]));
}

const models = Promise.all([createSession("yunet.onnx"), createSession("gender_vit_int8.onnx")])
  .then(([detector, classifier]) => ({ detector, classifier }));

const detectorCanvas = new OffscreenCanvas(INPUT, INPUT).getContext("2d", { willReadFrequently: true });
const cropCanvas = new OffscreenCanvas(SETTINGS.classifierSize, SETTINGS.classifierSize).getContext("2d", { willReadFrequently: true });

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
export const stats = { images: 0, faces: 0, load: 0, detect: 0, classify: 0 };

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
    detectorCanvas.fillStyle = "#000";
    detectorCanvas.fillRect(0, 0, INPUT, INPUT);
    detectorCanvas.drawImage(image.source, 0, 0, box.width, box.height);
    const pixels = detectorCanvas.getImageData(0, 0, INPUT, INPUT).data;
    const raw = await detector.run({ input: new ort.Tensor("float32", toYunetInput(pixels), [1, 3, INPUT, INPUT]) });
    const faces = countedFaces(decode(Object.fromEntries(Object.entries(raw).map(([name, tensor]) => [name, tensor.data])))).slice(0, MAX_FACES);
    stats.detect += performance.now() - t;
    if (faces.length === 0) {
      return "clean";
    }
    const size = SETTINGS.classifierSize;
    const stride = 3 * size * size;
    const batch = new Float32Array(faces.length * stride);
    let used = 0;
    for (const face of faces) {
      const c = faceCrop(face, box.scale, image.width, image.height);
      if (c) {
        cropCanvas.drawImage(image.source, c.x, c.y, c.w, c.h, 0, 0, size, size);
        toClassifierInput(cropCanvas.getImageData(0, 0, size, size).data, size, batch, used * stride);
        used++;
      }
    }
    if (used === 0) {
      return "clean";
    }
    t = performance.now();
    const out = await classifier.run({ pixel_values: new ort.Tensor("float32", batch.subarray(0, used * stride), [used, 3, size, size]) });
    stats.classify += performance.now() - t;
    stats.faces += used;
    return verdict(femaleProbabilities(out.logits.data));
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
