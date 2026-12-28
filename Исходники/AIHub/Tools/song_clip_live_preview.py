"""Optional previews for the pinned SongClip workers and their existing sampler callbacks."""

from base64 import b64encode
from contextlib import contextmanager
import faulthandler
from importlib import import_module
from io import BytesIO
import json
import logging
import os
from pathlib import Path
import sys
from time import monotonic


class Preview:
    def __init__(self):
        self.last_frame = 0.0
        self.all_steps = os.getenv("LOPATA_SONG_CLIP_ALL_STEPS") == "1"
        self.warned = False

    def warn_once(self):
        if not self.warned:
            self.warned = True
            logging.warning("SongClip live preview failed; continuing generation.", exc_info=True)

    def send(self, kind, scene, pass_index, step, steps, decode):
        now = monotonic()
        if not self.all_steps and step not in (1, steps) and now - self.last_frame < .25:
            return
        try:
            frame = decode()
            if frame is None:
                return
            frame.thumbnail((192, 192))
            buffer = BytesIO()
            frame.save(buffer, format="JPEG", quality=75)
            if self.all_steps and buffer.tell() > 24 * 1024:
                frame.thumbnail((128, 128))
                buffer = BytesIO()
                frame.save(buffer, format="JPEG", quality=70)
            if buffer.tell() > 24 * 1024:
                return
            print("@song-clip-preview " + json.dumps({
                "kind": kind, "scene": scene, "pass": pass_index, "step": step, "steps": steps,
                "jpeg": b64encode(buffer.getvalue()).decode("ascii"),
            }, separators=(",", ":")), flush=True)
            self.last_frame = now
        except Exception:
            self.warn_once()

    @contextmanager
    def sampling(self, kind, scene, *, last_video_frame=False):
        import latent_preview

        prepare = latent_preview.prepare_callback
        pass_index = 0

        def prepare_with_preview(model, steps, output=None):
            nonlocal pass_index
            report = prepare(model, steps, output)
            pass_index += 1
            current_pass = pass_index
            try:
                layout = model.model.latent_format
                if layout.latent_rgb_factors is None:
                    return report
                decoder = latent_preview.Latent2RGBPreviewer(
                    layout.latent_rgb_factors, layout.latent_rgb_factors_bias, layout.latent_rgb_factors_reshape)
            except Exception:
                self.warn_once()
                return report

            def reveal(x0):
                # Comfy unpacks joint A/V for the callback. Use its video stream.
                visual = x0.tensors[0] if x0.is_nested else x0
                if visual.ndim not in (4, 5) or visual.shape[1] != len(layout.latent_rgb_factors):
                    return None
                if visual.ndim == 5:
                    frame = visual.shape[2] - 1 if last_video_frame else visual.shape[2] // 2
                    visual = visual[:, :, frame:frame + 1]
                return decoder.decode_latent_to_preview(visual)

            def callback(step, x0, x, total):
                report(step, x0, x, total)
                self.send(kind, scene, current_pass, step + 1, total, lambda: reveal(x0))

            return callback

        latent_preview.prepare_callback = prepare_with_preview
        try:
            yield
        finally:
            latent_preview.prepare_callback = prepare


def install_comfy_preview(worker, preview, *, pi_h3=False):
    if worker.__name__ == "song_clip_motion":
        class PreviewMotion(worker.NativeMotion):
            def generate(self, plan, master, previous, seed):
                with preview.sampling("scene", plan["index"], last_video_frame=True):
                    return super().generate(plan, master, previous, seed)
        worker.NativeMotion = PreviewMotion
    elif worker.__name__ == "song_clip_montage":
        class PreviewMontage(worker.NativeMontage):
            def generate_shot(self, shot, audio, images, prompt, seed):
                with preview.sampling("scene", shot["index"]):
                    return super().generate_shot(shot, audio, images, prompt, seed)
        worker.NativeMontage = PreviewMontage
    else:
        def with_storyboard_preview(base):
            class PreviewStoryboard(base):
                def card(self, prompt, reference, index, total):
                    with preview.sampling("card", index + 1):
                        return super().card(prompt, reference, index, total)

                def segment(self, first, last, prompt, seconds, index, total):
                    with preview.sampling("transition", index + 1):
                        return super().segment(first, last, prompt, seconds, index, total)
            return PreviewStoryboard

        if pi_h3:
            import song_clip_pi_h3 as pi_worker
            pi_worker.NativePiH3 = with_storyboard_preview(pi_worker.NativePiH3)
        else:
            worker.NativeGeek = with_storyboard_preview(worker.NativeGeek)


def run_h3_worker(worker, preview, source):
    from h3_native import NativeH3

    fragment = 0
    emit = worker.emit
    generate = NativeH3.generate

    def report(kind, **data):
        nonlocal fragment
        if kind == "pass":
            fragment = data["index"]
        emit(kind, **data)

    def generate_with_preview(self, item, parent=None):
        with preview.sampling("scene", fragment, last_video_frame=parent is not None):
            return generate(self, item, parent)

    # ProgressiveH3 inherits generate and provides its own sample method.
    worker.emit = report
    NativeH3.generate = generate_with_preview
    sys.argv = [worker.__file__, source]
    try:
        worker.main()
    finally:
        NativeH3.generate = generate
        worker.emit = emit


def sdxl_preview(latents):
    from PIL import Image
    from torch.nn.functional import linear

    # ComfyUI 426f5ee, comfy/latent_formats.py, SDXL's numeric RGB fit.
    weights = latents.new_tensor(((.3651, .4232, .4341), (-.2533, -.0042, .1068),
                                  (.1076, .1111, -.0362), (-.3165, -.2492, -.2188))).T
    bias = latents.new_tensor((.1084, -.0175, -.0011))
    rgb = linear(latents[0].movedim(0, -1), weights, bias)
    pixels = ((rgb + 1) * 127.5).clamp(0, 255).byte().cpu().numpy()
    return Image.fromarray(pixels)


def install_glitch_preview(worker, preview):
    background_class = worker.planned_background_class

    def plan_background(base, request):
        from pipeline import background_stills

        generate_images = background_stills._generate_images

        def generate(pipe, prompts, *, num_inference_steps, seeds=None, step_callback=None, **options):
            scene = 1

            def report(index, total, step, steps):
                nonlocal scene
                # Upstream derives each seed from the original keyframe index,
                # including when some earlier keyframes have been cached.
                scene = seeds[index] - request["seed"] + 1 if seeds is not None else index + 1
                if step_callback is not None:
                    step_callback(index, total, step, steps)

            def sample(**kwargs):
                original = kwargs.get("callback_on_step_end")
                if original is not None:
                    def callback(pipeline, step, time, data):
                        result = original(pipeline, step, time, data)
                        if (latents := result.get("latents")) is not None:
                            preview.send("background", scene, 1, step + 1, pipeline.num_timesteps,
                                         lambda: sdxl_preview(latents))
                        return result
                    kwargs["callback_on_step_end"] = callback
                return pipe(**kwargs)

            return generate_images(sample, prompts, num_inference_steps=num_inference_steps,
                                   seeds=seeds, step_callback=report, **options)

        background_stills._generate_images = generate
        return background_class(base, request)

    worker.planned_background_class = plan_background


def main():
    script, action, source = sys.argv[1:]
    if script not in ("song_clip_motion.py", "song_clip_montage.py", "song_clip_geek.py", "song_clip_glitch.py", "h3_worker.py"):
        raise ValueError("Unsupported SongClip preview worker.")
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    worker = import_module(Path(script).stem)
    if script != "song_clip_glitch.py":
        faulthandler.enable(file=sys.stderr)
        logging.basicConfig(level=logging.INFO, stream=sys.stderr,
                            format="%(asctime)s %(levelname)s %(message)s", force=True)
    preview = Preview()
    try:
        if script == "h3_worker.py":
            run_h3_worker(worker, preview, source)
            return 0
        request = json.loads(Path(source).read_text(encoding="utf-8-sig"))
        if script == "song_clip_glitch.py":
            install_glitch_preview(worker, preview)
            worker.run(request)
        else:
            install_comfy_preview(worker, preview, pi_h3=script == "song_clip_geek.py" and request["modelId"] == worker.PI_H3)
            if script == "song_clip_montage.py":
                worker.run(request, source)
            elif script == "song_clip_geek.py":
                worker.run(request, action)
            else:
                worker.run(request)
    except Exception as error:
        if script == "song_clip_glitch.py":
            cuda = getattr(sys.modules.get("torch"), "cuda", None)
            worker.emit("error", 0, str(error), type=worker.worker_error_type(error, getattr(cuda, "OutOfMemoryError", ())))
        elif script == "h3_worker.py":
            worker.emit("error", error=str(error), type=type(error).__name__)
        else:
            worker.emit("error", fraction=0, message=str(error), type=type(error).__name__)
        logging.exception("SongClip generation failed")
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
