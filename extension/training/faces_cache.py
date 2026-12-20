# faces_cache.py <yunet.onnx> <small.onnx> <vit.onnx> <out.json> <label:path> ...
# For every picture: the faces YuNet finds (the extension's pipeline: 640 letterbox, score >= 0.7, side >= 16,
# at most 8, crop 1.5 x the face) and for each face P(female) by the small model and by the ViT. Cached, so
# the decision rules can be tuned without re-running the models (server_order.py).
import json, sys, numpy as np, cv2, onnxruntime as ort

yunet, small, vit, out = sys.argv[1:5]
items = [a.split(":", 1) for a in sys.argv[5:]]
so = ort.SessionOptions(); so.intra_op_num_threads = int(__import__("os").environ.get("THREADS", "1"))
det = cv2.FaceDetectorYN.create(yunet, "", (320, 320), 0.7, 0.3, 50)
ss = ort.InferenceSession(small, so, providers=["CPUExecutionProvider"])
vs = ort.InferenceSession(vit, so, providers=["CPUExecutionProvider"])


def probs(sess, crops, n):
    x = np.stack([(cv2.cvtColor(cv2.resize(c, (n, n), interpolation=cv2.INTER_AREA if c.shape[0] > n else cv2.INTER_LINEAR),
                                cv2.COLOR_BGR2RGB).astype(np.float32) / 127.5 - 1).transpose(2, 0, 1) for c in crops])
    o = sess.run(None, {"pixel_values": x})[0].astype(np.float32)
    o = np.exp(o - o.max(1, keepdims=True))
    return (o[:, 0] / o.sum(1)).tolist()


res = []
for n, (label, path) in enumerate(items):
    img = cv2.imread(path)
    if img is None:
        continue
    H, W = img.shape[:2]
    sc = min(1, 640 / W, 640 / H)
    small_img = cv2.resize(img, (round(W * sc), round(H * sc)), interpolation=cv2.INTER_AREA) if sc < 1 else img
    det.setInputSize((small_img.shape[1], small_img.shape[0]))
    _, faces = det.detect(small_img)
    crops = []
    for f in ([] if faces is None else faces)[:8]:
        x, y, w, h = f[:4]
        if min(w, h) < 16:
            continue
        side = max(w, h) * 1.5 / sc; cx, cy = (x + w / 2) / sc, (y + h / 2) / sc
        c = img[int(max(0, cy - side / 2)):int(min(H, cy + side / 2)), int(max(0, cx - side / 2)):int(min(W, cx + side / 2))]
        if c.size:
            crops.append(c)
    res.append({"label": label, "path": path, "small": probs(ss, crops, 160) if crops else [],
                "vit": probs(vs, crops, 224) if crops else []})
    if n % 500 == 0:
        print(n, flush=True)
json.dump(res, open(out, "w"))
print("done", len(res))
