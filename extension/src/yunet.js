// YuNet face detector (OpenCV Zoo, face_detection_yunet_2023mar.onnx, MIT).
// The model takes a fixed 1x3x640x640 BGR input with raw 0..255 values (no mean, no scale); images are
// letterboxed into it. The decoding follows OpenCV's FaceDetectorYN (modules/objdetect/src/face_detect.cpp).

export const INPUT = 640;
export const STRIDES = [8, 16, 32];

/** NCHW float32 BGR input (raw 0..255) from the RGBA pixels of a size x size canvas. */
export function toYunetInput(rgba, size = INPUT) {
  const plane = size * size;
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
export function decode(outputs, { threshold = 0.7, nms = 0.3, topK = 50, size = INPUT } = {}) {
  const faces = [];
  for (const stride of STRIDES) {
    const cols = size / stride;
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
