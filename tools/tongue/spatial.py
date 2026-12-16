"""Optional training-only localization branch on an 8x8 feature map.
No landmark images or auxiliary operators are exported.
"""
import torch
from torch import nn
from torch.nn import functional as F


def conv(i,o,s=1):
    return nn.Sequential(nn.Conv2d(i,o,3,padding=1,stride=s,bias=False),nn.BatchNorm2d(o),nn.ReLU())


class SpatialNet(nn.Module):
    def __init__(self):
        super().__init__()
        self.stem=nn.Sequential(conv(3,16,2),conv(16,16),conv(16,24,2),conv(24,32),
                                conv(32,40,2),conv(40,48),conv(48,48))
        self.heat=nn.Sequential(conv(48,24),nn.Conv2d(24,3,1))
        self.features=nn.Sequential(conv(48,72,2),conv(72,80),conv(80,88,2))
        self.readout=nn.Sequential(nn.Flatten(),nn.Linear(352,128),nn.ReLU(),nn.Dropout(.19),nn.Linear(128,16))

    def forward(self,x):
        features=self.stem(x)
        output=self.readout(self.features(features))
        if self.training:
            return output,self.heat(features)
        return output


def heat_loss(heat,marks,state):
    grid=(torch.arange(8,dtype=heat.dtype,device=heat.device)+.5)/8
    gx=grid[None,None,:]
    gy=grid[None,:,None]
    x,y,u,v,w=[z[:,None,None] for z in marks.unbind(1)]
    def distance(px,py):
        return (gx-px).square()+(gy-py).square()
    dx=u-x
    dy=v-y
    t=(((gx-x)*dx+(gy-y)*dy)/(dx.square()+dy.square()+1e-4)).clamp(0,1)
    radius=(w*.225).clamp(.055,.14)
    point=lambda a,b:torch.exp(-distance(a,b)/.012)
    target=torch.stack([point(x,y),point(u,v),torch.exp(-distance(x+t*dx,y+t*dy)/(2*radius.square()))],1)
    exists=(w>0)
    target=target*exists[:,None]
    negative=(state<2)|(state==7)
    mask=(exists[:,0,0]|negative).float()[:,None,None,None]
    error=(heat.sigmoid()-target).square()*(1+6*target)
    return (error*mask).mean()
