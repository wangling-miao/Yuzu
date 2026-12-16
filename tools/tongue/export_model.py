"""Export an operator-limited, fixed-input model. Inputs are RGB, NCHW, float32."""
import argparse
import hashlib
from pathlib import Path
import onnx
from onnx import TensorProto
import torch
from train import Net


def interpolate(base, tuned, amount):
    if base.keys() != tuned.keys():
        raise ValueError("Mismatched checkpoints")
    return {k: (base[k].lerp(v,amount) if v.is_floating_point() else v)
            for k,v in tuned.items()}


def check_veto(model):
    """Exercise the final projection independently of any labelled frame."""
    with torch.inference_mode():
        primary=torch.linspace(-4.,4.,96).reshape(6,16)
        penalties=torch.tensor([[0.],[.05],[.25],[1.0],[2.0],[6.0]])
        values=model.fuse(torch.cat((primary,penalties),dim=1))
        assert torch.equal(values[:,:2],primary[:,:2])
        assert torch.equal(values[:,7:],primary[:,7:])
        assert torch.equal(values[0],primary[0])
        assert torch.all(values[1:,2:7]<primary[1:,2:7])
        random=torch.Generator().manual_seed(4093)
        inputs=torch.randn((40,3,64,64),generator=random)
        baseline=model.primary(inputs)
        checked=model(inputs)
        assert torch.all(torch.isfinite(checked))
        assert torch.equal(checked[:,8:],baseline[:,8:])
        assert torch.all(checked[:,2:7]<=baseline[:,2:7])
        print("Verified: no positive evidence added; continuous outputs unchanged")


def export(source, target, paired=None, broad=None, verifier=None, save_base=None):
    def read(path):
        return torch.load(path,map_location="cpu",weights_only=True)
    weights=read(source)
    # The weight variants share the same initialization and tensor layout.
    # Interpolate once at export. Inference uses one regression backbone.
    if paired is not None:
        weights=interpolate(weights,read(paired),.33)
    if broad is not None:
        weights=interpolate(weights,read(broad),.25)
    if "stem.0.0.weight" in weights:
        from spatial import SpatialNet
        model=SpatialNet()
    else:
        model=Net()
    model.load_state_dict(weights)
    if save_base is not None:
        if save_base.resolve().is_relative_to(Path(__file__).resolve().parents[2]):
            raise ValueError("Choose a checkpoint directory outside the repository")
        with save_base.open("xb") as stream:
            torch.save(weights,stream)
    if verifier is not None:
        from verifier import Verifier, Guarded
        state=read(verifier)
        if "location.1.weight" in state:
            from focus import FocusNet
            check=FocusNet()
        else:
            check=Verifier()
        check.load_state_dict(state)
        model=Guarded(model,check)
    model.eval()
    if verifier is not None:
        check_veto(model)
    torch.onnx.export(model,(torch.zeros(1,3,64,64),),target,input_names=["mouth_rgb"],
                      output_names=["tongue"],opset_version=17,dynamo=False,external_data=False)
    graph=onnx.load(target)
    onnx.checker.check_model(graph,full_check=True)
    assert len(graph.graph.input)==len(graph.graph.output)==1
    assert all(node.op_type in {"Conv","Relu","Flatten","Gemm","Identity","AveragePool","Concat"} for node in graph.graph.node)
    assert all(i.data_location!=TensorProto.EXTERNAL for i in graph.graph.initializer)
    graph.doc_string="Yuzu tongue v1, RGB 64x64. AGPL-3.0-only. See docs/TONGUE.md."
    onnx.save(graph,target)
    print(target,target.stat().st_size,hashlib.sha256(target.read_bytes()).hexdigest())


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("checkpoint",type=Path)
    parser.add_argument("target",type=Path)
    parser.add_argument("--paired",type=Path)
    parser.add_argument("--broad",type=Path)
    parser.add_argument("--verifier",type=Path)
    parser.add_argument("--save-base",type=Path,help="Save the interpolated backbone for a later training stage")
    p=parser.parse_args()
    export(p.checkpoint,p.target,p.paired,p.broad,p.verifier,p.save_base)
