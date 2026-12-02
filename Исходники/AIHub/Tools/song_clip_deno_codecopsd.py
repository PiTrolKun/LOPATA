"""Use the audited local CodecOPSD bundle for Turbo shots with three user references."""

from contextlib import ExitStack
import faulthandler
import json
import logging
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
from types import SimpleNamespace

sys.path.insert(0, str(Path(__file__).resolve().parent))
from song_clip_deno_turbo import TurboDeno, montage


MIN_REFERENCES = 3


class CodecOpsdDeno(TurboDeno):
    def generate_shot(self, shot, audio, images, prompt, seed):
        used = self.user_reference_counts[shot["index"]]
        if used < MIN_REFERENCES:
            return super().generate_shot(shot, audio, images, prompt, seed)
        if not used <= len(images) <= used + 1:
            raise ValueError("The live H3 reference count differs from the accepted scene route.")
        bundle = Path(self.request["deno"]["codecOpsd"])
        montage.reject_links(bundle)
        if not bundle.is_absolute() or not bundle.is_dir():
            raise ValueError("Missing CodecOPSD bundle.")
        # Load the adapter after TurboDeno has selected its CUDA 13 torch overlay.
        if str(bundle) not in sys.path:
            sys.path.insert(0, str(bundle))
        with ExitStack() as stack:
            self.attach_codecopsd(stack, bundle, shot["index"], used)
            return super().generate_shot(shot, audio, images, prompt, seed)

    def attach_codecopsd(self, stack, bundle, index, references):
        from comfy.ldm.minimax import model
        from comfy_extras import nodes_minimax_h3
        from native_reference_layout import attach_visual_masks, temporary_layout_hooks
        from native_reference_lora import temporary_eager_ff2
        from picture_diagnostic import DECODER, decode_picture, encode_picture, mask_for_picture
        from safetensors import safe_open
        from sol_reference_lora import temporary_sol_reference_lora

        weights = montage.contained(bundle, "weights/codecopsd_minimax_h3_ref2va.safetensors")
        adapter = stack.enter_context(safe_open(weights, framework="pt", device="cpu"))
        stack.enter_context(temporary_layout_hooks(model))
        original_encode = self.encode
        original_shift = self.shift
        scratch = montage.contained(self.job, "native-temp")

        def encode(*args, **kwargs):
            resize = nodes_minimax_h3._resize
            masks = []

            def capture(image, width, height, crop):
                resized = resize(image, width, height, crop)
                if len(masks) >= references:
                    # The automatic previous-frame anchor keeps its visual grid.
                    masks.append(None)
                    return resized
                rgb = resized[0].detach().cpu().mul(255).round().clamp(0, 255).to(self.torch.uint8).contiguous()
                with TemporaryDirectory(prefix="codecopsd-", dir=scratch) as name:
                    folder = Path(name)
                    bitstream = folder / "condition.mp4"
                    encode_picture(rgb.numpy().tobytes(), width, height, bitstream)
                    decoded = decode_picture(DECODER, bitstream, folder / "condition.yuv")
                if len(decoded) != 3 * width * height:
                    raise ValueError("CodecOPSD decoded an unexpected image size.")
                keep, _ = mask_for_picture(decoded[:width * height], width, height)
                masks.append(self.torch.tensor(list(keep), dtype=self.torch.bool))
                return resized

            nodes_minimax_h3._resize = capture
            try:
                conditioning, latent = tuple(original_encode.execute(*args, **kwargs))
            finally:
                nodes_minimax_h3._resize = resize
            if len(masks) != len(kwargs["ref_images"]):
                raise ValueError("The encoder resized a different number of references.")
            actual = [mask for mask in masks if mask is not None]
            montage.emit("deno-codecopsd", index=index, references=len(actual),
                         kept=sum(int(mask.sum()) for mask in actual), total=sum(mask.numel() for mask in actual))
            return attach_visual_masks(conditioning, masks), latent

        def shift(*args, **kwargs):
            result = original_shift.execute(*args, **kwargs)
            diffusion = result[0].model.diffusion_model
            stack.enter_context(temporary_eager_ff2(diffusion))
            stack.enter_context(temporary_sol_reference_lora(diffusion, adapter, {}))
            return result

        stack.callback(setattr, self, "encode", original_encode)
        stack.callback(setattr, self, "shift", original_shift)
        self.encode = SimpleNamespace(execute=encode)
        self.shift = SimpleNamespace(execute=shift)


def run_codec_montage(request, source, verify_only=False, worker=CodecOpsdDeno):
    reference_counts = {}
    original_route = montage.route_shot
    original_worker = montage.NativeMontage

    def route(selector, shot, references):
        result = original_route(selector, shot, references)
        reference_counts[shot["index"]] = len(result["referenceIndices"])
        return result

    class RoutedCodecOpsd(worker):
        user_reference_counts = reference_counts

    montage.route_shot = route
    montage.NativeMontage = RoutedCodecOpsd
    try:
        montage.run(request, source, verify_only=verify_only)
    finally:
        montage.route_shot = original_route
        montage.NativeMontage = original_worker


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO, stream=sys.stderr, format="%(asctime)s %(levelname)s %(message)s", force=True)
    faulthandler.enable(file=sys.stderr)
    try:
        verify = len(sys.argv) == 3 and sys.argv[1] == "--verify"
        source = sys.argv[-1]
        request = json.loads(Path(source).read_text(encoding="utf-8-sig"))
        run_codec_montage(request, source, verify_only=verify)
    except Exception as error:
        montage.emit("error", fraction=0, message=str(error), type=type(error).__name__)
        logging.exception("Deno RTX CodecOPSD generation failed")
        sys.exit(1)
