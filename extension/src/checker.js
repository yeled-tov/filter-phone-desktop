// The models, in a worker (so a long run never holds the answers to the pages). Two of these run: "pictures" (the
// whole-picture model, and the faces when it is unsure) and "video" (faces only, small models, one thread).
// CPU only (WebAssembly, SIMD, threads): the same path on every computer, with or without a GPU. The whole-picture
// model is 8-bit (training/siglip_int8.py): ~90 ms per picture with 3 threads, ~230 ms with one.

import * as ort from "./lib/ort.wasm.bundle.min.mjs";
import { INPUT, decode, inputSize, toYunetInput } from "./yunet.js";
import {
  SETTINGS, countedFaces, faceCrop, femaleProbabilities, firstOpinion, letterbox, parseHeads, pictureOpinion,
  pictureScores, pictureViews, toClassifierInput, withoutFaces,
} from "./decide.js";

const role = new URL(self.location.href).searchParams.get("role") === "video" ? "video" : "pictures";
const cores = navigator.hardwareConcurrency || 2;
ort.env.wasm.wasmPaths = new URL("lib/", self.location.href).href;
// One core is always left free for the page and the rest of the computer (a dual-core PC gets one thread).
ort.env.wasm.numThreads = role === "video" || !self.crossOriginIsolated ? 1 : Math.max(1, Math.min(4, cores - 1));

const MAX_FACES = 8;
const MAX_DECODE = 1024; // px, longer side: larger pictures are scaled down first, as on the server

const loadModel = (file) => ort.InferenceSession.create(new URL(`models/${file}`, self.location.href).href, {
  executionProviders: ["wasm"],
  graphOptimizationLevel: "all",
});

const once = (make) => {
  let value = null;
  return () => (value ??= make().catch((error) => {
    value = null; // try again next time
    throw error;
  }));
};
const siglip = once(() => loadModel("siglip.onnx"));
const heads = once(async () => parseHeads(await (await fetch(new URL("models/heads.json", self.location.href))).json()));
const detector = once(() => loadModel("yunet.onnx"));
const classifier = once(() => loadModel("gender.onnx"));
const vit = once(() => loadModel("gender_vit_int8.onnx")); // large and rarely needed: loaded on first use

let lastRun = Promise.resolve();
/** One model run at a time: runs share the CPU threads. */
function run(session, feeds, fetches) {
  const result = lastRun.then(() => session.run(feeds, fetches));
  lastRun = result.catch(() => {});
  return result;
}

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
function pictureInput(image, whole = false) {
  const size = SETTINGS.pictureSize;
  const views = whole ? [{ x: 0, y: 0, w: image.width, h: image.height }] : pictureViews(image.width, image.height);
  const stride = 3 * size * size;
  const data = new Float32Array(views.length * stride);
  views.forEach((v, i) => {
    pictureCanvas.fillStyle = "#fff"; // transparency on white, as the browser shows it (and the server reads it)
    pictureCanvas.fillRect(0, 0, size, size);
    pictureCanvas.drawImage(image, v.x, v.y, v.w, v.h, 0, 0, size, size);
    toClassifierInput(pictureCanvas.getImageData(0, 0, size, size).data, size, data, i * stride);
  });
  return new ort.Tensor("float32", data, [views.length, 3, size, size]);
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
    ctx.drawImage(image, c.x, c.y, c.w, c.h, 0, 0, size, size);
    toClassifierInput(ctx.getImageData(0, 0, size, size).data, size, batch, i * stride);
  });
  return new ort.Tensor("float32", batch, [rects.length, 3, size, size]);
}

/** A file (Blob) or pixels (ImageData) as a bitmap of a reasonable size. */
async function decodeImage(source) {
  const bitmap = await createImageBitmap(source);
  const scale = MAX_DECODE / Math.max(bitmap.width, bitmap.height);
  if (scale >= 1) {
    return bitmap;
  }
  try {
    return await createImageBitmap(bitmap, {
      resizeWidth: Math.max(1, Math.round(bitmap.width * scale)),
      resizeHeight: Math.max(1, Math.round(bitmap.height * scale)),
      resizeQuality: "high",
    });
  } finally {
    bitmap.close();
  }
}

/** The scores of the server's heads for a picture (whole: without the parts of a banner). */
async function scoresOf(image, whole = false) {
  const out = await run(await siglip(), { pixel_values: pictureInput(image, whole) }, ["pooler_output"]);
  return pictureScores(out.pooler_output.data, await heads());
}

// ------------------------------------------------------------------ faces

/** The faces in the picture: [{ rect, p }] with P(female) of the small model, largest score first. */
async function facesOf(image) {
  const box = letterbox(image.width, image.height);
  const { width, height } = inputSize(box.width, box.height);
  detectorCanvas.fillStyle = "#000";
  detectorCanvas.fillRect(0, 0, width, height);
  detectorCanvas.drawImage(image, 0, 0, box.width, box.height);
  const pixels = detectorCanvas.getImageData(0, 0, width, height).data;
  const raw = await run(await detector(), { input: new ort.Tensor("float32", toYunetInput(pixels, width, height), [1, 3, height, width]) });
  const outputs = Object.fromEntries(Object.entries(raw).map(([name, tensor]) => [name, tensor.data]));
  const rects = countedFaces(decode(outputs, { width })).slice(0, MAX_FACES)
    .map((face) => faceCrop(face, box.scale, image.width, image.height)).filter(Boolean);
  if (rects.length === 0) {
    return [];
  }
  const out = await run(await classifier(), { pixel_values: cropBatch(image, rects, SETTINGS.classifierSize) });
  return femaleProbabilities(out.logits.data).map((p, i) => ({ rect: rects[i], p }));
}

/** Which of the faces are women: sure by the small model, or by the large one for the faces in between. */
async function women(image, faces) {
  const unsure = faces.filter((f) => firstOpinion(f.p) === "unsure");
  if (unsure.length > 0) {
    const out = await run(await vit(), { pixel_values: cropBatch(image, unsure.map((f) => f.rect), SETTINGS.vitSize) });
    femaleProbabilities(out.logits.data).forEach((p, i) => (unsure[i].woman = p >= SETTINGS.femaleThreshold));
  }
  return faces.filter((f) => f.woman ?? firstOpinion(f.p) === "woman");
}

/** The picture with the women's faces painted grey (level 2, modest dress), as a data: address. */
async function paint(image, faces) {
  const ctx = new OffscreenCanvas(image.width, image.height).getContext("2d");
  ctx.drawImage(image, 0, 0);
  ctx.fillStyle = "#b9bfc8";
  for (const { rect } of faces) {
    ctx.beginPath();
    ctx.ellipse(rect.x + rect.w / 2, rect.y + rect.h / 2, rect.w * 0.42, rect.h * 0.46, 0, 0, 2 * Math.PI);
    ctx.fill();
  }
  const blob = await ctx.canvas.convertToBlob({ type: "image/webp", quality: 0.85 });
  const bytes = new Uint8Array(await blob.arrayBuffer());
  let text = "";
  for (let i = 0; i < bytes.length; i += 32768) {
    text += String.fromCharCode(...bytes.subarray(i, i + 32768));
  }
  return `data:${blob.type};base64,${btoa(text)}`;
}

// ------------------------------------------------------------------ one check

async function checkPicture({ image: source, level }) {
  const image = await decodeImage(source);
  try {
    if (Math.min(image.width, image.height) < SETTINGS.minSide) {
      return { v: "clean" }; // an icon
    }
    const scores = await scoresOf(image);
    const { thresholds } = await heads();
    const opinion = pictureOpinion(scores, thresholds, level);
    if (opinion === "blocked" || opinion === "clean") {
      return { v: opinion };
    }
    const faces = await facesOf(image);
    if (opinion === "paint") {
      const found = await women(image, faces);
      return found.length > 0 ? { v: "paint", src: await paint(image, found) } : { v: "clean" };
    }
    if (faces.length === 0) {
      return { v: withoutFaces(scores.female, thresholds) };
    }
    return { v: (await women(image, faces)).length > 0 ? "blocked" : "clean" };
  } finally {
    image.close();
  }
}

/** A video frame, faces only: a woman's face the small model is sure about. */
async function checkFrame({ image: source }) {
  const image = await createImageBitmap(source);
  try {
    const faces = await facesOf(image);
    return { v: faces.some((f) => firstOpinion(f.p) === "woman") ? "blocked" : "clean" };
  } finally {
    image.close();
  }
}

/** A video frame, the whole-picture model only: nudity, and (below level 3) a woman it is sure about. */
async function checkScene({ image: source, level }) {
  const image = await createImageBitmap(source);
  try {
    const { female, nsfw } = await scoresOf(image, true);
    const { thresholds } = await heads();
    return { v: nsfw >= SETTINGS.nsfw || (level < 3 && female >= thresholds.female_strict) ? "blocked" : "clean" };
  } finally {
    image.close();
  }
}

const CHECKS = { picture: checkPicture, frame: checkFrame, scene: checkScene };

self.onmessage = async ({ data }) => {
  try {
    self.postMessage({ id: data.id, result: await CHECKS[data.kind](data) });
  } catch (error) {
    self.postMessage({ id: data.id, error: String(error?.message ?? error) });
  }
};

const models = role === "video" ? [detector(), classifier()] : [siglip(), heads(), detector(), classifier()];
Promise.all(models).then(async () => {
  const info = { threads: ort.env.wasm.numThreads, isolated: self.crossOriginIsolated };
  self.postMessage({ info: role === "video" ? info : { ...info, heads: (await heads()).version } });
}, (error) => self.postMessage({ info: { error: String(error?.message ?? error) } }));
