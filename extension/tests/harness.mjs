// A browser with the built extension, a small web site with test photos, and a stand-in for the FilterPhone server.
// The photos are COCO val2017 images (http://images.cocodataset.org), the same set the server's engine smoke test
// uses; downloaded on first use and cached in .cache/e2e. The site answers on made-up public names (the browser
// maps them to this computer), because the extension sends only public addresses to the server.

import assert from "node:assert/strict";
import { createServer } from "node:http";
import { cp, mkdir, mkdtemp, readFile, rm, stat, writeFile } from "node:fs/promises";
import { createRequire } from "node:module";
import { tmpdir } from "node:os";
import { basename, dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { build } from "../build.mjs";

// Playwright from devDependencies (CI), or the machine's preinstalled copy (resolved through NODE_PATH).
const { chromium } = await import("playwright").catch(() => createRequire(import.meta.url)("playwright"));
const CACHE = join(dirname(fileURLToPath(import.meta.url)), "..", ".cache", "e2e");
export const SITE = "www.fp-e2e.com";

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

/**
 * The web site and the stand-in server on one port. /img/<id>.jpg (any query) is a photo, other paths come from
 * pages[path]. The server's side is `api`: change its fields during a test; `api.asked` lists what it was asked.
 */
export async function startSite(ids, given) {
  const pages = { ...given };
  const extra = {}; // path -> [content type, bytes]
  const files = Object.fromEntries(await Promise.all(ids.map(async (id) => [id, await photo(id)])));
  const api = {
    config: { rev: "1" },
    verdict: () => ({ a: "pass" }), // url -> answer; null: never answers
    delay: 20,
    down: false,
    sites: {}, // host -> answer of /v1/pc/site
    asked: [],
    headers: [],
    siteRequests: [],
    channels: [], // the approved YouTube channels of /v1/pc/youtube
    channelRequests: [],
    youtube: () => ({}), // (kind, body) -> what "YouTube" answers on /youtubei/v1/<kind>
    sent: 0, // photos the site served
  };
  const server = createServer(async (req, res) => {
    const url = new URL(req.url, "http://localhost");
    const json = (body, status = 200) => {
      res.writeHead(status, { "content-type": "application/json" });
      res.end(JSON.stringify(body));
    };
    if (url.pathname.startsWith("/v1/pc/")) {
      let body = "";
      for await (const chunk of req) {
        body += chunk;
      }
      body = body ? JSON.parse(body) : null;
      api.headers.push(req.headers);
      if (api.down) {
        json({ error: "down" }, 503);
      } else if (url.pathname === "/v1/pc/config") {
        json(api.config);
      } else if (url.pathname === "/v1/pc/site") {
        json(api.sites[body.host] ?? { state: "open" });
      } else if (url.pathname === "/v1/pc/site/request") {
        api.siteRequests.push(body);
        json({ result: "pending" });
      } else if (url.pathname === "/v1/pc/youtube") {
        json({ rev: JSON.stringify(api.channels).length.toString(), channels: api.channels });
      } else if (url.pathname === "/v1/pc/youtube/request") {
        api.channelRequests.push(body);
        json({ result: "sent", message: "הבקשה נשלחה" });
      } else {
        api.asked.push(...body.urls);
        res.writeHead(200, { "content-type": "application/x-ndjson" });
        res.write(`${JSON.stringify({ rev: api.config.rev })}\n`);
        await Promise.all(body.urls.map(async (u, i) => {
          const answer = api.verdict(u);
          await new Promise((r) => setTimeout(r, answer ? api.delay : 60_000).unref());
          res.write(`${JSON.stringify({ i, ...answer })}\n`);
        }));
        res.end();
      }
      return;
    }
    if (url.pathname.startsWith("/youtubei/v1/")) {
      let body = "";
      for await (const chunk of req) {
        body += chunk;
      }
      json(api.youtube(url.pathname.slice(13), body ? JSON.parse(body) : null));
      return;
    }
    const m = /^\/img\/(\d+)\.jpg$/.exec(url.pathname);
    if (m && files[m[1]]) {
      api.sent++;
      res.writeHead(200, { "content-type": "image/jpeg", "cache-control": "max-age=3600" });
      res.end(files[m[1]]);
    } else if (extra[url.pathname]) {
      const [type, bytes] = extra[url.pathname];
      const range = /bytes=(\d+)-(\d*)/.exec(req.headers.range ?? "");
      const from = range ? Number(range[1]) : 0;
      const to = range?.[2] ? Number(range[2]) : bytes.length - 1;
      res.writeHead(range ? 206 : 200, {
        "content-type": type, "accept-ranges": "bytes", "content-length": to - from + 1,
        ...(range ? { "content-range": `bytes ${from}-${to}/${bytes.length}` } : {}),
      });
      res.end(bytes.subarray(from, to + 1));
    } else if (pages[url.pathname]) {
      res.writeHead(200, { "content-type": "text/html; charset=utf-8" });
      res.end(pages[url.pathname]);
    } else {
      res.writeHead(404);
      res.end();
    }
  });
  await new Promise((r) => server.listen(0, "127.0.0.1", r));
  const { port } = server.address();
  return {
    api,
    pages,
    files: extra,
    policy: { server: `http://127.0.0.1:${port}`, token: "test-token" },
    url: (path, host = SITE) => `http://${host}:${port}${path}`,
    close: () => server.closeAllConnections() ?? server.close(),
  };
}

let built = null;

/** Chromium with the extension, set up by `policy` (what FilterPhone Desktop writes as Chrome policy). */
export async function startBrowser(policy) {
  built ??= build();
  const dist = join(await mkdtemp(join(tmpdir(), "fp-e2e-")), "ext");
  await cp(await built, dist, { recursive: true });
  const background = join(dist, "background.js");
  const source = await readFile(background, "utf8");
  assert.ok(source.includes("const TEST_POLICY = null;"));
  await writeFile(background, source.replace("const TEST_POLICY = null;", `const TEST_POLICY = ${JSON.stringify(policy)};`));
  const context = await chromium.launchPersistentContext("", {
    channel: "chromium",
    headless: true,
    args: [
      `--disable-extensions-except=${dist}`, `--load-extension=${dist}`, "--autoplay-policy=no-user-gesture-required",
      "--host-resolver-rules=MAP *.fp-e2e.com 127.0.0.1", "--no-proxy-server",
    ],
  });
  const worker = context.serviceWorkers()[0] ?? (await context.waitForEvent("serviceworker"));
  const send = (message) => worker.evaluate((m) => chrome.runtime.sendMessage(m).catch(() => null), message);
  for (let i = 0; i < 100 && !(await send({ type: "fp:ping" }))?.ready; i++) {
    await new Promise((r) => setTimeout(r, 100));
  }
  return {
    context,
    page: () => context.newPage(),
    stats: () => send({ type: "fp:stats" }),
    /** The settings as they are now, after asking the server again. */
    refresh: () => worker.evaluate(async () => {
      await globalThis.fpRefresh();
      return (await chrome.storage.local.get("config")).config;
    }),
    async close() {
      await context.close();
      assert.equal(basename(dist), "ext");
      await rm(dirname(dist), { recursive: true, force: true });
    },
  };
}

/** Waits until every element of the selector has one of the final states; returns { data-kind: [states] }. */
export async function settled(page, { selector = "[data-kind]", timeout = 60_000 } = {}) {
  const read = ([sel, final]) => {
    const all = [...document.querySelectorAll(sel)].map((e) => [e.dataset.kind, e.getAttribute("data-fp-state") ?? e.getAttribute("data-fp-bg")]);
    return final && !all.every(([, s]) => ["clean", "blocked", "paint"].includes(s)) ? null : all;
  };
  const handle = await page.waitForFunction(read, [selector, true], { timeout, polling: 50 }).catch(async (error) => {
    throw new Error(`${error.message}\n${JSON.stringify(await page.evaluate(read, [selector, false]))}`);
  });
  const by = {};
  for (const [kind, state] of await handle.jsonValue()) {
    (by[kind] ??= []).push(state);
  }
  return by;
}
