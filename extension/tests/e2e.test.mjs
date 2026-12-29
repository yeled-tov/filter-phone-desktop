// End to end in a real Chromium with the built extension loaded (tests/harness.mjs). What a person sees: every
// picture is hidden until it was checked and then shown quickly, by the server or by this computer; videos play;
// sites follow the browsing level.

import { test } from "node:test";
import assert from "node:assert/strict";
import { startBrowser, startSite, settled } from "./harness.mjs";

// kind -> [photos, expected verdict at level 1]. "noFace": women with no visible face (from behind, far away) — the
// whole-picture model must find them. "*ByFace": the whole-picture score is in between, the faces decide.
const PHOTOS = {
  woman: [["000000240250", "000000022705"], "blocked"],
  noFace: [["000000172617", "000000445792"], "blocked"],
  womanByFace: [["000000261061"], "blocked"],
  man: [["000000519208", "000000172877"], "clean"],
  manByFace: [["000000156076", "000000180751"], "clean"],
  none: [["000000304817", "000000099053"], "clean"],
};
const IDS = Object.values(PHOTOS).flatMap(([ids]) => ids);
const WOMAN = PHOTOS.woman[0][0];
const MAN = PHOTOS.man[0][0];
const EXPECTED = Object.fromEntries(Object.entries(PHOTOS).map(([kind, [ids, v]]) => [kind, ids.map(() => v)]));
// A 16 x 16 grey PNG: an icon-sized image (shorter side under 24 px) is shown without analysis.
const ICON = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAAAAAA6mKC9AAAAD0lEQVR4nGNoQAMMI1sAAAUMgAFaSOXNAAAAAElFTkSuQmCC";

const html = (body, head = "") => `<!doctype html><meta charset="utf-8">${head}<body>${body}</body>`;
const photosPage = (tag) => html(`<p id="text">text</p>${Object.entries(PHOTOS).flatMap(([kind, [ids]]) =>
  ids.map((id) => `<img data-kind="${kind}" src="/img/${id}.jpg?${tag}" width="160">`)).join("\n")}
  <img data-kind="icon" src="${ICON}">`);
const ROWS = 300;
const PAGES = {
  "/a": photosPage("a"),
  "/b": photosPage("b"),
  "/many": html(Array.from({ length: ROWS }, (_, i) => `<p>row ${i}<br><img data-row="${i}" src="/img/${IDS[i % IDS.length]}.jpg?r${i}" width="300" height="200"></p>`).join("")),
  "/other": html(`
    <div data-kind="inline" style="width:200px;height:150px;background-image:url('/img/${WOMAN}.jpg?i')"><b id="inside">text</b></div>
    <div data-kind="sheet" class="hero"></div>
    <div data-kind="gradient" id="gradient" style="fill:url(#x);background-image:linear-gradient(red,blue)"></div>
    <svg id="vector" width="50" height="50" style="fill:url(#x)"><circle r="20" cx="25" cy="25"/></svg>
    <img data-kind="srcset" width="200" srcset="/img/${WOMAN}.jpg?s1 1x, /img/${WOMAN}.jpg?s2 2x">
    <picture><source srcset="/img/${WOMAN}.jpg?p"><img data-kind="picture" width="200" src="/img/${MAN}.jpg?p"></picture>
    <img data-kind="blob" id="blob" width="200">
    <x-card></x-card>
    <img id="broken" src="/img/none.jpg" width="60" height="60">
    <script>
      fetch("/img/${WOMAN}.jpg?blob").then((r) => r.blob()).then((b) => document.getElementById("blob").src = URL.createObjectURL(b));
      customElements.define("x-card", class extends HTMLElement { connectedCallback() {
        this.attachShadow({ mode: "closed" }).innerHTML = '<img width="200" src="/img/${WOMAN}.jpg?shadow">'; window.closed = () => 1; } });
    </script>`, `<style>.hero{width:200px;height:150px;background:url(/img/${WOMAN}.jpg?h) center}</style>`),
  "/video": html(`<img id="woman" src="/img/${WOMAN}.jpg?v" hidden><img id="man" src="/img/${MAN}.jpg?v" hidden>
    <video data-kind="video" id="v" width="640" height="480" muted autoplay></video>
    <script>
      window.scene = "man";
      const c = document.createElement("canvas"); c.width = 640; c.height = 480; const x = c.getContext("2d");
      const draw = () => { const i = document.getElementById(window.scene); if (i.naturalWidth) x.drawImage(i, 0, 0, 640, 480); };
      addEventListener("load", () => { draw(); setInterval(draw, 40); v.srcObject = c.captureStream(25); v.play(); });
    </script>`),
};
const isWoman = (url) => [...PHOTOS.woman[0], ...PHOTOS.noFace[0], ...PHOTOS.womanByFace[0]].some((id) => url.includes(id));
const byList = (url) => ({ a: isWoman(url) ? "block" : "pass" });

test("without a server, this computer checks every picture itself (level 1)", { timeout: 180_000 }, async () => {
  const site = await startSite(IDS, PAGES);
  const browser = await startBrowser({ level: 1 });
  try {
    const p = await browser.page();
    await p.goto(site.url("/a"), { waitUntil: "commit" });
    await p.waitForSelector("img[data-kind='woman']", { state: "attached" });
    // Before any answer a photo is simply not shown yet; the text is there, and nothing is blurred.
    const early = await p.evaluate(() => {
      const img = document.querySelector("img[data-kind='woman']");
      return { state: img.getAttribute("data-fp-state"), opacity: getComputedStyle(img).opacity, filter: getComputedStyle(img).filter,
        text: getComputedStyle(document.getElementById("text")).opacity };
    });
    if (early.state === "pending") {
      assert.equal(early.opacity, "0");
    }
    assert.equal(early.filter, "none");
    assert.equal(early.text, "1");
    const t = Date.now();
    assert.deepEqual(await settled(p, { timeout: 120_000 }), { ...EXPECTED, icon: ["clean"] });
    const t2 = Date.now();
    await p.goto(site.url("/b"));
    assert.deepEqual(await settled(p), { ...EXPECTED, icon: ["clean"] });
    const n = IDS.length;
    console.log(`on this computer: first page (models loading) ${t2 - t} ms, ${n} new photos ${Date.now() - t2} ms`);
    assert.equal(site.api.headers.length, 0);
    const look = await p.evaluate(() => ["woman", "man"].map((k) => {
      const s = getComputedStyle(document.querySelector(`img[data-kind='${k}']`));
      return [s.opacity, s.objectPosition.startsWith("-99999px")];
    }));
    assert.deepEqual(look, [["1", true], ["1", false]]); // a grey box / the photo
  } finally {
    await browser.close();
    site.close();
  }
});

test("with the server: only addresses are sent, the screen first, and known pictures are not asked again", { timeout: 120_000 }, async () => {
  const site = await startSite(IDS, PAGES);
  site.api.verdict = byList;
  site.api.config = { rev: "1", level: 1 };
  const browser = await startBrowser(site.policy);
  try {
    const p = await browser.page();
    await p.goto(site.url("/a"));
    assert.deepEqual(await settled(p), { ...EXPECTED, icon: ["clean"] });
    assert.deepEqual([...site.api.asked].sort(), IDS.map((id) => site.url(`/img/${id}.jpg?a`)).sort());
    assert.ok(site.api.headers.every((h) => h.authorization === "Bearer test-token" && !h.referer && !h.cookie));

    site.api.asked.length = 0;
    await p.goto(site.url("/a"));
    assert.deepEqual(await settled(p), { ...EXPECTED, icon: ["clean"] });
    assert.deepEqual(site.api.asked, []);

    // A page with hundreds of pictures: what is on the screen is there at once, the far end is not asked about.
    await p.goto(site.url("/many"));
    const visible = "[data-row='0'], [data-row='1'], [data-row='2']";
    const t = Date.now();
    await settled(p, { selector: visible, timeout: 5000 });
    console.log(`a page with ${ROWS} pictures: the screen was ready ${Date.now() - t} ms after the page`);
    await p.waitForTimeout(500);
    assert.ok(site.api.asked.length < 40, `asked about ${site.api.asked.length}`);
    await p.evaluate(() => document.querySelector("[data-row='250']").scrollIntoView());
    await settled(p, { selector: "[data-row='250'], [data-row='251']", timeout: 5000 });
    assert.ok(site.api.asked.length < 90, `asked about ${site.api.asked.length}`);
    const { local, workers } = await browser.stats();
    assert.deepEqual({ local, workers }, { local: 0, workers: 0 }); // the computer only connects: no model was even loaded
  } finally {
    await browser.close();
    site.close();
  }
});

test("a server that is down or silent: this computer takes over, nothing stays hidden", { timeout: 180_000 }, async () => {
  const site = await startSite(IDS, PAGES);
  site.api.config = { rev: "1", level: 1 };
  site.api.verdict = () => null; // accepts the question and never answers
  const browser = await startBrowser(site.policy);
  try {
    const p = await browser.page();
    await p.goto(site.url("/a"));
    assert.deepEqual(await settled(p, { timeout: 90_000 }), { ...EXPECTED, icon: ["clean"] });
    site.api.down = true;
    await p.goto(site.url("/b"));
    assert.deepEqual(await settled(p), { ...EXPECTED, icon: ["clean"] });
    assert.ok((await browser.stats()).local >= 2 * IDS.length);
  } finally {
    await browser.close();
    site.close();
  }
});

test("every kind of picture on a page: backgrounds, srcset, blob:, inside web components; never the text", { timeout: 120_000 }, async () => {
  const site = await startSite(IDS, PAGES);
  site.api.verdict = byList;
  site.api.config = { rev: "1", level: 1 };
  const browser = await startBrowser(site.policy);
  try {
    const p = await browser.page();
    await p.goto(site.url("/other"));
    const kinds = ["inline", "sheet", "srcset", "picture", "blob"];
    const states = await settled(p, { selector: kinds.map((k) => `[data-kind='${k}']`).join(), timeout: 60_000 });
    assert.deepEqual(states, Object.fromEntries(kinds.map((k) => [k, ["blocked"]])));
    const look = await p.evaluate(() => {
      const css = (q) => getComputedStyle(document.querySelector(q));
      return {
        inline: css("[data-kind='inline']").backgroundImage, sheet: css(".hero").backgroundImage, text: css("#inside").opacity,
        gradient: css("#gradient").backgroundImage.startsWith("linear-gradient"), vector: css("#vector").opacity + css("#vector").filter,
      };
    });
    assert.deepEqual(look, { inline: "none", sheet: "none", text: "1", gradient: true, vector: "1none" });
    assert.ok(site.api.asked.some((u) => u.endsWith("?shadow")), "the picture in the closed shadow tree was not checked");
  } finally {
    await browser.close();
    site.close();
  }
});

test("a video plays at once, is covered while a woman is seen, and the sound goes on", { timeout: 120_000 }, async () => {
  const site = await startSite(IDS, PAGES);
  site.api.verdict = byList;
  site.api.config = { rev: "1", level: 1 };
  const browser = await startBrowser(site.policy);
  try {
    const p = await browser.page();
    await p.goto(site.url("/video"));
    const state = (s, timeout) => p.waitForFunction((x) => document.getElementById("v").getAttribute("data-fp-state") === x, s, { timeout, polling: 50 });
    await state("clean", 60_000); // the first time also loads the models
    for (const [scene, expected] of [["woman", "blocked"], ["man", "clean"], ["woman", "blocked"]]) {
      const t = Date.now();
      await p.evaluate((s) => { window.scene = s; }, scene);
      await state(expected, 10_000);
      console.log(`video: ${scene} -> ${expected} after ${Date.now() - t} ms`);
      const now = await p.evaluate(() => { const v = document.getElementById("v"); return { paused: v.paused, blur: getComputedStyle(v).filter.includes("blur") }; });
      assert.deepEqual(now, { paused: false, blur: expected === "blocked" });
    }
    site.api.config = { rev: "2", level: 1, video: "allow" };
    await browser.refresh();
    await state("clean", 3000);
    site.api.config = { rev: "3", level: 1, video: "block" };
    await browser.refresh();
    await p.waitForFunction(() => { const v = document.getElementById("v"); return v.paused && getComputedStyle(v).visibility === "hidden"; }, null, { timeout: 3000 });
  } finally {
    await browser.close();
    site.close();
  }
});

test("a video file of another site, which the page itself may not read, is filtered too", { timeout: 120_000 }, async () => {
  const site = await startSite(IDS, PAGES);
  site.api.verdict = byList;
  site.api.config = { rev: "1", level: 1 };
  const browser = await startBrowser(site.policy);
  try {
    const p = await browser.page();
    // A short film made here: 2 seconds a man, 3 seconds a woman, 3 seconds a man.
    await p.goto(site.url("/video"));
    const film = await p.evaluate(async () => {
      const recorder = new MediaRecorder(document.getElementById("v").srcObject ?? await new Promise((r) => setTimeout(() => r(document.getElementById("v").srcObject), 1500)), { mimeType: "video/webm" });
      const parts = [];
      recorder.ondataavailable = (e) => parts.push(e.data);
      const wait = (ms) => new Promise((r) => setTimeout(r, ms));
      recorder.start(200);
      for (const [scene, ms] of [["man", 2000], ["woman", 3000], ["man", 3000]]) {
        window.scene = scene;
        await wait(ms);
      }
      await new Promise((r) => { recorder.onstop = r; recorder.stop(); });
      const bytes = new Uint8Array(await new Blob(parts).arrayBuffer());
      let text = "";
      bytes.forEach((b) => { text += String.fromCharCode(b); });
      return btoa(text);
    });
    site.files["/film.webm"] = ["video/webm", Buffer.from(film, "base64")];
    site.pages["/film"] = html(`<video id="v" width="640" src="${site.url("/film.webm", "cdn.fp-e2e.com")}" muted autoplay></video>`);
    await p.goto(site.url("/film"));
    const seen = await p.evaluate(async () => {
      const v = document.getElementById("v");
      const list = [];
      while (!v.ended && list.length < 400) {
        list.push([v.currentTime, v.getAttribute("data-fp-state")]);
        await new Promise((r) => setTimeout(r, 50));
      }
      return list;
    });
    const at = (from, to) => [...new Set(seen.filter(([t]) => t >= from && t < to).map(([, s]) => s))];
    assert.deepEqual(at(1.3, 1.9), ["clean"], JSON.stringify(seen));
    assert.deepEqual(at(3.2, 4.9), ["blocked"], JSON.stringify(seen));
    assert.deepEqual(at(6.8, 7.5), ["clean"], JSON.stringify(seen));
  } finally {
    await browser.close();
    site.close();
  }
});

test("levels and settings change on the open page: basic shows people, hide shows no pictures, pause shows all", { timeout: 120_000 }, async () => {
  const site = await startSite(IDS, PAGES);
  const at3 = () => ({ a: "pass" });
  site.api.config = { rev: "1", level: 1 };
  site.api.verdict = byList;
  const browser = await startBrowser(site.policy);
  try {
    const p = await browser.page();
    await p.goto(site.url("/a"));
    assert.deepEqual((await settled(p)).woman, ["blocked", "blocked"]);
    // Back and forth: the open page always ends with the answer of the new level, never with one of the level before.
    for (const [rev, level, verdict, state] of [["2", 3, at3, "clean"], ["3", 1, byList, "blocked"], ["4", 3, at3, "clean"], ["5", 1, byList, "blocked"], ["6", 3, at3, "clean"]]) {
      site.api.verdict = verdict;
      site.api.config = { rev, level };
      assert.equal((await browser.refresh()).level, level);
      await p.waitForFunction((x) => document.querySelector("[data-kind='woman']").getAttribute("data-fp-state") === x, state, { timeout: 5000 });
    }
    const man = () => p.evaluate(() => {
      const s = getComputedStyle(document.querySelector("[data-kind='man']"));
      return `${s.opacity} ${s.objectPosition.startsWith("-99999px")}`;
    });
    assert.equal(await man(), "1 false");
    site.api.config = { rev: "7", level: 3, images: "hide" };
    await browser.refresh();
    await p.waitForFunction(() => document.documentElement.getAttribute("data-fp-images") === "hide", null, { timeout: 3000 });
    assert.equal(await man(), "1 true");
    site.api.config = { rev: "8", level: 1, paused: true, pausedUntil: 0 };
    await browser.refresh();
    await p.waitForFunction(() => document.documentElement.getAttribute("data-fp-images") === "off", null, { timeout: 3000 });
    assert.equal(await man(), "1 false");
  } finally {
    await browser.close();
    site.close();
  }
});

test("browsing level: open sites open, others show the block page with a request to the administrator", { timeout: 120_000 }, async () => {
  const site = await startSite(IDS, { ...PAGES, "/": html("<p id='text'>site</p>") });
  site.api.config = { rev: "1", level: 1, web: "clean" };
  site.api.sites["games.fp-e2e.com"] = { state: "blocked", reason: "אתר משחקים", can_request: true };
  site.api.sites["new.fp-e2e.com"] = { state: "checking" };
  const browser = await startBrowser(site.policy);
  try {
    await browser.refresh();
    const p = await browser.page();
    const shown = () => p.waitForFunction(() => getComputedStyle(document.body).display !== "none", null, { timeout: 5000 });
    await p.goto(site.url("/", SITE_OPEN));
    await shown();
    await p.goto(site.url("/", "games.fp-e2e.com")).catch(() => {});
    await p.waitForURL(/^chrome-extension:.*blocked\.html/, { timeout: 5000 });
    assert.equal(await p.textContent("#host"), "games.fp-e2e.com");
    assert.equal(await p.textContent("#text"), "אתר משחקים");
    await p.fill("#note", "לשיעורי בית");
    await p.click("#send");
    await p.waitForFunction(() => document.getElementById("result").textContent.includes("הבקשה נשלחה"), null, { timeout: 5000 });
    assert.deepEqual(site.api.siteRequests, [{ host: "games.fp-e2e.com", note: "לשיעורי בית" }]);
    // A site nobody opened before: checked first, then opened by itself.
    await p.goto(site.url("/", "new.fp-e2e.com"));
    assert.equal(await p.evaluate(() => getComputedStyle(document.body).display), "none");
    await p.waitForFunction(() => document.documentElement.getAttribute("data-fp-gate") === "checking", null, { timeout: 3000 });
    site.api.sites["new.fp-e2e.com"] = { state: "open" };
    await shown();
  } finally {
    await browser.close();
    site.close();
  }
});
const SITE_OPEN = "news.fp-e2e.com";
