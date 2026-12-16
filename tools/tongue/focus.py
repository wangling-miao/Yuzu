"""Supervise visible blade location in an independent RGB verifier.

No photos leave the input cache. Only the numeric weights and aggregate
measurements are used. This network can veto an observation, never create
a tongue or change the signed regression signals.
"""
import math

import cv2
import numpy as np
import torch
from torch import nn
from torch.nn import functional as F
from flow import tracked_anchors
from motion_samples import render, bend
from train import norm
from verifier import Crops, layer


class FocusNet(nn.Module):
    """Suppress illumination and background shortcuts at the patch level."""
    def __init__(self):
        super().__init__()
        self.encoder=nn.Sequential(
            layer(3,16,5,2),layer(16,24,3,2),layer(24,24),
            layer(24,32,3,2),layer(32,40),layer(40,48))
        self.location=nn.Sequential(layer(48,16),nn.Conv2d(16,1,1))
        self.aggregate=nn.Sequential(
            layer(48,56,3,2),layer(56,64),nn.AvgPool2d(2),
            nn.Flatten(),nn.Dropout(.20))
        self.margin=nn.Linear(256,1)
        self.subtype=nn.Linear(256,8)

    def forward(self,x):
        h=self.encoder(x)
        z=self.aggregate(h)
        if self.training:
            return self.margin(z).flatten(),self.subtype(z),self.location(h).squeeze(1)
        return self.margin(z)


class LocalExamples(Crops):
    def __init__(self,folder,fold):
        super().__init__(folder,fold)
        people=self.groups[:,0]
        self.pools={(p,c):np.where((people==p)&(self.states==c))[0]
                    for p in self.train for c in range(7)}
        assert all(len(ids) for ids in self.pools.values())
        # Only track training-fold examples. No motion is extrapolated
        # across people or between coarse state labels.
        self.marks=tracked_anchors(self.images,self.groups,people=self.train)
        self.lookup={idx:g for idx,_,g in self.marks}
        assert all(people[i] in self.train for i in self.lookup)

    def draw(self,rng,batch):
        n_out=batch//2
        labels=np.concatenate((rng.integers(0,2,n_out),rng.integers(2,7,batch-n_out)))
        pixels=np.empty((batch,64,64,3),np.uint8)
        marks=np.zeros((batch,5),np.float32)
        # Match subject frequencies in both classes even where recordings
        # are unbalanced. Include the same background at different poses.
        people=rng.choice(self.train,size=batch-n_out,replace=True)
        for i,label in enumerate(labels):
            person=people[i%(batch-n_out)]
            prob=rng.random()
            geo=None
            if prob<.11:
                out=rng.uniform(.22,1.) if label>=2 else 0.
                image,label,_,geo=render(rng,out,kind="plain")
            elif label>=2 and prob<.36:
                idx,label,g=self.marks[rng.integers(len(self.marks))]
                image,label,_,geo=bend(self.images[idx],label,g,rng)
            else:
                pool=self.pools[person,label]
                idx=pool[rng.integers(len(pool))]
                image=self.images[idx]
                if idx in self.lookup:
                    geo=self.lookup[idx][:5]

            # Include both loosely registered records and the tighter crop
            # around the lip corners used by the camera path.
            m=cv2.getRotationMatrix2D((39.5,39.5),rng.uniform(-16,16),rng.uniform(.68,1.08))
            m[:,2]+=rng.uniform(-5,5,2)-8
            if geo is not None and rng.random()<.56:
                x,y,_,_,width=geo
                scale=np.clip(64/(2.48*width),.64,1.19)*rng.uniform(.85,1.15)
                m=cv2.getRotationMatrix2D((float(x),float(y)),rng.uniform(-14,14),scale)
                m[:,2]+=31.5-np.array([x,y])+rng.uniform(-4.8,4.8,2)
            horizontal,vertical=rng.uniform(.86,1.14,2)
            m[0]*=horizontal
            m[1]*=vertical
            m[0,2]+=31.5*(1.-horizontal)
            m[1,2]+=31.5*(1.-vertical)
            if rng.random()<.5:
                m[0]*=-1
                m[0,2]+=63
                if label in (3,4):
                    label=7-label
            im=cv2.warpAffine(image,m,(64,64),borderMode=cv2.BORDER_REPLICATE)
            if rng.random()<.18:
                im=cv2.GaussianBlur(im,(5,5),rng.uniform(.5,1.2))
            if rng.random()<.046:
                colour=tuple(int(c) for c in rng.integers(25,230,3))
                cv2.ellipse(im,(31,32),(19,40),rng.uniform(-40,40),0,360,colour,-1)
                label=7
                geo=None
            if geo is not None:
                for j in (0,2):
                    marks[i,j:j+2]=(m@np.array([*geo[j:j+2],1])+.5)/64
                marks[i,4]=geo[4]*math.hypot(*m[0,:2])/64
            labels[i]=label
            pixels[i]=im
        # Fast local contrast augmentation. The shallow branch learns to
        # distinguish a blade from teeth, lip boundaries and oral shadow.
        x=norm(pixels)
        def rand(c=1):
            return torch.rand(batch,c,1,1)
        hp=F.avg_pool2d(x,9,stride=1,padding=4,count_include_pad=False)
        x=x+(x-hp)*(.98*rand()-.37)
        # Lipstick, beard shadows and white balance can dominate these
        # small crops. Vary chroma along a random colour axis, including
        # intensity inversions. This augmentation never runs on the camera.
        grey=x.mean(1,keepdim=True)
        chroma=x-grey
        contrast=(chroma*(rand(3)-.5)).sum(1,keepdim=True)
        x=grey+chroma*((1-rand().square())*(.77+1.3*rand()))+1.25*contrast
        x*=((.65+.78*rand())*(.72+.56*rand(3)))
        # Camera white balance, background contrast and sensor noise
        # should not carry class evidence.
        x+=torch.randn_like(x)*(.15*rand())
        return x.clamp(-3,3),torch.from_numpy(labels),torch.from_numpy(marks)


def blade_loss(logits,markers,labels):
    # Soft foreground support down the axis of a visible tongue. Coarse
    # positive labels without geometry are ignored here. A closed mouth,
    # the oral cavity and an occluder have zero target everywhere.
    grid=(torch.arange(8,dtype=logits.dtype,device=logits.device)+.5)/8
    x,y,tx,ty,w=[v[:,None,None] for v in markers.unbind(1)]
    gx,gy=grid[None,None,:],grid[None,:,None]
    ux,uy=tx-x,ty-y
    t=(((gx-x)*ux+(gy-y)*uy)/(ux.square()+uy.square()+1e-4)).clamp(.32,.95)
    r=(w*.18).clamp(.048,.105)
    d=(gx-x-t*ux).square()+(gy-y-t*uy).square()
    foreground=(w>0)
    mask=torch.exp(-d/(2*r.square()))*foreground
    use=foreground|((labels<2)|(labels==7))[:,None,None]
    return ((logits.sigmoid()-mask).square()*(1+6*mask)*use).mean()
