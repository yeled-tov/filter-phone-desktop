"""The server's picture model (SigLIP2 base/32, 256 x 256) with 8-bit weights and activations, for computers without
a GPU: about 4 times faster in the browser than the 4-bit file used before, and closer to the original.

    python3 siglip_int8.py <vision_model.onnx> <out.onnx>          make it (deterministic with the pinned versions)
    python3 siglip_int8.py --ranges <vision_model.onnx> <photos>   measure siglip_ranges.npz again

Plain 8-bit quantization ruins this model: in every layer a few channels carry values 5-10 times larger than the
rest, and one 8-bit scale for the whole layer leaves the others almost nothing. So the channels are balanced first
(SmoothQuant, https://arxiv.org/abs/2211.10438): each activation channel is divided by a factor and the matching row
of the weights multiplied by it, which changes nothing in the result. The factors come from the largest value of
every channel on 96 photos (siglip_ranges.npz). The second step of the MLP in layers 0, 5 and 10, and the pooling
head, stay in full precision.

Versions: onnx 1.24.0, onnxruntime 1.32.0 (requirements in training/README.md).
"""

import glob
import os
import sys
import tempfile

import numpy as np
import onnx
from onnx import helper, numpy_helper
from onnxruntime.quantization import QuantType, quantize_dynamic

RANGES = os.path.join(os.path.dirname(os.path.abspath(__file__)), "siglip_ranges.npz")
LAYER_ALPHA = 0.7  # how much of the activation range moves into the weights
FC2_ALPHA = 0.6
FULL_PRECISION_FC2 = (0, 5, 10)


def factors(activation, weights, alpha):
    a = np.maximum(activation.astype(np.float64), 1e-5)
    w = np.max([np.abs(x).max(1) for x in weights], 0).astype(np.float64).clip(1e-5)
    s = a**alpha / w ** (1 - alpha)
    s = (s / np.exp(np.log(s).mean())).clip(1e-2, 1e2)
    return s.astype(np.float16).astype(np.float32)  # rounded: the same file on every processor


def balance(model, ranges):
    graph = model.graph
    consts = {i.name: i for i in graph.initializer}
    maker = {o: n for n in graph.node for o in n.output}
    users = {}
    for n in graph.node:
        for i in n.input:
            users.setdefault(i, []).append(n)

    def get(name):
        return numpy_helper.to_array(consts[name])

    def put(name, value):
        consts[name].CopyFrom(numpy_helper.from_array(value.astype(np.float32), name))

    def const_input(node):
        found = [i for i in node.input if i in consts]
        assert len(found) == 1, node.name
        return found[0]

    fc2 = {}
    for name, activation in sorted(ranges.items()):
        mats = [n for n in users[name] if n.op_type == "MatMul" and n.input[1] in consts]
        if not mats or len(mats) != len(users[name]):
            continue
        if "mlp/activation_fn" in name:
            s = factors(activation, [get(mats[0].input[1])], FC2_ALPHA)
            fc2[mats[0].name] = s
        else:
            s = factors(activation, [get(n.input[1]) for n in mats], LAYER_ALPHA)
            if "layer_norm" in name or "layernorm" in name:  # x * weight + bias
                add = maker[name]
                mul = maker[next(i for i in add.input if i not in consts)]
                for c in (const_input(add), const_input(mul)):
                    put(c, get(c) / s)
            elif "self_attn/Reshape_3" in name:  # attention mixes tokens, not channels: into the values
                v = maker[name.split("Reshape_3")[0] + "v_proj/MatMul_output_0"]
                put(v.input[1], get(v.input[1]) / s[None, :])
                bias = const_input(next(n for n in users[v.output[0]] if n.op_type == "Add"))
                put(bias, get(bias) / s)
            else:
                continue
        for n in mats:
            put(n.input[1], get(n.input[1]) * s[:, None])

    nodes = []
    for n in graph.node:  # after GELU the factor cannot move into an earlier layer: one multiplication
        if n.name in fc2:
            c = n.name.replace("/", "_") + "_scale"
            graph.initializer.append(numpy_helper.from_array(1 / fc2[n.name], c))
            nodes.append(helper.make_node("Mul", [n.input[0], c], [c + "_out"], name=c + "_mul"))
            n.input[0] = c + "_out"
        nodes.append(n)
    kept = [onnx.NodeProto.FromString(n.SerializeToString()) for n in nodes]
    del graph.node[:]
    graph.node.extend(kept)


def make(source, out):
    model = onnx.load(source)
    # Only the picture's embedding is used.
    for o in [o for o in model.graph.output if o.name != "pooler_output"]:
        model.graph.output.remove(o)
    ranges = {k.replace("|", "/"): v.astype(np.float32) for k, v in np.load(RANGES).items()}
    balance(model, ranges)
    full = [n.name for n in model.graph.node if n.op_type in ("MatMul", "Gemm") and (
        "/head/" in n.name or any(f"layers.{k}/mlp/fc2" in n.name for k in FULL_PRECISION_FC2))]
    with tempfile.TemporaryDirectory() as tmp:
        balanced = os.path.join(tmp, "balanced.onnx")
        onnx.save(model, balanced)
        quantize_dynamic(balanced, out, op_types_to_quantize=["MatMul"], per_channel=True, weight_type=QuantType.QInt8,
                         nodes_to_exclude=full, extra_options={"MatMulConstBOnly": True})


def measure(source, photos):
    import onnxruntime as ort
    from PIL import Image

    files = sorted(glob.glob(os.path.join(photos, "**", "*.jpg"), recursive=True))
    files = [files[i] for i in np.random.default_rng(1).choice(len(files), 96, replace=False)]
    x = np.stack([
        (np.asarray(Image.open(f).convert("RGB").resize((256, 256), Image.BILINEAR, reducing_gap=2), np.float32) / 127.5 - 1)
        .transpose(2, 0, 1) for f in files])
    model = onnx.load(source)
    consts = {i.name for i in model.graph.initializer}
    names = sorted({n.input[0] for n in model.graph.node if n.op_type == "MatMul" and n.input[1] in consts})
    model.graph.output.extend([helper.make_tensor_value_info(n, 1, None) for n in names])
    session = ort.InferenceSession(model.SerializeToString(), providers=["CPUExecutionProvider"])
    top = {}
    for i in range(0, len(x), 16):
        for n, a in zip(names, session.run(names, {"pixel_values": x[i:i + 16]})):
            top[n] = np.maximum(top.get(n, 0), np.abs(a.reshape(-1, a.shape[-1])).max(0))
    np.savez_compressed(RANGES, **{n.replace("/", "|"): v.astype(np.float16) for n, v in top.items()})


if __name__ == "__main__":
    if sys.argv[1] == "--ranges":
        measure(sys.argv[2], sys.argv[3])
    else:
        make(sys.argv[1], sys.argv[2])
