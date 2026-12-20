# The models of the Chrome component

## The whole picture first: the server's model

The Chrome component decides as the FilterPhone server does (level 1), on the computer itself:

1. **The server's model** looks at the whole picture: SigLIP2 base/32 at 256 x 256, the vision part with
   4-bit weights (onnx-community, `vision_model_q4.onnx`, 67 MB), and the server's own linear head and
   thresholds (`server/filterphone/engine/heads.json` in the backend, copied into the build — not into this
   public repository; `../build.mjs`). The same input as the server (stretched to a square; banners also in
   up to 3 squares). It sees women also without a visible face: from behind, far away, face covered.
   P(woman) >= `female_strict` blocks, < `female_check` is clean.
2. In between (about a fifth of the photos) **the faces decide**, with the face models below. No face found:
   P(woman) >= `female` blocks, as on the server.

Measured (`server_scores.py`, `faces_cache.py`, `server_order.py`) on 3,086 held-out Open Images photos
(`oi_photos.py`: 973 with a woman, 981 with people but no woman, 1,121 without people — independent of the
server's training, which used COCO) and on the 360 COCO photos below:

| | Open Images: with a woman blocked | only men, blocked | no people, blocked | COCO: woman / men / none |
|---|---|---|---|---|
| faces only (before) | 72.6% | 9.2% | 0.7% | 79.2% / 5.0% / 1.7% |
| **the extension (server order, 4-bit model)** | **88.6%** | 15.9% | 1.1% | **99.2%** / 16.7% / 0.8% |
| the server's model at full precision, same order | 89.1% | 14.8% | 1.4% | 99.2% / 10.0% / 1.7% |

The 4-bit model changes the female score by 0.035 on average; plain int8 quantisation (activations too) was
unusable (0.20 on average: women's photos at 0.6 fell from 97.5% to 57.5%) and 8-bit weights, though exact,
run 2.7 times slower in Chrome. In Chrome itself (all 360 COCO photos through the built extension) the
results are the same: 98.3% / 16.7% / 0.8%, scores within 0.011 of the Python reference.

Speed in Chrome (WASM, 4 threads, a 4-core cloud machine): ~220 ms for one picture alone, ~115-140 ms per
picture when several are scored in one batch; the extension prepares up to 8 pictures at once and batches
them: 360 photos in 64 s (177 ms per photo, faces included). On a computer with a real GPU the extension
also tries WebGPU once at start, and moves the model there only if the GPU gives the same embeddings as the
CPU on a check batch and is faster (`tests/gpu.test.mjs` checks this path on an emulated GPU).

A small whole-picture model of our own (MobileNetV4, distilled from the server's scores on 35,000 Open Images
photos) reached only AUC 0.86 for "a woman in the picture" (the server's model: 0.96) and, as a shortcut for
"nobody in the picture", spared the server's model on too few photos (5-11%) to pay for itself; it is not used.

# The face models

For the pictures in between, three steps per picture:

1. **YuNet** (`models/yunet_dynamic.onnx`) finds the faces. It is OpenCV Zoo's 2023mar model with its input
   made any-size (`yunet_dynamic.py`; weights unchanged), so a small picture is not padded to 640 x 640.
2. **Our small classifier** (`models/gender_mnv4s_160.onnx`, ~12 ms per face in Chrome) decides every face it
   is sure about: P(female) >= 0.8 is a woman, <= 0.2 a man.
3. **The ViT** (dima806/fairface_gender_image_detection, int8, ~400 ms per face in Chrome) gives the second
   opinion for the faces in between, about a quarter of them.

Before, the ViT classified every face. The cascade is as accurate and the classification step is ~3.5 times
faster on real photos (see the measurements below).

## The small classifier

- Backbone: `mobilenetv4_conv_small.e2400_r224_in1k` from timm (Apache-2.0), ImageNet-pretrained,
  fine-tuned end to end. 2.5M parameters, 10 MB, only Conv / ReLU / Add / Mul / pooling / Gemm.
- Input: `pixel_values`, float32 NCHW `[n, 3, 160, 160]`, RGB, `x / 127.5 - 1` (ImageNet normalisation is
  folded into the graph). Output: `logits` `[n, 2]` = `[female, male]`.
- Data:
  - FairFace (Kärkkäinen & Joo, WACV 2021, CC BY 4.0), the "1.25 padding" images from
    `HuggingFaceM4/FairFace` on Hugging Face: 76,835 training faces (labels from the dataset).
  - Open Images V7 (images CC BY 2.0, boxes CC BY 4.0), validation + test splits: 36,829 faces from 24,228
    real-world photos. A face is labelled by the human-drawn Woman / Girl or Man / Boy box around it; faces
    outside such boxes have no label. 8% of the photos are held out for validation.
  - Soft labels: the ViT's P(female) for every Open Images face (`teacher.py`), so the small model also learns
    from the big one on the kind of pictures the extension sees.

### Crops match the extension exactly

`prep.py` / `prep_oi.py` run YuNet the way the extension does (640 letterbox), take the face and cut the same
square the extension cuts (`decide.js` `faceCrop`: 1.5 x the face's longer side, clipped to the image).
FairFace's own tight crops would not match what the classifier sees in Chrome (there the face fills about
two thirds of the crop, with the hair and shoulders).

### Reproduce

```
python -m venv venv && venv/bin/pip install torch torchvision timm pillow pyarrow opencv-python onnx onnxruntime onnxscript
python -I yunet_dynamic.py face_detection_yunet_2023mar.onnx ../models/yunet_dynamic.onnx

# FairFace 1.25 parquets: https://huggingface.co/datasets/HuggingFaceM4/FairFace/tree/main/1.25
python -I prep.py yunet.onnx val.pkl   data/validation-*.parquet
python -I prep.py yunet.onnx train.pkl data/train-*.parquet

# Open Images: annotation CSVs (see openimages.py), then the photos listed in oi/urls.txt
python -I openimages.py oi
python -I prep_oi.py yunet.onnx oi/boxes.json oi/img oi.pkl
python -I split_oi.py oi.pkl oi_train.pkl oi_val.pkl
python -I teacher.py oi_train.pkl vit_gender_int8.onnx teacher_oi.npy

# 1) FairFace only, from ImageNet weights (6 epochs, peak lr 1.5e-3)
python -I train.py --train train.pkl --val val.pkl --epochs 6 --out ff
# 2) continue on FairFace + Open Images with the soft labels (2 epochs, peak lr 1e-4)
python -I train.py --train train.pkl --train oi_train.pkl:teacher_oi.npy --val val.pkl --val oi_val.pkl \
                   --epochs 2 --init ff_160.pt --lr 1e-4 --out gender_mnv4s_kd2
```

On 4 CPU cores step 1 takes ~80 min and step 2 ~35 min. A higher learning rate in step 2 (5e-4) made the
model worse: a fresh optimizer at that rate knocks a converged small network off and 3 epochs did not recover.

`train.py`: AdamW, cosine schedule with warm-up, label smoothing 0.1, EMA of the weights; augmentation for real
web pictures: small shifts and zoom of the crop, flips, slight rotation, colour and grey, and — since most faces
on web pages are small — shrinking to 18..160 px and back, plus JPEG artefacts.

## Measurements

Face level (`eval_pkl.py`, P(female) >= 0.5; cascade with `cascade.py` logic):

| model | FairFace val (9,632) | Open Images held out (2,616) |
|---|---|---|
| ViT int8 | 95.6% | 92.6% (female recall 87.8%, male->female 4.3%) |
| small, FairFace only | 93.9% | 88.1% (85.9%, 10.5%) |
| small, + Open Images + soft labels | 94.0% | 89.6% (84.3%, 7.0%) |
| **cascade 0.2 / 0.8** (ViT on 23% of faces) | | **92.2%** (87.6%, 4.8%) |

Image level, 360 COCO val2017 photos (`coco_set.py`: 120 with a woman, 120 with only men, 120 without people,
by their captions; people cover >= 10% of the picture), with the extension's pipeline (`eval_model.py`):

| | photos with a woman blocked | only men, blocked | no people, blocked |
|---|---|---|---|
| ViT alone | 80.8% | 4.2% | 0.8% |
| small model alone (0.5) | 72.5% | 8.3% | 1.7% |
| **cascade 0.2 / 0.8** | **79.2%** | **5.0%** | **1.7%** |

In Chrome (WASM, 4 threads, 90 of those photos, `fp:stats`): load 16 ms and detection 36 ms per image,
small model 12 ms per face, ViT 450 ms per unsure face (15 of 69 faces). Before: ViT 374 ms on every face,
detection 40-48 ms at a fixed 640 x 640.

Photos with a woman whose face YuNet does not find (from behind, far away, covered) are not caught by any of
these models — about 16% of the COCO photos with a woman. The server's model above catches them.
