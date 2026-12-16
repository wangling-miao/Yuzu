"""Training-only perturbations of light and the perioral surround.

Real capture crops can include a bright cheek, a shadow from a nose
or a beard. Randomize those cues independently of tongue presence and
position. Keep the central patch intact. Use the same transformation for
all seven states and for occlusions.
"""
import torch


def relight(images):
    x=torch.as_tensor(images,dtype=torch.float32)
    n,size=x.shape[:2]
    def rand(c=1):
        return torch.rand(n,1,1,c)
    coordinate=(torch.arange(size)+.5)/size
    xx=coordinate[None,None,:,None]
    yy=coordinate[None,:,None,None]
    # Analog gain and a slanted edge of light, independent of the label.
    ax,ay=rand()-.5,rand()-.5
    bias=3*(rand()-.5)
    field=(13*(ax*(xx-.5)+ay*(yy-.5))+bias).tanh()
    gain=(.70+.55*rand())*(1+field*.5*rand())
    x=x*gain
    # Never read training landmarks or labels to choose a boundary.
    w=.36+.23*rand()
    h=.32+.24*rand()
    cx=.42+.16*rand()
    cy=.44+.18*rand()
    d=((xx-cx)/w).square()+((yy-cy)/h).square()
    blend=((d-.54)*(.5+1.65*rand())).clamp(0,1)
    base=x.mean((1,2),keepdim=True)
    surround=base*(.46+1.44*rand())+(rand()-.36)*173
    surround=surround*(.84+.32*rand(3))*(1+.31*field)
    output=torch.lerp(x,surround,blend*(.43+.45*rand()))
    return torch.where(rand()<.62,output.clamp(0,255),torch.as_tensor(images,dtype=torch.float32))
