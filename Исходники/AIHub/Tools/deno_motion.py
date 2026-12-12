"""Opt-in Deno quality passes. All hooks are scoped to one pass of a private worker."""
from contextlib import contextmanager, nullcontext
import hashlib
import logging
from pathlib import Path
import re
from time import monotonic


def enabled(config):
    return any(config.get(k) for k in ("motion", "background", "denseFinish", "lightDetail"))


@contextmanager
def _dense():
    # Keep the selected model, Sage kernel, audio masks and sampler. Bypass only SOL.
    from comfy_extras.nodes_sparse_attention import SparseAttnPatch
    saved = SparseAttnPatch.dense_reason
    try:
        SparseAttnPatch.dense_reason = lambda *a, **kw: "Deno dense finish"
        yield
    finally:
        SparseAttnPatch.dense_reason = saved


@contextmanager
def _edge(height, width):
    # The 432-pixel side has 27 latent cells. Never wrap the opposite edge into it.
    from comfy.ldm import common_dit
    pad = common_dit.pad_to_patch_size

    def edge(img, patch_size=(2, 2), padding_mode="circular"):
        if (img.ndim == 5 and img.shape[-2:] == (height, width)
                and tuple(patch_size) == (1, 2, 2) and padding_mode == "circular"):
            padding_mode = "replicate"
        return pad(img, patch_size, padding_mode)

    try:
        common_dit.pad_to_patch_size = edge
        yield
    finally:
        common_dit.pad_to_patch_size = pad


class _OverBudget(Exception):
    pass


@contextmanager
def _observe_steps(latent, observe=None, deadline=None):
    import latent_preview
    import comfy.utils
    from comfy.nested_tensor import NestedTensor

    shapes = [v.shape for v in latent["samples"].unbind()]
    original = latent_preview.prepare_callback

    def prepare(model, steps, output=None):
        callback = original(model, steps, output)

        def capture(step, x0, x, total):
            if deadline is not None and monotonic() >= deadline:
                raise _OverBudget()
            callback(step, x0, x, total)
            if observe is not None and step + 1 < steps:
                def extract():
                    raw = x0 if x0.is_nested else NestedTensor(comfy.utils.unpack_latents(x0, shapes))
                    return model.model.process_latent_out(raw.cpu()).unbind()[0]
                observe(extract)
        return capture

    try:
        latent_preview.prepare_callback = prepare
        yield
    finally:
        latent_preview.prepare_callback = original


def _cpu(video):
    return video.detach().cpu().float().numpy()


class ShotQuality:
    def __init__(self, worker, config, emit, directory, key, *, accelerated, turbo,
                 performer=False, protected=False, count=1):
        self.worker = worker
        self.emit = emit
        self.started = monotonic()
        self.analysis = 0.
        self.directory = Path(directory)
        self.count = max(1, count)
        self.token = hashlib.sha256(str(key).encode()).hexdigest()[:32]
        regular = accelerated and not turbo
        self.background = regular and bool(config.get("background"))
        self.light = regular and performer and bool(config.get("lightDetail"))
        self.dense = regular and bool(config.get("denseFinish"))
        self.motion = bool(config.get("motion"))
        self.signal = None
        if self.background and self.light:
            raise ValueError("Incompatible Deno working resolutions.")
        for flag, name, used in (("background", "Background", self.background),
                                 ("lightDetail", "Light", self.light), ("denseFinish", "Dense", self.dense)):
            if config.get(flag):
                emit(name + ("Active" if used else "Skipped"), "selected" if used else "profile")
        if self.motion:
            if not accelerated or self.dense or performer or protected:
                emit("MotionSkipped", "already-dense" if self.dense else "protected" if accelerated else "no-sol")
            else:
                from deno_motion_signal import MotionSignal
                self.signal = MotionSignal()

    @classmethod
    def song(cls, worker, shot, turbo, emit, has_images=False):
        q = worker.request
        config = q["deno"]
        if min(config["width"], config["height"]) < 2160:
            raise ValueError("Deno quality requires 4K.")
        return cls(worker, config, lambda key, reason: emit(
            "deno-quality", index=shot["index"], key="DenoQuality." + key, reason=reason),
            q["job"], shot["index"], accelerated=bool(config.get("torch")), turbo=turbo,
            performer=shot["performerVisible"], protected=has_images or bool(shot.get("referenceIndices")),
            count=len(q.get("montagePlan", {}).get("shots", [])))

    @classmethod
    def workshop(cls, worker, item, parent):
        q = worker.request
        cfg = q["Deno"]
        # No performer routing in Workshop. Be conservative for pins, speech and people.
        protected = bool(parent or item.get("Images") or re.search(
            r"\b(?:sing\w*|woman|man|girl|boy|people|face|talk\w*|speak\w*|person|danc\w*|animal\w*|car|"
            r"по[её]т\w*|девуш\w*|женщин\w*|мужчин\w*|лицо|человек\w*|говор\w*|танц\w*)\b",
            item.get("Prompt", ""), re.I))
        # h3_worker creates a fresh random item Id on every try. Completed takes
        # are persisted, so the ordinal remains stable across a restart or new seed.
        ordinal = getattr(worker, "_quality_ordinal", len(q.get("Takes", ())))
        worker._quality_ordinal = ordinal + 1
        return cls(worker, cfg, lambda key, reason: worker.emit(
            "deno-quality", key="DenoQuality." + key, reason=reason),
            Path(q["Output"]).parent, ordinal, accelerated=worker.sparse,
            turbo=bool(cfg.get("turbo")), protected=protected, count=len(q["Items"]))

    def profiles(self, passes):
        if self.background:
            return [(n, *size) for (n, _, _), size in zip(passes, (
                [(768, 432), (1024, 576), (1536, 864)] if len(passes) == 3 else [(768, 432), (1536, 864)]))]
        if self.light:
            return [*passes[:-1], (passes[-1][0], 1152, 640)]
        return passes

    def _look(self, extract):
        if self.signal is None:
            return False
        start = monotonic()
        try:
            return self.signal.observe(_cpu(extract()))
        except (ValueError, ArithmeticError, RuntimeError, TypeError, IndexError, AttributeError, MemoryError):
            logging.warning("Deno motion observation unavailable", exc_info=True)
            self.signal = None
            self.emit("MotionSkipped", "unavailable")
            return False
        finally:
            self.analysis += monotonic() - start

    def _reserve(self, elapsed, estimate):
        # A slot is spent before the optional pass, even across cancellation or worker restart.
        # A dense finish can take half of a short landscape shot. Share the projected
        # 20% across the montage. Charge the full reservation even after a crash.
        baseline = max(0., elapsed - self.analysis)
        allowance = (baseline * .20 - self.analysis) * self.count
        try:
            stamp = self.directory / ("deno-motion-" + self.token + ".once")
            if stamp.exists():
                return None
            # One serial renderer per attempt. Reject unreadable or partial reservations.
            spent = 0.
            for entry in self.directory.glob("deno-motion-*.once"):
                charge = int(entry.read_bytes())
                if charge <= 0:
                    return None
                spent += charge / 1000
            room = min(baseline * .60, allowance - spent)
            if room < estimate:
                return None
            with stamp.open("xb") as f:
                f.write(str(int(room * 1000) + 1).encode("ascii"))
            return monotonic() + room
        except (OSError, ValueError, OverflowError):
            return None

    def sample(self, run, latent, *, last):
        height, width = latent["samples"].unbind()[0].shape[-2:]
        edge = self.background and (height % 2 or width % 2)
        with _edge(height, width) if edge else nullcontext():
            if last and self.dense:
                with _dense():
                    return run()
            if self.signal is None:
                return run()
            t = self.worker.torch
            device = self.worker.device
            if last:
                cpu, gpu = t.get_rng_state(), t.cuda.get_rng_state(device)
                calls = self._calls()
            began = monotonic()
            with _observe_steps(latent, self._look):
                original = run()
            duration = monotonic() - began
            suspect = self._look(lambda: original["samples"].unbind()[0])
            if not last or self.signal is None:
                return original
            if not suspect or self._calls() == calls:
                self.emit("MotionSkipped", "insufficient-evidence" if not suspect else "already-dense")
                return original
            deadline = self._reserve(monotonic() - self.started, duration * 1.50)
            if deadline is None:
                self.emit("MotionSkipped", "budget-or-resume")
                return original
            after_cpu, after_gpu = t.get_rng_state(), t.cuda.get_rng_state(device)
            try:
                t.set_rng_state(cpu)
                t.cuda.set_rng_state(gpu, device)
                with _dense(), _observe_steps(latent, deadline=deadline):
                    candidate = run()
                video = candidate["samples"].unbind()[0]
                if self.signal.improved(_cpu(video)) and monotonic() < deadline:
                    from comfy.nested_tensor import NestedTensor
                    audio = original["samples"].unbind()[1]
                    selected = dict(original, samples=NestedTensor((video, audio)))
                    self.emit("MotionAccepted", "improved")
                    return selected
                self.emit("MotionKept", "no-gain")
            except _OverBudget:
                self.emit("MotionKept", "time")
            except (RuntimeError, ValueError, ArithmeticError, MemoryError, LookupError, TypeError, AttributeError):
                logging.warning("Deno optional pass failed, retaining the completed shot", exc_info=True)
                self.emit("MotionKept", "trial-failed")
            finally:
                t.set_rng_state(after_cpu)
                t.cuda.set_rng_state(after_gpu, device)
            return original

    def _calls(self):
        return getattr(self.worker, "sparse_calls", getattr(self.worker, "calls", 0))
