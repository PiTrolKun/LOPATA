"""Use the approved Deno profile for each shot in one montage worker."""

import faulthandler
import json
import logging
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))

from song_clip_deno_codecopsd import CodecOpsdDeno, MIN_REFERENCES, run_codec_montage
from song_clip_deno_sol import AcceleratedDeno, montage
from song_clip_deno_turbo import TurboDeno


class SceneTurboDeno(CodecOpsdDeno):
    def generate_shot(self, shot, audio, images, prompt, seed):
        decision = shot["sceneAcceleration"]
        montage.emit("deno-scene-acceleration", index=shot["index"], **decision)
        if not decision["turbo"]:
            return AcceleratedDeno.generate_shot(self, shot, audio, images, prompt, seed)
        if self.request["deno"].get("codecOpsd") and self.user_reference_counts[shot["index"]] >= MIN_REFERENCES:
            return super().generate_shot(shot, audio, images, prompt, seed)
        return TurboDeno.generate_shot(self, shot, audio, images, prompt, seed)


def run_scene_montage(request, source, verify_only=False, worker=SceneTurboDeno):
    if request.get("deno", {}).get("situationalTurbo") is not True:
        raise ValueError("Missing situational Deno profile.")
    original_route = montage.route_shot

    def route(selector, shot, references):
        decision = shot.get("sceneAcceleration")
        if (not isinstance(decision, dict) or set(decision) != {"turbo", "reason"}
                or type(decision["turbo"]) is not bool
                or decision["reason"] not in ("manual", "articulation", "motion", "calm", "uncertain")
                or decision["reason"] != "manual" and decision["turbo"] != (decision["reason"] == "calm")):
            raise ValueError("Invalid Deno scene acceleration choice.")
        result = original_route(selector, shot, references)
        result["sceneAcceleration"] = decision
        result["codecOpsd"] = bool(request["deno"].get("codecOpsd")) and decision["turbo"] and (
            len(result["referenceIndices"]) >= MIN_REFERENCES)
        return result

    montage.route_shot = route
    try:
        run_codec_montage(request, source, verify_only=verify_only, worker=worker)
    finally:
        montage.route_shot = original_route


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO, stream=sys.stderr, format="%(asctime)s %(levelname)s %(message)s", force=True)
    faulthandler.enable(file=sys.stderr)
    try:
        source = sys.argv[-1]
        request = json.loads(Path(source).read_text(encoding="utf-8-sig"))
        run_scene_montage(request, source, verify_only=len(sys.argv) == 3 and sys.argv[1] == "--verify")
    except Exception as error:
        montage.emit("error", fraction=0, message=str(error), type=type(error).__name__)
        logging.exception("Situational Deno RTX generation failed")
        sys.exit(1)
