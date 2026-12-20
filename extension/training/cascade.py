# Cascade on the COCO set: the small model decides when it is sure (p <= lo: man, p >= hi: woman); faces in
# between go to the ViT. Reports image-level results and the share of faces that needed the ViT.
# usage: cascade.py <eval dir> <small.onnx> <size> <vit.onnx>
import json, sys, numpy as np, cv2, onnxruntime as ort

E, small, size, vit = sys.argv[1], sys.argv[2], int(sys.argv[3]), sys.argv[4]
S = json.load(open(f"{E}/coco/set.json"))
so = ort.SessionOptions(); so.intra_op_num_threads = 4
det = cv2.FaceDetectorYN.create(f"{E}/models/yunet.onnx", "", (320, 320), 0.7, 0.3, 50)
ss = ort.InferenceSession(small, so, providers=["CPUExecutionProvider"])
vs = ort.InferenceSession(vit, so, providers=["CPUExecutionProvider"])


def sm(x):
    x = x - x.max(axis=-1, keepdims=True); e = np.exp(x); return (e / e.sum(axis=-1, keepdims=True))[:, 0]


def prep(c, n):
    c = cv2.resize(c, (n, n), interpolation=cv2.INTER_AREA if c.shape[0] > n else cv2.INTER_LINEAR)
    return (cv2.cvtColor(c, cv2.COLOR_BGR2RGB).astype(np.float32) / 127.5 - 1).transpose(2, 0, 1)


rows = []  # (label, [(p_small, p_vit), ...])
for lab, files in S.items():
    for fn in files:
        img = cv2.imread(f"{E}/coco/img/{fn}"); H, W = img.shape[:2]
        sc = min(1, 640 / W, 640 / H)
        sm_img = cv2.resize(img, (round(W * sc), round(H * sc))) if sc < 1 else img
        det.setInputSize((sm_img.shape[1], sm_img.shape[0])); _, faces = det.detect(sm_img)
        a, b = [], []
        for f in ([] if faces is None else faces)[:8]:
            x, y, w, h = f[:4]
            if min(w, h) < 16: continue
            side = max(w, h) * 1.5 / sc; cx, cy = (x + w / 2) / sc, (y + h / 2) / sc
            c = img[int(max(0, cy - side / 2)):int(min(H, cy + side / 2)), int(max(0, cx - side / 2)):int(min(W, cx + side / 2))]
            if c.size == 0: continue
            a.append(prep(c, size)); b.append(prep(c, 224))
        if a:
            ps = sm(ss.run(None, {"pixel_values": np.stack(a)})[0].astype(np.float32))
            pv = sm(vs.run(None, {"pixel_values": np.stack(b)})[0].astype(np.float32))
            rows.append((lab, list(zip(ps, pv))))
        else:
            rows.append((lab, []))
nfaces = sum(len(r) for _, r in rows)
for lo, hi in [(0.5, 0.5), (0.2, 0.8), (0.1, 0.9), (0.05, 0.95), (0.1, 0.7), (0.15, 0.85), (0.0, 1.01)]:
    hits = {"female": 0, "male": 0, "none": 0}; tot = {"female": 0, "male": 0, "none": 0}; vit_faces = 0
    for lab, faces in rows:
        tot[lab] += 1
        blocked = False
        for ps, pv in faces:
            if ps <= lo: continue
            if ps >= hi: blocked = True; continue
            vit_faces += 1
            if pv >= 0.5: blocked = True
        hits[lab] += blocked
    r = {k: 100 * hits[k] / tot[k] for k in tot}
    print(f"lo {lo:.2f} hi {hi:.2f}: female {r['female']:5.1f}%  male-false {r['male']:4.1f}%  none-false {r['none']:4.1f}%  "
          f"ViT on {100 * vit_faces / max(1, nfaces):4.1f}% of {nfaces} faces")
