"""Opt-in 12-step SOL profile for the SongClip Deno RTX worker."""

import faulthandler
import gc
import json
import logging
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from song_clip_deno import LATENT_MODEL, SAGE_KERNEL, pass_sigmas, sample_deno_pass
from song_clip_deno_lipsync import DenoLipSync
from song_clip_deno_sol import AcceleratedDeno, montage


class TurboDeno(AcceleratedDeno):
    def generate_shot(self, shot, audio, images, prompt, seed):
        from comfy_extras.nodes_lt import LTXVConcatAVLatent, LTXVSeparateAVLatent

        frame_plan = montage.shot_frames(shot)
        profiles = [(8, 512, 288), (2, 768, 448), (2, 1024, 576)]
        if self.request["width"] < self.request["height"]:
            profiles = [(steps, height, width) for steps, width, height in profiles]
        total_steps = sum(steps for steps, _, _ in profiles)
        if self.request["steps"] != total_steps:
            raise ValueError("Invalid Deno RTX turbo step count.")
        _, width, height = profiles[0]
        with self.torch.cuda.device(self.device), self.torch.no_grad():
            self.clip = self.nodes.CLIPLoader().load_clip(self.request["encoder"], "minimax", "default")[0]
            conditioning, latent = tuple(self.encode.execute(
                self.clip, prompt, width, height, frame_plan["rawFrames"], "match", self.video_vae, self.audio_vae,
                ref_images={f"ref_image_{index}": image for index, image in enumerate(images)},
                ref_audios={"ref_audio_0": audio},
            ))
            lipsync = DenoLipSync.for_shot(self.request, shot, audio, latent, self.audio_vae, turbo=True)
            self.clip = None
            self.memory.unload_all_models()
            gc.collect()
            self.memory.soft_empty_cache()
            self.model = self.shift.execute(self.nodes.UNETLoader().load_unet(self.request["model"], "default")[0], 12.0, 3.0)[0]
            if lipsync is not None:
                self.model = lipsync.attach(self.model)
            sage_before = self.sage_calls
            sparse_before = self.sparse_calls
            if self.sage_patch is not None:
                self.model = self.sage_patch.patch(self.model, SAGE_KERNEL, False)[0]
            noise = self.noise.get_noise(seed)[0]
            guider = self.guider.get_guider(self.model, conditioning)[0]
            sigmas = self.scheduler.get_sigmas(self.model, "simple", total_steps, 1.0)[0]
            sampler = self.sampler_select.get_sampler("res_multistep")[0]
            start = 0
            for steps, width, height in profiles:
                if start:
                    video, sound = LTXVSeparateAVLatent.execute(latent)
                    video = self.upscaler.MinimaxH3LatentUpscaler3D.execute(
                        video, LATENT_MODEL,
                        {"mode": self.upscaler.UpscaleMode.TARGET_DIMENSIONS, "width": width, "height": height},
                        32, True, True, "cuda", "fp16",
                    )[0]
                    if video["samples"].shape[-2:] != (height // 16, width // 16):
                        raise RuntimeError("H3 latent upscaler returned unexpected dimensions.")
                    latent = LTXVConcatAVLatent.execute(video, sound)[0]
                segment = pass_sigmas(sigmas, start, steps, self.request["deno"].get("primary", False))
                montage.emit("deno-pass", index=shot["index"], offset=start, steps=len(segment) - 1, width=width, height=height)
                latent = sample_deno_pass(self, lipsync, noise, guider, sampler, segment, latent, shot, start)
                start += steps
            if self.sage_patch is not None and self.sage_calls == sage_before:
                raise RuntimeError("SageAttention did not run during H3 sampling.")
            montage.emit("deno-accelerated", index=shot["index"], calls=self.sparse_calls - sparse_before)
            return self.tensors(latent)["video"]


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO, stream=sys.stderr, format="%(asctime)s %(levelname)s %(message)s", force=True)
    faulthandler.enable(file=sys.stderr)
    try:
        verify = len(sys.argv) == 3 and sys.argv[1] == "--verify"
        source = sys.argv[-1]
        request = json.loads(Path(source).read_text(encoding="utf-8-sig"))
        montage.NativeMontage = TurboDeno
        montage.run(request, source, verify_only=verify)
    except Exception as error:
        montage.emit("error", fraction=0, message=str(error), type=type(error).__name__)
        logging.exception("Deno RTX turbo generation failed")
        sys.exit(1)
