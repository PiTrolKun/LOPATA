"""Run the pinned H3 and optional Fun ControlNet on a frozen edit window."""
import gc
from pathlib import Path


def configure(request):
    lite = request["ModelId"] == "minimax-h3-w4a8"
    if not lite and request["ModelId"] != "minimax-h3":
        raise ValueError("Unknown H3 repair profile")
    # Keep the loader defaults that completed the two real 24 fps repair trials.
    reserve = 8 if lite else (4 if request["Edit"].get("ControlNet") else 2)
    settings = dict(Width=0, Height=0, Steps=8, Sampler="res_multistep", Scheduler="simple",
                    VideoShift=12, AudioShift=3, Attention="pytorch", MemoryMode="auto",
                    Spectrum=False, Turbo="off", ContentLoraFile="", VramReserveGb=reserve)
    settings.update(request.get("Settings") or {})
    request["Settings"] = settings


def command(edit, mask, width, height):
    text = edit["Prompt"].strip()
    if not text:
        raise ValueError("Empty repair instruction")
    reference = bool(edit.get("Reference"))
    # A complete, already tagged H3 instruction can be replayed verbatim.
    # Do not silently drop an attached sample from an otherwise complete brief.
    if "<Video 1>" in text and (not reference or "<Picture 1>" in text):
        return text
    parts = ["Edit <Video 1>."]
    if reference and "<Picture 1>" not in text:
        parts.append("Match the requested appearance to <Picture 1>. Use the action from <Video 1>.")
    parts.append(text)
    if mask is not None and not edit.get("ControlNet") and not edit.get("Detail"):
        import numpy as np
        # A second full-length guide video greatly increases memory and sampling
        # cost. Locate the selection in the brief, then composite with the exact mask.
        index = int(mask.sum(axis=(1, 2)).argmax())
        y, x = np.where(mask[index])
        area = (round(100 * x.min() / width), round(100 * y.min() / height),
                round(100 * (x.max() + 1) / width), round(100 * (y.max() + 1) / height))
        if area != (0, 0, 100, 100):
            parts.append(f"The target at {index / 24:.2f} seconds is in the box {area} "
                         "(left, top, right, bottom as percentages of the frame). Follow it as it moves.")
    parts.append("Keep the timing, camera motion, lighting and all other details exactly as in "
                 "<Video 1>. Show only the edited footage.")
    return " ".join(parts)


def apply_control(native, path, source, mask):
    from comfy_extras.nodes_minimax_h3 import MiniMaxH3FunControlNetApply, video_latent_t
    from comfy_extras.nodes_model_patch import ModelPatchLoader
    import comfy.model_management as memory

    weight = Path(path).resolve(strict=True)
    native.paths.add_model_folder_path("model_patches", str(weight.parent), is_default=True)
    resolved = native.paths.get_full_path("model_patches", weight.name)
    if not resolved or not weight.samefile(resolved):
        raise ValueError("Unexpected ControlNet file")
    patch = ModelPatchLoader().load_model_patch(weight.name)[0]
    if not patch.model.inpaint_post_norm or len(patch.model.control_blocks) != 10:
        raise ValueError("Incompatible H3 ControlNet patch")
    # ComfyUI bypasses a control node with neither a mask nor a control video.
    # Whole-frame edits get a luminance hint for the source motion and geometry.
    hint = None
    if mask is None:
        hint = source.mean(dim=-1, keepdim=True).expand_as(source)
    model = MiniMaxH3FunControlNetApply.execute(
        native.model, patch, native.video_vae, 1.0, 0.0, 1.0,
        control_video=hint, mask=mask, source_video=source if mask is not None else None)[0]
    patches = model.model_options["transformer_options"]["patches_replace"]["dit"]
    controller = next(p.control_patch for p in patches.values() if hasattr(p, "control_patch"))
    # Eagerly encode the control latent before loading the denoiser onto the device.
    frames, h, w, _ = source.shape
    controller.prepare_control_latent((1, 24, video_latent_t(frames), h // 16, w // 16))
    if controller.control_latent is None:
        raise ValueError("ControlNet failed to encode the repair window")
    native.model = model
    memory.unload_all_models()
    gc.collect()
    memory.soft_empty_cache()


def generate(native, rgb, selection):
    import comfy.model_management as memory
    from repair_frames import write_output
    from repair_memory import bounded_activations

    q = native.request
    edit = q["Edit"]
    seed = int(edit["Seed"])
    if not 0 <= seed < 2**64:
        raise ValueError("Invalid seed")
    torch = native.torch
    raw, count = rgb
    closeup = None
    if edit.get("Detail"):
        from repair_detail import CloseUp
        closeup = CloseUp(raw, selection)
        raw, selection = closeup.video, closeup.mask
        if edit.get("Expression"):
            from repair_expression import Expression
            closeup.expression = Expression(q["Environment"]["Face"])
    frames, height, width, _ = raw.shape
    native.settings.update(Width=width, Height=height)
    text = command(edit, selection, width, height)
    control = edit.get("ControlNet")
    with torch.no_grad():
        source = torch.from_numpy(raw).float().div_(255)
        images = native.image_refs([edit["Reference"]]) if edit.get("Reference") else {}
        native.load(conditioning_only=True)
        native.emit("stage", text="conditioning")
        positive, latent = native.encode.execute(
            native.clip, text, width, height, frames, "match", native.video_vae, native.audio_vae,
            ref_images=images, ref_videos={"ref_video_0": source})
        if len(positive[0][1].get("minimax_refs", [])) != 1 + len(images):
            raise ValueError("A required H3 reference did not reach the model")
        del images
        native.clip = None
        memory.unload_all_models()
        gc.collect()
        memory.soft_empty_cache()
        if native.lite:
            native.clipproj.NODE_CLASS_MAPPINGS["ClipProjFree"]().free("all models")
        native.load_diffusion()
        if control:
            native.emit("stage", text="loading-controlnet")
            mask = torch.from_numpy(selection).float() if selection is not None else None
            apply_control(native, control, source, mask)
        del source
        with bounded_activations(native, memory):
            samples, _, _ = native.sample({"Seed": seed}, None, positive, latent)
        if native.lite:
            memory.unload_all_models()
            memory.soft_empty_cache()
        native.emit("stage", text="decoding")
        video, _ = native.separate.execute(samples)
        decoded = native.nodes.VAEDecodeTiled().decode(
            native.video_vae, video, tile_size=512, overlap=64, temporal_size=120, temporal_overlap=8)[0]
        if len(decoded) != frames:
            raise ValueError("Unexpected number of decoded H3 frames")
        if closeup is not None and closeup.expression is not None:
            native.emit("stage", text="expression")
            closeup.expression.prepare(closeup, decoded, count, native.emit)
        native.emit("stage", text="encoding")
        provenance = dict(q["Provenance"], ModelId=q["ModelId"], Seed=seed,
                          ControlNet=Path(control).name if control else None)
        width, height = write_output(edit["Destination"], decoded, count, provenance, closeup)
    native.emit("done", frames=count, width=width, height=height, seed=seed, prompt=text)
