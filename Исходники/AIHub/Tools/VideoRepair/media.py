"""Private file protocol: invoked by the local, audited VideoRepair runtime."""
import json
import sys
import os
from pathlib import Path
from contextlib import closing
import cv2 as cv
import numpy as np

from vrp_video import probe, frames, encode, composite, fit, run, Preview, progress
from vrp_cut import snapshot, align, surface


def inspect(r):
    info=probe(r['Source'])
    Path(r['Dest']).write_text(json.dumps(info,allow_nan=False),encoding='utf-8')
    count=len(info['Times'])-1
    w,h=fit(info['Width'],info['Height'],160)
    strip=[]
    indices=np.linspace(0,count-1,min(count,20),dtype=int)
    if count<=480:
        # Short 4K clips often have only one keyframe. Decode them just once.
        wanted=set(indices)
        for i,im in enumerate(frames(r['Source'],0,count,info['Times'],(w,h))):
            if i in wanted:
                strip.append(im)
    else:
        for i in indices:
            strip.append(next(frames(r['Source'],int(i),int(i)+1,info['Times'],(w,h))))
    cv.imencode('.jpg',np.hstack(strip))[1].tofile(r['Strip'])


def preview(r):
    size=fit(r['Width'],r['Height'],1920)
    with closing(Preview(r['Dest'])) as out:
        for i,im in composite(r,0,len(r['Times'])-1,size,True):
            out.add(i,im)


def sample(r):
    i=r['First']
    im=next(composite(r,i,i+1))[1]
    x,y,a,b=r['Crop']
    h,w=im.shape[:2]
    region=im[round(y*h):round(b*h),round(x*w):round(a*w)]
    cv.imencode('.png',region)[1].tofile(r['Dest'])


def mux_args(r, info, video, begin, duration, *, trim, first_audio=False):
    ff=[r['Ffmpeg'],'-v','error','-nostdin','-n']
    if not trim and info['VideoDelay']:
        # The complete copy includes any audio before the first image.
        ff+=['-itsoffset',str(info['VideoDelay'])]
    ff+=['-i',str(video)]
    if trim:
        ff+=['-ss',str(begin+info['VideoDelay']),'-t',str(duration)]
    ff+=['-i',r['Source'],'-map','0:v:0','-map','1:a:0?' if first_audio else '1:a?',
         '-map_metadata','-1','-map_chapters','-1','-c:v','copy','-c:a','aac' if trim else 'copy',
         '-movie_timescale','90000']
    if trim and info['Audio']:
        # Preserve silence before a late track and after an early end, even for one frame.
        ff+=['-af',f'aresample=first_pts=0,apad=whole_dur={duration},atrim=duration={duration}']
    for i,lang in enumerate(info['AudioLanguages']):
        if first_audio and i:
            break
        if len(lang)==3 and lang.isascii() and lang.isalpha():
            ff+=[f'-metadata:s:a:{i}','language='+lang]
    return ff


def export(r):
    first,stop=r['First'],r['Stop']
    times=r['Times']
    begin=times[first]
    seq=[x-begin for x in times[first:stop+1]]
    info=probe(r['Source'])
    video=Path(r['Silent'])
    with encode(str(video),(r['Width'],r['Height']),r['Fps'],times=seq,crf=15) as put:
        for i,im in composite(r,first,stop):
            put(im)
            progress(i-first+1,stop-first)
    clip=first!=0 or stop!=len(times)-1
    ff=mux_args(r,info,video,begin,seq[-1],trim=clip)
    for k,v in r['Metadata'].items():
        ff+=['-metadata',k+'='+v]
    ff+=['-movflags','+faststart+use_metadata_tags',r['Dest']]
    try:
        run(ff)
    except RuntimeError:
        if clip or not info['Audio']:
            raise
        # The input may contain a codec unsupported by MP4.
        Path(r['Dest']).unlink(missing_ok=True)
        ff[ff.index('-c:a')+1]='aac'
        run(ff)
    final=probe(r['Dest'])
    if (len(final['Times'])!=len(seq) or final['Audio']!=info['Audio'] or
        max(abs(x-y) for x,y in zip(final['Times'],seq))>.002 or
        (final['Width'],final['Height']) != (r['Width'],r['Height'])):
        raise ValueError('VideoRepair.Timestamps')
    meta=json.loads(run([r['Ffprobe'],'-v','error','-of','json','-show_format',r['Dest']]))
    if meta['format']['tags'].get('LOPATA_VIDEO')!=r['Metadata']['LOPATA_VIDEO']:
        raise ValueError('VideoRepair.Metadata')


def proxy(r):
    src=r['Source']
    info=probe(src)
    w,h=fit(info['Width'],info['Height'],1920)
    times=info['Times']
    temp=Path(r['Dest']).with_suffix('.silent.mp4')
    try:
        with encode(str(temp),(w,h),info['Fps'],times=times,crf=20) as put:
            for i,im in enumerate(frames(src,0,len(times)-1,times,(w,h))):
                put(im)
                progress(i+1,len(times)-1)
        run(mux_args(r,info,temp,0,times[-1],trim=True,first_audio=True)+[r['Dest']])
    finally:
        temp.unlink(missing_ok=True)


def main(request):
    cv.setNumThreads(3)
    handlers=dict(inspect=inspect,preview=preview,sample=sample,export=export,proxy=proxy,
                  snapshot=snapshot,track=snapshot,align=align,surface=surface)
    handlers[request['Op']](request)


if __name__=='__main__':
    main(json.loads(Path(sys.argv[1]).read_bytes()))
