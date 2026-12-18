import { test } from "node:test";
import assert from "node:assert/strict";
import { decode, iou, nonMaxSuppression, toYunetInput, INPUT } from "../src/yunet.js";
import { countedFaces, faceCrop, femaleProbabilities, letterbox, toClassifierInput, verdict, SETTINGS } from "../src/decide.js";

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

test("female probability comes from the [female, male] logits; any woman blocks the image", () => {
  const probs = femaleProbabilities(new Float32Array([2, 0, -3, 1]));
  assert.ok(probs[0] > 0.85 && probs[1] < 0.05);
  assert.equal(verdict(probs), "blocked");
  assert.equal(verdict([probs[1]]), "clean");
  assert.equal(verdict([]), "clean");
  assert.equal(SETTINGS.femaleThreshold, 0.5);
});
