"""Propagate training-only manual landmarks locally, with bidirectional checks.
These are auxiliary, approximate supervision. Never treat them as test labels.
"""
from collections import Counter
from pathlib import Path
import cv2
import numpy as np
from dataset import TRAIN, SIDE
from motion_samples import get_anchors


def tracked_anchors(rgb, groups, people=TRAIN):
    assert set(people).issubset(TRAIN)
    manual = [m for m in get_anchors(groups) if groups[m[0],0] in people]
    result = {i:(lab,g) for i,lab,g in manual}
    distance = {i:0 for i,_,_ in manual}
    options = dict(winSize=(15,15),maxLevel=1,
                   criteria=(cv2.TERM_CRITERIA_COUNT | cv2.TERM_CRITERIA_EPS,16,.02))

    def channel(i):
        return cv2.cvtColor(rgb[i],cv2.COLOR_RGB2GRAY)

    for anchor,lab,g in manual:
        person = groups[anchor,0]
        assert person in TRAIN and lab in range(2,7)
        x,y,tx,ty,w,n = g
        seeds = np.array([[x,y],[tx,ty],[x-w*.43,y],[x+w*.43,y],
                          [tx*.79+x*.21,ty*.79+y*.21]],np.float32)
        for step in (-1,1):
            start = anchor
            prev = channel(start)
            initial = prev
            pts = seeds.copy()
            for hop in range(1,53):
                j = start + step
                if not (0 <= j < len(groups) and groups[j,0] == person and groups[j,1] == lab
                        and abs(groups[j,2]-groups[start,2]) <= 3):
                    break
                gray = channel(j)
                q,ok,e = cv2.calcOpticalFlowPyrLK(prev,gray,pts,None,**options)
                back,valid,_ = cv2.calcOpticalFlowPyrLK(gray,prev,q,None,**options)
                if (not ok.all() or not valid.all() or e.max()>22 or
                        np.linalg.norm(back-pts,axis=1).max()>1.45 or np.linalg.norm(q-pts,axis=1).max()>10):
                    break
                if hop%5 == 0:
                    # Reject tracks that drift from the manual mark.
                    direct,ok,e = cv2.calcOpticalFlowPyrLK(initial,gray,seeds,q.copy(),
                                      flags=cv2.OPTFLOW_USE_INITIAL_FLOW,**options)
                    if not ok.all() or e.max()>28 or np.max(np.linalg.norm(direct-q,axis=1))>3.75:
                        break
                    q=q*.54+direct*.46
                if not np.all((q>1) & (q<SIDE-1)):
                    break
                width=np.linalg.norm(q[2]-q[3])/.86
                root=.72*q[0]+.14*(q[2]+q[3])
                tip=.78*q[1]+.22*(q[4]-.21*root)/.79
                length=n+.77*(np.linalg.norm(tip-root)-np.hypot(x-tx,y-ty))
                if not (.74*w<width<1.26*w and .08*width<length<1.18*width
                        and .08*width<np.linalg.norm(tip-root)<1.19*width):
                    break
                if hop<distance.get(j,100):
                    result[j]=(lab,np.array([*root,*tip,width,length],np.float32))
                    distance[j]=hop
                prev,pts,start=gray,q,j
    return [(i,lab,g) for i,(lab,g) in sorted(result.items())]


if __name__=="__main__":
    import sys
    cache=Path(sys.argv[1])
    cv2.setNumThreads(1)
    landmarks=tracked_anchors(np.load(cache/"rgb.npy",mmap_mode="r"),np.load(cache/"groups.npy"))
    print("Approximate training-only anchors",len(landmarks),Counter(lab for _,lab,_ in landmarks))
