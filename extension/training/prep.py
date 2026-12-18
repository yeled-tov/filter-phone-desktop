# Builds the training crops exactly the way the extension crops faces: YuNet on the image, then a square of
# 1.5 x the face's longer side around its centre, clipped to the image (decide.js faceCrop, margin 0.25).
# Input: FairFace "1.25 padding" parquets (the labelled face in the middle with plenty of context).
# Output: <out>.pkl = {"jpeg": [bytes], "female": [0/1], "race": [int], "age": [int]} with crops at 192 px.
import sys, glob, io, pickle, numpy as np, cv2, pyarrow.parquet as pq
from multiprocessing import Pool
from PIL import Image

YUNET = None
STORE = 192


def init(yunet_path):
    global YUNET
    cv2.setNumThreads(1)
    YUNET = cv2.FaceDetectorYN.create(yunet_path, "", (320, 320), 0.5, 0.3, 50)


def crop(args):
    data, gender, race, age = args
    img = cv2.cvtColor(np.array(Image.open(io.BytesIO(data)).convert("RGB")), cv2.COLOR_RGB2BGR)
    H, W = img.shape[:2]
    sc = min(1, 640 / W, 640 / H)  # the extension's 640 letterbox (never enlarges)
    small = cv2.resize(img, (round(W * sc), round(H * sc)), interpolation=cv2.INTER_AREA) if sc < 1 else img
    YUNET.setInputSize((small.shape[1], small.shape[0]))
    _, faces = YUNET.detect(small)
    if faces is None:
        return None
    # The labelled face is the one in the middle of the picture.
    best, best_d = None, 1e9
    for f in faces:
        x, y, w, h = (v / sc for v in f[:4])
        d = abs(x + w / 2 - W / 2) / W + abs(y + h / 2 - H / 2) / H
        if d < 0.12 and d < best_d and min(w, h) * sc >= 16:
            best, best_d = (x, y, w, h), d
    if best is None:
        return None
    x, y, w, h = best
    side = max(w, h) * 1.5
    cx, cy = x + w / 2, y + h / 2
    x0, y0 = max(0, int(cx - side / 2)), max(0, int(cy - side / 2))
    x1, y1 = min(W, int(cx + side / 2)), min(H, int(cy + side / 2))
    c = img[y0:y1, x0:x1]
    if c.size == 0:
        return None
    c = cv2.resize(c, (STORE, STORE), interpolation=cv2.INTER_AREA if c.shape[0] > STORE else cv2.INTER_LINEAR)
    ok, enc = cv2.imencode(".jpg", c, [cv2.IMWRITE_JPEG_QUALITY, 95])
    return enc.tobytes(), int(gender == 1), int(race), int(age), int(max(w, h))  # FairFace gender: 0 Male, 1 Female


def main(yunet_path, out, *parquets):
    rows = []
    for p in parquets:
        t = pq.read_table(p, columns=["image", "gender", "race", "age"]).to_pydict()
        rows += [(im["bytes"], g, r, a) for im, g, r, a in zip(t["image"], t["gender"], t["race"], t["age"])]
    print(len(rows), "images", flush=True)
    res = {"jpeg": [], "female": [], "race": [], "age": [], "face": []}
    miss = 0
    with Pool(4, init, (yunet_path,)) as pool:
        for i, r in enumerate(pool.imap(crop, rows, chunksize=64)):
            if r is None:
                miss += 1
            else:
                for k, v in zip(res, r):
                    res[k].append(v)
            if i % 10000 == 0:
                print(i, "done, missed", miss, flush=True)
    print("kept", len(res["jpeg"]), "missed", miss, "female share %.3f" % np.mean(res["female"]),
          "median face px", np.median(res["face"]), flush=True)
    pickle.dump(res, open(out, "wb"))


if __name__ == "__main__":
    main(*sys.argv[1:])
