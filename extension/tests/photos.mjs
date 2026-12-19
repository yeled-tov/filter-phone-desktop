// Test photos: COCO val2017 images (http://images.cocodataset.org), the same set the server's engine smoke test
// uses; downloaded on first use and cached in .cache/e2e. A local page server shows them to the extension.

import assert from "node:assert/strict";
import { createServer } from "node:http";
import { mkdir, readFile, stat, writeFile } from "node:fs/promises";
import { join, dirname } from "node:path";
import { fileURLToPath } from "node:url";

const CACHE = join(dirname(fileURLToPath(import.meta.url)), "..", ".cache", "e2e");

export async function photo(id) {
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

/** Serves /img/<id>.jpg from the given photos and page(tag) for every other path (?tag=...). Returns its base URL. */
export async function servePhotos(ids, page) {
  const files = Object.fromEntries(await Promise.all(ids.map(async (id) => [id, await photo(id)])));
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
  return { base: `http://127.0.0.1:${server.address().port}`, close: () => server.close() };
}

/** Waits until every image has a verdict; returns [{ kind, state }] for the elements with data-kind. */
export async function settled(p, timeoutMs) {
  await p.waitForFunction(
    () => [...document.querySelectorAll("img")].every((i) => ["clean", "blocked", "unverified"].includes(i.getAttribute("data-fp-state"))),
    null,
    { timeout: timeoutMs, polling: 100 },
  );
  return p.$$eval("[data-kind]", (els) => els.map((e) => ({ kind: e.dataset.kind, state: e.getAttribute("data-fp-state") })));
}
