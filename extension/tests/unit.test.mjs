import { test } from "node:test";
import assert from "node:assert/strict";
import { decode, inputSize, iou, nonMaxSuppression, toYunetInput, INPUT } from "../src/yunet.js";
import {
  countedFaces, faceCrop, femaleProbabilities, isWoman, letterbox, pictureOpinion, pictureScores, pictureViews, toClassifierInput,
  withoutFaces, SETTINGS,
} from "../src/decide.js";
import { Breaker, JsonLines, publicHost, publicPicture, svgHasPhoto, urlKey } from "../src/shared.js";
import { filterAnswer, pageOwner, pathKey, prune, tokenChannel, videoOf, watchOwner } from "../src/ytrules.js";
import { DEFAULTS, LIVE_FRESH_MS, effective, serverOf } from "../src/settings.js";
import { stat } from "node:fs/promises";
import { MODELS, youtubeScript } from "../build.mjs";

/** Zeroed YuNet outputs for a 640 input. */
function emptyOutputs() {
  const out = {};
  for (const s of [8, 16, 32]) {
    const n = (INPUT / s) ** 2;
    out[`cls_${s}`] = new Float32Array(n);
    out[`obj_${s}`] = new Float32Array(n);
    out[`bbox_${s}`] = new Float32Array(n * 4);
  }
  return out;
}

test("decode places a face at its anchor and scales the box by the stride", () => {
  const out = emptyOutputs();
  const cols = INPUT / 16;
  const idx = 10 * cols + 20; // row 10, col 20 at stride 16
  out.cls_16[idx] = 0.81;
  out.obj_16[idx] = 1;
  out.bbox_16.set([0.5, 0.5, Math.log(4), Math.log(5)], idx * 4); // centre (20.5, 10.5) cells, 4 x 5 cells
  const faces = decode(out);
  assert.equal(faces.length, 1);
  const f = faces[0];
  assert.ok(Math.abs(f.score - 0.9) < 1e-6); // sqrt(0.81 * 1)
  assert.ok(Math.abs(f.w - 64) < 1e-3 && Math.abs(f.h - 80) < 1e-3);
  assert.ok(Math.abs(f.x - (20.5 * 16 - 32)) < 1e-3 && Math.abs(f.y - (10.5 * 16 - 40)) < 1e-3);
});

test("decode ignores scores below the threshold and clamps out-of-range scores", () => {
  const out = emptyOutputs();
  out.cls_8[0] = 0.4; out.obj_8[0] = 0.4; // 0.4 < 0.7
  out.cls_32[1] = 5; out.obj_32[1] = -3; // clamped to 1 * 0 = 0
  assert.equal(decode(out).length, 0);
});

test("NMS keeps the best of overlapping boxes and separate boxes both", () => {
  const a = { x: 0, y: 0, w: 100, h: 100, score: 0.9 };
  const b = { x: 10, y: 10, w: 100, h: 100, score: 0.8 };
  const c = { x: 300, y: 300, w: 50, h: 50, score: 0.75 };
  assert.ok(iou(a, b) > 0.3);
  assert.deepEqual(nonMaxSuppression([b, c, a], 0.3, 50), [a, c]);
  assert.deepEqual(nonMaxSuppression([a, b, c], 0.3, 1), [a]);
});

test("the detector input is BGR planes with raw values", () => {
  const rgba = new Uint8ClampedArray([10, 20, 30, 255, 40, 50, 60, 255, 70, 80, 90, 255, 1, 2, 3, 255]);
  assert.deepEqual([...toYunetInput(rgba, 2)], [30, 60, 90, 3, 20, 50, 80, 2, 10, 40, 70, 1]);
  assert.deepEqual([...toYunetInput(rgba, 4, 1)], [30, 60, 90, 3, 20, 50, 80, 2, 10, 40, 70, 1]);
});

test("the detector input is the image's own size, rounded up to multiples of 32", () => {
  assert.deepEqual(inputSize(300, 200), { width: 320, height: 224 });
  assert.deepEqual(inputSize(640, 480), { width: 640, height: 480 });
  assert.deepEqual(inputSize(10, 1), { width: 32, height: 32 });
});

test("decode on a non-square input uses its width for the anchor grid", () => {
  const out = {};
  for (const s of [8, 16, 32]) {
    const n = (320 / s) * (224 / s);
    out[`cls_${s}`] = new Float32Array(n);
    out[`obj_${s}`] = new Float32Array(n);
    out[`bbox_${s}`] = new Float32Array(n * 4);
  }
  const idx = 3 * (320 / 32) + 7; // row 3, col 7 at stride 32
  out.cls_32[idx] = 1;
  out.obj_32[idx] = 1;
  out.bbox_32.set([0.5, 0.5, 0, 0], idx * 4); // centre (7.5, 3.5) cells, 1 x 1 cell
  const [f] = decode(out, { width: 320 });
  assert.ok(Math.abs(f.x - (7.5 * 32 - 16)) < 1e-3 && Math.abs(f.y - (3.5 * 32 - 16)) < 1e-3);
});

test("letterbox scales large images down and never enlarges small ones", () => {
  assert.deepEqual(letterbox(1280, 960), { scale: 0.5, width: 640, height: 480 });
  assert.deepEqual(letterbox(300, 200), { scale: 1, width: 300, height: 200 });
});

test("only confident faces of at least 16 px count", () => {
  const faces = [
    { x: 0, y: 0, w: 40, h: 40, score: 0.95 },
    { x: 0, y: 0, w: 12, h: 40, score: 0.95 },
    { x: 0, y: 0, w: 40, h: 40, score: 0.6 },
  ];
  assert.deepEqual(countedFaces(faces), [faces[0]]);
});

test("the face crop is a square with a margin, in original pixels, clipped to the image", () => {
  // A 40 px face at (100, 100) in a letterbox at scale 0.5 -> 80 px face at (200, 200) in the original.
  assert.deepEqual(faceCrop({ x: 100, y: 100, w: 40, h: 40 }, 0.5, 1000, 1000), { x: 180, y: 180, w: 120, h: 120 });
  assert.deepEqual(faceCrop({ x: 0, y: 0, w: 40, h: 40 }, 1, 1000, 1000), { x: 0, y: 0, w: 50, h: 50 });
});

test("classifier input is RGB planes scaled to [-1, 1]", () => {
  const rgba = new Uint8ClampedArray([0, 255, 127.5, 255]);
  const v = toClassifierInput(rgba, 1);
  assert.deepEqual([...v].map((x) => Math.round(x * 100) / 100), [-1, 1, 0]);
});

test("female probability comes from the [female, male] logits", () => {
  const probs = femaleProbabilities(new Float32Array([2, 0, -3, 1]));
  assert.ok(probs[0] > 0.85 && probs[1] < 0.05);
});

test("a face is a woman's from an even chance; a video needs to be sure", () => {
  assert.ok(isWoman(SETTINGS.femaleFace) && isWoman(0.95) && !isWoman(0.2));
  assert.ok(SETTINGS.femaleFace < SETTINGS.sureFemale);
});

test("scores: one probability per question, the strictest view of a banner counts", () => {
  const sigmoid = (z) => 1 / (1 + Math.exp(-z));
  const near = (a, b) => assert.ok(Math.abs(a - b) < 1e-6, `${a} != ${b}`);
  const one = pictureScores(new Float32Array([3, 0.5, -1, -4]));
  assert.deepEqual(Object.keys(one), ["person", "female", "immodest", "nsfw"]);
  near(one.female, sigmoid(0.5));
  near(one.nsfw, sigmoid(-4));
  const two = pictureScores(new Float32Array([3, 0.5, -1, -4, 1, 2, -2, 0]));
  near(two.person, sigmoid(3));
  near(two.female, sigmoid(2));
  near(two.nsfw, sigmoid(0));
});

test("what the whole picture says, by level", () => {
  const { femaleStrict, femaleCheck, immodest: limit, nsfw } = SETTINGS;
  const at = (level, female, immodest = 0, nude = 0) => pictureOpinion({ female, immodest, nsfw: nude }, level);
  assert.equal(at(1, femaleStrict), "blocked");
  assert.equal(at(1, femaleCheck - 0.01), "clean");
  assert.equal(at(1, femaleCheck), "look"); // the faces decide
  assert.equal(at(2, 0.9), "paint");
  assert.equal(at(2, 0.9, limit), "blocked");
  assert.equal(at(2, femaleCheck - 0.01, 0.9), "clean"); // nobody to be immodest
  assert.equal(at(3, 0.99, 0.99), "clean");
  for (const level of [1, 2, 3]) {
    assert.equal(at(level, 0, 0, nsfw), "blocked");
  }
  assert.equal(withoutFaces(SETTINGS.female), "blocked");
  assert.equal(withoutFaces(SETTINGS.female - 0.01), "clean");
  assert.ok(femaleCheck < SETTINGS.female && SETTINGS.female < femaleStrict);
});

test("only addresses that anyone on the internet could open are sent to the server", () => {
  for (const url of ["https://images.example.com/a.jpg", "http://cdn.site.co.il:8080/x?y=1"]) {
    assert.ok(publicPicture(url), url);
  }
  for (const url of [
    "data:image/png;base64,AAAA", "blob:https://a.com/1", "http://localhost/a.jpg", "http://192.168.1.4/a.jpg", "http://[::1]/a.jpg",
    "https://router.lan/a.png", "https://printer/a.png", "https://user:pass@site.com/a.jpg", "https://site.com/logo.svg",
    "file:///C:/a.jpg", `https://site.com/${"a".repeat(5000)}`,
  ]) {
    assert.ok(!publicPicture(url), url);
  }
  assert.ok(publicHost("www.ynet.co.il") && !publicHost("10.0.0.1") && !publicHost("nas.local") && !publicHost(""));
});

test("the server's answers are read line by line, however they are cut on the way", () => {
  const got = [];
  const lines = new JsonLines((x) => got.push(x));
  for (const part of ['{"rev":"a"}\n{"i"', ':0,"a":"pass"}\n', '\n{"i":1,"a":"bl', 'ock"}\n']) {
    lines.feed(part);
  }
  assert.deepEqual(got, [{ rev: "a" }, { i: 0, a: "pass" }, { i: 1, a: "block" }]);
});

test("a server that does not answer is left alone for a while, longer each time, and tried again", () => {
  let now = 0;
  const b = new Breaker({ failures: 3, base: 5000, max: 60_000, now: () => now });
  b.fail();
  b.fail();
  assert.ok(b.closed);
  b.fail();
  assert.ok(!b.closed);
  now = 5000;
  assert.ok(b.closed); // one try
  b.fail(); // still down: at once, and for longer
  now = 14_999;
  assert.ok(!b.closed);
  now = 15_000;
  assert.ok(b.closed);
  b.ok();
  b.fail();
  assert.ok(b.closed);
});

test("what is kept on disk is a short key, not the address", () => {
  const a = urlKey("https://example.com/a.jpg");
  assert.equal(a, urlKey("https://example.com/a.jpg"));
  assert.notEqual(a, urlKey("https://example.com/b.jpg"));
  assert.ok(!a.includes("example"));
  const keys = new Set(Array.from({ length: 50_000 }, (_, i) => urlKey(`https://example.com/${i}.jpg`)));
  assert.equal(keys.size, 50_000);
});

test("a vector drawing is only checked when a photo is placed in it", () => {
  assert.ok(!svgHasPhoto('<svg><path d="M0 0"/></svg>'));
  assert.ok(svgHasPhoto('<svg><image href="data:image/jpeg;base64,AA"/></svg>'));
});

test("settings: strict by default, the server's fresh answer over the policy, unknown values ignored", () => {
  assert.deepEqual(effective({}, null), DEFAULTS);
  assert.equal(DEFAULTS.video, "filter");
  const managed = { level: 2, video: "allow", web: "clean", paused: false };
  assert.deepEqual(effective(managed, null), { ...DEFAULTS, level: 2, video: "allow", web: "clean" });
  const now = 1_000_000_000_000;
  const live = { at: now - 1000, config: { level: 3, video: "block", web: "", rev: "x" } };
  assert.deepEqual(effective(managed, live, now), { ...DEFAULTS, level: 3, video: "block" });
  assert.equal(effective(managed, { ...live, at: now - LIVE_FRESH_MS - 1 }, now).level, 2); // an old answer: the policy again
  assert.deepEqual(effective({ level: 9, video: "x", web: "all", images: 1, paused: "yes" }, null), DEFAULTS);
});

test("settings: a pause ends by itself", () => {
  const now = 1_000_000_000_000;
  const live = (until) => ({ at: now, config: { paused: true, pausedUntil: until } });
  assert.ok(effective({}, live(now / 1000 + 60), now).paused);
  assert.ok(!effective({}, live(now / 1000 - 1), now).paused);
  assert.ok(effective({}, live(0), now).paused); // until it is turned on again
});

test("settings: the server is used only with an address and a key", () => {
  assert.deepEqual(serverOf({ server: "https://api.example.com", token: "t" }), { server: "https://api.example.com", token: "t" });
  for (const bad of [undefined, {}, { server: "https://api.example.com" }, { server: "https://a.com/x", token: "t" }, { server: "ftp://a", token: "t" }]) {
    assert.equal(serverOf(bad), null);
  }
});

test("picture views: the whole picture, and for a banner up to 3 squares along it (as on the server)", () => {
  assert.deepEqual(pictureViews(640, 480), [{ x: 0, y: 0, w: 640, h: 480 }]);
  assert.deepEqual(pictureViews(400, 200), [{ x: 0, y: 0, w: 400, h: 200 }]); // aspect 2 exactly: not a banner
  assert.deepEqual(pictureViews(900, 100), [
    { x: 0, y: 0, w: 900, h: 100 },
    { x: 0, y: 0, w: 100, h: 100 },
    { x: 400, y: 0, w: 100, h: 100 },
    { x: 800, y: 0, w: 100, h: 100 },
  ]);
  assert.deepEqual(pictureViews(100, 250), [
    { x: 0, y: 0, w: 100, h: 250 },
    { x: 0, y: 0, w: 100, h: 100 },
    { x: 0, y: 75, w: 100, h: 100 },
    { x: 0, y: 150, w: 100, h: 100 },
  ]);
});

test("the component is light: the models together are under 25 MB", async () => {
  const sizes = await Promise.all(MODELS.map(async ({ from }) => (await stat(new URL(`../${from}`, import.meta.url))).size));
  assert.ok(sizes.reduce((a, b) => a + b) < 25_000_000, String(sizes));
});

// ------------------------------------------------------------------ YouTube with approved channels only

const GOOD = `UC${"g".repeat(22)}`;
const OTHER = `UC${"o".repeat(22)}`;
const approved = (id) => id === GOOD;
const browse = (id) => ({ navigationEndpoint: { browseEndpoint: { browseId: id } } });
const clip = (id, name) => ({ videoRenderer: { videoId: name, ownerText: { runs: [{ text: name, ...browse(id) }] } } });
const player = (id, more = {}) => ({
  playabilityStatus: { status: "OK" }, streamingData: { formats: [1] }, videoDetails: { videoId: "v".repeat(11), channelId: id, author: "name" }, ...more,
});

test("YouTube lists keep only items whose every channel is approved, and lose the shelves this leaves empty", () => {
  const data = { contents: [
    { shelfRenderer: { title: "both", items: [clip(GOOD, "a"), clip(OTHER, "b"), { adSlotRenderer: {} }] } },
    { shelfRenderer: { title: "none", items: [clip(OTHER, "c")] } },
    { richItemRenderer: { content: { lockupViewModel: { rows: [browse(GOOD), browse(OTHER)] } } } }, // together with another channel
    { shortsLockupViewModel: { onTap: { videoId: "whose" } } }, // does not say whose
    { continuationItemRenderer: { token: "t" } },
    { guideEntryRenderer: { title: "Home" } },
    { guideEntryRenderer: { title: "other", ...browse(OTHER) } },
  ] };
  const [kept] = prune(data, approved);
  assert.equal(kept, 2);
  assert.deepEqual(data.contents.map((x) => Object.values(x)[0].title ?? Object.keys(x)[0]), ["both", "continuationItemRenderer", "Home"]);
  assert.deepEqual(data.contents[0].shelfRenderer.items.map((x) => x.videoRenderer.videoId), ["a"]);
});

test("a video of another channel cannot be played, also inside other answers; a refusal of YouTube itself stays", () => {
  const closed = [];
  const seen = { closed: (o) => closed.push(o.channel) };
  const good = filterAnswer("player", player(GOOD, { adPlacements: [1] }), approved, null, seen);
  assert.ok(good.streamingData && !good.adPlacements && closed.length === 0);
  for (const answer of [
    filterAnswer("player", player(OTHER), approved, null, seen),
    filterAnswer("reel/reel_item_watch", { x: { playerResponse: player(OTHER) }, entries: [1] }, approved, null, seen).x.playerResponse,
    filterAnswer("get_watch", [{ playerResponse: player(OTHER) }, {}], approved, null, seen)[0].playerResponse,
    filterAnswer("player", { streamingData: {}, playabilityStatus: { status: "OK" } }, approved, null, seen), // whose is it?
  ]) {
    assert.equal(answer.playabilityStatus.status, "ERROR");
    assert.ok(!answer.streamingData);
  }
  assert.deepEqual(closed, [OTHER, OTHER, OTHER, ""]);
  const refused = { playabilityStatus: { status: "LOGIN_REQUIRED" } };
  assert.equal(filterAnswer("player", refused, approved, null, seen).playabilityStatus.status, "LOGIN_REQUIRED");
});

test("the page of a channel: closed for another channel, whole for an approved one, also after 'show more'", () => {
  const page = (id) => ({ metadata: { channelMetadataRenderer: { externalId: id, title: "T", vanityChannelUrl: "http://www.youtube.com/@Some%20Name" } },
    contents: [{ shortsLockupViewModel: { onTap: 1 } }, clip(OTHER, "a friend's")] });
  const closed = [];
  assert.deepEqual(filterAnswer("browse", page(OTHER), approved, null, { closed: (o) => closed.push(o) }), { responseContext: {} });
  assert.deepEqual(closed, [{ channel: OTHER, name: "T", paths: [`/channel/${OTHER}`, "/@some name"] }]);
  assert.equal(filterAnswer("browse", page(GOOD), approved).contents.length, 1);
  const token = (id) => Buffer.from(`\u0012\u0018${id}\u001a\u0010abc`, "latin1").toString("base64url");
  assert.equal(tokenChannel(encodeURIComponent(`${token(GOOD)}==`)), GOOD);
  assert.equal(filterAnswer("browse", { items: [{ lockupViewModel: {} }] }, approved, { continuation: token(GOOD) }).items.length, 1);
  assert.equal(filterAnswer("browse", { items: [{ lockupViewModel: {} }] }, approved, { continuation: "home" }).items.length, 0);
  assert.equal(pageOwner({}), null);
});

test("which video and which channel an address or a watch page is about", () => {
  assert.equal(videoOf("https://www.youtube.com/watch?v=abcdefghijk&t=1"), "abcdefghijk");
  assert.equal(videoOf("https://www.youtube.com/shorts/abcdefghijk?x=1"), "abcdefghijk");
  assert.equal(videoOf("https://www.youtube.com/"), "");
  assert.deepEqual(["/@Name/videos", "/channel/UCx/about", "/c/Some/x", "/watch", "/"].map(pathKey), ["/@name", "/channel/UCx", "/c/some", "", ""]);
  const next = { currentVideoEndpoint: { watchEndpoint: { videoId: "v1" } }, contents: { a: [{ videoOwnerRenderer: { title: { runs: [{ text: "N" }] }, ...browse(OTHER) } }] } };
  assert.deepEqual(watchOwner(next), { video: "v1", channel: OTHER, name: "N" });
  assert.deepEqual(watchOwner({ watchNextResponse: next }), { video: "v1", channel: OTHER, name: "N" });
});

test("the YouTube filter becomes one plain script", async () => {
  assert.doesNotThrow(async () => new Function(await youtubeScript()));
});
