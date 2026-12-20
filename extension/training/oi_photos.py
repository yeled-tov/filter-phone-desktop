# oi_photos.py <oi dir> <n_none>: image-level labels for whole Open Images photos (the photo set of the
# measurements in README.md), from the validation + test boxes (exhaustive there for every positive label).
#   woman: 1 = a Woman/Girl box covering >= 1% of the picture; 0 = people, but only Man/Boy boxes, or no people;
#          -1 = unknown (only tiny women, or only ungendered Person / body-part boxes)
#   person: 1 = any Person / Man / Woman / Boy / Girl / Human-* box; 0 = none
# Writes <oi>/scene.json {"split/id": [woman, person, woman_area]} for the photos already downloaded plus a
# random sample of photos without people, and <oi>/urls_none.txt for those. Held out: the split_oi.py rule.
import csv, json, random, sys, os, collections

d, n_none = sys.argv[1], int(sys.argv[2])
names = {r[0]: r[1].strip() for r in csv.reader(open(f"{d}/ann/class-descriptions-boxable.csv", encoding="utf-8"))}
WOMAN = {m for m, n in names.items() if n in ("Woman", "Girl")}
MAN = {m for m, n in names.items() if n in ("Man", "Boy")}
HUMAN = {m for m, n in names.items() if n in ("Person", "Woman", "Girl", "Man", "Boy") or n.startswith("Human ")}
info = collections.defaultdict(lambda: {"w": 0.0, "wn": 0, "m": 0, "h": 0})
rotation, all_ids = {}, set()
for split in ("validation", "test"):
    for r in csv.DictReader(open(f"{d}/ann/{split}-images-with-rotation.csv")):
        rotation[r["ImageID"]] = r["Rotation"]
        all_ids.add(f"{split}/{r['ImageID']}")
    for r in csv.DictReader(open(f"{d}/ann/{split}-annotations-bbox.csv")):
        lab = r["LabelName"]
        if lab not in HUMAN:
            continue
        k = info[f"{split}/{r['ImageID']}"]
        k["h"] += 1
        if lab in WOMAN:
            k["wn"] += 1
            k["w"] = max(k["w"], (float(r["XMax"]) - float(r["XMin"])) * (float(r["YMax"]) - float(r["YMin"])))
        elif lab in MAN:
            k["m"] += 1
unrot = {k for k in all_ids if rotation.get(k.split("/")[1], "") in ("", "0", "0.0")}
scene = {}
for k in unrot:
    if not os.path.exists(f"{d}/img/{k}.jpg"):
        continue
    i = info.get(k)
    if i is None:
        scene[k] = [0, 0, 0.0]
    elif i["wn"]:
        scene[k] = [1 if i["w"] >= 0.01 else -1, 1, round(i["w"], 4)]
    elif i["m"]:
        scene[k] = [0, 1, 0.0]
    else:
        scene[k] = [-1, 1, 0.0]
none = sorted(k for k in unrot if k not in info and k not in scene)
random.Random(11).shuffle(none)
for k in none[:n_none]:
    scene[k] = [0, 0, 0.0]
json.dump(scene, open(f"{d}/scene.json", "w"))
open(f"{d}/urls_none.txt", "w").write("".join(f"{k}\n" for k in none[:n_none]))
c = collections.Counter((v[0], v[1]) for v in scene.values())
print(len(none), "photos without people available;", dict(c))
