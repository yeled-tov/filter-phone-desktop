// The decision on this computer, used when the FilterPhone server did not answer for a picture (needs a sign-in,
// blob:, data:, the server is busy or unreachable) and for video frames. The server's own order:
//
// 1. Too small to show anyone (shorter side under 24 px, as on the server): an icon, clean.
// 2. The server's own model on the whole picture: SigLIP2 base/32 (4-bit weights) with the server's linear heads
//    (heads.json, taken from the server at build time), the same input and thresholds. Nudity: blocked at every
//    level. A woman: level 1 blocks, level 2 blocks immodest dress and paints the face otherwise, level 3 shows.
// 3. In between (about a fifth of the photos) the faces decide: YuNet finds them; our small gender model
//    (MobileNetV4, a few ms per face) decides every face it is sure about, the large ViT the rest. No face found:
//    the whole-picture score decides, as on the server.
//
// Measured for level 1 on 3,086 held-out Open Images photos: 88.6% of the photos with a woman blocked (the server:
// 89.1%; faces alone: 72.6%), 15.9% of the photos with only men and 1.1% of the photos without people
// (training/README.md).

export const SETTINGS = Object.freeze({
  pictureSize: 256, // the server's model input (the picture stretched to a square, as on the server)
  tileAspect: 2, // a picture longer than this (a banner) is also checked in up to 3 square parts, as on the server
  faceThreshold: 0.7, // YuNet score
  minFace: 16, // px, smallest face side counted (in the 640 letterbox)
  sureMale: 0.2, // small model P(female) at or below this: a man, final
  sureFemale: 0.8, // small model P(female) at or above this: a woman, final
  femaleThreshold: 0.5, // ViT P(female) for the faces in between
  margin: 0.25, // crop margin around the face, per side, as a share of its size
  minSide: 24, // px: pictures whose shorter side is smaller are icons, not checked (the server's MIN_SIDE)
  classifierSize: 160, // small model input
  vitSize: 224, // ViT input
  nsfw: 0.3, // P(nudity) at or above this: blocked at every level (the server also has a body-parts detector)
});

/**
 * Geometry of an image placed in the size x size detector input: large images are scaled down to fit, small
 * ones are not enlarged (as in the measurement), top-left aligned, the rest padded with black.
 */
export function letterbox(width, height, size = 640) {
  const scale = Math.min(1, size / width, size / height);
  return { scale, width: Math.round(width * scale), height: Math.round(height * scale) };
}

/** Faces that count: confident and large enough. */
export function countedFaces(faces, settings = SETTINGS) {
  return faces.filter((f) => f.score >= settings.faceThreshold && Math.min(f.w, f.h) >= settings.minFace);
}

/**
 * The source rectangle in the original image for one face: a square around it with a margin, clipped to the
 * image (the classifiers then resize it to their input size). Returns null for an empty crop.
 */
export function faceCrop(face, scale, imageWidth, imageHeight, margin = SETTINGS.margin) {
  const side = (Math.max(face.w, face.h) * (1 + 2 * margin)) / scale;
  const cx = (face.x + face.w / 2) / scale;
  const cy = (face.y + face.h / 2) / scale;
  const x0 = Math.max(0, Math.floor(cx - side / 2));
  const y0 = Math.max(0, Math.floor(cy - side / 2));
  const x1 = Math.min(imageWidth, Math.floor(cx + side / 2));
  const y1 = Math.min(imageHeight, Math.floor(cy + side / 2));
  return x1 > x0 && y1 > y0 ? { x: x0, y: y0, w: x1 - x0, h: y1 - y0 } : null;
}

/** NCHW float32 classifier input (both models) from the RGBA pixels of a size x size canvas: x / 127.5 - 1. */
export function toClassifierInput(rgba, size = SETTINGS.classifierSize, out = new Float32Array(3 * size * size), offset = 0) {
  const plane = size * size;
  for (let i = 0; i < plane; i++) {
    out[offset + i] = rgba[i * 4] / 127.5 - 1;
    out[offset + plane + i] = rgba[i * 4 + 1] / 127.5 - 1;
    out[offset + 2 * plane + i] = rgba[i * 4 + 2] / 127.5 - 1;
  }
  return out;
}

/** P(female) per face from the classifier logits [female, male] for each face. */
export function femaleProbabilities(logits) {
  const probs = [];
  for (let i = 0; i + 1 < logits.length; i += 2) {
    const m = Math.max(logits[i], logits[i + 1]);
    const f = Math.exp(logits[i] - m);
    probs.push(f / (f + Math.exp(logits[i + 1] - m)));
  }
  return probs;
}

/**
 * The parts of a picture the server's model looks at, as source rectangles: the whole picture, and for a long
 * banner (aspect above tileAspect) also up to 3 overlapping squares along it — the server's siglip_views.
 */
export function pictureViews(width, height, settings = SETTINGS) {
  const views = [{ x: 0, y: 0, w: width, h: height }];
  const long = Math.max(width, height);
  const short = Math.min(width, height);
  if (short > 0 && long / short > settings.tileAspect) {
    const n = Math.min(3, Math.ceil(long / short));
    const step = (long - short) / Math.max(n - 1, 1);
    for (let i = 0; i < n; i++) {
      const o = Math.round(i * step);
      views.push(width >= height ? { x: o, y: 0, w: short, h: height } : { x: 0, y: o, w: width, h: short });
    }
  }
  return views;
}

/**
 * The server's heads (models/heads.json): logistic regressions on the L2-normalised SigLIP2 embedding, weights
 * as base64 little-endian float32.
 */
export function parseHeads(doc) {
  const floats = (b64) => {
    const bytes = Uint8Array.from(atob(b64), (c) => c.charCodeAt(0));
    return new Float32Array(bytes.buffer, 0, bytes.length / 4);
  };
  const heads = {};
  for (const name of HEADS) {
    const w = floats(doc.heads[name].w);
    if (w.length !== doc.dim) {
      throw new Error(`heads: expected ${doc.dim} weights for ${name}, got ${w.length}`);
    }
    heads[name] = { w, b: Number(doc.heads[name].b) };
  }
  const t = doc.thresholds;
  for (const k of ["female_strict", "female_check", "female", "immodest"]) {
    if (!(typeof t[k] === "number" && t[k] > 0 && t[k] < 1)) {
      throw new Error(`heads: bad threshold ${k}`);
    }
  }
  return { version: doc.version, dim: doc.dim, heads, thresholds: t };
}

export const HEADS = ["female", "immodest", "nsfw"];

/** { female, immodest, nsfw } from the SigLIP2 embeddings (views x dim): the strictest view counts. */
export function pictureScores(embeddings, { dim, heads }) {
  const scores = {};
  for (const name of HEADS) {
    const { w, b } = heads[name];
    let best = 0;
    for (let v = 0; v * dim < embeddings.length; v++) {
      let dot = 0;
      let norm = 0;
      for (let i = 0; i < dim; i++) {
        const e = embeddings[v * dim + i];
        dot += e * w[i];
        norm += e * e;
      }
      const z = Math.min(30, Math.max(-30, dot / Math.sqrt(norm || 1) + b));
      best = Math.max(best, 1 / (1 + Math.exp(-z)));
    }
    scores[name] = best;
  }
  return scores;
}

/**
 * What the whole-picture scores say at a level: "blocked", "clean", "look" (the faces decide whether there is a
 * woman) or "paint" (modest dress at level 2: the women's faces are painted over).
 */
export function pictureOpinion({ female, immodest, nsfw }, thresholds, level = 1, settings = SETTINGS) {
  if (nsfw >= settings.nsfw) {
    return "blocked";
  }
  if (level >= 3 || female < thresholds.female_check) {
    return "clean";
  }
  if (level === 2) {
    return immodest >= thresholds.immodest ? "blocked" : "paint";
  }
  return female >= thresholds.female_strict ? "blocked" : "look";
}

/** In between and no face found (from behind, far away, a drawing): the whole-picture score decides, as on the server. */
export function withoutFaces(female, thresholds) {
  return female >= thresholds.female ? "blocked" : "clean";
}

/** What the small model's P(female) means for one face: "woman", "man", or "unsure" (ask the ViT). */
export function firstOpinion(p, settings = SETTINGS) {
  if (p >= settings.sureFemale) {
    return "woman";
  }
  return p <= settings.sureMale ? "man" : "unsure";
}
