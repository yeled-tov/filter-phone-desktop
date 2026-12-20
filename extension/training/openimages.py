# openimages.py <dir>: picks the Open Images V7 validation + test photos that have a human-drawn Woman / Girl /
# Man / Boy box (not "group of"), unrotated, and writes <dir>/boxes.json ({"split/id": [[female, x0, y0, x1, y1,
# depiction], ...]}, coordinates relative) and <dir>/urls.txt (the photos, from the CVDF mirror).
# Needs <dir>/ann/{validation,test}-annotations-bbox.csv and <dir>/ann/{validation,test}-images-with-rotation.csv:
#   https://storage.googleapis.com/openimages/v5/{validation,test}-annotations-bbox.csv
#   https://storage.googleapis.com/openimages/2018_04/{validation,test}/{validation,test}-images-with-rotation.csv
import csv, json, sys, collections

GENDER = {"/m/03bt1vf": 1, "/m/05r655": 1, "/m/04yx4": 0, "/m/01bl7v": 0}  # Woman, Girl / Man, Boy; 1 = female
d = sys.argv[1]
boxes, rotation = collections.defaultdict(list), {}
for split in ("validation", "test"):
    for r in csv.DictReader(open(f"{d}/ann/{split}-images-with-rotation.csv")):
        rotation[r["ImageID"]] = r["Rotation"]
    for r in csv.DictReader(open(f"{d}/ann/{split}-annotations-bbox.csv")):
        if r["LabelName"] in GENDER and r["IsGroupOf"] == "0":
            boxes[f"{split}/{r['ImageID']}"].append([GENDER[r["LabelName"]], float(r["XMin"]), float(r["YMin"]),
                                                     float(r["XMax"]), float(r["YMax"]), int(r["IsDepiction"])])
keep = {k: b for k, b in boxes.items() if rotation.get(k.split("/")[1], "") in ("", "0", "0.0")}
print(len(keep), "photos")
json.dump(keep, open(f"{d}/boxes.json", "w"))
open(f"{d}/urls.txt", "w").write("".join(f"https://open-images-dataset.s3.amazonaws.com/{k}.jpg\n" for k in sorted(keep)))
