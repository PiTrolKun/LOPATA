"""Avoid the double full-length GPU canvas in x1 release runs.
Only substitute the known source of Runner.run in this subprocess. Preserve the upstream
StreamingTAEBi encoder state and its flush, the padded area, all temporal context and noise.
"""

from pathlib import Path
import inspect, textwrap, hashlib, json, os


def sha(p):
    return hashlib.sha256(Path(p).read_bytes()).hexdigest()


SOURCE = "709248287adb6e20531324332294dfbe8df0af074384a83a267c103d2afa93be"


MEMORY_FRACTION = 0.83
BLOCK = 16


def budget(cuda, device):
    free, total = cuda.mem_get_info(device)
    return dict(free=free, limit=int(total * MEMORY_FRACTION),
                allocated=cuda.memory_allocated(device), reserved=cuda.memory_reserved(device))


def portion(shape, memory):
    _, channels, frames, height, width = shape
    # The allocator can reuse free blocks inside its reservation. Count them only once.
    space = min(memory["limit"], memory["free"] + memory["reserved"]) - memory["allocated"]
    pixel = channels * height * width
    # FP16 upload, FP32 conversion and headroom for the decoder's live layer history.
    need = frames * pixel * 6 + max(256 << 20, height * width * 4096)
    return frames if space >= need else min(BLOCK, frames)


class _Frames:
    """The injection layers can ask for earlier frames across a block boundary."""

    def __init__(self, source, device, block):
        self.source, self.device, self.block = source, device, block
        self.shape = source.shape
        self.pages = {}
        self.copies = 0

    def __call__(self, index):
        index = min(index, self.shape[2] - 1)
        first = index // self.block * self.block
        if first not in self.pages:
            if len(self.pages) == 2:
                del self.pages[next(iter(self.pages))]
            # On the current CUDA stream the allocator can only reuse a page after its last read.
            self.pages[first] = self.source[:, :, first:first + self.block].to(self.device).float()
            self.copies += 1
        return self.pages[first][:, :, index - first]

    def close(self):
        self.pages.clear()
        self.source = None


def _decode(factory, model, latent, frames, torch):
    decoder = None
    try:
        decoder = factory(model, frames)
        result = []
        for i in range(latent.shape[2]):
            for image in decoder.decode(latent[:, :, i]):
                result.append(image[:, :, None].detach().cpu())
        for image in decoder.flush():
            result.append(image[:, :, None].detach().cpu())
        return torch.cat(result, dim=2)
    finally:
        # _InjState.q is a bound method on the decoder. Drop both sides of that cycle
        # on every exit, even with cyclic GC disabled or a traceback still alive.
        frames.close()
        if decoder is not None:
            decoder.lq_frame = None
            decoder.seq = None


def _event(phase, scene, tile, count, **extra):
    print("@motion " + json.dumps(dict(kind="vovr", phase=phase, index=int(scene), tile=tile,
                                        tiles=count, childPid=os.getpid(), **extra)), flush=True)


def _decode_source(body):
    release = "    del z_lq, noise, z_sum, weight_sum"
    start = "                lq_tile = None"
    end = "                decoded = decoded.float()"
    done = "                del z_tile, decoded, lq_tile"
    for marker in (release, start, end, done):
        if body.count(marker) != 1:
            raise RuntimeError("Unexpected decoder source: " + marker)
    body = body.replace(release, release + ", lq")
    body = body[:body.index(start)] + """                number = yi * len(xs) + xi + 1
                memory = __budget(torch.cuda, device)
                __event('tile-start', case_name, number, tile_count, **memory)
                if lq_canvas is None:
                    with torch.autocast('cuda', dtype=torch.bfloat16):
                        decoded = codec_decode(self.dec_vae, z_tile, opt.vae_mode)
                    block = copies = 0
                else:
                    source = lq_canvas[None, :, :, y0:y0 + th, x0:x0 + tw]
                    block = __portion(source.shape, memory)
                    frames_in = __frames(source, device, block)
                    with torch.autocast('cuda', dtype=torch.bfloat16):
                        decoded = __decode(StreamingLRDecoder, self.dec_vae.m, z_tile, frames_in, torch)
                    copies = frames_in.copies
                    del frames_in, source
""" + body[body.index(end):]
    return body.replace(done, """                del z_tile, decoded
                __event('tile-done', case_name, number, tile_count, block=block, copies=copies,
                        padded=T_pad, **__budget(torch.cuda, device))""")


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
        + _decode_source(src[b:c])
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
    space = dict(vars(module), __pipe_log=info["cases"], __budget=budget, __portion=portion,
                 __frames=_Frames, __decode=_decode, __event=_event)
    exec(compile(code, "<stream-Runner.run>", "exec"), space)
    module.Runner.run = space["run"]
    return info
