# split_oi.py <oi.pkl> <train.pkl> <val.pkl>: holds out ~8% of the Open Images photos (all their faces) for validation.
import sys, pickle, zlib
d = pickle.load(open(sys.argv[1], "rb"))
is_val = [zlib.crc32(k.encode()) % 100 < 8 for k in d["image"]]
for out, want in ((sys.argv[2], False), (sys.argv[3], True)):
    idx = [i for i, v in enumerate(is_val) if v == want]
    pickle.dump({k: [d[k][i] for i in idx] for k in d}, open(out, "wb"))
    lab = [d["female"][i] for i in idx]
    print(out, len(idx), "faces; female", lab.count(1), "male", lab.count(0), "unlabelled", lab.count(-1))
