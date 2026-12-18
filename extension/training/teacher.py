# teacher.py <crops.pkl> <vit.onnx> <out.npy>: the ViT's P(female) for every stored crop (for distillation).
import sys, pickle, numpy as np, cv2, onnxruntime as ort
d = pickle.load(open(sys.argv[1], "rb"))
so = ort.SessionOptions(); so.intra_op_num_threads = 4
s = ort.InferenceSession(sys.argv[2], so, providers=["CPUExecutionProvider"])
P = np.zeros(len(d["jpeg"]), np.float32)
for i in range(0, len(d["jpeg"]), 32):
    x = np.stack([(cv2.cvtColor(cv2.resize(cv2.imdecode(np.frombuffer(b, np.uint8), 1), (224, 224), interpolation=cv2.INTER_AREA),
                                cv2.COLOR_BGR2RGB).astype(np.float32) / 127.5 - 1).transpose(2, 0, 1) for b in d["jpeg"][i:i + 32]])
    o = s.run(None, {"pixel_values": x})[0]
    o = np.exp(o - o.max(1, keepdims=True))
    P[i:i + len(x)] = o[:, 0] / o.sum(1)
    if i % 3200 == 0:
        print(i, flush=True)
np.save(sys.argv[3], P)
f = np.array(d["female"]) == 1
print("teacher agrees with labels: %.4f" % np.mean((P >= 0.5) == f))
