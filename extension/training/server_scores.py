# server_scores.py <vision_model.onnx> <heads.json> <out.npy> <image paths ...>
# The FilterPhone server's scores (SigLIP2 base/32 @256 + the server's linear heads: person, female, immodest,
# nsfw) for each picture, preprocessed as the server does (stretch to 256 x 256, [-1, 1]; banners also in up to
# 3 squares, the strictest view counts). heads.json: server/filterphone/engine/heads.json in the backend.
# The vision model: the server's full-precision vision_model.onnx or the extension's 4-bit vision_model_q4.onnx
# (onnx-community/siglip2-base-patch32-256-ONNX, the revision pinned in ../build.mjs).
import base64, json, os, sys, numpy as np, onnxruntime as ort
from PIL import Image

model, heads, out = sys.argv[1:4]
paths = sys.argv[4:]
so = ort.SessionOptions(); so.intra_op_num_threads = int(os.environ.get("THREADS", "4"))
sess = ort.InferenceSession(model, so, providers=["CPUExecutionProvider"])
doc = json.load(open(heads))
NAMES = ("person", "female", "immodest", "nsfw")
W = np.stack([np.frombuffer(base64.b64decode(doc["heads"][n]["w"]), dtype="<f4") for n in NAMES], 1)
b = np.array([float(doc["heads"][n]["b"]) for n in NAMES], np.float32)


def views(im):
    out = [im]
    w, h = im.size
    long, short = max(w, h), min(w, h)
    if short > 0 and long / short > 2.0:
        n = min(3, int(np.ceil(long / short)))
        step = (long - short) / max(n - 1, 1)
        for i in range(n):
            o = int(round(i * step))
            out.append(im.crop((o, 0, o + short, h) if w >= h else (0, o, w, o + short)))
    return [(np.asarray(v.resize((256, 256), Image.BILINEAR), dtype=np.float32) / 127.5 - 1).transpose(2, 0, 1) for v in out]


S = np.zeros((len(paths), 4), np.float32)
for i, p in enumerate(paths):
    im = Image.open(p).convert("RGB")
    im.thumbnail((1024, 1024), Image.BILINEAR)
    e = sess.run(["pooler_output"], {"pixel_values": np.stack(views(im))})[0]
    e = e / np.linalg.norm(e, axis=1, keepdims=True)
    S[i] = (1 / (1 + np.exp(-np.clip(e @ W + b, -30, 30)))).max(0)
    if i % 500 == 0:
        print(i, flush=True)
np.save(out, S)
print("done", S.shape)
