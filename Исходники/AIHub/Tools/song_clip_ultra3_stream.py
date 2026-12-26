"""Avoid the double full-length GPU canvas in x1 release runs.
Only substitute the known source of Runner.run in this subprocess. Preserve the upstream
StreamingTAEBi encoder state and its flush, the padded area, all temporal context and noise.
"""

from pathlib import Path
import inspect, textwrap, hashlib


def sha(p):
    return hashlib.sha256(Path(p).read_bytes()).hexdigest()


SOURCE = "709248287adb6e20531324332294dfbe8df0af074384a83a267c103d2afa93be"


def transform(src):
    # Only supplying and collecting frames changes. No change to tile order, overlaps or CUDA kernels.
    start = "        clip = torch.stack([canvas_frame(t) for t in range(T_pad)], dim=2)"
    end = "        del clip"
    blend = "        sr = sr_sum / sr_w"
    finish = "    return list(out), dict("
    for marker in (start, end, blend, finish):
        if src.count(marker) != 1:
            raise RuntimeError("Unexpected source: " + marker)
    a, b, c, d = src.index(start), src.index(end) + len(end), src.index(blend), src.index(finish)
    if not a < b < c < d:
        raise RuntimeError("Unexpected code order")
    return (
        src[:a]
        + """        if opt.vae_mode!='stream' or opt.encoder!='tae' or opt.decoder not in ('lrdec','fc'):
            raise RuntimeError('V1 requires the release streaming pipeline')
        record=dict(name=str(case_name),shape=[T,T_pad,Hp,Wp],decoder=opt.decoder,seen=0,
                    avoidedStackBytes=T_pad*3*Hp*Wp*4,startBytes=torch.cuda.memory_allocated())
        __pipe_log.append(record)
        lq_canvas=torch.empty((3,T_pad,Hp,Wp),device='cpu',dtype=torch.float16) if opt.decoder=='lrdec' else None
        def supply():
            for n in range(T_pad):
                with torch.autocast('cuda',enabled=False):
                    frame=canvas_frame(n)
                    if lq_canvas is not None:
                        lq_canvas[:,n].copy_(frame[0].to(torch.float16))
                    record['seen']+=1
                yield frame[:,:,None]
        with torch.autocast('cuda',dtype=torch.bfloat16):
            raw=torch.cat(list(self.enc_vae.encode_stream(supply())),dim=2)
            z_lq=self.lnorm.norm(raw).float()
            del raw
        if record['seen']!=T_pad:raise RuntimeError('Short input')
        record.update(latents=int(z_lq.shape[2]),encoderPeak=torch.cuda.max_memory_allocated())
        print('STREAM',record,flush=True)"""
        + src[b:c]
        + """        sr=sr_sum.div_(sr_w)
    with timer('blend'):
        out=np.empty((T,H,W,3),dtype=np.uint8)
        for n in range(0,T,4):
            cut=sr[0,:,n:min(T,n+4),:H,:W]*0.5+0.5
            out[n:n+4]=(cut.clamp(0,1)*255).round().to(torch.uint8).permute(1,2,3,0).numpy()
        record['decoded']=T
"""
        + src[d:]
    )


def install(module):
    p = Path(module.__file__).resolve()
    if sha(p) != SOURCE:
        raise RuntimeError("Refuse an untested release")
    f = module.Runner.run
    if Path(inspect.getsourcefile(inspect.unwrap(f))).resolve() != p:
        raise RuntimeError("Already replaced")
    code = transform(textwrap.dedent(inspect.getsource(f)))
    info = dict(source=SOURCE, hook=sha(__file__), method=hashlib.sha256(code.encode()).hexdigest(), cases=[])
    space = dict(vars(module), __pipe_log=info["cases"])
    exec(compile(code, "<stream-Runner.run>", "exec"), space)
    module.Runner.run = space["run"]
    return info
