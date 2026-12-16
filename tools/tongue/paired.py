"""Optional paired, geometry-supervised tongue movement for training only.
Each pair keeps the aperture, skin and acquisition transform fixed while
varying the projected tongue. Neither partner is measured ground truth.
"""
import math
import cv2
import numpy as np
import torch
from torch.nn import functional as F
from motion_samples import X,Y,calibrate,render


def deformed(image,state,source,scale,angle):
    # Weighted two-point inverse warp with exact positions at the tip and
    # the mouth centre. Fade into the surrounding unmodified skin.
    x,y,tx,ty,w,n=source
    c,s=scale*math.cos(angle),scale*math.sin(angle)
    u=x+(tx-x)*c-(ty-y)*s
    v=y+(tx-x)*s+(ty-y)*c
    f=(u-x)**2+(v-y)**2
    a=(X-u)**2+(Y-v)**2
    b=(X-x)**2+(Y-y)**2
    mask=np.exp(-a/(.19*w*w))*np.minimum(1,b/np.maximum(.52*f,1.))
    out=cv2.remap(image,X+mask*(tx-u),Y+mask*(ty-v),cv2.INTER_LINEAR,
                  borderMode=cv2.BORDER_REPLICATE)
    g=np.array([x,y,u,v,w,n*scale],np.float32)
    return out,state,calibrate(state,g),g[:5]


def pair(data,rng):
    if data.broad and rng.random()<.31:
        from broad import broad
        return broad(data,rng)
    if rng.random()<(.68 if data.broad else .63):
        i,state,src=data.anchors[rng.integers(len(data.anchors))]
        side=rng.uniform(-.21,.21)
        a=deformed(data.images[i],state,src,rng.uniform(.48,.72),side)
        b=deformed(data.images[i],state,src,rng.uniform(.95,1.14),side)
        w=.85
    else:
        seed=int(rng.integers(0,2**31))
        dx,dy=rng.uniform(-1,1,2)
        a=render(np.random.default_rng(seed),rng.uniform(.12,.42),dx,dy,"plain")
        b=render(np.random.default_rng(seed),rng.uniform(.57,.99),dx,dy,"plain")
        w=1.
    return a,b,w


def insert(data,batch,rng):
    pixels,labels,values,weights,marks=batch
    n=len(labels)//10
    for k in range(n):
        low,high,w=pair(data,rng)
        x,y,_,_,span=high[-1]
        centre=np.array([x,y])
        scale=np.clip(64/(2.48*span),.61,1.17)*rng.uniform(.88,1.11)
        matrix=cv2.getRotationMatrix2D((float(x),float(y)),rng.uniform(-10,10),scale)
        matrix[:,2]+=31.5-centre+rng.uniform(-5,5,2)
        reflect=rng.random()<.5
        if reflect:
            matrix[0,:]*=-1
            matrix[0,2]+=63
        for j,(rgb,state,target,geo) in enumerate((low,high)):
            index=2*k+j
            if reflect:
                if state in (3,4):
                    state=7-state
                target[1]*=-1
            picture=cv2.warpAffine(rgb,matrix,(64,64),borderMode=cv2.BORDER_REPLICATE)
            pixels[index]=picture
            labels[index]=state
            values[index]=target
            weights[index]=w
            if geo is None:
                marks[index]=0
                continue
            for q in (0,2):
                point=matrix @ np.array([*geo[q:q+2],1])
                marks[index,q:q+2]=(point+.5)/64
            marks[index,4]=span*scale/64


def supervision(pred,target,state):
    n=pred.shape[0]//10*2
    estimate=pred[1:n:2,8]-pred[:n:2,8]
    real=target[1:n:2,0]-target[:n:2,0]
    order=F.smooth_l1_loss(estimate,real,beta=.17) if n else 0
    # Keep the measurement of a closed mouth separate from the five
    # directional classes, even when that mouth has strong contrast.
    positive=(state>=2)&(state<7)
    margin=pred[:,2:7].logsumexp(1)-pred[:,[0,1,7]].logsumexp(1)
    visibility=F.binary_cross_entropy_with_logits(margin,positive.float(),reduction="none")
    return order*.60+(visibility*torch.where(positive,.22,.66)).mean()
