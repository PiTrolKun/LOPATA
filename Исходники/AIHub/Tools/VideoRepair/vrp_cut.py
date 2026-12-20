"""Short model windows at 24 fps and frame-for-frame return into the source."""
from contextlib import closing
import bisect
import json
import math
from pathlib import Path
import cv2 as cv
import numpy as np
from vrp_video import composite, frames, fit, progress, encode, Preview
from vrp_masks import masks


def selection(t, first, begin, end, count):
    # Assign at least one 24 Hz sample to a very short edit, including the final frame.
    lo = min(count-1, math.ceil((t[begin]-t[first])*24-1.e-6))
    hi = min(count-1, math.ceil((t[end]-t[first])*24-1.e-6)-1)
    if lo > hi:
        lo = hi = min(count-1,round((t[begin]-t[first])*24))
    return lo,hi


def snapshot(r):
    edit=r['Edit']
    begin,end=edit['StartFrame'],edit['EndFrame']
    first,stop=r['First'],r['Stop']
    t=r['Times']
    if not (0<=first<=begin<end<=stop<len(t)) or t[end]-t[begin]>10.001:
        raise ValueError("VideoRepair.Length")
    size=fit(r['Width'],r['Height'],960)
    images=[]
    for i,im in composite(r,first,stop,size):
        images.append(im)
        progress(i-first+1,stop-first)
    matte,guard,uncertain=masks(images[begin-first:end-first],edit,r.get('Cache'))
    if r['Op']=='track':
        with closing(Preview(r['Dest'])) as output:
            for i,(m,g) in enumerate(zip(matte,guard)):
                overlay=np.zeros((*m.shape,4),np.uint8)
                for mask,color in [(m,(190,220,15)),(g,(10,173,255))]:
                    contour=cv.morphologyEx(mask,cv.MORPH_GRADIENT,np.ones((3,3),np.uint8))
                    overlay[mask>30]=(*color,80)
                    overlay[contour>90]=(*color,255)
                output.add(i+begin,overlay,True)
        Path(r['Report']).write_text(json.dumps(uncertain),encoding='utf-8')
        return
    n=min(243,max(1,round((t[stop]-t[first])*24)))
    lo,hi=selection(t,first,begin,end,n)
    zero=np.zeros_like(matte[0])
    with encode(r['Dest'],size,crf=10) as video, encode(r['Mask'],size,mask=True) as cover:
        for i in range(n):
            pos=t[first]+i/24
            j=min(stop-1,bisect.bisect_right(t,pos+1.e-7)-1)
            if lo<=i<=hi:
                j=min(end-1,max(j,begin))
            video(images[j-first])
            cover(matte[j-begin] if begin<=j<end else zero)
    # Keep the native-rate matte for the return, even between model samples.
    with encode(r['Native'],size,mask=True) as put:
        for m in matte:
            put(m)


def surface(r):
    from vrp_surface import restore
    images=list(frames(r['Source']))
    matte=list(frames(r['Mask'],gray=True))
    with encode(r['Dest'],images[0].shape[1::-1]) as put:
        for i,im in enumerate(restore(images,matte,min(len(images)-1,r["Anchor"]))):
            put(im)
            progress(i+1,len(images))


def align(r):
    # A model frame may cover several original PTS. Interpolate only inside the edit.
    times=r['Times']
    start,end=r['Edit']['StartFrame'],r['Edit']['EndFrame']
    seq=list(frames(r['Source']))
    count=min(243,max(1,round((times[r['Stop']]-times[r['First']])*24)))
    lo,hi=selection(times,r['First'],start,end,count)
    if len(seq)!=count:
        raise ValueError("VideoRepair.Timestamps")
    with encode(r['Dest'],seq[0].shape[1::-1],crf=11) as put:
        for j in range(start,end):
            f=min(hi,max(lo,(times[j]-times[r['First']])*24))
            i=min(int(f),len(seq)-1)
            frac=min(1.,f-i)
            put(cv.addWeighted(seq[i],1.-frac,seq[min(i+1,len(seq)-1)],frac,0) if frac>1.e-6 else seq[i])
    if sum(1 for _ in frames(r['Dest']))!=end-start:
        raise ValueError("VideoRepair.Timestamps")
