"""Translate the five pinned, Apache 2.0 MediaPipe TFLite graphs for Windows ML.

The OpenVINO frontend resolves layouts and shapes. This build-time translator
supports precisely those static operators and fails on changes. The original
TFLite files still drive CPU / Intel. ONNX conversion proves no hardware support.
"""
import argparse
from hashlib import sha256
import json
import os
from pathlib import Path

# Keep the build-only Python runtime offline, including local rebuilds.
os.environ["OPENVINO_TELEMETRY_OPTOUT"] = "1"

import numpy as np
import onnx
from onnx import helper as h, numpy_helper as nh
import openvino as ov

ROOT = Path(__file__).resolve().parents[1]
CATALOG = ROOT / "src" / "Yuzu.Core" / "models.json"
DERIVED = CATALOG.with_name("onnx.json")
FLOAT = onnx.TensorProto.FLOAT
BASIC = dict(Add="Add", Subtract="Sub", Multiply="Mul", Divide="Div", Power="Pow",
             Relu="Relu", PRelu="PRelu", Negative="Neg", Sigmoid="Sigmoid")


def ensure(ok, what):
    if not ok:
        raise ValueError(what)


def read(core, path):
    graph = core.read_model(path)
    if graph.input().partial_shape.is_dynamic:
        ensure(path.stem == "face_landmarks_detector", "unexpected dynamic model")
        graph.reshape([1, 256, 256, 3])
    return graph


def translate(model, title, original_sha):
    nodes, tensors, cache = [], [], {}

    def reference(value):
        if isinstance(value, str):
            return value
        name = f"c{len(tensors)}"
        tensors.append(nh.from_array(np.asarray(value), name))
        return name

    def put(op, *xs, **attrs):
        name = f"n{len(nodes)}"
        nodes.append(h.make_node(op, [reference(x) for x in xs], [name], name=name, **attrs))
        return name

    def shape(v):
        return list(v.shape)

    def reshape(x, size):
        if isinstance(x, np.ndarray):
            return x.reshape(size)
        return put("Reshape", x, np.asarray(size, np.int64))

    def integer_array(v):
        return np.asarray(v, np.int64).reshape(-1)

    def convert(node):
        k, a = node.get_type_name(), node.get_attributes()
        xs = [visit(v) for v in node.input_values()]
        if k == "Parameter":
            return "input"
        if k == "Constant":
            return np.array(node.data, copy=True)
        if k in BASIC:
            return put(BASIC[k], *xs)
        if k == "SquaredDifference":
            d = put("Sub", *xs)
            return put("Mul", d, d)
        x = xs[0]
        out = shape(node.output(0))
        if k == "Convert":
            ensure(a["destination_type"] == "f32", k)
            if isinstance(x, np.ndarray):
                return x.astype(np.float32)
            ensure(node.input_value(0).element_type == ov.Type.f32, "variable float conversion")
            return x
        if k in ("Reshape", "Unsqueeze"):
            return reshape(x, out)
        if k == "Transpose":
            perm = xs[1].tolist()
            if isinstance(x, np.ndarray):
                return x.transpose(perm)
            return put("Transpose", x, perm=perm)
        if k in ("ReduceMean", "ReduceSum"):
            axes = integer_array(xs[1])
            kw = {"keepdims": int(a["keep_dims"])}
            return (put(k, x, axes=axes.tolist(), **kw) if k == "ReduceMean"
                    else put(k, x, axes, **kw))
        if k == "Concat":
            return put(k, *xs, axis=a["axis"])
        if k == "Pad":
            ensure(a["pad_mode"] == "constant" and float(xs[3]) == 0, k)
            return put(k, x, integer_array(np.concatenate(xs[1:3])))
        if k == "Clamp":
            return put("Clip", x, np.float32(a["min"]), np.float32(a["max"]))
        if k in ("GroupConvolution", "Convolution", "MaxPool"):
            opts = dict(strides=a["strides"], dilations=a["dilations"],
                        pads=a["pads_begin"] + a["pads_end"])
            if k == "MaxPool":
                ensure(a["rounding_type"] == "floor", k)
                return put(k, x, kernel_shape=a["kernel"], **opts)
            w = xs[1]
            ensure(isinstance(w, np.ndarray), "variable convolution kernel")
            if k == "GroupConvolution":
                g, channels, per_group, height, width = w.shape
                w = w.reshape(g * channels, per_group, height, width)
                opts["group"] = g
            return put("Conv", x, w, **opts)
        if k == "MatMul":
            ensure(not a["transpose_a"] and a["transpose_b"] and xs[1].ndim == 2, k)
            return put("MatMul", x, xs[1].T)
        if k == "Interpolate":
            ensure(a["mode"] == "linear_onnx" and a["coordinate_transformation_mode"] == "half_pixel"
                   and not a["antialias"] and not any(a["pads_begin"] + a["pads_end"]), k)
            return put("Resize", x, "", "", integer_array(out),
                       mode="linear", coordinate_transformation_mode="half_pixel")
        if k == "StridedSlice":
            ensure(not any(a["new_axis_mask"] + a["ellipsis_mask"]) and (xs[3] == 1).all(), k)
            before = shape(node.input_value(0))
            start = np.where(a["begin_mask"], 0, xs[1]).astype(np.int64)
            start = np.where(start < 0, start + before, start)
            end = np.where(a["end_mask"], before, xs[2]).astype(np.int64)
            end = np.where(end < 0, end + before, end)
            end = np.where(a["shrink_axis_mask"], start + 1, end)
            if list(end - start) == before:
                return x if out == before else reshape(x, out)
            sliced = put("Slice", x, start, end)
            return sliced if list(end - start) == out else reshape(sliced, out)
        raise ValueError("unhandled op " + k)

    def visit(v):
        ensure(v.get_index() == 0, "unexpected output port")
        node = v.get_node()
        key = node.get_instance_id()
        if key not in cache:
            cache[key] = convert(node)
        return cache[key]

    inputs = [h.make_tensor_value_info("input", FLOAT, shape(model.input()))]
    outputs = []
    for r in model.get_results():
        v = r.input_value(0)
        outputs.append(h.make_tensor_value_info(visit(v), FLOAT, shape(v)))
    graph = h.make_graph(nodes, title, inputs, outputs, initializer=tensors)
    result = h.make_model(graph, producer_name="Yuzu", ir_version=9, opset_imports=[h.make_opsetid("", 17)])
    result.doc_string = ("MediaPipe, Google, Apache-2.0. Modified by Yuzu: static shapes and ONNX conversion. "
                         "Original TFLite SHA-256 " + original_sha)
    onnx.checker.check_model(result, full_check=True)
    return result.SerializeToString(deterministic=True)


def compare(core, original, data, name, use_ort):
    opts = {"INFERENCE_PRECISION_HINT": "f32", "INFERENCE_NUM_THREADS": 2}
    base = core.compile_model(original, "CPU", opts)
    other = core.compile_model(core.read_model(data, b""), "CPU", opts)
    rng = np.random.default_rng(614)
    compare_ort = None
    if use_ort:
        import onnxruntime as ort
        settings = ort.SessionOptions()
        settings.intra_op_num_threads = 2
        compare_ort = ort.InferenceSession(data, settings, providers=["CPUExecutionProvider"])
    errors = []
    for i in range(5):
        x = rng.random(list(original.input().shape), dtype=np.float32)
        if name == "face_blendshapes":
            # A single point repeated 146 times has zero spatial scale.
            # Real input and the runtime warm-up both use distinct points.
            if i == 0:
                x[0, :, 0] = np.arange(146) % 19 / 19.
                x[0, :, 1] = np.arange(146) // 19 / 8.
            x *= 190
        elif i == 0:
            x.fill(.125)
        old = list(base([x]).values())
        for group in [list(other([x]).values())] + ([compare_ort.run(None, {"input": x})] if compare_ort else []):
            ensure(len(old) == len(group), "output count")
            for a, b in zip(old, group):
                ensure(a.shape == b.shape and np.isfinite(b).all(), "bad model output")
                errors.append(float(np.max(np.abs(a-b))))
                np.testing.assert_allclose(a, b, atol=.005, rtol=.0005, equal_nan=False)
    print(name, "CPU parity", "OpenVINO + ORT" if use_ort else "OpenVINO", "max abs", max(errors))


def main():
    p = argparse.ArgumentParser()
    p.add_argument("directory", type=Path)
    p.add_argument("--report", type=Path, help="Developer comparison only. Does not update the pinned manifest.")
    p.add_argument("--ort", action="store_true", help="Also compare with an installed test-only ORT CPU runtime")
    args = p.parse_args()
    core = ov.Core()
    meta = json.loads(CATALOG.read_text(encoding="utf-8"))
    files = {k: v for group in ("face", "palm", "hand") for k, v in meta[group]["files"].items()}
    dest = args.directory / "amd"
    dest.mkdir(exist_ok=True)
    report = {}
    for name, sha in sorted(files.items()):
        path = args.directory / name
        ensure(sha256(path.read_bytes()).hexdigest() == sha, "TFLite input mismatch")
        model = read(core, path)
        data = translate(model, path.stem, sha)
        compare(core, model, data, path.stem, args.ort)
        converted = path.stem + ".onnx"
        report[converted] = sha256(data).hexdigest()
        (dest / converted).write_bytes(data)
    if args.report:
        args.report.write_text(json.dumps(report, indent=2)+"\n", encoding="utf-8")
    else:
        ensure(json.loads(DERIVED.read_text(encoding="utf-8")) == report, "ONNX digest mismatch")
        print("All converted model hashes verified")


if __name__ == "__main__":
    main()
