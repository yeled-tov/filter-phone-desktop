# yunet_dynamic.py <face_detection_yunet_2023mar.onnx> <out.onnx>
# Makes YuNet's input any-size (height x width, multiples of 32) instead of a fixed 640 x 640, so the
# extension runs it on the image's own size, as OpenCV's FaceDetectorYN does. Only the declared input/output
# shapes change; the graph and weights are untouched (its Reshape/Resize nodes already work for any size).
# Source: https://huggingface.co/opencv/face_detection_yunet (revision 3cc26e7f), SHA-256
# 8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4, MIT License.
import hashlib, sys, onnx

src, dst = sys.argv[1], sys.argv[2]
assert hashlib.sha256(open(src, "rb").read()).hexdigest() == "8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4"
m = onnx.load(src)
dims = m.graph.input[0].type.tensor_type.shape.dim
for i, name in ((2, "height"), (3, "width")):
    dims[i].ClearField("dim_value")
    dims[i].dim_param = name
for out in m.graph.output:
    d = out.type.tensor_type.shape.dim[1]
    d.ClearField("dim_value")
    d.dim_param = "anchors"
del m.graph.value_info[:]
onnx.checker.check_model(m)
onnx.save(m, dst)
print(dst, hashlib.sha256(open(dst, "rb").read()).hexdigest())
