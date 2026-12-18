// End to end in a real Chromium with the built extension loaded: a local page with photos of women, photos of
// men, photos without people, an icon and a video. Every photo must start blurred and end with the right
// verdict; the timings show how long the on-device filter takes (cold: models loading; warm: new photos).
//
// Photos are COCO val2017 images (http://images.cocodataset.org), the same set the server's engine smoke test
// uses; they are downloaded on first run and cached in .cache/e2e.

import { test } from "node:test";
import assert from "node:assert/strict";
import { createServer } from "node:http";
import { mkdir, readFile, stat, writeFile } from "node:fs/promises";
import { join, dirname } from "node:path";
import { fileURLToPath } from "node:url";
import { createRequire } from "node:module";
import { build } from "../build.mjs";

// Playwright from devDependencies (CI), or the machine's preinstalled copy (resolved through NODE_PATH).
const { chromium } = await import("playwright").catch(() => createRequire(import.meta.url)("playwright"));

const HERE = dirname(fileURLToPath(import.meta.url));
const CACHE = join(HERE, "..", ".cache", "e2e");
const PHOTOS = {
  woman: ["000000240250", "000000022705"],
  man: ["000000519208", "000000172877"],
  none: ["000000304817", "000000099053"],
};
// A 32 x 32 grey PNG: an icon-sized image is shown without analysis.
const ICON = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAACAAAAAgCAAAAABWESUoAAAAEklEQVR42mNkYGBgYGBgYGAAAAAMAAG4l3qOAAAAAElFTkSuQmCC";

async function photo(id) {
  const file = join(CACHE, `${id}.jpg`);
  try {
    await stat(file);
  } catch {
    const res = await fetch(`http://images.cocodataset.org/val2017/${id}.jpg`);
    assert.ok(res.ok, `download ${id}: HTTP ${res.status}`);
    await mkdir(CACHE, { recursive: true });
    await writeFile(file, Buffer.from(await res.arrayBuffer()));
  }
  return readFile(file);
}

function page(tag) {
  const imgs = Object.entries(PHOTOS).flatMap(([kind, ids]) =>
    ids.map((id) => `<img data-kind="${kind}" src="/img/${id}.jpg?${tag}" width="320">`));
  return `<!doctype html><meta charset="utf-8"><body>
    <p id="text">טקסט הדף מוצג מיד</p>
    ${imgs.join("\n")}
    <img data-kind="icon" src="${ICON}">
    <video data-kind="video" width="320" height="180"></video>
  </body>`;
}

async function settled(p, timeoutMs) {
  await p.waitForFunction(
    () => [...document.querySelectorAll("img")].every((i) => ["clean", "blocked", "unverified"].includes(i.getAttribute("data-fp-state"))),
    null,
    { timeout: timeoutMs, polling: 100 },
  );
  return p.$$eval("[data-kind]", (els) => els.map((e) => ({ kind: e.dataset.kind, state: e.getAttribute("data-fp-state") })));
}

test("the on-device filter blurs first, then shows men and scenery and blocks women", { timeout: 300_000 }, async () => {
  const dist = await build();
  const files = Object.fromEntries(await Promise.all(Object.values(PHOTOS).flat().map(async (id) => [id, await photo(id)])));
  const server = createServer((req, res) => {
    const url = new URL(req.url, "http://localhost");
    const m = /^\/img\/(\d+)\.jpg$/.exec(url.pathname);
    if (m && files[m[1]]) {
      res.writeHead(200, { "content-type": "image/jpeg", "cache-control": "max-age=3600" });
      res.end(files[m[1]]);
    } else {
      res.writeHead(200, { "content-type": "text/html; charset=utf-8" });
      res.end(page(url.searchParams.get("tag") ?? "a"));
    }
  });
  await new Promise((r) => server.listen(0, "127.0.0.1", r));
  const base = `http://127.0.0.1:${server.address().port}`;
  const context = await chromium.launchPersistentContext("", {
    channel: "chromium",
    headless: true,
    args: [`--disable-extensions-except=${dist}`, `--load-extension=${dist}`],
  });
  try {
    if (context.serviceWorkers().length === 0) {
      await context.waitForEvent("serviceworker");
    }
    const p = await context.newPage();

    let t = Date.now();
    await p.goto(`${base}/?tag=cold`);
    // Before any verdict, a photo is blurred while the page text is not.
    const early = await p.evaluate(() => ({
      text: getComputedStyle(document.getElementById("text")).filter,
      img: getComputedStyle(document.querySelector("img[data-kind='woman']")).filter,
      state: document.querySelector("img[data-kind='woman']").getAttribute("data-fp-state"),
    }));
    assert.equal(early.text, "none");
    if (early.state !== "clean") {
      assert.match(early.img, /blur/);
    }
    const cold = await settled(p, 240_000);
    const coldMs = Date.now() - t;

    t = Date.now();
    await p.goto(`${base}/?tag=warm`); // new URLs: analysed again, models already loaded
    const warm = await settled(p, 120_000);
    const warmMs = Date.now() - t;

    console.log(`cold (models loading + 6 photos): ${coldMs} ms; warm (6 new photos): ${warmMs} ms`);
    for (const result of [cold, warm]) {
      const by = (kind) => result.filter((r) => r.kind === kind).map((r) => r.state);
      assert.deepEqual(by("woman"), ["blocked", "blocked"], JSON.stringify(result));
      assert.deepEqual(by("man"), ["clean", "clean"], JSON.stringify(result));
      assert.deepEqual(by("none"), ["clean", "clean"], JSON.stringify(result));
      assert.deepEqual(by("icon"), ["clean"]);
      assert.deepEqual(by("video"), ["blocked"]);
    }
    const blockedLook = await p.evaluate(() => getComputedStyle(document.querySelector("img[data-kind='woman']")).objectPosition);
    assert.match(blockedLook, /-99999px/);
  } finally {
    await context.close();
    server.close();
  }
});
