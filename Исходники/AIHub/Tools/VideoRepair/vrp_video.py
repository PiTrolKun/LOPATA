"""Indexed source reader, layer composition, and frame-accurate video writing."""
import bisect
import contextlib
from fractions import Fraction
import math
from pathlib import Path
import struct
import subprocess

import av
import cv2 as cv
import numpy as np


def progress(i, total):
    if i == total or i % max(1, total // 100) == 0:
        print("VRP", i, total, flush=True)


def run(args):
    p = subprocess.run([str(x) for x in args], capture_output=True, stdin=subprocess.DEVNULL,
                       creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    if p.returncode:
        raise RuntimeError(p.stderr.decode("utf8", "replace")[-1700:])
    return p.stdout


def probe(path):
    with av.open(path) as c:
        v = c.streams.video[0]
        pts = [(float(p.pts * v.time_base), float((p.duration or 0) * v.time_base))
               for p in c.demux(v) if p.pts is not None and p.size]
        pts.sort()
        fps = float(v.average_rate or v.guessed_rate or 24)
        if not pts or any(a[0] >= b[0] for a, b in zip(pts, pts[1:])):
            raise ValueError("VideoRepair.Timestamps")
        origin = pts[0][0]
        times = [max(0., t-origin) for t, _ in pts]
        times.append(times[-1] + (pts[-1][1] or 1/fps))
        audio = len(c.streams.audio)
        # ffmpeg input seeks are relative to the container, not the first displayed image.
        delay = max(0., origin - (c.start_time or 0) / av.time_base)
        languages = [a.metadata.get('language', '') for a in c.streams.audio]
    with av.open(path) as c:
        f = next(c.decode(video=0))
        w, h = f.width, f.height
        if f.rotation % 180:
            w, h = h, w
        return dict(Width=w, Height=h, Fps=fps, Times=times, Audio=audio, Origin=origin,
                    VideoDelay=delay, AudioLanguages=languages)


def fit(w, h, maximum):
    k = min(1., maximum / max(w, h))
    return max(2, round(w*k/2)*2), max(2, round(h*k/2)*2)


def frames(path, first=0, stop=None, times=None, size=None, gray=False):
    """Seek to a preceding keyframe and discard decoder preroll in presentation order."""
    with av.open(path) as c:
        v = c.streams.video[0]
        v.thread_count = 3
        start = v.start_time or 0
        if first and times is not None:
            c.seek(start + int(times[first] / v.time_base), stream=v, backward=True)
        for i, frame in enumerate(c.decode(v)):
            if times is not None and frame.pts is not None:
                t = float((frame.pts - start) * v.time_base)
                i = bisect.bisect_right(times, t + .00001)-1
            if i < first:
                continue
            if stop is not None and i >= stop:
                break
            rot = frame.rotation // 90
            target = size[::-1] if rot % 2 and size else size
            im = frame.to_ndarray(format="gray" if gray else "bgr24",
                                  **(dict(width=target[0], height=target[1]) if target else {}))
            yield np.ascontiguousarray(np.rot90(im, rot)) if rot else im


@contextlib.contextmanager
def encode(path, size, fps=24, mask=False, times=None, crf=14):
    with av.open(path, 'w') as c:
        v = c.add_stream("ffv1" if mask else "libx264", rate=Fraction(fps).limit_denominator(10000))
        v.width, v.height = size
        v.thread_count = 4
        v.pix_fmt = "gray" if mask else ("yuv444p" if any(n%2 for n in size) else "yuv420p")
        tb = Fraction(1, 90000)
        if times is not None:
            v.codec_context.time_base = v.time_base = tb
        if not mask:
            v.options = dict(preset="veryfast", crf=str(crf), bf="0")
        count = 0

        def mux(packets):
            for packet in packets:
                if times is not None:
                    i = bisect.bisect_right(times, float(packet.pts*packet.time_base)+.00001)-1
                    packet.duration = max(1, round((times[i+1]-times[i])/packet.time_base))
                c.mux(packet)

        def put(image):
            nonlocal count
            f = av.VideoFrame.from_ndarray(image, format="gray" if mask else "bgr24")
            if times is not None:
                f.pts, f.time_base = round(times[count]/tb), tb
            mux(v.encode(f))
            count += 1
        yield put
        mux(v.encode())
        if not count or times is not None and count != len(times)-1:
            raise ValueError("VideoRepair.Timestamps")


class Preview:
    """A sparse, random access stream of JPEG patches, or transparent PNG masks."""
    def __init__(self, path):
        self.file = open(path, "wb")

    def add(self, i, image, mask=False):
        data = cv.imencode(".png" if mask else ".jpg", image, [] if mask else [cv.IMWRITE_JPEG_QUALITY, 95])[1]
        self.file.write(struct.pack("<ii", i, len(data)))
        self.file.write(data)

    def close(self):
        self.file.close()


def blend(frame, layer, mask):
    h, w = frame.shape[:2]
    x, y, mw, mh = cv.boundingRect(mask)
    if not mw:
        return
    if mask.shape != (h,w):
        mask = cv.resize(mask, (w,h))
        x, y, mw, mh = cv.boundingRect(mask)
    if not mw:
        return
    if layer.shape != frame.shape:
        layer = cv.resize(layer, (w,h), interpolation=cv.INTER_CUBIC)
    roi = np.s_[y:y+mh, x:x+mw]
    a = mask[roi].astype(np.float32) / 255.
    cv.blendLinear(layer[roi], frame[roi], a, 1.-a, frame[roi])


def composite(r, first, stop, size=None, only_changes=False):
    streams = []
    cuts = {first, stop}
    for l in r["Layers"]:
        start, end = max(first,l["Start"]), min(stop,l["End"])
        if start >= end:
            continue
        cuts.update([start,end])
        off = start-l["Start"]
        streams.append((start,end,frames(l["Video"],off),frames(l["Mask"],off,gray=True)))
    cuts = sorted(cuts)
    for a,b in zip(cuts,cuts[1:]):
        if only_changes and not any(i<=a<j for i,j,*_ in streams):
            continue
        reader = frames(r["Source"],a,b,r["Times"],size)
        for i in range(a,b):
            im = next(reader)
            for start,end,video,alpha in streams:
                if start<=i<end:
                    blend(im,next(video),next(alpha))
            yield i,im
