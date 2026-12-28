"""Live Latent2RGB for the existing Deno worker, outside its saved generation contract."""

from base64 import b64encode
import faulthandler
from io import BytesIO
import json
import logging
import os
import math
from pathlib import Path
import sys
from time import monotonic


class PreviewSampler:
    def __init__(self, sampler):
        self.sampler = sampler
        self.scene = self.pass_index = 0
        self.last_frame = 0.0
        self.all_steps = os.getenv("LOPATA_SONG_CLIP_ALL_STEPS") == "1"
        self.warned = False

    def sample(self, noise, guider, sampler, sigmas, latent):
        import latent_preview

        prepare = latent_preview.prepare_callback
        self.pass_index += 1
        sample = latent["samples"]
        shape = (sample.tensors[0] if sample.is_nested else sample).shape

        def prepare_with_preview(model, steps, output=None):
            report = prepare(model, steps, output)
            try:
                layout = model.model.latent_format
                previewer = latent_preview.Latent2RGBPreviewer(
                    layout.latent_rgb_factors, layout.latent_rgb_factors_bias, layout.latent_rgb_factors_reshape)
            except Exception:
                self.warn_once()
                return report

            def callback(step, x0, x, total):
                report(step, x0, x, total)
                now = monotonic()
                if not self.all_steps and step and step + 1 != total and now - self.last_frame < .2:
                    return
                try:
                    video = x0.tensors[0] if x0.is_nested else x0
                    if video.ndim == 3 and video.shape[1] == 1 and len(shape) == 5:
                        video = video[:, :, :math.prod(shape[1:])].reshape(shape)
                    if video.ndim != 5 or video.shape[1] != 24:
                        return
                    frame = previewer.decode_latent_to_preview(video)
                    if self.all_steps:
                        frame.thumbnail((192, 192))
                    buffer = BytesIO()
                    frame.save(buffer, format="JPEG", quality=80)
                    if self.all_steps and buffer.tell() > 24 * 1024:
                        frame.thumbnail((128, 128))
                        buffer = BytesIO()
                        frame.save(buffer, format="JPEG", quality=70)
                    if buffer.tell() > 24 * 1024:
                        return
                    self.last_frame = now
                    print("@deno-preview " + json.dumps({
                        "scene": self.scene, "pass": self.pass_index, "step": step + 1, "steps": total,
                        "jpeg": b64encode(buffer.getvalue()).decode("ascii"),
                    }, separators=(",", ":")), flush=True)
                except Exception:
                    self.warn_once()

            return callback

        latent_preview.prepare_callback = prepare_with_preview
        try:
            return self.sampler.sample(noise, guider, sampler, sigmas, latent)
        finally:
            latent_preview.prepare_callback = prepare

    def warn_once(self):
        if not self.warned:
            self.warned = True
            logging.warning("Deno Latent2RGB preview failed; continuing sampling.", exc_info=True)


def main():
    worker, source = sys.argv[1:]
    run_montage = None
    if worker == "song_clip_deno_scene_turbo.py":
        from song_clip_deno_scene_turbo import SceneTurboDeno as Deno, montage, run_scene_montage as run_montage
    elif worker == "song_clip_deno_codecopsd.py":
        from song_clip_deno_codecopsd import CodecOpsdDeno as Deno, montage, run_codec_montage as run_montage
    elif worker == "song_clip_deno_sol.py":
        from song_clip_deno_sol import AcceleratedDeno as Deno, montage
    elif worker == "song_clip_deno_turbo.py":
        from song_clip_deno_turbo import TurboDeno as Deno, montage
    elif worker == "song_clip_ultra3.py":
        from song_clip_ultra3 import UltraDeno as Deno, montage, run_ultra_montage as run_montage
    elif worker == "song_clip_deno_ultra.py":
        from song_clip_deno_ultra import UltraDeno as Deno, montage, run_ultra_montage as run_montage
    elif worker == "song_clip_deno.py":
        from song_clip_deno import DenoMontage as Deno, montage
    else:
        raise ValueError("Unsupported Deno preview worker.")

    class DenoWithPreview(Deno):
        def __init__(self, request, job):
            super().__init__(request, job)
            self.sampler = PreviewSampler(self.sampler)

        def generate_shot(self, shot, audio, images, prompt, seed):
            self.sampler.scene = shot["index"]
            self.sampler.pass_index = 0
            return super().generate_shot(shot, audio, images, prompt, seed)

    logging.basicConfig(level=logging.INFO, stream=sys.stderr, format="%(asctime)s %(levelname)s %(message)s", force=True)
    faulthandler.enable(file=sys.stderr)
    try:
        request = json.loads(Path(source).read_text(encoding="utf-8-sig"))
        if run_montage is not None:
            run_montage(request, source, worker=DenoWithPreview)
        else:
            montage.NativeMontage = DenoWithPreview
            montage.run(request, source)
    except Exception as error:
        montage.emit("error", fraction=0, message=str(error), type=type(error).__name__)
        logging.exception("Deno RTX generation failed")
        return 1
    return 0


if __name__ == "__main__":
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    sys.exit(main())
