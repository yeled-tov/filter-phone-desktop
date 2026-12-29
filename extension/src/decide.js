// The decision on this computer, used when the FilterPhone server did not answer for a picture (needs a sign-in,
// blob:, data:, the server is busy or unreachable) and for video frames. The same order as the server's, with small
// models (training/README.md has the measurements):
//
// 1. Too small to show anyone (shorter side under 24 px, as on the server): an icon, clean.
// 2. The whole picture, by our small model, taught by the server's (scene.onnx). Nudity: blocked at every level. A
//    woman: level 1 blocks, level 2 blocks immodest dress and paints the face otherwise, level 3 shows.
// 3. In between the faces decide: YuNet finds them, our small gender model says whose they are. No face found: the
//    whole-picture score decides, as on the server.

export const SETTINGS = Object.freeze({
  pictureSize: 224, // the whole-picture model's input (the picture stretched to a square)
  tileAspect: 2, // a picture longer than this (a banner) is also checked in up to 3 square parts, as on the server
  femaleStrict: 0.8, // P(a woman in the picture) at or above this: a woman, final
  femaleCheck: 0.17, // below this: no woman, final; in between the faces decide
  female: 0.45, // in between and no face found
  // For these two the small model is less sure than the server's, so on this computer they block earlier than there.
  immodest: 0.25, // P(immodest dress) at or above this: blocked at level 2
  nsfw: 0.15, // P(nudity) at or above this: blocked at every level
  faceThreshold: 0.7, // YuNet score
  minFace: 16, // px, smallest face side counted (in the 640 letterbox)
  femaleFace: 0.5, // P(female) of a face at or above this: a woman
  sureFemale: 0.8, // the same for a video frame (one wrong frame blurs the whole video)
  sureNsfw: 0.3, // and nudity in a video frame
  margin: 0.25, // crop margin around the face, per side, as a share of its size
  minSide: 24, // px: pictures whose shorter side is smaller are icons, not checked (the server's MIN_SIDE)
  classifierSize: 160, // the gender model's input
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
 * The parts of a picture the whole-picture model looks at, as source rectangles: the whole picture, and for a long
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

/** What the whole-picture model gives per view, in its order. */
const OUTPUTS = ["person", "female", "immodest", "nsfw"];

/** { person, female, immodest, nsfw } from the logits (views x 4): the strictest view counts. */
export function pictureScores(logits) {
  const scores = {};
  OUTPUTS.forEach((name, k) => {
    let best = -Infinity;
    for (let i = k; i < logits.length; i += OUTPUTS.length) {
      best = Math.max(best, logits[i]);
    }
    scores[name] = 1 / (1 + Math.exp(-best));
  });
  return scores;
}

/**
 * What the whole-picture scores say at a level: "blocked", "clean", "look" (the faces decide whether there is a
 * woman) or "paint" (modest dress at level 2: the women's faces are painted over).
 */
export function pictureOpinion({ female, immodest, nsfw }, level = 1, settings = SETTINGS) {
  if (nsfw >= settings.nsfw) {
    return "blocked";
  }
  if (level >= 3 || female < settings.femaleCheck) {
    return "clean";
  }
  if (level === 2) {
    return immodest >= settings.immodest ? "blocked" : "paint";
  }
  return female >= settings.femaleStrict ? "blocked" : "look";
}

/** In between and no face found (from behind, far away, a drawing): the whole-picture score decides, as on the server. */
export function withoutFaces(female, settings = SETTINGS) {
  return female >= settings.female ? "blocked" : "clean";
}

export function isWoman(p, settings = SETTINGS) {
  return p >= settings.femaleFace;
}
