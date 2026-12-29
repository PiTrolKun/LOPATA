"""Read-only lightPRO pass over the very same Any Song compiler used by the H3 renderer."""

from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
import song_clip_montage as montage


def compile_commands(request):
    files = montage.source_files(request)
    director = montage.load_module("lopata_anysong_director", files["director_parser.py"])
    selector = director.MiniMaxH3ReferenceSelector()
    composer = director.MiniMaxH3PromptComposer()
    plan = request["montagePlan"]
    references = request["pictures"]
    shots = montage.validate_plan(plan, request["duration"], references)
    scores = montage.score_rows(request, shots)
    prompts = []
    for shot, score in zip(shots, scores, strict=True):
        route = montage.route_shot(selector, shot, references)
        prompt = montage.compose_prompt(composer, plan, shot, references, route,
                                        strict_references=request["strictReferenceIndices"], score=score)
        montage.verify_score_prompt(shot, references, route, score, prompt, total=len(shots))
        prompts.append(prompt)
    return prompts


if __name__ == "__main__":
    path = Path(sys.argv[-1]).absolute()
    data = montage.read_document(path, maximum=None)
    montage.atomic_json(montage.contained(path.parent, "commands.json"), compile_commands(data))
