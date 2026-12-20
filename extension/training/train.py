# Fine-tunes a small ImageNet CNN (timm MobileNetV4-Conv-Small) as the extension's gender classifier.
# Input contract (same as before, so decide.js toClassifierInput stays): RGB, NCHW, (x / 127.5 - 1), size S.
# Output: logits [female, male] (so decide.js femaleProbabilities stays).
#
# Training data: crops made by prep.py (FairFace) and prep_oi.py (Open Images), each optionally with a
# teacher file (teacher.py: the big ViT's P(female) per crop). A crop with a human label learns from the label
# and the teacher (half each); a crop without a label (Open Images faces outside any Man/Woman box) learns
# from the teacher alone.
#
# usage: train.py --train fairface.pkl:fairface_teacher.npy --train oi.pkl:oi_teacher.npy --val val.pkl
#                 [--size 160] [--epochs 6] [--init checkpoint.pt] [--out name]
import argparse, io, math, time, pickle, random, numpy as np, torch, timm
import torch.nn as nn, torch.nn.functional as F
from PIL import Image
from torch.utils.data import ConcatDataset, DataLoader, Dataset
import torchvision.transforms as T

torch.set_num_threads(4)
ARCH = "mobilenetv4_conv_small.e2400_r224_in1k"
BATCH = 96
SIZE = 160


class Net(nn.Module):
    """The backbone with ImageNet normalisation folded in: takes (x/127.5 - 1), returns [female, male]."""

    def __init__(self, pretrained=True):
        super().__init__()
        self.body = timm.create_model(ARCH, pretrained=pretrained, num_classes=2, drop_rate=0.2)
        cfg = self.body.pretrained_cfg
        mean = torch.tensor(cfg["mean"]).view(1, 3, 1, 1)
        std = torch.tensor(cfg["std"]).view(1, 3, 1, 1)
        # (x+1)/2 then (v-mean)/std  ==  x * a + b
        self.register_buffer("a", 0.5 / std)
        self.register_buffer("b", (0.5 - mean) / std)

    def forward(self, x):
        return self.body(x * self.a + self.b)


class LowRes:
    """Most faces on web pages are small: shrink to 18..S px and back, like a small face being upscaled."""

    def __init__(self, p):
        self.p = p

    def __call__(self, im):
        if random.random() < self.p:
            s = int(math.exp(random.uniform(math.log(18), math.log(SIZE))))
            im = im.resize((s, s), Image.BILINEAR).resize((SIZE, SIZE), Image.BILINEAR)
        return im


class Jpeg:
    def __init__(self, p):
        self.p = p

    def __call__(self, im):
        if random.random() < self.p:
            b = io.BytesIO()
            im.save(b, "JPEG", quality=random.randint(30, 90))
            im = Image.open(io.BytesIO(b.getvalue())).convert("RGB")
        return im


def to_input(im):
    a = torch.from_numpy(np.asarray(im, dtype=np.float32)).permute(2, 0, 1)
    return a / 127.5 - 1


class Faces(Dataset):
    """Items: (input, label 0 female / 1 male / -1 none, teacher P(female) or -1)."""

    def __init__(self, d, train, teacher=None, keep=None):
        idx = range(len(d["jpeg"])) if keep is None else keep
        self.jpeg = [d["jpeg"][i] for i in idx]
        self.y = [(-1 if d["female"][i] < 0 else 0 if d["female"][i] else 1) for i in idx]
        self.t = [float(teacher[i]) for i in idx] if teacher is not None else [-1.0] * len(self.jpeg)
        if train:
            self.tf = T.Compose([
                # The stored crop has the extension's framing; jitter it a little (detector box noise).
                T.RandomResizedCrop(SIZE, scale=(0.75, 1.0), ratio=(0.85, 1.18)),
                T.RandomHorizontalFlip(),
                T.RandomApply([T.RandomRotation(12)], p=0.3),
                T.ColorJitter(0.35, 0.35, 0.3, 0.04),
                T.RandomGrayscale(0.06),
                LowRes(0.45),
                Jpeg(0.25),
            ])
        else:
            self.tf = T.Resize((SIZE, SIZE))

    def __len__(self):
        return len(self.jpeg)

    def __getitem__(self, i):
        im = Image.open(io.BytesIO(self.jpeg[i])).convert("RGB")
        return to_input(self.tf(im)), self.y[i], self.t[i]


def evaluate(model, loader):
    model.eval()
    correct = n = fem_hit = fem = male_fp = male = 0
    with torch.no_grad():
        for x, y, _ in loader:
            keep = y >= 0
            x, y = x[keep], y[keep]
            if len(y) == 0:
                continue
            pred_f = F.softmax(model(x), 1)[:, 0] >= 0.5
            correct += (pred_f == (y == 0)).sum().item()
            n += len(y)
            fem += (y == 0).sum().item()
            fem_hit += (pred_f & (y == 0)).sum().item()
            male += (y == 1).sum().item()
            male_fp += (pred_f & (y == 1)).sum().item()
    model.train()
    return correct / n, fem_hit / fem, male_fp / male


def loss_fn(logits, y, t):
    """Label (smoothed) where there is one, teacher where there is one; half each when both."""
    has_y, has_t = y >= 0, t >= 0
    total = torch.zeros((), dtype=logits.dtype)
    if has_y.any():
        ce = F.cross_entropy(logits[has_y], y[has_y], label_smoothing=0.1, reduction="none")
        total = total + (ce * torch.where(has_t[has_y], 0.5, 1.0)).sum()
    if has_t.any():
        soft = torch.stack([t[has_t], 1 - t[has_t]], 1).float()
        kd = F.cross_entropy(logits[has_t], soft, reduction="none")
        total = total + (kd * torch.where(has_y[has_t], 0.5, 1.0)).sum()
    return total / len(y)


def main():
    global SIZE
    ap = argparse.ArgumentParser()
    ap.add_argument("--train", action="append", required=True, help="crops.pkl[:teacher.npy]")
    ap.add_argument("--val", action="append", required=True, help="crops.pkl with labels")
    ap.add_argument("--size", type=int, default=160)
    ap.add_argument("--epochs", type=int, default=6)
    ap.add_argument("--init")
    ap.add_argument("--lr", type=float, help="peak learning rate (default 1.5e-3 from ImageNet, 1e-4 from --init)")
    ap.add_argument("--out", default="gender_mnv4s")
    a = ap.parse_args()
    SIZE = a.size
    parts = []
    for spec in a.train:
        pkl, _, npy = spec.partition(":")
        d = pickle.load(open(pkl, "rb"))
        teacher = np.load(npy) if npy else None
        keep = [i for i in range(len(d["jpeg"])) if d["female"][i] >= 0 or teacher is not None]
        parts.append(Faces(d, True, teacher, keep))
        print(f"train part {pkl}: {len(keep)} crops, teacher {bool(npy)}", flush=True)
    tr = ConcatDataset(parts)
    vals = [(v, DataLoader(Faces(pickle.load(open(v, "rb")), False), 256, num_workers=2)) for v in a.val]
    tl = DataLoader(tr, BATCH, shuffle=True, num_workers=2, drop_last=True, persistent_workers=True)
    model = Net(pretrained=a.init is None)
    if a.init:
        model.load_state_dict(torch.load(a.init, map_location="cpu"))
    model = model.to(memory_format=torch.channels_last)
    ema = timm.utils.ModelEmaV3(model, decay=0.999)
    opt = torch.optim.AdamW(model.parameters(), lr=a.lr or (1e-4 if a.init else 1.5e-3), weight_decay=0.03)
    total, warm = a.epochs * len(tl), (300 if a.init else 400)
    sched = torch.optim.lr_scheduler.LambdaLR(
        opt, lambda s: min(1, (s + 1) / warm) * 0.5 * (1 + math.cos(math.pi * min(1, s / total))))
    print(f"train {len(tr)}  size {SIZE}  epochs {a.epochs}  steps {total}", flush=True)
    step, t0 = 0, time.time()
    for ep in range(a.epochs):
        run = 0.0
        for i, (x, y, t) in enumerate(tl):
            loss = loss_fn(model(x.to(memory_format=torch.channels_last)), y, t)
            opt.zero_grad(set_to_none=True)
            loss.backward()
            opt.step()
            sched.step()
            ema.update(model, step)
            step += 1
            run += loss.item()
            if step % 100 == 0:
                print(f"ep {ep} step {step}/{total} loss {run / (i + 1):.4f} "
                      f"{100 * BATCH / (time.time() - t0):.0f} img/s", flush=True)
                t0 = time.time()
        for name, vl in vals:
            acc, rec, fp = evaluate(ema.module, vl)
            print(f"== epoch {ep} {name.split('/')[-1]}: EMA acc {acc:.4f}  female recall {rec:.4f}  male->female {fp:.4f}", flush=True)
        torch.save(ema.module.state_dict(), f"{a.out}_{SIZE}.pt")
    m = ema.module.eval().to(memory_format=torch.contiguous_format)
    torch.onnx.export(m, torch.zeros(1, 3, SIZE, SIZE), f"{a.out}_{SIZE}.onnx", input_names=["pixel_values"],
                      output_names=["logits"], dynamic_axes={"pixel_values": {0: "batch"}, "logits": {0: "batch"}},
                      opset_version=17, dynamo=False)
    print("exported", f"{a.out}_{SIZE}.onnx", flush=True)


if __name__ == "__main__":
    main()
