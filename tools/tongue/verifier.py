"""Train a small veto network on the existing CC0 training groups only.

The visibility task balances closed mouth, open mouth and tongue frames.
It can reduce the confidence of a proposed motion, never create a detection.
Use --fold for out-of-fold estimates on known training participants. No
participant from the separate three-person evaluation set is used here.
"""
import argparse
import copy
import math
from pathlib import Path
import time
import cv2
import numpy as np
import torch
from torch import nn
from torch.nn import functional as F
from dataset import TRAIN, VALID
from motion_samples import render
from train import norm

FOLDS=((1,5,10,13),(2,6,11,15),(3,8,12,17))
assert sorted(sum(FOLDS,()))==sorted(TRAIN)
cv2.setNumThreads(1)


def layer(a,b,k=3,s=1):
    return nn.Sequential(nn.Conv2d(a,b,k,stride=s,padding=k//2,bias=False),
                         nn.BatchNorm2d(b),nn.ReLU())


class Verifier(nn.Module):
    def __init__(self):
        super().__init__()
        self.encoder=nn.Sequential(
            layer(3,12,5,2),layer(12,20,3,2),layer(20,24),
            layer(24,28,3,2),layer(28,36),layer(36,40),
            layer(40,48,3,2),layer(48,64),nn.AvgPool2d(2),
            nn.Flatten(),nn.Dropout(.21))
        self.margin=nn.Linear(256,1)
        self.subtype=nn.Linear(256,8)

    def forward(self,x):
        x=self.encoder(x)
        if self.training:
            return self.margin(x).flatten(),self.subtype(x)
        return self.margin(x)


class Guarded(nn.Module):
    """Subtract evidence for tongue classes when the verifier disagrees.

    The final fixed matrix is the identity on the original 16 outputs, with
    one extra column. It cannot boost visibility, change direction or change
    the predicted mouth and tip positions. No new native interface is needed.
    """
    def __init__(self,primary,verifier):
        super().__init__()
        self.primary=primary
        self.verifier=verifier
        self.fuse=nn.Linear(17,16)
        with torch.no_grad():
            # Only subtract when the independent verifier votes against visibility.
            # Rectifying its negative logit prevents a boost on uncertain frames.
            self.verifier.margin.weight.neg_()
            self.verifier.margin.bias.neg_()
            self.fuse.weight.zero_()
            self.fuse.bias.zero_()
            self.fuse.weight[:,:16].copy_(torch.eye(16))
            self.fuse.weight[2:7,16].fill_(-1.5)

    def forward(self,x):
        original=self.primary(x)
        penalty=F.relu(self.verifier(x))
        return self.fuse(torch.cat((original,penalty),dim=1))


class Crops:
    def __init__(self,folder,fold):
        self.images=np.load(folder/"rgb.npy",mmap_mode="r",allow_pickle=False)
        self.groups=np.load(folder/"groups.npy",allow_pickle=False)
        assert self.images.shape==(30231,80,80,3) and self.groups.shape==(30231,3)
        self.held=VALID if fold<0 else FOLDS[fold]
        self.train=[p for p in TRAIN if p not in self.held]
        assert set(self.held).isdisjoint(self.train)
        selected=np.isin(self.groups[:,0],self.train)
        self.states=self.groups[:,1]
        self.strata=[np.where(selected & (self.states==label))[0] for label in range(7)]
        self.validation=np.where(np.isin(self.groups[:,0],self.held))[0]
        self.count=int(selected.sum())

    def draw(self,rng,batch):
        # Half with no tongue. Equal representation of the five positive
        # classes. Random sampling with replacement across sequences.
        labels=rng.choice(7,batch,p=[.25,.25,.1,.1,.1,.1,.1])
        pixels=np.empty((batch,64,64,3),np.uint8)
        for i,label in enumerate(labels):
            if rng.random()<.125:
                p=int(rng.integers(0,100))
                e=rng.uniform(.23,1) if p>=50 else 0.
                image,label,_,_=render(rng,e)
            else:
                pool=self.strata[label]
                image=self.images[pool[rng.integers(len(pool))]]
            scale=rng.uniform(.67,1.12)
            m=cv2.getRotationMatrix2D((39.5,39.5),rng.uniform(-16,16),scale)
            m[:,2]+=rng.uniform(-5.6,5.6,2)-8.
            if rng.random()<.5:
                m[0]*=-1
                m[0,2]+=63
                if label in (3,4):
                    label=7-label
            m[1,0]+=rng.uniform(-.075,.075)
            im=cv2.warpAffine(image,m,(64,64),borderMode=cv2.BORDER_REPLICATE)
            if rng.random()<.13:
                im=cv2.GaussianBlur(im,(5,5),rng.uniform(.45,1.2))
            if rng.random()<.032:
                # Large object crossing the centre, with no assumed colour.
                colour=tuple(int(c) for c in rng.integers(30,220,3))
                cv2.ellipse(im,(31,32),(20,40),rng.uniform(-40,40),0,360,colour,-1)
                label=7
            pixels[i]=im
            labels[i]=label
        x=norm(pixels)
        def rand(c=1):
            return torch.rand(len(x),c,1,1)
        # Expose the secondary classifier to lighting, desaturation and
        # different camera white balances.
        gain=(.66+.64*rand())*(.73+.52*rand(3))
        x=torch.lerp(x,x.mean(1,keepdim=True),rand().square())*gain
        x+=torch.randn_like(x)*(.14*rand())
        return x.clamp(-3,3),torch.from_numpy(labels)


def score(net,data,batch):
    net.eval()
    all_scores=[]
    with torch.no_grad():
        for j in range(0,len(data.validation),batch):
            ids=data.validation[j:j+batch]
            a=np.stack([cv2.resize(data.images[q],(64,64),interpolation=cv2.INTER_LINEAR) for q in ids])
            x=norm(a)
            pred=net(torch.cat([x,x.flip(-1)])).reshape(2,-1)
            all_scores.append(pred.mean(0).numpy())
    values=np.concatenate(all_scores)
    labels=data.states[data.validation]
    return " ".join(f"{name} pass@0={np.mean(values[mask]>=0):.3f} pass@1={np.mean(values[mask]>=1):.3f}"
                    for name,mask in [("closed",labels==0),("open",labels==1),("visible",labels>=2)])


def main():
    cli=argparse.ArgumentParser()
    cli.add_argument("cache",type=Path)
    cli.add_argument("folder",type=Path)
    cli.add_argument("--epochs",type=int,default=26)
    cli.add_argument("--batch",type=int,default=96)
    cli.add_argument("--seed",type=int,default=907)
    cli.add_argument("--threads",type=int,default=3)
    cli.add_argument("--fold",type=int,choices=(-1,0,1,2),default=-1)
    cli.add_argument("--focus",action="store_true",help="Add local training targets and matched examples")
    args=cli.parse_args()
    if args.folder.resolve().is_relative_to(Path(__file__).resolve().parents[2]):
        cli.error("Choose a checkpoint directory outside the repository")
    args.folder.mkdir(exist_ok=True,parents=True)
    rng=np.random.default_rng(args.seed)
    torch.manual_seed(args.seed)
    torch.set_num_threads(args.threads)
    if args.focus:
        from focus import FocusNet, LocalExamples, blade_loss
        data=LocalExamples(args.cache,args.fold)
        model=FocusNet()
    else:
        data=Crops(args.cache,args.fold)
        model=Verifier()
    model=model.to(memory_format=torch.channels_last)
    ema=copy.deepcopy(model).eval().requires_grad_(False)
    opt=torch.optim.AdamW(model.parameters(),weight_decay=.01)
    steps=math.ceil(data.count/args.batch)
    schedule=torch.optim.lr_scheduler.OneCycleLR(opt,max_lr=.0028,
                                                  total_steps=steps*args.epochs,pct_start=.16)
    print(f"frames {data.count} held {len(data.validation)} params {sum(p.numel() for p in model.parameters())}")
    for epoch in range(1,args.epochs+1):
        start=time.monotonic()
        model.train()
        cost=0.
        for k in range(steps):
            x,state,*extra=data.draw(rng,args.batch)
            label=((state>=2)&(state<=6)).float()
            opt.zero_grad(set_to_none=True)
            logits,types,*location=model(x)
            bce=F.binary_cross_entropy_with_logits(logits,.98*label+.01,reduction="none")
            loss=(bce*(1.28-.28*label)).mean()+.30*F.cross_entropy(types,state,label_smoothing=.01)
            if args.focus:
                loss=loss+3.4*blade_loss(location[0],extra[0],state)
            loss.backward()
            opt.step()
            schedule.step()
            cost+=float(loss.detach())
            with torch.no_grad():
                alpha=max(.011,1/((epoch-1)*steps+k+1))
                for old,new in zip(ema.parameters(),model.parameters()):
                    old.lerp_(new,alpha)
                for old,new in zip(ema.buffers(),model.buffers()):
                    if old.is_floating_point():
                        old.lerp_(new,alpha)
                    else:
                        old.copy_(new)
        result=score(ema,data,args.batch)
        print(f"{epoch} {time.monotonic()-start:.1f}s train={cost/steps:.4f} {result}",flush=True)
        torch.save(ema.state_dict(),args.folder/"last.pt")
        if epoch in (8,14,20,args.epochs):
            torch.save(ema.state_dict(),args.folder/f"epoch{epoch}.pt")


if __name__=="__main__":
    main()
