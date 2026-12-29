// Builds the FilterPhone Chrome component into dist/ (and filterphone-chrome.zip with --zip): the extension sources,
// ONNX Runtime Web from node_modules, and the three small models of this repository (models/, made by training/),
// each checked by SHA-256. Nothing is downloaded, and nothing of the server is needed.

import { createHash } from "node:crypto";
import { execFileSync } from "node:child_process";
import { copyFile, cp, mkdir, readFile, rm, writeFile } from "node:fs/promises";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const HERE = dirname(fileURLToPath(import.meta.url));
const DIST = join(HERE, "dist");

export const MODELS = [
  {
    // Is there a woman, immodest dress, nudity: the whole picture (training/scene_train.py).
    file: "scene.onnx",
    from: "models/scene_vitxs_224.onnx",
    sha256: "ab769099ddfb451ec87dd4a0dd7ed2e12ba19fa377edce3d91f5f987c0149175",
  },
  {
    // Where the faces are: YuNet, OpenCV Zoo (MIT): face_detection_yunet_2023mar.onnx (SHA-256 8f2383e4…, from
    // https://huggingface.co/opencv/face_detection_yunet revision 3cc26e7f) with its input made any-size by
    // training/yunet_dynamic.py; the weights are unchanged.
    file: "yunet.onnx",
    from: "models/yunet_dynamic.onnx",
    sha256: "ebafce4e3c118d6554634be5c27ab333b4c047a9a8c3faf1d7cf93101c22f0f0",
  },
  {
    // Whose face it is: MobileNetV4-Conv-Small trained on FairFace and Open Images face crops (training/README.md).
    file: "gender.onnx",
    from: "models/gender_mnv4s_160.onnx",
    sha256: "64dc6ac36d9b452f68c027d3d8443c7099ef06f7b8f4c6c262a1c4472ccb68ed",
  },
];

// CPU only (WebAssembly): the same path on every computer, with or without a GPU.
const ORT_FILES = ["ort.wasm.bundle.min.mjs", "ort-wasm-simd-threaded.mjs", "ort-wasm-simd-threaded.wasm"];
const SOURCES = [
  "background.js", "blocked.html", "blocked.js", "channels.html", "channels.js", "checker.js", "content.css", "content.js", "decide.js", "gate.js",
  "offscreen.html", "offscreen.js", "popup.html", "popup.js", "settings.js", "shared.js", "video.js", "ytgate.js", "yunet.js",
];

/** A script inside a web page cannot import: the rules and the page's part of the YouTube filter become one file. */
export async function youtubeScript() {
  const [rules, page] = await Promise.all(["ytrules.js", "ytpage.js"].map((f) => readFile(join(HERE, "src", f), "utf8")));
  const joined = `${rules.replaceAll(/^export /gm, "")}\n${page.replace(/^import .* from "\.\/ytrules\.js";\n/m, "")}`;
  if (/^(import|export) /m.test(joined)) {
    throw new Error("youtube.js: an import or export is left");
  }
  return `(() => {\n${joined}})();\n`;
}

export async function build({ zip = false } = {}) {
  await rm(DIST, { recursive: true, force: true });
  await mkdir(join(DIST, "lib"), { recursive: true });
  await mkdir(join(DIST, "models"), { recursive: true });
  for (const f of SOURCES) {
    await copyFile(join(HERE, "src", f), join(DIST, f));
  }
  await writeFile(join(DIST, "youtube.js"), await youtubeScript());
  for (const f of ["manifest.json", "schema.json", "THIRD_PARTY_NOTICES.txt"]) {
    await copyFile(join(HERE, f), join(DIST, f));
  }
  await cp(join(HERE, "icons"), join(DIST, "icons"), { recursive: true });
  const ort = join(HERE, "node_modules", "onnxruntime-web", "dist");
  for (const f of ORT_FILES) {
    await copyFile(join(ort, f), join(DIST, "lib", f));
  }
  for (const { file, from, sha256 } of MODELS) {
    const model = await readFile(join(HERE, from));
    const actual = createHash("sha256").update(model).digest("hex");
    if (actual !== sha256) {
      throw new Error(`${from}: SHA-256 ${actual} does not match the pinned ${sha256}`);
    }
    await writeFile(join(DIST, "models", file), model);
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
