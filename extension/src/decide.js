// The on-device decision: which faces count, how each face is cropped for the gender classifier, and the
// image verdict. Thresholds were chosen on 360 COCO val2017 images (120 with a woman, 120 with a man,
// 120 without people): YuNet >= 0.7 + the ViT gender classifier at 0.5 flagged 81% of the images with a
// woman, 4% of the images with only men and 1% of the images without people.

export const SETTINGS = Object.freeze({
  faceThreshold: 0.7, // YuNet score
  minFace: 16, // px, smallest face side counted (in the 640 letterbox)
  femaleThreshold: 0.5, // classifier probability
  margin: 0.25, // crop margin around the face, per side, as a share of its size
  minImage: 64, // px: images smaller than this on their longest side are icons, not photos
  classifierSize: 224,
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
 * image (the classifier then resizes it to 224 x 224). Returns null for an empty crop.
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

/** NCHW float32 input for the ViT classifier from the RGBA pixels of a size x size canvas: (x/255 - 0.5) / 0.5. */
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

/** "blocked" when any counted face is classified as a woman, otherwise "clean". */
export function verdict(probabilities, settings = SETTINGS) {
  return probabilities.some((p) => p >= settings.femaleThreshold) ? "blocked" : "clean";
}
