# server_order.py <heads.json> (<faces.json> <scores.npy>)...
# Image-level results of the extension's decision (decide.js), from cached results: faces.json from
# faces_cache.py, scores.npy from server_scores.py (same pictures, same order). The server's level-1 order:
# whole-picture female score >= female_strict blocks, < female_check is clean, in between the faces decide
# (small model sure, else the ViT), and with no face found the score again (>= female).
import json, sys, numpy as np

t = json.load(open(sys.argv[1]))["thresholds"]


def faces_woman(r, lo=0.2, hi=0.8):
    return any(ps >= hi or (lo < ps < hi and pv >= 0.5) for ps, pv in zip(r["small"], r["vit"]))


def extension(r, female):
    if female >= t["female_strict"]:
        return True
    if female < t["female_check"]:
        return False
    return faces_woman(r) if r["small"] else female >= t["female"]


for fj, npy in zip(sys.argv[2::2], sys.argv[3::2]):
    rows, sc = json.load(open(fj)), np.load(npy)[:, 1]
    groups = sorted({r["label"] for r in rows})
    print(f"{fj}: " + ", ".join(f"{g} {sum(r['label'] == g for r in rows)}" for g in groups))
    rules = {
        "faces only (before)": lambda r, s: faces_woman(r),
        "whole picture >= female": lambda r, s: s >= t["female"],
        "the extension (server order)": extension,
    }
    for name, rule in rules.items():
        cells = [f"{g} {100 * np.mean([rule(r, s) for r, s in zip(rows, sc) if r['label'] == g]):5.1f}%" for g in groups]
        print(f"  {name:30s} " + "  ".join(cells))
    middle = np.mean((sc >= t["female_check"]) & (sc < t["female_strict"]))
    print(f"  faces checked on {100 * middle:.1f}% of the pictures")
