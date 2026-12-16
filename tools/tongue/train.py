"""Fit a tiny RGB tongue detector to participant-disjoint CC0 mouth crops.
The released labels are seven broad states, not measured protrusion distances.
The three motion outputs are separate, signed continuous estimates.
"""
import argparse
import math
from pathlib import Path
import time
import copy
import cv2
import numpy as np
import torch
from torch import nn
from torch.nn import functional as F
from dataset import TRAIN, VALID, SIDE
from motion_samples import get_anchors, bend, render

cv2.setNumThreads(1)
N = 64
VECTORS = np.array([(0,0,0),(0,0,0),(.54,0,0),(.79,-.93,0),
                    (.79,.93,0),(.76,0,.88),(.82,0,-.9),(0,0,0)], np.float32)


def layer(i, o, stride=1):
    return nn.Sequential(nn.Conv2d(i, o, 3, stride=stride, padding=1, bias=False),
                         nn.BatchNorm2d(o), nn.ReLU())


class Net(nn.Module):
    def __init__(self):
        super().__init__()
        self.features = nn.Sequential(layer(3,12,2),layer(12,16),layer(16,24,2),layer(24,24),
                                      layer(24,32,2),layer(32,40),layer(40,48,2),layer(48,64),
                                      layer(64,64,2))
        self.readout = nn.Sequential(nn.Flatten(), nn.Linear(256,96), nn.ReLU(), nn.Dropout(.17),
                                     nn.Linear(96,16))

    def forward(self,x):
        return self.readout(self.features(x))


def norm(batch):
    x = torch.as_tensor(batch,dtype=torch.float32)
    x = x - x.mean(dim=(1,2),keepdim=True)
    x = x * torch.rsqrt(x.square().mean(dim=(1,2,3),keepdim=True) + 196)
    return x.clamp(-3,3).permute(0,3,1,2)


class Data:
    def __init__(self,cache):
        self.images = np.load(cache / "rgb.npy",mmap_mode="r",allow_pickle=False)
        self.groups = np.load(cache / "groups.npy",allow_pickle=False)
        assert len(self.images)==len(self.groups)==30231
        self.train = self.subset(TRAIN)
        self.val = self.subset(VALID)
        self.anchors = get_anchors(self.groups)
        self.geometry = False
        self.flow = False
        self.spatial = False
        self.profile = False
        self.paired = False
        self.broad = False
        self.surround = False

    def prepare_flow(self):
        from flow import tracked_anchors
        marks=tracked_anchors(self.images,self.groups)
        self.anchors=marks
        self.flow=True
        self.geometry=True
        print("Local training anchors",len(marks))

    def subset(self,people):
        return np.nonzero(np.isin(self.groups[:,0],people))[0]

    def get(self,idx,rng):
        lab = int(self.groups[idx,1])
        truth = VECTORS[lab].copy()
        image = self.images[idx]
        geom_weight = .20 if self.spatial else .105 if self.flow else .18
        geo = None
        rand = rng.random()
        if self.profile and rand < .16:
            from articulation import profile
            image,lab,truth,geo = profile(rng)
            geom_weight = 1.0
        elif self.geometry and rand < (.27 if self.profile else .19 if self.flow else .14):
            image,lab,truth,geo = render(rng)
            geom_weight = 1.0
        elif self.geometry and rand < (.46 if self.profile else .41 if self.flow else .32):
            choice,lab,g = self.anchors[rng.integers(len(self.anchors))]
            image,lab,truth,geo = bend(self.images[choice],lab,g,rng)
            geom_weight = .90
            if self.spatial:
                # Bent intermediate directions are only partly informed by
                # the sequence label, and their lengths come from geometry.
                truth[1:]=.76*truth[1:]+.24*VECTORS[lab,1:]
        elif rand > .92:
            # Non-mouth crops and severe occlusions are a distinct abstention class.
            side = int(rng.integers(1,10))
            image = cv2.resize(rng.integers(0,256,(side,side,3),dtype=np.uint8),(SIDE,SIDE))
            for _ in range(3):
                center = tuple(int(v) for v in rng.integers(12,68,2))
                axes = tuple(int(v) for v in rng.integers(4,40,2))
                color = tuple(int(v) for v in rng.integers(0,256,3))
                cv2.ellipse(image, center, axes, float(rng.uniform(-60,60)),0,360,color,-1)
            truth = VECTORS[7].copy()
            lab=7
        if self.flow and .83 < rand <= .92:
            # Partial foreground occlusion independent of teeth, lips and jaw.
            # Covers the lip centre and/or the projected tip. Other classes
            # receive the same photometric and geometric transformations.
            image=image.copy()
            center=tuple(int(i) for i in rng.integers(34,47,2))
            rx,ry=int(rng.integers(13,33)),int(rng.integers(23,54))
            col=tuple(int(i) for i in rng.integers(8,252,3))
            if rng.random()<.57:
                sx=image[rng.integers(1,15),rng.integers(1,15)].astype(float)
                col=tuple(int(x) for x in np.clip(sx*rng.uniform(.75,1.2),0,255))
            cv2.ellipse(image,center,(rx,ry),float(rng.uniform(-80,80)),0,360,col,-1)
            image=cv2.GaussianBlur(image,(5,5),rng.uniform(.52,1.7))
            truth=VECTORS[7].copy()
            lab,geo=7,None
        if rng.random() < .5:
            image = image[:,::-1]
            if lab in (3,4):
                lab = 7-lab
            truth[1] *= -1
            if geo is not None:
                geo[0:4:2] = SIDE-1-geo[0:4:2]
        theta = rng.uniform(-14,14)
        scale = rng.uniform(.85,1.41)
        tx = rng.uniform(-.068,.068)
        ty = rng.uniform(-.077,.077)
        if self.flow and geo is not None and rng.random()<.56:
            # Registration close to what the landmark-based camera crop uses.
            scale=np.clip(SIDE/(2.48*geo[4]),.78,1.52)*rng.uniform(.89,1.09)
            tx+=np.clip((39.5-geo[0])*scale/SIDE,-.24,.24)
            ty+=np.clip((39.5-geo[1])*scale/SIDE,-.24,.24)
        transform = cv2.getRotationMatrix2D((39.5,39.5),theta,scale*N/SIDE)
        transform[:,2] += (N-SIDE)*.5 + N*np.array([tx,ty])
        output = cv2.warpAffine(image,transform,(N,N),flags=cv2.INTER_LINEAR,borderMode=cv2.BORDER_REPLICATE)
        if self.spatial and rng.random()<.38:
            # Simulate off-axis foreshortening and variable camera distances.
            scale_x=rng.uniform(.78,1.18)
            scale_y=rng.uniform(.78,1.18)
            transform[0,:]*=scale_x
            transform[1,:]*=scale_y
            transform[:,2]+=(1-np.array([scale_x,scale_y]))*(N-1)*.5
            output=cv2.warpAffine(image,transform,(N,N),flags=cv2.INTER_LINEAR,borderMode=cv2.BORDER_REPLICATE)
            if geo is not None:
                geo[4]*=scale_x
        if rng.random()<.18:
            output = cv2.GaussianBlur(output,(5,5),float(rng.uniform(.5,1.2)))
        elif rng.random()<.12:
            side=int(rng.integers(32,55))
            output = cv2.resize(cv2.resize(output,(side,side),interpolation=cv2.INTER_AREA),(N,N))
        marks = np.zeros(5,np.float32)
        if geo is not None:
            for j in (0,2):
                point = transform @ np.array([*geo[j:j+2],1])
                marks[j:j+2] = (point+.5)/N
            marks[4] = geo[4]*scale/SIDE
        return output,lab,truth,geom_weight,marks

    def batch(self,choices,rng):
        pixels = np.empty((len(choices),N,N,3), np.uint8)
        state = np.empty(len(choices), np.int64)
        actions = np.empty((len(choices),3),np.float32)
        weights = np.empty(len(choices),np.float32)
        marks = np.empty((len(choices),5),np.float32)
        for n,idx in enumerate(choices):
            pixels[n],state[n],actions[n],weights[n],marks[n] = self.get(idx,rng)
        if self.paired:
            from paired import insert
            insert(self,(pixels,state,actions,weights,marks),rng)
        if self.surround:
            from surround import relight
            pixels=relight(pixels)
        x = norm(pixels)
        count = len(x)
        def uniform(low,high,channels=1):
            return torch.empty(count,channels,1,1).uniform_(low,high)
        x = x * uniform(.72,1.3) * uniform(.72,1.28,3)
        x = torch.lerp(x,x.mean(1,keepdim=True),uniform(0,1)**3)
        x += torch.randn_like(x) * uniform(0,.18)
        return x.clamp(-3,3),torch.from_numpy(state),torch.from_numpy(actions),torch.from_numpy(weights),torch.from_numpy(marks)


def metrics(labels,logits,threshold=.86):
    prob = logits[:,:8].softmax(1).numpy()
    seen = (prob[:,2:7].sum(1)>threshold)
    positive = (labels>=2)&(labels<=6)
    prediction = 2+np.argmax(prob[:,2:7],axis=1)
    correct = seen & (prediction==labels)
    return (np.mean(seen[positive]),np.mean(seen[~positive]),np.mean(correct[positive]),
            np.mean(correct[seen&positive]) if (seen&positive).any() else 0)


def check(model,data,indices,bs):
    model.eval()
    with torch.no_grad():
        out = []
        for i in range(0,len(indices),bs):
            x=np.stack([cv2.resize(data.images[j],(N,N),interpolation=cv2.INTER_AREA)
                        for j in indices[i:i+bs]])
            out.append(model(norm(x)))
        scores=torch.cat(out)
    return metrics(data.groups[indices,1], scores)


def main():
    parser=argparse.ArgumentParser()
    parser.add_argument("cache",type=Path)
    parser.add_argument("out",type=Path)
    parser.add_argument("--epochs",type=int,default=20)
    parser.add_argument("--batch",type=int,default=96)
    parser.add_argument("--threads",type=int,default=4)
    parser.add_argument("--seed",type=int,default=482)
    parser.add_argument("--initial",type=Path)
    parser.add_argument("--geometry",action="store_true")
    parser.add_argument("--flow",action="store_true",help="Use propagated training geometry, occlusions and averaged weights")
    parser.add_argument("--spatial",action="store_true",help="Enable auxiliary spatial supervision")
    parser.add_argument("--profile",action="store_true",help="Additional procedural mouth surfaces and teeth")
    parser.add_argument("--paired",action="store_true",help="Projected length pairs and a harder visibility objective")
    parser.add_argument("--broad",action="store_true",help="Include varying blade widths and matched closed-lip negatives")
    parser.add_argument("--surround",action="store_true",help="Vary peripheral light and contrast independently of visibility")
    args=parser.parse_args()
    if args.broad and not args.paired:
        parser.error("--broad requires --paired")
    if args.paired and (not args.spatial or args.batch<10):
        parser.error("--paired requires --spatial and batch >= 10")
    if args.out.resolve().is_relative_to(Path(__file__).resolve().parents[2]):
        parser.error("Choose a checkpoint directory outside the repository")
    args.out.mkdir(exist_ok=True,parents=True)
    torch.set_num_threads(args.threads)
    torch.manual_seed(args.seed)
    rng=np.random.default_rng(args.seed)
    data=Data(args.cache)
    data.geometry=args.geometry
    if args.flow or args.spatial:
        data.prepare_flow()
    data.spatial=args.spatial
    data.profile=args.profile
    data.paired=args.paired
    data.broad=args.broad
    data.surround=args.surround
    if data.broad:
        from broad import register
        data.lines=register(data)
    if args.spatial:
        from spatial import SpatialNet, heat_loss
        model=SpatialNet()
    else:
        model=Net()
    model=model.to(memory_format=torch.channels_last)
    if args.initial:
        initial=torch.load(args.initial,map_location="cpu",weights_only=True)
        for name,dst in model.state_dict().items():
            if initial[name].shape!=dst.shape:
                dst[:len(initial[name])].copy_(initial[name])
                initial[name]=dst
        model.load_state_dict(initial)
    shadow=copy.deepcopy(model).eval().requires_grad_(False) if args.flow or args.spatial else None
    opt=torch.optim.AdamW(model.parameters(),lr=.002,weight_decay=.012)
    batches=math.ceil(len(data.train)/args.batch)
    rate=.00115 if args.profile else .002 if args.initial else .0035
    if args.paired and args.initial:
        rate=.00072 if args.broad else .00094
        if args.surround: rate=.00056
    schedule=torch.optim.lr_scheduler.OneCycleLR(opt,max_lr=rate,total_steps=args.epochs*batches,pct_start=.13)
    best=-1
    print("train",len(data.train),"valid",len(data.val),"parameters",sum(p.numel() for p in model.parameters()))
    for epoch in range(1,args.epochs+1):
        start=time.monotonic()
        ids=rng.permutation(data.train)
        model.train()
        loss_sum=0
        for i in range(0,len(ids),args.batch):
            x,states,target,weights,marks=data.batch(ids[i:i+args.batch],rng)
            opt.zero_grad(set_to_none=True)
            pred=model(x)
            auxiliary=0
            if args.spatial:
                pred,heat=pred
                auxiliary=heat_loss(heat,marks,states)
            cls=F.cross_entropy(pred[:,:8],states,label_smoothing=.015)
            reg=(F.smooth_l1_loss(pred[:,8:11],target,beta=.15,reduction="none").mean(1)*weights).mean()
            key=(F.smooth_l1_loss(pred[:,11:],marks,beta=.03,reduction="none").mean(1)*(marks[:,4]>0)).mean()
            loss=cls+reg*3+key*9+auxiliary*2.4
            if args.paired:
                from paired import supervision
                loss=loss+supervision(pred,target,states)
            loss.backward()
            opt.step()
            schedule.step()
            if shadow is not None:
                with torch.no_grad():
                    alpha=max(.009,1/(i//args.batch+1+(epoch-1)*batches))
                    for avg,new in zip(shadow.parameters(),model.parameters()):
                        avg.lerp_(new,alpha)
                    for avg,new in zip(shadow.buffers(),model.buffers()):
                        if avg.is_floating_point():
                            avg.lerp_(new,alpha)
                        else:
                            avg.copy_(new)
            loss_sum+=loss.item()
            if not i and epoch==1: print("first training batch in",round(time.monotonic()-start,3),"s")
        candidate=shadow if shadow is not None else model
        recall,false,correct,selective=check(candidate,data,data.val,args.batch)
        print(f"epoch {epoch} time {time.monotonic()-start:.1f}s loss {loss_sum/batches:.4f} "
              f"valid recall {recall:.3f} false {false:.4f} direction-all {correct:.3f} direction-seen {selective:.3f}",flush=True)
        metric=correct-.95*false+.12*recall
        if args.paired:
            metric-=.55*false
            if epoch in (1,5,10,16,24,32,40):
                torch.save(candidate.state_dict(),args.out/f"epoch{epoch}.pt")
        if metric>best:
            best=metric
            torch.save(candidate.state_dict(),args.out/"best.pt")
        torch.save(candidate.state_dict(),args.out/"last.pt")


if __name__=="__main__":
    main()
