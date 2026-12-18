# Face crops from Open Images (CC BY 2.0 images, CC BY 4.0 boxes) — real-world photos, the kind the extension
# sees. Faces are found with YuNet exactly as in the extension and cut with the same crop (decide.js faceCrop).
# A face gets a label from the human-drawn Woman/Girl (female) or Man/Boy (male) box around it, when every
# such box containing its centre agrees; other faces get -1 (no label: only the teacher's answer is used).
# usage: prep_oi.py <yunet.onnx> <boxes.json> <image root> <out.pkl>
import sys, json, pickle, numpy as np, cv2
from multiprocessing import Pool

STORE = 192
YUNET = None


def init(path):
    global YUNET
    cv2.setNumThreads(1)
    YUNET = cv2.FaceDetectorYN.create(path, "", (320, 320), 0.6, 0.3, 50)


def faces_of(job):
    root, key, boxes = job
    img = cv2.imread(f"{root}/{key}.jpg")
    if img is None:
        return []
    H, W = img.shape[:2]
    sc = min(1, 640 / W, 640 / H)
    small = cv2.resize(img, (round(W * sc), round(H * sc)), interpolation=cv2.INTER_AREA) if sc < 1 else img
    YUNET.setInputSize((small.shape[1], small.shape[0]))
    _, faces = YUNET.detect(small)
    out = []
    for f in ([] if faces is None else faces)[:8]:
        if min(f[2], f[3]) < 16:
            continue
        x, y, w, h = (v / sc for v in f[:4])
        cx, cy = x + w / 2, y + h / 2
        labels = {g for g, x0, y0, x1, y1, _ in boxes if x0 * W <= cx <= x1 * W and y0 * H <= cy <= y1 * H}
        label = labels.pop() if len(labels) == 1 else -1
        side = max(w, h) * 1.5
        a0, b0 = max(0, int(cx - side / 2)), max(0, int(cy - side / 2))
        a1, b1 = min(W, int(cx + side / 2)), min(H, int(cy + side / 2))
        c = img[b0:b1, a0:a1]
        if c.size == 0:
            continue
        c = cv2.resize(c, (STORE, STORE), interpolation=cv2.INTER_AREA if c.shape[0] > STORE else cv2.INTER_LINEAR)
        out.append((cv2.imencode(".jpg", c, [cv2.IMWRITE_JPEG_QUALITY, 95])[1].tobytes(), label, int(max(w, h) * sc), key))
    return out


def main(yunet, boxes_json, root, out):
    boxes = json.load(open(boxes_json))
    jobs = [(root, k, b) for k, b in sorted(boxes.items())]
    res = {"jpeg": [], "female": [], "face": [], "image": []}
    with Pool(int(__import__("os").environ.get("PROCS", "4")), init, (yunet,)) as pool:
        for i, faces in enumerate(pool.imap(faces_of, jobs, chunksize=32)):
            for r in faces:
                for k, v in zip(res, r):
                    res[k].append(v)
            if i % 4000 == 0:
                print(i, "images,", len(res["jpeg"]), "faces", flush=True)
    lab = np.array(res["female"])
    print("faces", len(lab), "female", int((lab == 1).sum()), "male", int((lab == 0).sum()), "unlabelled", int((lab < 0).sum()),
          "median face px (letterbox)", np.median(res["face"]), flush=True)
    pickle.dump(res, open(out, "wb"))


if __name__ == "__main__":
    main(*sys.argv[1:])
