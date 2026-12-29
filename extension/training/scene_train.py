# scene_train.py: the small whole-picture model of the extension ("is there a woman, immodest dress, nudity"), taught by
# the FilterPhone server's own model.
#
#   prepare <oi dir> <held-out faces.json> <out>      photos as 256x256 pixels + labels (held-out photos left out)
#   prepare-list <faces.json> <out>                   the same for the photos of a measurement list
#   teach <server model.onnx> <out>                   the server model's embedding of every prepared photo
#   train <heads.json> <start.safetensors> <out> [epochs] [lr]
#   export <model.pt> <out.onnx>                      8-bit ONNX (~9 MB) for the extension
#   score <model.onnx> <prepared> <out.npy>           person, female, immodest, nsfw per photo (for order.py)
#
# Start: TinyCLIP ViT-XS/16 (timm/vit_xsmall_patch16_clip_224.tinyclip_yfcc15m, MIT), 8M parameters: it already knows
# what is in a photo, which an ImageNet model does not. It learns the server model's probabilities, the labels people gave
# the photos, and (in a branch that is dropped afterwards) the server model's embedding.
import base64, json, os, sys, time
import numpy as np
import torch, torch.nn as nn, torch.nn.functional as F

NAMES = ("person", "female", "immodest", "nsfw")
SIZE = 224
MEAN, STD = (0.48145466, 0.4578275, 0.40821073), (0.26862954, 0.26130258, 0.27577711)


def picture(path):
    from PIL import Image
    try:
        im = Image.open(path); im.draft("RGB", (512, 512))
        return np.asarray(im.convert("RGB").resize((256, 256), Image.BILINEAR, reducing_gap=2.0))
    except OSError:
        return None                                                      # a few downloads are not a photo


def cache(paths, out):
    from multiprocessing import Pool
    X = np.lib.format.open_memmap(out + "_x.npy", "w+", np.uint8, (len(paths), 256, 256, 3)); ok = np.zeros(len(paths), bool)
    with Pool(3) as p:
        for i, a in enumerate(p.imap(picture, paths, 64)):
            if a is not None: X[i] = a; ok[i] = True
    X.flush(); np.save(out + "_ok.npy", ok)


def prepare(oi, held, out):
    val = {r["path"].split("/img/")[1][:-4] for r in json.load(open(held))}
    scene = json.load(open(f"{oi}/scene.json"))
    ids = sorted(k for k in scene if k not in val and os.path.exists(f"{oi}/img/{k}.jpg"))
    cache([f"{oi}/img/{k}.jpg" for k in ids], out)
    np.save(out + "_y.npy", np.array([scene[k][:2] for k in ids], np.int8))


def teach(model, out):
    import onnxruntime as ort
    s = ort.InferenceSession(model, providers=["CPUExecutionProvider"])
    X = np.load(out + "_x.npy", mmap_mode="r"); E = np.zeros((len(X), 768), np.float16)
    for i in range(0, len(X), 16):
        e = s.run(["pooler_output"], {"pixel_values": (X[i:i + 16].astype(np.float32) / 127.5 - 1).transpose(0, 3, 1, 2)})[0]
        E[i:i + 16] = e / np.linalg.norm(e, axis=1, keepdims=True)
    np.save(out + "_e.npy", E)


class Scene(nn.Module):
    """pixel_values (x / 127.5 - 1, NCHW, 224) -> logits of NAMES."""

    def __init__(self, start=None):
        super().__init__()
        import timm
        self.body = timm.create_model("vit_xsmall_patch16_clip_224.tinyclip_yfcc15m", pretrained=False, drop_path_rate=0.1 if start else 0)
        if start:
            from safetensors.torch import load_file
            self.body.load_state_dict(load_file(start))
        self.body.head = nn.Identity()
        self.head = nn.Linear(self.body.num_features, len(NAMES))
        self.like_server = nn.Linear(self.body.num_features, 768)      # only while training
        self.register_buffer("mean", torch.tensor(MEAN).view(1, 3, 1, 1)); self.register_buffer("std", torch.tensor(STD).view(1, 3, 1, 1))

    def features(self, x):
        return self.body(((x + 1) / 2 - self.mean) / self.std)

    def forward(self, x):
        return self.head(self.features(x))


def batch(X, idx, train, rng):
    x = torch.from_numpy(X[np.sort(idx)]).permute(0, 3, 1, 2).float()
    if not train:
        return F.interpolate(x, size=SIZE, mode="bilinear", antialias=True, align_corners=False) / 127.5 - 1
    out = []
    for p in x:                                                          # small shifts and zoom, colour, small pictures
        s = rng.uniform(0.82, 1.0); w, h = int(256 * s), int(256 * min(1.0, s * rng.uniform(0.92, 1.08)))
        l, t = rng.integers(0, 257 - w), rng.integers(0, 257 - h)
        p = p[None, :, t:t + h, l:l + w]
        if rng.random() < 0.35:
            k = int(rng.integers(64, 200)); p = F.interpolate(p, size=k, mode="bilinear", antialias=True, align_corners=False)
        p = F.interpolate(p, size=SIZE, mode="bilinear", antialias=True, align_corners=False)
        if rng.random() < 0.5:
            p = p.flip(3)
        if rng.random() < 0.5:
            p = (p * rng.uniform(0.75, 1.25) + rng.uniform(-20, 20)).clamp(0, 255)
        if rng.random() < 0.12:
            p = p.mean(1, keepdim=True).expand(-1, 3, -1, -1)
        out.append(p)
    return torch.cat(out) / 127.5 - 1


def server(heads, E):
    d = json.load(open(heads))["heads"]
    W = np.stack([np.frombuffer(base64.b64decode(d[n]["w"]), "<f4") for n in NAMES], 1)
    return torch.sigmoid(torch.from_numpy(E.astype(np.float32) @ W + np.array([float(d[n]["b"]) for n in NAMES], np.float32)))


def auc(s, y):
    r = np.empty(len(s)); r[np.argsort(s)] = np.arange(1, len(s) + 1); p = y.sum()
    return (r[y].sum() - p * (p + 1) / 2) / (p * (len(y) - p))


def train(heads, start, out, epochs=4, lr=4e-4, size=48):
    torch.manual_seed(0); rng = np.random.default_rng(0)
    X = np.load(out + "_x.npy", mmap_mode="r"); E = np.load(out + "_e.npy"); Y = torch.from_numpy(np.load(out + "_y.npy")).float()
    T = server(heads, E); order = rng.permutation(np.flatnonzero(np.load(out + "_ok.npy"))); val, tr = np.sort(order[:2000]), order[2000:]; np.save(out + "_val.npy", val)
    m = Scene(start); ema = Scene(); ema.load_state_dict(m.state_dict()); ema.eval()
    named = [(n, p) for n, p in m.named_parameters()]
    depth = lambda n: 12 if "head" in n or "like_server" in n or n.startswith("body.norm") else int(n.split("blocks.")[1].split(".")[0]) if "blocks." in n else -1
    last = max(depth(n) for n, _ in named if depth(n) < 12)
    groups = [{"params": [p], "lr": lr * (3 if depth(n) == 12 else 0.8 ** (last - depth(n))), "weight_decay": 0.05 if p.ndim > 1 else 0} for n, p in named]
    opt = torch.optim.AdamW(groups); steps = int(epochs * (len(tr) // size)); peak = [g["lr"] for g in groups]
    weight = torch.tensor([0.5, 2.0, 1.0, 1.0]); t0 = time.time(); step = 0; seen = []
    while step < steps:
        for i in np.array_split(rng.permutation(tr), len(tr) // size):
            if step >= steps: break
            i = np.sort(i); k = min(1, (step + 1) / 200) * 0.5 * (1 + np.cos(np.pi * step / steps))
            for g, p in zip(opt.param_groups, peak): g["lr"] = p * max(k, 0.01)
            m.train()
            with torch.autocast("cpu", torch.bfloat16): f = m.features(batch(X, i, True, rng))
            f = f.float(); z = m.head(f)
            loss = (F.binary_cross_entropy_with_logits(z, T[i], reduction="none") * weight).mean()
            labels = torch.stack([Y[i, 1], Y[i, 0]], 1)
            loss = loss + 0.25 * F.binary_cross_entropy_with_logits(z[:, :2], labels)
            loss = loss + 1.0 * (1 - F.cosine_similarity(m.like_server(f), torch.from_numpy(E[i].astype(np.float32)))).mean()
            opt.zero_grad(); loss.backward(); nn.utils.clip_grad_norm_(m.parameters(), 1.0); opt.step(); step += 1; seen.append(loss.item())
            with torch.no_grad():
                d = min(0.998, step / (step + 10))
                for a, b in zip(ema.state_dict().values(), m.state_dict().values()): a.mul_(d).add_(b, alpha=1 - d) if a.is_floating_point() else a.copy_(b)
            if step % 50 == 0 or step == steps:
                line = f"{step}/{steps} loss {np.mean(seen[-50:]):.4f} {time.time() - t0:.0f}s"
                if step % 350 == 0 or step == steps:
                    with torch.no_grad(): s = torch.cat([ema(batch(X, j, False, rng)) for j in np.array_split(val, 40)]).numpy()
                    y = Y[val, 0].numpy() > 0; tt = T[val, 1].numpy()
                    line += f"  woman: AUC {auc(s[:, 1], y):.4f} (server {auc(tt, y):.4f}), against the server's answer {auc(s[:, 1], tt > 0.4446):.4f}"
                    torch.save(ema.state_dict(), out + "_scene.pt")
                print(line, flush=True)


def export(weights, out):
    from onnxruntime.quantization import QuantType, quant_pre_process, quantize_dynamic
    m = Scene(); m.load_state_dict(torch.load(weights)); m.eval(); full = out + ".full"
    torch.onnx.export(m, (torch.zeros(1, 3, SIZE, SIZE),), full, input_names=["pixel_values"], output_names=["logits"], opset_version=17,
                      dynamic_axes={"pixel_values": {0: "n"}, "logits": {0: "n"}}, dynamo=False)
    quant_pre_process(full, full, skip_symbolic_shape=True)
    quantize_dynamic(full, out, weight_type=QuantType.QInt8, op_types_to_quantize=["MatMul", "Gemm"], per_channel=True)
    os.remove(full); print(out, os.path.getsize(out))


def score(model, name, out):
    import onnxruntime as ort
    s = ort.InferenceSession(model, providers=["CPUExecutionProvider"]); X = np.load(name + "_x.npy", mmap_mode="r")
    z = [s.run(None, {"pixel_values": batch(X, np.arange(i, min(i + 16, len(X))), False, None).numpy()})[0] for i in range(0, len(X), 16)]
    np.save(out, 1 / (1 + np.exp(-np.concatenate(z))))


if __name__ == "__main__":
    kind, a = sys.argv[1], sys.argv[2:]
    if kind == "prepare": prepare(*a)
    elif kind == "prepare-list": cache([r["path"] for r in json.load(open(a[0]))], a[1])
    elif kind == "teach": teach(*a)
    elif kind == "train": train(a[0], a[1], a[2], *(float(v) for v in a[3:5]))
    elif kind == "export": export(*a)
    elif kind == "score": score(*a)
    else: sys.exit("usage: see the top of this file")
