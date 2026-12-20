// The GPU path of the server's model (WebGPU), on a machine without a GPU: Chromium's emulated GPU
// (SwiftShader) with the test switch on (GPU_TEST: emulated GPUs are taken, also when slower). The GPU must
// give the same embeddings as the CPU on the check batch (the extension then moves to it), and the pictures
// must get the same verdicts as on the CPU. Slow (the emulated GPU runs on the CPU): npm run test:gpu.

import { test } from "node:test";
import assert from "node:assert/strict";
import { cp, mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { createRequire } from "node:module";
import { build } from "../build.mjs";
import { servePhotos, settled } from "./photos.mjs";

const { chromium } = await import("playwright").catch(() => createRequire(import.meta.url)("playwright"));

const PHOTOS = {
  woman: [["000000240250"], "blocked"],
  noFace: [["000000172617"], "blocked"],
  man: [["000000519208"], "clean"],
  none: [["000000304817"], "clean"],
};

function page(tag) {
  const imgs = Object.entries(PHOTOS).flatMap(([kind, [ids]]) =>
    ids.map((id) => `<img data-kind="${kind}" src="/img/${id}.jpg?${tag}" width="320">`));
  return `<!doctype html><meta charset="utf-8"><body>${imgs.join("\n")}</body>`;
}

test("the server's model on the GPU: same check embeddings as the CPU, same verdicts", { timeout: 1_800_000 }, async () => {
  const dir = await mkdtemp(join(tmpdir(), "fp-gpu-"));
  const dist = join(dir, "dist");
  await cp(await build(), dist, { recursive: true });
  const file = join(dist, "offscreen.js");
  const source = await readFile(file, "utf8");
  assert.match(source, /^const GPU_TEST = false;$/m);
  await writeFile(file, source.replace(/^const GPU_TEST = false;$/m, "const GPU_TEST = true;"));

  const server = await servePhotos(Object.values(PHOTOS).flatMap(([ids]) => ids), page);
  const context = await chromium.launchPersistentContext("", {
    channel: "chromium",
    headless: true,
    args: ["--enable-unsafe-webgpu", "--use-webgpu-adapter=swiftshader", `--disable-extensions-except=${dist}`, `--load-extension=${dist}`],
  });
  try {
    const worker = context.serviceWorkers()[0] ?? (await context.waitForEvent("serviceworker"));
    const stats = () => worker.evaluate(() => chrome.runtime.sendMessage({ type: "fp:stats" }));
    const p = await context.newPage();
    await p.goto(`${server.base}/?tag=cpu`);
    const onCpu = await settled(p, 300_000);

    let s = await stats();
    for (let i = 0; i < 1200 && !s.gpuCheck; i++) {
      await new Promise((r) => setTimeout(r, 1000));
      s = await stats();
    }
    console.log(`GPU check: ${s.gpuCheck}`);
    assert.equal(s.device, "gpu", s.gpuCheck);

    const before = s.batches;
    await p.goto(`${server.base}/?tag=gpu`);
    const onGpu = await settled(p, 1_200_000);
    s = await stats();
    assert.equal(s.device, "gpu", s.gpuCheck); // no GPU error on the way
    assert.ok(s.batches > before);
    for (const result of [onCpu, onGpu]) {
      for (const [kind, [ids, expected]] of Object.entries(PHOTOS)) {
        assert.deepEqual(result.filter((r) => r.kind === kind).map((r) => r.state), ids.map(() => expected), `${kind}: ${JSON.stringify(result)}`);
      }
    }
  } finally {
    await context.close();
    server.close();
    await rm(dir, { recursive: true, force: true });
  }
});
