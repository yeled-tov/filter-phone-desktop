// YuNet face detector (OpenCV Zoo, face_detection_yunet_2023mar.onnx, MIT), with its input made any-size
// (training/yunet_dynamic.py; the weights are unchanged). Input: BGR, raw 0..255 values (no mean, no scale),
// width and height multiples of 32. As OpenCV's FaceDetectorYN does, the image goes top-left into the
// smallest such input that holds it, so a small picture costs a fraction of the full 640 x 640.
// The decoding follows FaceDetectorYN (modules/objdetect/src/face_detect.cpp).

export const INPUT = 640; // the largest input: bigger images are scaled down to fit (decide.js letterbox)
export const STRIDES = [8, 16, 32];

/** The detector input size for an image placed at width x height: rounded up to multiples of 32. */
export function inputSize(width, height) {
  const up = (v) => Math.max(32, Math.ceil(v / 32) * 32);
  return { width: up(width), height: up(height) };
}

/** NCHW float32 BGR input (raw 0..255) from the RGBA pixels of a width x height canvas region. */
export function toYunetInput(rgba, width = INPUT, height = width) {
  const plane = width * height;
  const out = new Float32Array(3 * plane);
  for (let i = 0; i < plane; i++) {
    out[i] = rgba[i * 4 + 2];
    out[plane + i] = rgba[i * 4 + 1];
    out[2 * plane + i] = rgba[i * 4];
  }
  return out;
}

/**
 * Faces from the raw outputs ({cls_8, obj_8, bbox_8, ...} as flat Float32Arrays), in input coordinates:
 * [{x, y, w, h, score}], best first, after non-maximum suppression.
 */
export function decode(outputs, { threshold = 0.7, nms = 0.3, topK = 50, width = INPUT } = {}) {
  const faces = [];
  for (const stride of STRIDES) {
    const cols = width / stride;
    const cls = outputs[`cls_${stride}`];
    const obj = outputs[`obj_${stride}`];
    const box = outputs[`bbox_${stride}`];
    for (let idx = 0; idx < cls.length; idx++) {
      const score = Math.sqrt(clamp01(cls[idx]) * clamp01(obj[idx]));
      if (score < threshold) {
        continue;
      }
      const row = Math.floor(idx / cols);
      const col = idx % cols;
      const cx = (col + box[idx * 4]) * stride;
      const cy = (row + box[idx * 4 + 1]) * stride;
      const w = Math.exp(box[idx * 4 + 2]) * stride;
      const h = Math.exp(box[idx * 4 + 3]) * stride;
      faces.push({ x: cx - w / 2, y: cy - h / 2, w, h, score });
    }
  }
  return nonMaxSuppression(faces, nms, topK);
}

export function iou(a, b) {
  const x1 = Math.max(a.x, b.x);
  const y1 = Math.max(a.y, b.y);
  const x2 = Math.min(a.x + a.w, b.x + b.w);
  const y2 = Math.min(a.y + a.h, b.y + b.h);
  const inter = Math.max(0, x2 - x1) * Math.max(0, y2 - y1);
  const union = a.w * a.h + b.w * b.h - inter;
  return union > 0 ? inter / union : 0;
}

/** Greedy NMS, highest score first (as OpenCV's NMSBoxes). */
export function nonMaxSuppression(boxes, threshold, topK) {
  const sorted = [...boxes].sort((p, q) => q.score - p.score);
  const kept = [];
  for (const b of sorted) {
    if (kept.every((k) => iou(k, b) <= threshold)) {
      kept.push(b);
      if (kept.length >= topK) {
        break;
      }
    }
  }
  return kept;
}

function clamp01(v) {
  return v < 0 ? 0 : v > 1 ? 1 : v;
}
