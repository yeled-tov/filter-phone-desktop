import json, random, re, sys, concurrent.futures as cf, urllib.request, os
coco, out = sys.argv[1], sys.argv[2]
caps = json.load(open(f"{coco}/captions_val2017.json"))
inst = json.load(open(f"{coco}/instances_val2017.json"))
imgs = {i["id"]: i for i in inst["images"]}
person_area = {}
for a in inst["annotations"]:
    if a["category_id"] == 1:
        im = imgs[a["image_id"]]
        frac = a["area"] / (im["width"] * im["height"])
        person_area[a["image_id"]] = max(person_area.get(a["image_id"], 0), frac)
F = re.compile(r"\b(woman|women|girl|girls|lady|ladies|female|she|her|mother|bride)\b", re.I)
M = re.compile(r"\b(man|men|boy|boys|guy|guys|male|he|his|father|groom|gentleman)\b", re.I)
by = {}
for c in caps["annotations"]:
    by.setdefault(c["image_id"], []).append(c["caption"])
fem, mal, non = [], [], []
for iid, cs in by.items():
    f = sum(1 for c in cs if F.search(c)); m = sum(1 for c in cs if M.search(c))
    pa = person_area.get(iid, 0)
    if iid not in person_area:
        non.append(iid)
    elif pa >= 0.10 and f >= 3 and m == 0:
        fem.append(iid)
    elif pa >= 0.10 and m >= 3 and f == 0:
        mal.append(iid)
rnd = random.Random(7)
sel = {"female": rnd.sample(sorted(fem), 120), "male": rnd.sample(sorted(mal), 120), "none": rnd.sample(sorted(non), 120)}
print({k: len(v) for k, v in {"female": fem, "male": mal, "none": non}.items()}, "available")
def get(iid):
    p = f"{out}/{iid:012d}.jpg"
    if not os.path.exists(p):
        urllib.request.urlretrieve(f"http://images.cocodataset.org/val2017/{iid:012d}.jpg", p)
    return iid
with cf.ThreadPoolExecutor(16) as ex:
    list(ex.map(get, [i for v in sel.values() for i in v]))
json.dump({k: [f"{i:012d}.jpg" for i in v] for k, v in sel.items()}, open(f"{out}/../set.json", "w"))
print("downloaded", sum(len(v) for v in sel.values()))
