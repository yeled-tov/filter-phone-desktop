// Builds the FilterPhone Chrome component into dist/ (and dist.zip with --zip): the extension sources, ONNX
// Runtime Web from node_modules, and the two models, downloaded from their original publishers and verified
// by SHA-256 (a changed or tampered file fails the build). Models are cached in .cache/.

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
    // YuNet face detector, OpenCV Zoo (MIT).
    file: "yunet.onnx",
    url: "https://huggingface.co/opencv/face_detection_yunet/resolve/3cc26e7f1014a5ee5d74a42acee58bafc9d0a310/face_detection_yunet_2023mar.onnx",
    sha256: "8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4",
  },
  {
    // ViT gender classifier trained on FairFace (dima806/fairface_gender_image_detection, Apache-2.0), ONNX int8.
    file: "gender_vit_int8.onnx",
    url: "https://huggingface.co/onnx-community/fairface_gender_image_detection-ONNX/resolve/8e2913896361751b45f598ab1bcd914541a51ee2/onnx/model_int8.onnx",
    sha256: "bffd871d6e8ce462f201f252ab3558ee3ea6d8340e228978ea6ecb7ee7fe9424",
  },
];

const ORT_FILES = ["ort.bundle.min.mjs", "ort-wasm-simd-threaded.jsep.mjs", "ort-wasm-simd-threaded.jsep.wasm"];
const SOURCES = ["background.js", "content.js", "content.css", "decide.js", "offscreen.html", "offscreen.js", "yunet.js"];

const sha256 = (buf) => createHash("sha256").update(buf).digest("hex");

async function exists(path) {
  try {
    await stat(path);
    return true;
  } catch {
    return false;
  }
}

async function model({ file, url, sha256: expected }) {
  const cached = join(CACHE, file);
  if (await exists(cached)) {
    const buf = await readFile(cached);
    if (sha256(buf) === expected) {
      return cached;
    }
  }
  console.log(`downloading ${file}`);
  const res = await fetch(url, { redirect: "follow" });
  if (!res.ok) {
    throw new Error(`${file}: HTTP ${res.status}`);
  }
  const buf = Buffer.from(await res.arrayBuffer());
  const actual = sha256(buf);
  if (actual !== expected) {
    throw new Error(`${file}: SHA-256 ${actual} does not match the pinned ${expected}`);
  }
  await mkdir(CACHE, { recursive: true });
  await writeFile(cached, buf);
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
