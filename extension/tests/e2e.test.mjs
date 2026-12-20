// End to end in a real Chromium with the built extension loaded: a local page with photos of women (also with
// no visible face), photos of men, photos without people, an icon and a video. Every photo must start blurred
// and end with the right verdict; the timings show how long the on-device filter takes (cold: models loading;
// warm: new photos). Photos: tests/photos.mjs.

import { test } from "node:test";
import assert from "node:assert/strict";
import { createRequire } from "node:module";
import { build } from "../build.mjs";
import { servePhotos, settled } from "./photos.mjs";

// Playwright from devDependencies (CI), or the machine's preinstalled copy (resolved through NODE_PATH).
const { chromium } = await import("playwright").catch(() => createRequire(import.meta.url)("playwright"));

// kind -> [photos, expected verdict]. "noFace": women with no visible face (from behind, far away) — the
// whole-picture model must find them. "*ByFace": the whole-picture score is in between, the faces decide.
const PHOTOS = {
  woman: [["000000240250", "000000022705"], "blocked"],
  noFace: [["000000172617", "000000445792"], "blocked"],
  womanByFace: [["000000261061"], "blocked"],
  man: [["000000519208", "000000172877"], "clean"],
  manByFace: [["000000156076", "000000180751"], "clean"],
  none: [["000000304817", "000000099053"], "clean"],
};
const COUNT = Object.values(PHOTOS).reduce((n, [ids]) => n + ids.length, 0);
// A 16 x 16 grey PNG: an icon-sized image (shorter side under 24 px) is shown without analysis.
const ICON = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAAAAAA6mKC9AAAAD0lEQVR4nGNoQAMMI1sAAAUMgAFaSOXNAAAAAElFTkSuQmCC";

function page(tag) {
  const imgs = Object.entries(PHOTOS).flatMap(([kind, [ids]]) =>
    ids.map((id) => `<img data-kind="${kind}" src="/img/${id}.jpg?${tag}" width="320">`));
  return `<!doctype html><meta charset="utf-8"><body>
    <p id="text">טקסט הדף מוצג מיד</p>
    ${imgs.join("\n")}
    <img data-kind="icon" src="${ICON}">
    <video data-kind="video" width="320" height="180"></video>
  </body>`;
}

test("the on-device filter blurs first, then shows men and scenery and blocks women (also without a face)", { timeout: 300_000 }, async () => {
  const dist = await build();
  const server = await servePhotos(Object.values(PHOTOS).flatMap(([ids]) => ids), page);
  const { base } = server;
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

    console.log(`cold (models loading + ${COUNT} photos): ${coldMs} ms; warm (${COUNT} new photos): ${warmMs} ms`);
    for (const result of [cold, warm]) {
      const by = (kind) => result.filter((r) => r.kind === kind).map((r) => r.state);
      for (const [kind, [ids, expected]] of Object.entries(PHOTOS)) {
        assert.deepEqual(by(kind), ids.map(() => expected), `${kind}: ${JSON.stringify(result)}`);
      }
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
