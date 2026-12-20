# export.py <checkpoint.pt> <out.onnx> [size]: ONNX export of a train.py checkpoint (train.py also exports at the end).
import os, sys, torch
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import train

pt, out = sys.argv[1], sys.argv[2]
size = int(sys.argv[3]) if len(sys.argv) > 3 else 160
m = train.Net(pretrained=False)
m.load_state_dict(torch.load(pt, map_location="cpu"))
m.eval()
torch.onnx.export(m, torch.zeros(1, 3, size, size), out, input_names=["pixel_values"], output_names=["logits"],
                  dynamic_axes={"pixel_values": {0: "batch"}, "logits": {0: "batch"}}, opset_version=17, dynamo=False)
print("exported", out)
