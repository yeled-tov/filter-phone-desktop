# order.py (<faces.json> <scores.npy>)...
# Picture-level results of the extension's order (decide.js, level 1) from cached results: faces.json from
# faces_cache.py, scores.npy from `scene_train.py score` (the same pictures, in the same order). The whole-picture score
# of a woman >= STRICT blocks, < CHECK is clean; in between the faces decide (P(female) >= 0.5), and with no face found
# the score again (>= FEMALE). Nudity >= NSFW always blocks. Also prints other thresholds, to choose them.
import itertools, json, sys, numpy as np

STRICT, CHECK, FEMALE, FACE, NSFW = 0.8, 0.17, 0.45, 0.5, 0.15
sets = [(f, json.load(open(f)), np.load(n)) for f, n in zip(sys.argv[1::2], sys.argv[2::2])]


def table(rows, scores, strict, check, female, face=FACE, nsfw=NSFW):
    score = scores[:, 1]
    faces = np.array([len(r["small"]) > 0 for r in rows]); woman = np.array([any(p >= face for p in r["small"]) for r in rows])
    blocked = (scores[:, 3] >= nsfw) | (score >= strict) | ((score >= check) & np.where(faces, woman, score >= female))
    label = np.array([r["label"] for r in rows])
    return {g: 100 * blocked[label == g].mean() for g in sorted(set(label))}


for name, rows, scores in sets:
    show = lambda t: "  ".join(f"{g} {v:5.1f}%" for g, v in t.items())
    print(name)
    print("  faces only          ", show(table(rows, np.zeros((len(rows), 4)), 2, 0, 2)))
    print("  the extension       ", show(table(rows, scores, STRICT, CHECK, FEMALE)))
    for t in itertools.product((0.6, 0.7, 0.8, 0.9), (0.1, 0.17, 0.25), (0.35, 0.45, 0.55)):
        print("  %.2f %.2f %.2f      " % t, show(table(rows, scores, *t)))
