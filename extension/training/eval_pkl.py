# eval_pkl.py <crops.pkl> <model.onnx> <size>: face-level accuracy on labelled crops (P(female) = softmax[0] >= 0.5).
import sys, pickle, numpy as np, cv2, onnxruntime as ort
d = pickle.load(open(sys.argv[1], "rb")); size = int(sys.argv[3])
so = ort.SessionOptions(); so.intra_op_num_threads = 4
s = ort.InferenceSession(sys.argv[2], so, providers=["CPUExecutionProvider"]); name = s.get_inputs()[0].name
idx = [i for i, f in enumerate(d["female"]) if f >= 0]; P = []
for j in range(0, len(idx), 32):
    x = np.stack([(cv2.cvtColor(cv2.resize(cv2.imdecode(np.frombuffer(d["jpeg"][i], np.uint8), 1), (size, size), interpolation=cv2.INTER_AREA),
                                cv2.COLOR_BGR2RGB).astype(np.float32) / 127.5 - 1).transpose(2, 0, 1) for i in idx[j:j + 32]])
    o = s.run(None, {name: x})[0].astype(np.float32); o = np.exp(o - o.max(1, keepdims=True)); P += list(o[:, 0] / o.sum(1))
P = np.array(P) >= 0.5; f = np.array([d["female"][i] for i in idx]) == 1
print(f"{sys.argv[2].split('/')[-1]:28s} acc {np.mean(P == f):.4f}  female recall {np.mean(P[f]):.4f}  male->female {np.mean(P[~f]):.4f}  (n={len(idx)})")
