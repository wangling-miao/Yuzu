"""Export an operator-limited, fixed-input model. Inputs are RGB, NCHW, float32."""
import argparse
import hashlib
from pathlib import Path
import onnx
from onnx import TensorProto
import torch
from train import Net


def export(source, target):
    weights=torch.load(source,map_location="cpu",weights_only=True)
    if "stem.0.0.weight" in weights:
        from spatial import SpatialNet
        model=SpatialNet()
    else:
        model=Net()
    model.load_state_dict(weights)
    model.eval()
    torch.onnx.export(model,(torch.zeros(1,3,64,64),),target,input_names=["mouth_rgb"],
                      output_names=["tongue"],opset_version=17,dynamo=False,external_data=False)
    graph=onnx.load(target)
    onnx.checker.check_model(graph,full_check=True)
    assert len(graph.graph.input)==len(graph.graph.output)==1
    assert all(node.op_type in {"Conv","Relu","Flatten","Gemm","Identity"} for node in graph.graph.node)
    assert all(i.data_location!=TensorProto.EXTERNAL for i in graph.graph.initializer)
    graph.doc_string="Yuzu tongue v1, RGB 64x64. AGPL-3.0-only. See docs/TONGUE.md."
    onnx.save(graph,target)
    print(target,target.stat().st_size,hashlib.sha256(target.read_bytes()).hexdigest())


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("checkpoint",type=Path)
    parser.add_argument("target",type=Path)
    p=parser.parse_args()
    export(p.checkpoint,p.target)
