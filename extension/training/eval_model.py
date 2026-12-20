# COCO image-level evaluation of a gender classifier with the extension's pipeline:
# 640 letterbox (never enlarge) -> YuNet >= 0.7, faces >= 16 px -> 1.5x square crop from the original image ->
# resize to S -> (x/127.5 - 1) -> P(female) = softmax(logits)[0]; an image is "blocked" if any face >= threshold.
# usage: eval_model.py <eval dir> <model.onnx> <size> [threshold ...]
import json, sys, time, numpy as np, cv2, onnxruntime as ort

E, model, size = sys.argv[1], sys.argv[2], int(sys.argv[3])
ths = [float(t) for t in sys.argv[4:]] or [0.5]
S = json.load(open(f"{E}/coco/set.json"))
so = ort.SessionOptions(); so.intra_op_num_threads = 4
det = cv2.FaceDetectorYN.create(f"{E}/models/yunet.onnx", "", (320, 320), 0.7, 0.3, 50)
sess = ort.InferenceSession(model, so, providers=["CPUExecutionProvider"])
name = sess.get_inputs()[0].name


def sm(x):
    x = x - x.max(axis=-1, keepdims=True); e = np.exp(x); return e / e.sum(axis=-1, keepdims=True)


res, times = {}, []
for lab, files in S.items():
    for fn in files:
        img = cv2.imread(f"{E}/coco/img/{fn}")
        H, W = img.shape[:2]
        sc = min(1, 640 / W, 640 / H)
        small = cv2.resize(img, (round(W * sc), round(H * sc))) if sc < 1 else img
        det.setInputSize((small.shape[1], small.shape[0])); _, faces = det.detect(small)
        cs = []
        for f in ([] if faces is None else faces)[:8]:
            x, y, w, h = f[:4]
            if min(w, h) < 16: continue
            side = max(w, h) * 1.5 / sc; cx, cy = (x + w / 2) / sc, (y + h / 2) / sc
            c = img[int(max(0, cy - side / 2)):int(min(H, cy + side / 2)), int(max(0, cx - side / 2)):int(min(W, cx + side / 2))]
            if c.size == 0: continue
            c = cv2.resize(c, (size, size), interpolation=cv2.INTER_AREA if c.shape[0] > size else cv2.INTER_LINEAR)
            cs.append((cv2.cvtColor(c, cv2.COLOR_BGR2RGB).astype(np.float32) / 127.5 - 1).transpose(2, 0, 1))
        p = 0.0
        if cs:
            t = time.perf_counter(); out = sess.run(None, {name: np.stack(cs)})[0]; times.append((time.perf_counter() - t) / len(cs))
            p = float(sm(out.astype(np.float32))[:, 0].max())
        res.setdefault(lab, []).append(p)
for th in ths:
    r = {lab: 100 * sum(1 for p in v if p >= th) / len(v) for lab, v in res.items()}
    print(f"{model.split('/')[-1]:28s} th {th:.2f}  {1000 * np.median(times):5.1f} ms/face  female {r['female']:5.1f}%  "
          f"male-false {r['male']:4.1f}%  none-false {r['none']:4.1f}%")
