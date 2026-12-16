"""Bind Deno's target audio to the source song at the selected sampling step."""

import math


STEPS = {
    "gentle": (12, 5),
    "enhanced": (6, 3),
    "maximum": (0, 0),
}
SAMPLE_RATE = 32000
SAMPLES_PER_AUDIO_TOKEN = 800


class DenoLipSync:
    def __init__(self, mode, step, target):
        self.mode = mode
        self.step = step
        self.target = target
        self._mask_active = False

    @classmethod
    def for_shot(cls, request, shot, audio, latent, vae, turbo):
        from torch.nn.functional import pad

        deno = request["deno"]
        mode = deno.get("lipSync")
        if mode is None:
            return None
        if mode not in STEPS:
            raise ValueError("SongClip.InvalidSettings")
        indices = shot["referenceIndices"]
        roles = request.get("montagePlan", {}).get("referenceRoles", ())
        if (not shot["performerVisible"]
                or sum(role["kind"] == "performer" and role["index"] in indices for role in roles) > 1
                or turbo and deno.get("codecOpsd") and len(indices) >= 3):
            return None

        _, stream = latent["samples"].unbind()
        waveform = audio["waveform"]
        capacity = stream.shape[-1] * SAMPLES_PER_AUDIO_TOKEN
        if (audio["sample_rate"] != SAMPLE_RATE or getattr(vae, "audio_sample_rate", SAMPLE_RATE) != SAMPLE_RATE
                or waveform.shape[-1] > capacity + SAMPLES_PER_AUDIO_TOKEN // 2):
            raise ValueError("The source song does not fit the Deno lip-sync audio grid.")
        # H3 rounds the audio token count to the nearest token. Adjust only the
        # end of the VAE input, keeping the scene start and final soundtrack intact.
        waveform = waveform[..., :capacity]
        target = vae.encode(pad(waveform, (0, capacity - waveform.shape[-1])).movedim(1, -1)).detach().cpu().contiguous()
        if target.shape != stream.shape or not target.isfinite().all().item():
            raise ValueError("The Deno lip-sync audio encoder returned an invalid target.")
        return cls(mode, STEPS[mode][int(turbo)], target)

    def attach(self, model):
        from comfy.patcher_extension import WrappersMP

        model = model.clone()
        # MiniMax H3 has its own audio-time mask in addition to the sampler mask.
        model.add_wrapper_with_key(WrappersMP.APPLY_MODEL, "lopata-deno-lipsync", self._apply_model)
        return model

    def _apply_model(self, executor, x, sigma, *args, **kwargs):
        if self._mask_active:
            batch, _, channels, tokens = self.target.shape
            kwargs["audio_denoise_mask"] = x.new_zeros((batch, 1, channels, tokens))
        return executor(x, sigma, *args, **kwargs)

    def _locked_input(self, latent):
        from comfy.nested_tensor import NestedTensor
        from torch import ones_like, zeros_like

        video, audio = latent["samples"].unbind()
        mask = latent.get("noise_mask")
        video_mask = ones_like(video) if mask is None else mask.unbind()[0]
        return {**latent, "samples": NestedTensor((video, self.target.to(audio))),
                "noise_mask": NestedTensor((video_mask, zeros_like(audio)))}

    def _switch_in_solver(self, solver, model, state, sigmas, **kwargs):
        import torch

        if not 0 < self.step < len(sigmas) - 1 or not torch.all(sigmas[1:] < sigmas[:-1]).item():
            raise ValueError("Deno lip-sync requires a strictly decreasing first pass.")
        control = self
        saved = model.latent_image
        previous = None
        late_mask = None
        counter = 0

        class GuidedModel:
            def __getattr__(self, name):
                return getattr(model, name)

            def __call__(self, state, sigma, denoise_mask, **options):
                nonlocal previous, late_mask, counter
                if counter == control.step:
                    base = model.inner_model.inner_model
                    video_shape, audio_shape = base.latent_shapes
                    if tuple(control.target.shape) != tuple(audio_shape):
                        raise ValueError("The solver audio grid differs from the Deno lip-sync target.")
                    offset = math.prod(video_shape[1:])
                    clean = base.latent_format.process_in(control.target.to(saved)) * base.audio_scale()
                    clean = clean.reshape(saved.shape[0], 1, -1)
                    late_mask = torch.ones_like(saved) if denoise_mask is None else denoise_mask.clone()
                    late_mask[..., offset:] = 0
                    model.latent_image = torch.cat((saved[..., :offset], clean), dim=-1)
                    # The stock solver holds this prior x0 by reference. Change only its audio.
                    previous[..., offset:].copy_(clean)
                    injected = base.scale_latent_inpaint(sigma, model.noise, model.latent_image,
                                                         x=state, denoise_mask=late_mask)
                    state[..., offset:].copy_(injected[..., offset:])
                    control._mask_active = True
                out = model(state, sigma, denoise_mask=late_mask if control._mask_active else denoise_mask,
                            **options)
                previous = out
                counter += 1
                return out

        try:
            result = solver(GuidedModel(), state, sigmas, **kwargs)
            if counter != len(sigmas) - 1 or not self._mask_active:
                raise RuntimeError("Deno lip-sync could not bind the intended solver step.")
            return result
        finally:
            self._mask_active = False
            model.latent_image = saved

    def sample(self, node, noise, guider, sampler, sigmas, latent, first_pass):
        from torch import equal

        if first_pass and self.step:
            stock = sampler.sampler_function
            if stock.__name__ != "sample_res_multistep":
                raise RuntimeError("Deno lip-sync requires the stock res_multistep solver.")

            def replacement(model, x, local_sigmas, **kwargs):
                return self._switch_in_solver(stock, model, x, local_sigmas, **kwargs)

            sampler.sampler_function = replacement
            try:
                result = node.sample(noise, guider, sampler, sigmas, latent)[1]
            finally:
                sampler.sampler_function = stock
        else:
            result = node.sample(noise, guider, sampler, sigmas, self._locked_input(latent))[1]
        _, audio = result["samples"].unbind()
        if not equal(audio, self.target.to(audio)):
            raise RuntimeError("The protected Deno lip-sync audio changed during sampling.")
        return result
