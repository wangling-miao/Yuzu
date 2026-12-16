"""Extra training domain. Independent control of teeth, lip shape and blade.

Only synthetic labels. A radial approximation of the tongue surface varies
width, shading, curvature, protrusion and foreshortening. These crops are
not used by the C# replay or by either real evaluation split.
"""
import cv2
import numpy as np

Y, X = np.mgrid[:80, :80].astype(np.float32)


def profile(rng):
    u = rng.uniform
    x, y, w = u(33, 47), u(32, 46), u(22, 43)
    dx = (X-x)/w
    dy = (Y-y)/w
    skin = u(67, 225)*np.array([1., u(.54, .94), u(.43, .83)], np.float32)
    lips = skin*np.array([u(.68, 1.14), u(.11, .86), u(.29, 1.02)])
    light = 1+u(-.3, .3)*dx+u(-.2, .2)*dy
    img = np.ones((80, 80, 3), np.float32)*skin
    visible = rng.random() < .62
    length = u(.13, 1.) if visible else 0
    opening = u(.055, .205) if visible else u(-.1, .32)
    arch = np.minimum(np.abs(dx/.5), 1)
    r = np.maximum(.0, 1-arch**u(1.4, 3.1))**u(.45, .9)
    seam = u(-.095, .055)*arch**1.7 + dx*u(-.05, .05)
    groove = np.exp(-dx**2/.009)
    top = seam - (max(0, opening)*.84-.024*groove)*r
    bottom = seam + max(0, opening)*r
    upper = top - r*(u(.03, .15)+.013*groove)
    lower = bottom + r*u(.04, .185)
    mask = (dy >= upper) & (dy < lower)
    img[mask] = lips*(.84+.22*np.sin((dy[mask]-upper[mask])*18))[:, None]
    inside = (dy > top) & (dy < bottom)
    img[inside] = lips*[.2, .135, .16]
    if opening <= .01:
        line = (arch < .96) & (np.abs(dy-seam) < u(.005, .024))
        img[line] = .32*lips
    # Tooth contours and lip creases have no statistical link to the target.
    for sign, edge in [(1, top), (-1, bottom)]:
        if rng.random() < .67:
            height = u(.026, .165)
            phase = np.abs(np.sin(dx*np.pi*7+u(-.3, .3)))
            m = inside & ((dy-edge)*sign < (height+.015*phase)*r) & (arch < u(.66, .98))
            img[m] = u(125, 248)*np.array([1., .976, .91])*(.83+.17*phase[m, None])
    if rng.random() < .9:
        for sign in [-1, 1]:
            shadow = np.exp(-((dx-sign*u(.12, .23))/.09)**2-((dy+u(.36, .6))/.044)**2)
            img *= 1-u(.26, .68)*shadow[:, :, None]
    geom = None
    label = int(opening > .01)
    target = np.zeros(3, np.float32)
    if visible:
        sx, sy = u(-1, 1), u(-1, 1)
        if rng.random() < .27:
            sx, sy = u(-.18, .18), u(-.24, .24)
        norm = max(float(np.hypot(sx, sy)), 1)
        sx, sy = sx/norm, sy/norm
        tipx = sx*(.14+.55*length)
        tipy = .043+(.47-.94*sy)*length*(1-.34*abs(sx))
        tipy = min(.99, tipy)
        # Curved elliptical cross-sections along a gradually tapering arc.
        rad = u(.135, .35)*(.56+.52*length)
        tone = skin*np.array([u(.68, 1.27), u(.25, .94), u(.44, 1.16)])
        px, py = .0, .0
        speed = max(.035, float(np.hypot(tipx, tipy)))
        ahead = min(speed*.63, rad*.71)
        tip = (1-ahead/speed)
        curve = u(-.14, .14)
        noise = rng.normal(0, .052, dx.shape)
        mask = np.zeros_like(dx, bool)
        relief = np.zeros_like(dx)
        for t in np.linspace(0, 1, 9, dtype=np.float32):
            px = t*tipx*tip + curve*t*(1-t)*tipy
            py = t*tipy*tip - curve*t*(1-t)*tipx
            rx = rad*(1+u(-.05, .045)-.1*t)
            rz = ahead*(.62+.38*t)
            along = ((dx-px)*tipx+(dy-py)*tipy)/speed
            across = ((dx-px)*tipy-(dy-py)*tipx)/speed
            d = (along/max(.045, rz))**2+(across/rx)**2
            q = d < 1
            z = np.sqrt(np.maximum(0, 1-d))*(.56+.44*t)
            mid = np.exp(-(across/.032)**2)
            relief[q] = np.maximum(relief[q], (z*(1-.32*mid))[q])
            mask |= q
        img[mask] = tone*(.55+.57*relief[mask, None]+noise[mask, None])
        if max(abs(sx), abs(sy)) < .37:
            label = 2
        elif abs(sx) > abs(sy):
            label = 4 if sx > 0 else 3
        else:
            label = 5 if sy > 0 else 6
        target[:] = length, sx, sy
        geom = np.array([x, y, x+tipx*w, y+tipy*w, w], np.float32)
        if not np.all((geom[:4] > 1) & (geom[:4] < 79)):
            return profile(rng)
    elif rng.random() < .33:
        # Bright red non-tongue objects, fingers or an occluded mouth.
        label = 7
        col = (u(95, 255), u(12, 135), u(30, 160))
        cv2.ellipse(img, (int(x+u(-8, 8)), int(y+u(-5, 12))),
                    (int(u(5, 20)), int(u(10, 49))), u(-75, 75), 0, 360, col, -1)
    img *= light[:, :, None]
    img += rng.normal(0, u(.5, 4), (80, 80, 1))
    img = cv2.GaussianBlur(img, (5, 5), u(.45, 1.16))
    return np.clip(img, 0, 255).astype(np.uint8), label, target, geom
