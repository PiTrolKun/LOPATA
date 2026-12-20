"""Motion-guided masks. Manual anchors remain exact, including empty frames."""
from hashlib import sha256
from pathlib import Path
from zipfile import BadZipFile
import cv2 as cv
import numpy as np


def paint(image, strokes, protect, full):
    h,w = image.shape[:2]
    canvas = np.full((h,w), 255 if full else 0, np.uint8)
    for s in strokes:
        if s['Protect'] != protect or not s['Points']:
            continue
        p = np.int32([[round(pt['X']*(w-1)),round(pt['Y']*(h-1))] for pt in s["Points"]])
        value = 0 if s["Subtract"] else 255
        rad = max(1, round(s['Radius'] * min(w,h)))
        if s['Tool']=='rect':
            cv.rectangle(canvas,p[0],p[-1],value,-1)
        elif s['Tool'] in ('lasso','polygon') and len(p)>2:
            cv.fillPoly(canvas,[p],value)
        elif s['Tool']=='point':
            # Constrain the colour-connected region to avoid a spill into the whole background.
            x,y = p[0]
            box = max(6*rad, min(w,h)//12)
            a,b = max(0,x-box),max(0,y-box)
            region = image[b:y+box+1,a:x+box+1]
            fill = np.zeros((region.shape[0]+2,region.shape[1]+2),np.uint8)
            cv.floodFill(cv.GaussianBlur(region,(5,5),0),fill,(int(x-a),int(y-b)),0,
                         (23,23,23),(23,23,23),cv.FLOODFILL_MASK_ONLY|cv.FLOODFILL_FIXED_RANGE|4)
            canvas[b:b+len(region),a:a+region.shape[1]][fill[1:-1,1:-1]!=0]=value
            cv.circle(canvas,(x,y),rad,value,-1)
        else:
            cv.polylines(canvas,[p],False,value,2*rad)
            for pt in (p[0],p[-1]):
                cv.circle(canvas,pt,rad,value,-1)
    return canvas


def carry(gray, initial, a, end, problems):
    step = 1 if end>a else -1
    motion = np.eye(3)
    current = initial
    lost = False
    h,w = initial.shape
    for i in range(a+step,end+step,step):
        prev, im = gray[i-step],gray[i]
        if lost or cv.absdiff(prev,im).mean()>60:
            lost = True
            problems.add(i)
            yield np.zeros_like(initial)
            continue
        region = cv.dilate(current,np.ones((13,13),np.uint8))
        points = cv.goodFeaturesToTrack(prev,140,.007,5,mask=region)
        matrix = None
        if points is not None and len(points)>=4:
            new,ok,_ = cv.calcOpticalFlowPyrLK(prev,im,points,None,winSize=(23,23))
            back,rev,_ = cv.calcOpticalFlowPyrLK(im,prev,new,None,winSize=(23,23))
            valid = ((ok*rev).ravel()>0) & (np.linalg.norm(back-points,axis=2).ravel()<2.)
            if valid.sum()>=4:
                matrix,inliers = cv.estimateAffinePartial2D(points[valid],new[valid],ransacReprojThreshold=2.5)
                if matrix is None or inliers.sum()<4 or not (.75<np.linalg.det(matrix[:,:2])<1.35):
                    matrix = None
        if matrix is None:
            problems.add(i)
        else:
            motion = np.vstack((matrix,[0,0,1])) @ motion
        current = cv.warpAffine(initial,motion[:2],(w,h))
        yield current


def follow(gray, marks, problems, cache=None):
    # A new anchor splits one interval. Recompute just its two neighbors.
    if not cache or not marks:
        return interpolate(gray, marks, problems)
    keys=sorted(marks)
    result=[None]*len(gray)
    bounds=sorted(set([0,*keys,len(gray)-1]))
    for a,b in zip(bounds,bounds[1:]):
        ends={i-a:marks[i] for i in (a,b) if i in marks}
        digest=sha256()
        for i,m in ends.items():
            digest.update(i.to_bytes(4,'little'))
            digest.update(m)
        for img in gray[a:b+1]:
            digest.update(img)
        path=Path(cache + f'-{a}-{b}.npz')
        key=digest.hexdigest()
        try:
            with np.load(path,allow_pickle=False) as data:
                if str(data['key'])==key:
                    block=data['frames']
                    if block.shape==(b-a+1,*gray[0].shape):
                        result[a:b+1]=list(block)
                        problems.update(a+int(i) for i in data['problems'])
                        continue
        except (OSError,ValueError,KeyError,EOFError,BadZipFile):
            pass
        local=set()
        block=interpolate(gray[a:b+1],ends,local)
        result[a:b+1]=block
        problems.update(a+i for i in local)
        temp=path.with_suffix('.tmp')
        try:
            with temp.open('wb') as stream:
                np.savez_compressed(stream,key=key,frames=np.stack(block),problems=sorted(local))
            temp.replace(path)
        except OSError:
            temp.unlink(missing_ok=True)
    for i,value in marks.items():
        result[i]=value
    return result


def interpolate(gray, marks, problems):
    if not marks:
        return [np.zeros_like(gray[0])]*len(gray)
    result = [None]*len(gray)
    keys = sorted(marks)
    for i in keys:
        result[i]=marks[i]
    for a,b in [(keys[0],0),(keys[-1],len(gray)-1)]:
        for i,m in zip(range(a-1 if b<a else a+1,b-1 if b<a else b+1,-1 if b<a else 1),
                       carry(gray,marks[a],a,b,problems)):
            result[i]=m
    for a,b in zip(keys,keys[1:]):
        if b<=a+1:
            continue
        left,right=marks[a],marks[b]
        if left.any():
            for i,m in enumerate(carry(gray,left,a,b-1,problems),a+1):
                result[i]=m
        if right.any():
            for n,m in enumerate(carry(gray,right,b,a+1,problems),1):
                i=b-n
                if result[i] is None or not result[i].any():
                    result[i]=m
                elif m.any():
                    # Interpolate signed distances instead of ghosting two silhouettes.
                    def field(v):
                        u = np.uint8(v>127)
                        return cv.distanceTransform(u,cv.DIST_L2,3) - cv.distanceTransform(1-u,cv.DIST_L2,3)
                    result[i]=np.uint8(field(result[i])*n+field(m)*(i-a)>0)*255
        for i in range(a+1,b):
            if result[i] is None:
                result[i]=np.zeros_like(left)
    return result


def masks(images, edit, cache=None):
    gray = [cv.cvtColor(im,cv.COLOR_BGR2GRAY) for im in images]
    start = edit["StartFrame"]
    manual = [a for a in edit['Anchors'] if start<=a['Frame']<edit['EndFrame']]
    problems=set()
    target,guard={},{}
    for a in manual:
        i=a['Frame']-start
        if a["Invisible"]:
            target[i]=np.zeros_like(gray[0])
        elif any(not s['Protect'] for s in a["Strokes"]):
            target[i]=paint(images[i],a["Strokes"],False,False)
        if any(s['Protect'] for s in a["Strokes"]):
            guard[i]=paint(images[i],a["Strokes"],True,False)
    if not target and edit['Method']!='model':
        raise ValueError("VideoRepair.NeedMask")
    change = follow(gray,target,problems,cache+'-edit' if cache else None) if target else [np.full_like(gray[0],255)]*len(images)
    protected=follow(gray,guard,problems,cache+'-keep' if cache else None)
    result=[]
    for m,p in zip(change,protected):
        alpha=cv.GaussianBlur(m,(0,0),max(1.,min(m.shape)*.003))
        result.append(cv.min(m,cv.min(alpha,255-p)))
    if not any(a.any() for a in result):
        raise ValueError("VideoRepair.NeedMask")
    return result,protected,sorted(start+i for i in problems)
