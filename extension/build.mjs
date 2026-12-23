// Builds the FilterPhone Chrome component into dist/ (and filterphone-chrome.zip with --zip): the extension
// sources, ONNX Runtime Web from node_modules, and the models: SigLIP2 (made 8-bit here) and the ViT downloaded from
// their publishers, YuNet (made any-size) and our own small gender classifier from models/ in this repository
// (training/). Every model is verified by SHA-256 (a changed or tampered file fails the build). Downloads are
// cached in .cache/.
//
// The server's heads (what turns the SigLIP2 embedding into "a woman in the picture", and its thresholds) come
// from a checkout of the FilterPhone backend — the same file the server uses, so the extension decides as the
// server does. The backend is private: the heads are not kept in this repository. FILTERPHONE_BACKEND is the
// checkout's path (CI: backend/, next to extension/; locally the default is ../../filterphone).

import { createHash } from "node:crypto";
import { execFileSync } from "node:child_process";
import { copyFile, cp, mkdir, readFile, rm, stat, writeFile } from "node:fs/promises";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const HERE = dirname(fileURLToPath(import.meta.url));
const DIST = join(HERE, "dist");
const CACHE = join(HERE, ".cache");

export const MODELS = [
  {
    // YuNet face detector, OpenCV Zoo (MIT): face_detection_yunet_2023mar.onnx (SHA-256 8f2383e4…, from
    // https://huggingface.co/opencv/face_detection_yunet revision 3cc26e7f) with its input made any-size by
    // training/yunet_dynamic.py; the weights are unchanged.
    file: "yunet.onnx",
    local: "models/yunet_dynamic.onnx",
    sha256: "ebafce4e3c118d6554634be5c27ab333b4c047a9a8c3faf1d7cf93101c22f0f0",
  },
  {
    // The FilterPhone server's model: SigLIP2 base/32 at 256 x 256 (google/siglip2-base-patch32-256,
    // Apache-2.0), vision part — the server's own full-precision file, made 8-bit here by
    // training/siglip_int8.py (4 times faster in Chrome without a GPU, nearly the same scores).
    file: "siglip.onnx",
    url: "https://huggingface.co/onnx-community/siglip2-base-patch32-256-ONNX/resolve/7efccb86b5b6601bfe9e14326e1c11b40b68d44c/onnx/vision_model.onnx",
    urlSha256: "0ddb7507cfcb54c2cd503029949add9dc6586de67164bb69c2c09588cdcc9719",
    make: "training/siglip_int8.py",
    sha256: "564810b191f6f1476540f58a18e69046247f566191715c6467240fc4d3ade7a7",
  },
  {
    // Our small gender classifier, decides most faces: MobileNetV4-Conv-Small trained on FairFace and Open
    // Images face crops (training/README.md).
    file: "gender.onnx",
    local: "models/gender_mnv4s_160.onnx",
    sha256: "64dc6ac36d9b452f68c027d3d8443c7099ef06f7b8f4c6c262a1c4472ccb68ed",
  },
  {
    // Second opinion for the faces the small model is unsure about: ViT gender classifier trained on FairFace
    // (dima806/fairface_gender_image_detection, Apache-2.0), ONNX int8.
    file: "gender_vit_int8.onnx",
    url: "https://huggingface.co/onnx-community/fairface_gender_image_detection-ONNX/resolve/8e2913896361751b45f598ab1bcd914541a51ee2/onnx/model_int8.onnx",
    sha256: "bffd871d6e8ce462f201f252ab3558ee3ea6d8340e228978ea6ecb7ee7fe9424",
  },
];

// CPU only (WebAssembly): the same path on every computer, with or without a GPU.
const ORT_FILES = ["ort.wasm.bundle.min.mjs", "ort-wasm-simd-threaded.mjs", "ort-wasm-simd-threaded.wasm"];
const SOURCES = [
  "background.js", "blocked.html", "blocked.js", "checker.js", "content.css", "content.js", "decide.js", "gate.js",
  "offscreen.html", "offscreen.js", "popup.html", "popup.js", "settings.js", "shared.js", "video.js", "yunet.js",
];
const HEAD_NAMES = ["female", "immodest", "nsfw"];

const sha256 = (buf) => createHash("sha256").update(buf).digest("hex");

const HEADS = join("server", "filterphone", "engine", "heads.json");
const EMBEDDER = "siglip2-base-patch32-256";

/**
 * The server's heads and thresholds that the extension uses, from the backend checkout;
 * the build fails when the backend is missing or its heads are for another model (no silent fallback).
 */
export async function serverHeads(backend = process.env.FILTERPHONE_BACKEND) {
  const roots = backend ? [backend] : [join(HERE, "..", "backend"), join(HERE, "..", "..", "filterphone")];
  for (const root of roots) {
    const path = join(root, HEADS);
    if (!(await exists(path))) {
      continue;
    }
    const doc = JSON.parse(await readFile(path, "utf8"));
    if (doc.format !== 1 || doc.embedder !== EMBEDDER || doc.dim !== 768 || !HEAD_NAMES.every((h) => doc.heads?.[h]?.w)) {
      throw new Error(`${path}: heads for ${doc.embedder} (format ${doc.format}), expected ${EMBEDDER}`);
    }
    const t = doc.thresholds;
    return {
      format: 1,
      version: doc.version,
      embedder: doc.embedder,
      dim: doc.dim,
      heads: Object.fromEntries(HEAD_NAMES.map((h) => [h, { w: doc.heads[h].w, b: doc.heads[h].b }])),
      thresholds: { female_strict: t.female_strict, female_check: t.female_check, female: t.female, immodest: t.immodest },
    };
  }
  throw new Error(`the server's heads (${HEADS}) were not found in ${roots.join(", ")}: set FILTERPHONE_BACKEND to a checkout of the FilterPhone backend`);
}

async function exists(path) {
  try {
    await stat(path);
    return true;
  } catch {
    return false;
  }
}

/** Downloads a file to the cache; it must match the pinned SHA-256. */
async function download(url, path, expected) {
  console.log(`downloading ${url}`);
  const res = await fetch(url, { redirect: "follow" });
  if (!res.ok) {
    throw new Error(`${url}: HTTP ${res.status}`);
  }
  const buf = Buffer.from(await res.arrayBuffer());
  const actual = sha256(buf);
  if (actual !== expected) {
    throw new Error(`${url}: SHA-256 ${actual} does not match the pinned ${expected}`);
  }
  await mkdir(CACHE, { recursive: true });
  await writeFile(path, buf);
}

async function model({ file, url, urlSha256, make, local, sha256: expected }) {
  if (local) {
    const path = join(HERE, local);
    const actual = sha256(await readFile(path));
    if (actual !== expected) {
      throw new Error(`${local}: SHA-256 ${actual} does not match the pinned ${expected}`);
    }
    return path;
  }
  const cached = join(CACHE, file);
  if (await exists(cached)) {
    const buf = await readFile(cached);
    if (sha256(buf) === expected) {
      return cached;
    }
  }
  if (!make) {
    await download(url, cached, expected);
    return cached;
  }
  // Made here from a pinned download (Python with the packages in training/requirements.txt).
  const source = join(CACHE, `source-${file}`);
  if (!(await exists(source)) || sha256(await readFile(source)) !== urlSha256) {
    await download(url, source, urlSha256);
  }
  console.log(`making ${file}`);
  execFileSync(process.env.FILTERPHONE_PYTHON || "python3", [join(HERE, make), source, cached], { stdio: "inherit" });
  await rm(source, { force: true }); // large, and needed once
  const actual = sha256(await readFile(cached));
  if (actual !== expected) {
    throw new Error(`${file}: SHA-256 ${actual} does not match the pinned ${expected}`);
  }
  return cached;
}

export async function build({ zip = false } = {}) {
  await rm(DIST, { recursive: true, force: true });
  await mkdir(join(DIST, "lib"), { recursive: true });
  await mkdir(join(DIST, "models"), { recursive: true });
  for (const f of SOURCES) {
    await copyFile(join(HERE, "src", f), join(DIST, f));
  }
  for (const f of ["manifest.json", "schema.json", "THIRD_PARTY_NOTICES.txt"]) {
    await copyFile(join(HERE, f), join(DIST, f));
  }
  await cp(join(HERE, "icons"), join(DIST, "icons"), { recursive: true });
  const ort = join(HERE, "node_modules", "onnxruntime-web", "dist");
  for (const f of ORT_FILES) {
    await copyFile(join(ort, f), join(DIST, "lib", f));
  }
  for (const m of MODELS) {
    await copyFile(await model(m), join(DIST, "models", m.file));
  }
  const heads = await serverHeads();
  await writeFile(join(DIST, "models", "heads.json"), JSON.stringify(heads));
  console.log(`server heads ${heads.version}`);
  if (zip) {
    const out = join(HERE, "filterphone-chrome.zip");
    await rm(out, { force: true });
    execFileSync("zip", ["-q", "-r", "-X", out, "."], { cwd: DIST });
    console.log(`packaged ${out}`);
  }
  console.log(`built ${DIST}`);
  return DIST;
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  await build({ zip: process.argv.includes("--zip") });
}
