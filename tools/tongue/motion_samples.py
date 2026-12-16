"""Manual visible tongue geometry and a procedural auxiliary training domain.
No identification, no audio, no user recordings. Positions are in square crops.
The intermediate motions are synthetic, never counted as ground-truth real frames.
"""
from pathlib import Path
import math
import cv2
import numpy as np
from dataset import SIDE, TRAIN

Y, X = np.mgrid[0:SIDE,0:SIDE].astype(np.float32)


def get_anchors(groups):
    path=Path(__file__).with_name("anchors.csv")
    rows=np.loadtxt(path,delimiter=",",comments="#",dtype=int)
    keys={tuple(g):i for i,g in enumerate(groups)}
    anchors=[]
    for p,state,f,x,y,w,tx,ty,n in rows:
        assert p in TRAIN and state in range(2,7)
        idx=keys[p,state,f]
        assert 0 < n <= 1.2*w and .1*w <= math.hypot(tx-x,ty-y) <= 1.2*w
        anchors.append((idx,int(state),np.array([x,y,tx,ty,w,n],np.float32)))
    return anchors


def calibrate(state,g):
    x,y,u,v,w,n=g
    # Extension is a projected visible length relative to drawn lip span. It
    # cannot, even in principle, measure metric tip depth under occlusion.
    dx=(u-x)/w
    dy=(y-v)/w
    out=float(np.clip((n/w-.045)/.80,.015,1))
    hor=np.clip(dx*1.5,-1,1)
    vert=np.clip((dy+.125)*1.64,-1,1)
    if state==2:
        vert*=.18
        hor*=.38
    elif state in (3,4):
        vert*=.55
    elif state in (5,6):
        hor*=.65
    return np.array([out,hor,vert],np.float32)


def bend(pix,state,geo,rng):
    # Local inverse deformation anchored near the manually marked tip. Keep
    # unmodified observations in the batch; every target is continuous.
    g=geo.copy()
    if rng.random()<.72:
        x,y,tx,ty,w,n=g
        extent=float(rng.uniform(.57,1.11))
        side=float(rng.uniform(-.17,.17))
        dx=(tx-x)*(extent-1)+side*(y-ty)
        dy=(ty-y)*(extent-1)+side*(tx-x)
        g[2:4]+=dx,dy
        g[5]*=extent
        r=max(7.,.37*w)
        influence=np.exp(-((X-g[2])**2+(Y-g[3])**2)/(r*r))
        pix=cv2.remap(pix,X-influence*dx,Y-influence*dy,cv2.INTER_LINEAR,borderMode=cv2.BORDER_REPLICATE)
    return pix,state,calibrate(state,g),g[:5]


def render(rng,out=None,sx=None,sy=None,kind=None):
    # Training images only. Jaws, teeth and distractors are independent of
    # tongue length. The production app never runs this generator.
    u=rng.uniform
    pick=lambda a,b:int(rng.integers(a,b))
    if out is None:
        out=u(.09,1) if rng.random() < .58 else 0.
    sx=u(-1,1) if sx is None else sx
    sy=u(-1,1) if sy is None else sy
    mag=max(1.,math.hypot(sx,sy))
    sx/=mag;sy/=mag
    x,y,w=pick(33,48),pick(31,49),pick(24,40)
    opening=u(.09,.36) if out else u(0,.42)
    skin=np.array([pick(100,240),0,0],dtype=float)
    skin[1:]=skin[0]*u(.55,.85),skin[0]*u(.45,.81)
    lip=skin*np.array([u(.72,1.24),u(.26,.9),u(.47,.97)])
    tongue=skin*np.array([u(.82,1.25),u(.4,.99),u(.6,1.22)])
    darkness=u(.22,.87)
    hole=skin*darkness*np.array([.58,.27,.38])
    light=1.+u(-.37,.37)*(X/SIDE-.5)+u(-.6,.6)*(Y/SIDE-.5)
    pic=(skin*light[:,:,None]).astype(np.float32)
    def oval(px,py,rx,ry,color,angle=0):
        cv2.ellipse(pic,(round(px),round(py)),(max(1,round(rx)),max(1,round(ry))),float(angle),0,360,
                    tuple(float(a) for a in color),-1)
    oval(x,y,w*.56,w*(opening+u(.07,.15)),lip)
    oval(x,y,w*.50,w*opening,hole)
    for side in (-1,1):
        oval(x+side*.22*w,y-w*(opening+.38),w*.09,w*.044,skin*.59,side*16)
    if opening>.11 and rng.random()<.58:
        oval(x,y-w*(opening-.055),w*.3,w*.065,skin*.09+u(121,211))
    kind = kind or ("plain" if out or rng.random()<.56 else "obstacle")
    if out:
        tx=x+sx*(.19+.50*out)*w
        ty=y+(.13+(.24-.66*sy)*out)*w
        width=w*u(.19,.29)*(.56+.44*out)
        length=math.hypot(tx-x,ty-y)
        angle=math.degrees(math.atan2(ty-y,tx-x))
        oval((x+tx)/2,(y+ty)/2,length*.49+width*.36,width,tongue*.66,angle)
        oval((x+tx)/2,(y+ty)/2,length*.49+width*.30,width*.90,tongue,angle)
        oval(tx*.85+x*.15-1,ty*.85+y*.15-2,width*.30,width*.14,tongue*1.21,angle)
        if max(abs(sx),abs(sy))<.34:
            lab=2
        elif abs(sx)>abs(sy):lab=4 if sx>0 else 3
        else:lab=5 if sy>0 else 6
        target=np.array([out,sx,sy],np.float32)
        geo=np.array([x,y,tx,ty,w],np.float32)
    else:
        lab=0 if opening<.06 else 1
        geo=None
        target=np.zeros(3,np.float32)
    if kind=="obstacle":
        lab=7
        oval(x+u(-8,8),y+u(0,8),u(6,23),u(19,44),
             [u(30,255),u(0,174),u(10,180)],u(-40,40))
        target[:]=0;geo=None
    pic=cv2.GaussianBlur(pic,(5,5),u(.48,1.25))
    pic=pic+17*(light[:,:,None]-1)+rng.normal(0,u(.4,4.6),(SIDE,SIDE,1))
    return np.clip(pic,0,255).astype(np.uint8),lab,target,geo
