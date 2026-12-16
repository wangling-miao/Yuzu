"""Compare visibility gates on held-out people drawn from training groups only."""
import argparse
import math
from pathlib import Path
import cv2
import numpy as np
import torch
from focus import FocusNet
from verifier import Crops, FOLDS, Verifier, norm


def metrics(s,y):
    pos=s[y>=2]
    neg=s[y<2]
    ns=np.sort(neg)
    # AUC with ties counted as one half.
    auc=(np.searchsorted(ns,pos,"left")+np.searchsorted(ns,pos,"right")).mean()/(2*len(neg))
    fixed=s>=math.log(4)
    parts=[f"{name} {fixed[k].sum()}/{k.sum()}" for k,name in
           [(y==0,"closed"),(y==1,"open"),(y>=2,"visible")]]
    pcut=np.quantile(pos,.15,method="lower")
    ncut=np.quantile(neg,.98,method="higher")
    print(" ".join(parts),f"AUC={auc:.4f} recall@FPR2%={(pos>ncut).mean():.4f}",
          f"FPR@recall85%={(neg>=pcut).mean():.4f}")


@torch.inference_mode()
def evaluate(path,data):
    state=torch.load(path,map_location="cpu",weights_only=True)
    net=FocusNet() if "location.1.weight" in state else Verifier()
    net.load_state_dict(state)
    net.eval()
    rows=[]
    for j in range(0,len(data.validation),96):
        ids=data.validation[j:j+96]
        x=norm(np.stack([cv2.resize(data.images[k],(64,64)) for k in ids]))
        rows.append(net(torch.cat([x,x.flip(-1)])).reshape(2,-1).mean(0).numpy())
    return np.concatenate(rows),data.states[data.validation]


if __name__=="__main__":
    cli=argparse.ArgumentParser(description=__doc__)
    cli.add_argument("cache",type=Path)
    cli.add_argument("prefix",help="Directory prefix followed by fold indices 0, 1, 2")
    cli.add_argument("--epoch",type=int,default=26)
    cli.add_argument("--fold",type=int,choices=range(len(FOLDS)))
    args=cli.parse_args()
    torch.set_num_threads(3)
    scores=[]
    for fold in range(len(FOLDS)) if args.fold is None else (args.fold,):
        crop=Crops(args.cache,fold)
        ckpt=Path(args.prefix+str(fold))/f"epoch{args.epoch}.pt"
        row=evaluate(ckpt,crop)
        print(f"Fold {fold}",end=" ")
        metrics(*row)
        scores.append(row)
    if len(scores)>1:
        print("Pooled",end=" ")
        metrics(*map(np.concatenate,zip(*scores)))
