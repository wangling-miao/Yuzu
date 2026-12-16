"""Auxiliary training pairs with independently varied lip closure and blade width.
Backgrounds are train-only CC0 registered lip lines. These are simulations,
not ground truth measurements of tongue motion on video.
"""
import cv2
import numpy as np
from dataset import TRAIN
from motion_samples import X,Y

# participant, frame, lip line centre and apparent width at 80 pixels.
LIPS = [
    (1,10,44,36,32), (1,20,49,38,35), (2,20,38,40,32),
    (2,210,45,38,31), (3,10,42,45,29), (3,40,41,48,27),
    (5,20,41,47,35), (5,135,49,38,31), (6,20,45,35,33),
    (6,80,44,34,30), (8,10,39,34,32), (8,20,41,35,31),
    (10,10,42,35,30), (10,20,41,36,33), (10,170,40,39,32),
    (11,10,39,44,32), (11,170,39,44,34), (12,10,41,42,34),
    (12,20,42,42,34), (13,188,43,39,31), (15,10,41,36,35),
    (15,20,40,34,34), (17,10,40,35,36), (17,20,40,36,36)
]


def register(data):
    keys={tuple(g):i for i,g in enumerate(data.groups)}
    assert all(p in TRAIN for p,_,_,_,_ in LIPS)
    return [(keys[p,0,f],x,y,w) for p,f,x,y,w in LIPS]


def broad(data,rng):
    i,x,y,w=data.lines[rng.integers(len(data.lines))]
    src=data.images[i].astype(np.float32)
    u=rng.uniform
    # A short blade over the lower lip and one curling toward the nose
    # can cover a similar area. The opposite lip stays visible.
    sense=rng.choice([-1,1])
    sx=u(-.45,.45)
    sy=-sense*u(.46,.95)
    color=src[y-8:y+5,x-10:x+10].mean((0,1))
    color*=u(1.01,1.45)*np.array([1.05,u(.66,.97),u(.80,1.19)])
    a=(X-x)/w
    seam=u(-.095,.095)*a+u(-.40,.40)*a*a
    b=((Y-y)/w-seam)*sense
    span=u(.22,.48)
    gap=u(.002,.089)
    shade=rng.normal(0,.066,X.shape).astype(np.float32)
    curve=u(-.15,.15)
    roll=u(.44,.93)
    reach=u(.44,.84)
    softness=u(.45,1.1)
    def project(length):
        d=length*reach+gap
        t=np.clip((b+gap)/(d+gap),0,1)
        q=a-(sx*length*.63*t+curve*t*(1-t))
        radius=span*(.75+.25*length)
        oval=(q/radius)**2+(np.maximum(0,(t-1+roll)/roll))**2
        kernel=np.clip(8*(1-oval),0,1)*np.clip(26*(b+gap),0,1)*(b<d)
        light=.74+.40*np.maximum(0,1-oval)**.52+shade
        light-=.13*np.exp(-np.square(q/.027))
        light+=.16*np.exp(-np.square((q-.079)/.045)-np.square((t-.67)/.16))
        mask=cv2.GaussianBlur(kernel.astype(np.float32),(5,5),softness)
        shadow=np.clip(1+.48*(mask-cv2.GaussianBlur(mask,(9,9),2.5)),.63,1)
        frozen=src*((1-mask)*shadow)[:,:,None]
        out=frozen+color*(light*mask)[:,:,None]
        dx=sx*length*.63
        g=np.array([x,y,x+dx*w,y+sense*d*w,w],np.float32)
        return np.clip(out,0,255).astype(np.uint8),6 if sense==1 else 5,np.array([length,sx,sy],np.float32),g
    # Keep the same texture, camera and person for both sides of the
    # visibility decision. Otherwise memorized backgrounds predict presence.
    if rng.random()<.58:
        empty=(src.astype(np.uint8),0,np.zeros(3,np.float32),None)
        return empty,project(u(.4,.94)),.97
    return project(u(.25,.45)),project(u(.62,.96)),.92
