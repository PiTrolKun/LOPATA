"""Offline host adapter for the audited Any Song H3 montage workflow.

Reuses the author's beat analysis, cut planner, deterministic reference router
and prompt composer. His near-final-frame policy is decoded with installed PyAV
instead of introducing OpenCV for one image. The desktop owns serial execution,
24 fps timing, checkpoint paths and exact original-song assembly instead of a
Comfy server queue, cloud Director or VHS output-directory discovery.
"""
import ast
from collections import deque
import faulthandler
from fractions import Fraction
import gc
import hashlib
import importlib.util
import io
import json
import logging
import math
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))
from song_clip_motion import (AUDIO_RATE, NativeMotion, SOURCE_REVISION, decode_master_audio,
                              emit, integer, probe_audio_seconds, reference_inputs, reference_receipt,
                              PRE_STORAGE_ADAPTER_SHA256)
from song_clip_motion_state import atomic_json, canonical, contained, file_hash, operation_lock, reject_links
from song_clip_montage_state import (MontageState, FPS, SUBJECT_MARKER, derived_portrayals,
                                     object_hash, read_document, shot_frames, validate_plan)
from song_clip_montage_media import join_video, scale_video


ANY_SONG_REVISION = "37b72ef49d9128e6853f2b7a2d1fa56bc65cfeb1"


class DiskSpaceError(OSError):
    pass


def load_module(name, source):
    reject_links(source)
    sys.dont_write_bytecode = True
    spec = importlib.util.spec_from_file_location(name, str(source))
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


def load_definitions(source, names, dependencies):
    """Execute exact audited definitions without plugin/cloud/server registration."""
    reject_links(source)
    parsed = ast.parse(Path(source).read_text(encoding="utf-8-sig"), filename=str(source))
    selected = [node for node in parsed.body if isinstance(node, (ast.FunctionDef, ast.ClassDef)) and node.name in names]
    if {node.name for node in selected} != set(names):
        raise ValueError("The audited Any Song helper definitions are missing.")
    namespace = dict(dependencies)
    exec(compile(ast.Module(body=selected, type_ignores=[]), str(source), "exec"), namespace)
    return namespace


def source_files(request):
    root = Path(request["anySongSource"]).absolute()
    reject_links(root)
    result = {name: contained(root, name) for name in ("__init__.py", "director_parser.py", "audio_preprocessor.py")}
    if any(not path.is_file() for path in result.values()):
        raise FileNotFoundError("The audited Any Song source is incomplete.")
    return result


def validate_request(request, analysis=False):
    if (request.get("sourceRevision") != SOURCE_REVISION
            or request.get("anySongSourceRevision") != ANY_SONG_REVISION
            or request.get("generationMode", "montage") != "montage"):
        raise ValueError("The montage mode or audited source revision is invalid.")
    for name in ("libraries", "comfy", "motionSource", "anySongSource", "song", "ffmpeg", "ffprobe"):
        if not isinstance(request.get(name), str) or not Path(request[name]).is_absolute():
            raise ValueError("An absolute audited montage path is required: " + name)
        reject_links(request[name])
        if not Path(request[name]).exists():
            raise FileNotFoundError("Missing montage component: " + name)
    if not isinstance(request.get("pins"), (dict, list)) or not request["pins"]:
        raise ValueError("Audited montage component pins are required.")
    job = Path(request["job"])
    if not job.is_absolute():
        raise ValueError("The montage job path must be absolute.")
    reject_links(job)
    source_files(request)
    if "halfTime" in request and type(request["halfTime"]) is not bool:
        raise ValueError("Invalid montage half-time setting.")
    clip = request.get("clipSeconds", 5)
    if isinstance(clip, bool) or not isinstance(clip, (int, float)) or not math.isfinite(clip) or not 2 <= clip <= 15:
        raise ValueError("Montage shot length must be between 2 and 15 seconds.")
    if analysis:
        if not isinstance(request.get("analysisLibraries"), str) or not Path(request["analysisLibraries"]).is_absolute():
            raise ValueError("An absolute audited beat-analysis library path is required.")
        reject_links(request["analysisLibraries"])
        if not Path(request["analysisLibraries"]).is_dir():
            raise FileNotFoundError("The audited beat-analysis library snapshot is missing.")
        return
    for key, default, low, high in (("width", 608, 32, 8192), ("height", 352, 32, 8192),
                                   ("steps", 20, 1, 100), ("quality", 85, 1, 100), ("seed", -1, -1, 2**53 - 1)):
        integer(request, key, default, low, high)
    if request["width"] % 32 or request["height"] % 32:
        raise ValueError("H3 dimensions must be multiples of 32.")
    for key, default in (("outputWidth", request["width"]), ("outputHeight", request["height"])):
        if integer(request, key, default, 2, 8192) % 2:
            raise ValueError("Montage output dimensions must be even.")
    if request.get("memoryMode", "auto") not in ("auto", "offload", "gpu"):
        raise ValueError("Invalid montage memory policy.")
    reserve = request.get("vramReserveGb", 2)
    if isinstance(reserve, bool) or not isinstance(reserve, (int, float)) or not math.isfinite(reserve) or not 0 <= reserve <= 128:
        raise ValueError("Invalid montage VRAM reserve.")
    if request.get("projection") or request.get("turbo"):
        raise ValueError("Montage uses the audited installed Ref2VA INT8/32B set without additional weights.")
    reference_inputs(request)


def grid_slots(ranges, duration):
    """Keep the author's bar-aligned cuts while using the actual native 24 fps."""
    bounds = [0]
    for start, length in ranges[:-1]:
        bound = round((start + length) * FPS)
        if bounds[-1] < bound < math.ceil(duration * FPS):
            while bound - bounds[-1] > 15 * FPS:
                bounds.append(bounds[-1] + 15 * FPS)
            bounds.append(bound)
    while duration * FPS - bounds[-1] > 15 * FPS + 1e-7:
        bounds.append(bounds[-1] + 15 * FPS)
    points = [value / FPS for value in bounds] + [duration]
    return [{"index": index + 1, "startSeconds": start, "endSeconds": end,
             "durationSeconds": end - start} for index, (start, end) in enumerate(zip(points, points[1:]))]


def analyze(request):
    validate_request(request, analysis=True)
    job = Path(request["job"]).absolute()
    job.mkdir(parents=True, exist_ok=True)
    with operation_lock(job):
        # Librosa's Numba kernels must never write executable caches into an
        # audited shared library tree. Match the existing Glitchframe worker.
        os.environ["NUMBA_CACHE_DIR"] = str(contained(job, "numba-cache"))
        sys.path[:0] = [str(Path(request["analysisLibraries"]).resolve()), str(Path(request["libraries"]).resolve())]
        os.environ.update(HF_HUB_OFFLINE="1", TRANSFORMERS_OFFLINE="1", HF_HUB_DISABLE_TELEMETRY="1")
        import torch
        files = source_files(request)
        source_hashes = {name: file_hash(path) for name, path in files.items()}
        original_hash = file_hash(request["song"])
        emit("stage", stage="montage-analysis", fraction=0, message="Analyzing the source song's beats without loading H3")
        audio = decode_master_audio(request["song"], torch)
        duration = probe_audio_seconds(request)
        if duration <= 0:
            raise ValueError("The original song duration cannot be determined.")
        preprocessor = load_module("lopata_anysong_audio", files["audio_preprocessor.py"])
        bpm, positions = preprocessor._analyze_beats(audio, bool(request.get("halfTime", False)), 0)
        beat_data = json.loads(positions)
        beats = beat_data.get("beat_times", [])
        if (not isinstance(beats, list) or any(type(value) not in (int, float) or not math.isfinite(value)
                                              or not 0 <= value <= duration + .1 for value in beats)
                or not math.isfinite(bpm) or bpm <= 0):
            raise ValueError("The Any Song beat analysis returned invalid timing.")
        helpers = load_definitions(files["__init__.py"], {"_chunk_ranges"}, {"json": json, "math": math})
        slots = grid_slots(helpers["_chunk_ranges"](duration, request.get("clipSeconds", 5), bpm, positions), duration)
        if not slots or any(item["durationSeconds"] > 15.001 for item in slots):
            raise ValueError("The montage analysis produced an invalid shot duration.")
        if file_hash(request["song"]) != original_hash:
            raise ValueError("The song changed during beat analysis.")
        if {name: file_hash(path) for name, path in files.items()} != source_hashes:
            raise ValueError("The audited Any Song helpers changed during beat analysis.")
        result = {"version": 1, "durationSeconds": duration, "fps": FPS, "framesPerSecond": FPS,
                  "beatTimes": beats, "bpm": bpm, "slots": slots, "analyzerRevision": ANY_SONG_REVISION,
                  "songSha256": original_hash, "sourceSha256": source_hashes,
                  "clipSeconds": request.get("clipSeconds", 5), "halfTime": bool(request.get("halfTime", False))}
        atomic_json(contained(job, "montage-analysis.json"), result)
        emit("analysis", fraction=1, **result)
        return result


def route_shot(selector, shot, references):
    transition = "match_cut" if shot["transition"] == "match" else shot["transition"]
    route = selector.select(None, None, None, None, None,
                            shot.get("shotSize", "medium"), shot.get("cameraAngle", "eye_level"),
                            shot["performerVisible"], transition, "high", strict_identity_mode=True)
    if route[3]:
        raise ValueError("An unexpected FL2VA route requires weights outside the audited set.")
    indices = list(shot["referenceIndices"])
    if not route[4]:
        variants = derived_portrayals(shot, references)
        indices = [index for index in indices if references[index - 1]["kind"] != "performer" or index in variants]
    if len(indices) + int(route[5]) > 9:
        raise ValueError("This montage shot exceeds H3's nine image references including its previous-frame anchor.")
    return {"strategy": route[7], "description": route[8], "referenceIndices": indices,
            "previousFrame": bool(route[5]), "identityProfile": route[2],
            "index": shot["index"], "performerVisible": shot["performerVisible"], "transition": shot["transition"]}


def scene_subjects(shot, references, route):
    variants = derived_portrayals(shot, references)
    variant_labels = {}
    next_label = max(route["referenceIndices"], default=0) + 1
    for index, includes_original in sorted(variants.items()):
        variant_labels[index] = next_label if includes_original else index
        if includes_original:
            next_label += 1
    scene_prompt = shot["prompt"]
    if variants:
        scene_prompt = SUBJECT_MARKER.sub(
            lambda match: f"<Subject {variant_labels[int(match[1])]}>" if match[2] == ".1" else match[0], scene_prompt)
    return scene_prompt, variants, variant_labels


_SCENE = "__LOPATA_APPROVED_SCENE__"
_MOUTH = "No visible character lip-syncs; any visible mouth stays naturally closed or remains outside clear view."
_VOICE = {
    "silent": "The soundtrack is instrumental. Keep the directed action silent.",
    "soundtrack": "Keep the approved framing. The song is heard independently of the view.",
    "directed": "Only synchronize a singing performance if shown in the directed action and framing.",
}


def scoped_style(style, selected, reference_count):
    """Keep global palette and lighting without importing an absent subject into a cutaway."""
    def absent(marker):
        index = int(marker[1])
        return 1 <= index <= reference_count and index not in selected

    if not any(absent(marker) for marker in SUBJECT_MARKER.finditer(style)):
        return style

    kept = []
    for sentence in re.split(r"(?<=[.!?;])\s+|\n+", style):
        missing = [m for m in SUBJECT_MARKER.finditer(sentence) if absent(m)]
        if not missing:
            kept.append(sentence)
            continue
        # "the blue of <Subject N>'s coat" still describes a usable colour.
        # Otherwise omit only the affected sentence, never the approved shot or its cues.
        if len(missing) == 1:
            marker = missing[0]
            prefix = re.fullmatch(r"(.+\S)\s+of\s+", sentence[:marker.start()], re.I)
            suffix = re.fullmatch(r"['’]s\s+[\w -]+([.!?;]?)", sentence[marker.end():])
            if prefix and suffix:
                kept.append(prefix[1] + suffix[1])
    return " ".join(kept).strip()


def compose_prompt(composer, plan, shot, references, route, *, preserve_legacy_text_rules=False, strict_references=None,
                   score=None):
    roles = plan.get("referenceRoles", [])
    if references and (not isinstance(roles, list) or len(roles) != len(references)):
        raise ValueError("Translated reference roles are missing from the montage plan.")
    scene_prompt, variants, variant_labels = scene_subjects(shot, references, route)
    style = plan["globalStyle"]
    if score:
        style = scoped_style(style, route["referenceIndices"], len(references))
    # Keep approved words outside template substitutions, even when the words match boilerplate.
    upstream = {"scene_prompt": _SCENE if score else scene_prompt, "duration_sec": shot["durationSeconds"],
                "shot_size": shot.get("shotSize", "medium"), "camera_angle": shot.get("cameraAngle", "eye_level"),
                "performance_mode": "narrative", "lighting": "the directed scene lighting",
                "palette": "consistent song-inspired", "motion_prompt": "Follow the scene's directed action"}
    if score:
        # The pinned composer otherwise emits empty camera/action/ending sentences.
        upstream.update(camera_motion="Follow the specified camera motion", action="Keep prior results until changed",
                        beat_sequence=["the described actions in order"], motion_prompt="Respect gravity, changing contacts and momentum",
                        ending_composition="the directed final state")
        if score["directedView"]:
            upstream.update(shot_size="directed", camera_angle="the specified viewpoint")
    composed = composer.compose(canonical(upstream), route["identityProfile"], route["strategy"], single_identity_mode=True)
    # Keep the author's shared cinematic shot/beat construction, without his
    # hard-coded Arabic lip-sync text, single-person assumption or wardrobe replacement.
    detail = composed[0].split("detailed_description:\n", 1)[1].split("\n\noverall_soundscape:", 1)[0]
    detail = detail.split(" Create symbolic cinematic B-roll only:", 1)[0]
    if not preserve_legacy_text_rules:
        legacy_text_rules = (
            "No internal cuts, subtitles, captions, logos, watermarks, signs, or visible written text. "
            "Any chalkboard, screen, poster, label, newspaper, or book is a completely blank, unmarked surface."
        )
        text_rules = "No internal cuts. Show only the on-screen text explicitly requested in the shot description."
        detail = text_rules.join(detail.rsplit(legacy_text_rules, 1))
    detail = detail.replace("The target video uses a premium contemporary cinematic music-video style with physically credible live-action "
                            "movement, the directed scene lighting, and a consistent song-inspired palette.",
                            "Follow the global visual style above, the scene's directed lighting and a consistent palette; keep movement physically coherent.")
    wardrobe = ("Let the directed portrayal determine the derived subject's clothing. Preserve the defining clothing of original performers."
                if variants else "Preserve the selected performer references' defining clothing where present.")
    if strict_references is not None:
        wardrobe = "Follow this shot's wardrobe direction, including deliberate changes carried forward from earlier shots."
    if score and not shot["performerVisible"] and not variants:
        wardrobe = "Preserve the current state of the setting and props."
    detail = detail.replace("The directed wardrobe is directed plain logo-free wardrobe.", wardrobe)
    detail = detail.replace("Do not slim, enlarge, beautify, age, caricature, duplicate, or reinterpret a referenced person.",
                            "Preserve the selected references according to their roles below.")
    if score:
        detail = detail.replace(_MOUTH, _VOICE[score["voice"]])
        if detail.count(_SCENE) != 1 or _MOUTH in detail:
            raise ValueError("Invalid score composition template.")
        detail = detail.replace("frames " + _SCENE + ".", "is shown. " + _SCENE)
        detail = detail.replace(_SCENE, scene_prompt if scene_prompt.endswith((".", "!", "?")) else scene_prompt + ".")
        if score["hints"]:
            detail += " Picture guidance for visible, unchanged features only. " + score["hints"]
    elif shot["performerVisible"]:
        detail = detail.replace(_MOUTH,
                                "Only performers directed to sing in this shot lip-sync." if strict_references is not None else
                                "Visible performers follow their stated role, directed action and the supplied song; preserve their identity.")
    definitions, retention = [], []
    names = {"performer": "performer or performers", "world": "setting or event world", "object": "object"}
    preserve = {"performer": "identity, number, defining appearance and clothing; the reference sheet layout is not the scene composition",
                "world": "the setting's identity and defining spatial features; do not turn the setting into a performer",
                "object": "the object's identity and shape while its handling and position may develop"}
    for picture, index in enumerate(route["referenceIndices"], 1):
        reference, role = references[index - 1], roles[index - 1]
        if (not isinstance(role, dict) or role.get("index") != index or role.get("kind") != reference["kind"]
                or not isinstance(role.get("description"), str) or not role["description"].strip()
                or any(character in role["description"] for character in "<>\r\n")):
            raise ValueError("Invalid translated montage reference role.")
        if index in variants:
            label = variant_labels[index]
            definitions.append(f"<Subject {label}> is the derived portrayal directed in this shot. "
                               f"<Picture {picture}> is its appearance source.")
            retention.append(f"<Subject {label}>: partially_preserved - keep recognizable identity cues from the picture. "
                             "Adapt the style, clothing and rendering to the requested portrayal.")
        if index not in variants or variants[index]:
            if strict_references is not None:
                # The legacy channel "object" can now mean a silent participant. Its
                # role and the limits of visual borrowing come from the selected card.
                if score and (score["hints"] or index in score["scoped"] or reference["kind"] == "performer"):
                    # The translated inventory describes the initial photograph. It is
                    # not a standing costume or visibility instruction for every shot.
                    definitions.append(f"<Subject {index}> uses <Picture {picture}> within this shot's role and current state.")
                else:
                    definitions.append(f'<Subject {index}> uses <Picture {picture}> for this role: {role["description"]}')
                strict = index in strict_references and (not score or index not in score["scoped"])
                policy = "fully_preserved" if strict else "partially_preserved"
                retention.append(f"<Subject {index}>: {policy} - follow the specified traits and directed changes in this shot.")
                continue
            definitions.append(f'<Subject {index}> is the {names[reference["kind"]]} from <Picture {picture}>. Role: {role["description"]}')
            retention.append(f'<Subject {index}>: fully_preserved - preserve {preserve[reference["kind"]]}.')
    if route["previousFrame"]:
        picture = len(route["referenceIndices"]) + 1
        definitions.append(f"<Picture {picture}> is the previous shot's near-final frame, an opening composition and screen-direction anchor.")
        retention.append(f"<Picture {picture}>: partially_preserved - retain the planned match/continuation anchor; it is not performer identity evidence.")
    definitions.append("<Audio 1> is the exact current source-song segment and supplies this shot's timing and soundtrack.")
    retention.append("<Audio 1>: fully_copy - retain the complete source segment without replacing vocals or music.")
    if any(variants.values()):
        detail += " Keep the original and derived portrayals distinct in their specified positions. Follow the directed vocal action for each."
    elif not shot["performerVisible"] and variants:
        detail += " Use the derived portrayal in the directed action without singing or lip-sync. Keep the original performer out of the frame."
    elif not shot["performerVisible"]:
        detail += " This is performer-free B-roll. Do not introduce the lead performer or a recognizable singer."
    return ("subject_definitions:\n" + "\n".join(definitions) + "\n\nsummary:\n[reference generation + audio reuse] "
            "One continuous song-inspired montage shot follows <Audio 1>.\n\nretention_analysis:\n" + "\n".join(retention)
            + "\n\ndetailed_description:\n" + style + "\n" + detail
            + "\n\noverall_soundscape:\nDo not add unrelated dialogue, narration or a replacement song."
            + "\n\nnon_diegetic_music:\n<Audio 1> is the original source song segment. The host retains the complete original master soundtrack.")


def score_rows(request, shots):
    if "scoreRender" not in request:
        return [None] * len(shots)
    score = request["scoreRender"]
    if (request.get("newDirection") is not True or not isinstance(score, dict)
            or type(score.get("version")) is not int or score["version"] != 1
            or not isinstance(score.get("shots"), list) or len(score["shots"]) != len(shots)):
        raise ValueError("Invalid montage score.")
    for row, shot in zip(score["shots"], shots):
        if (not isinstance(row, dict) or type(row.get("index")) is not int or row["index"] != shot["index"]
                or type(row.get("directedView")) is not bool or not isinstance(row.get("voice"), str) or row["voice"] not in _VOICE
                or ((row["directedView"] or not shot["performerVisible"]) and row["voice"] != "soundtrack")
                or not isinstance(row.get("hints"), str) or not isinstance(row.get("scoped"), list)
                or any(type(i) is not int or i not in shot["referenceIndices"] for i in row["scoped"])):
            raise ValueError("Invalid montage score shot.")
        views = row.get("singleViews", [])
        if (not isinstance(views, list) or any(type(i) is not int or i not in shot["referenceIndices"] for i in views)
                or views != sorted(set(views))):
            raise ValueError("Invalid single-view reference selection.")
        parts = row.get("groupParts", {})
        if (not isinstance(parts, dict)
                or any(k not in {str(i) for i in shot["referenceIndices"] if i not in views}
                       or side not in ("left", "right") for k, side in parts.items())):
            raise ValueError("Invalid group portrait selection.")
    return score["shots"]


def portrait_half(image, side):
    w, h = image.size
    if side not in ("left", "right") or w < 2:
        raise ValueError("Invalid group portrait.")
    return image.crop((0, 0, (w + 1) // 2, h) if side == "left" else (w // 2, 0, w, h))


def single_view(image, np):
    """Keep the original unless all three full-height views are clearly separated by transparency."""
    w, h = image.size
    if "A" not in image.getbands() or w < 192 or h < 64 or w * h > 32_000_000:
        return image
    alpha = np.asarray(image.getchannel("A"))
    occupied = (alpha > 64).sum(axis=0) > max(2, h // 500)
    edges = np.flatnonzero(np.diff(np.r_[False, occupied, False]))
    if len(edges) != 6:
        return image
    a, b, c, d, e, f = map(int, edges)
    if min(c - b, e - d) < max(3, w // 200) or b > .48 * w or e < .52 * w:
        return image
    for left, right in ((a, b), (c, d), (e, f)):
        if not .12 * w < right - left < .46 * w:
            return image
        rows = np.flatnonzero((alpha[:, left:right] > 64).sum(axis=1) > max(2, (right - left) // 50))
        if len(rows) < .64 * h or rows[0] > .2 * h or rows[-1] < .8 * h:
            return image
    return image.crop((0, 0, (b + c) // 2, h))


_LABEL = re.compile(r"(?<!<)(?:<Subject\s+(?P<subject>[0-9]+)>|<Picture (?P<picture>[0-9]+)>)(?!>)"
                    r"|(?P<bad><\s*/?\s*(?:subjects?|pictures?)(?![a-z])|(?<![\w<])(?:subject|picture)\s*[0-9.]+\s*>)", re.I)


def subject_pairs(indices, variants, labels):
    pairs = []
    for picture, index in enumerate(indices, 1):
        if index in variants:
            pairs.append((labels[index], picture))
        if variants.get(index, True):
            pairs.append((index, picture))
    return pairs


def verify_labels(shot, prompt, total=None, *, route=None):
    # Check the final text, including style, reference hints and any changes by adapters.
    def reject(message):
        emit("prompt-invalid", index=shot["index"], total=total, reason="reference")
        raise ValueError(f"Shot {shot['index']}: {message}")

    subjects, pictures = set(), set()
    for match in _LABEL.finditer(prompt):
        if match.lastgroup == "bad":
            reject("malformed subject or picture label in final H3 text.")
        (subjects if match.lastgroup == "subject" else pictures).add(match[match.lastgroup])
    # Subject numbers are project indices or resolved variants. Picture numbers are
    # local to the actual route, with the previous frame in the last slot if present.
    if route is None:
        route = {"referenceIndices": shot["referenceIndices"], "previousFrame": shot["transition"] != "fresh"}
    indices = route["referenceIndices"]
    _, variants, labels = scene_subjects(shot, None, route)
    expected = subject_pairs(indices, variants, labels)
    definitions = prompt.partition("\n\nsummary:\n")[0]
    actual = re.findall(r"^<Subject ([0-9]+)> [^\n]*?<Picture ([0-9]+)>", definitions, re.M)
    if (actual != [(str(s), str(p)) for s, p in expected]
            or subjects != {str(s) for s, _ in expected}
            or pictures != {str(p) for p in range(1, len(indices) + int(route["previousFrame"]) + 1)}):
        reject("reference or picture mismatch in final H3 text.")


def verify_score_prompt(shot, references, route, score, prompt, *, total=None, check_labels=True):
    """Run after all adapters (including ULTRA hand focus), before any GPU work."""
    def reject(reason, message):
        emit("prompt-invalid", index=shot["index"], total=total, reason=reason)
        raise ValueError(f"Shot {shot['index']}: {message}")

    if check_labels:
        verify_labels(shot, prompt, total, route=route)
    indices = shot["referenceIndices"]
    anchor = shot["transition"] != "fresh"
    if (route["index"] != shot["index"] or route["transition"] != shot["transition"]
            or route["performerVisible"] != shot["performerVisible"] or route["referenceIndices"] != indices
            or route["previousFrame"] != anchor or len(indices) + int(anchor) > 9
            or any(int(i) not in indices for i, _ in SUBJECT_MARKER.findall(shot["prompt"]))):
        reject("reference", "selected pictures or transition disagree with the actual route.")
    scene, variants, labels = scene_subjects(shot, references, route)
    definitions = prompt.partition("\n\nsummary:\n")[0]
    detail = prompt.partition("\n\ndetailed_description:\n")[2].rpartition("\n\noverall_soundscape:\n")[0]
    expected = subject_pairs(indices, variants, labels)
    actual = [(int(subject), int(pic)) for subject, pic in
              re.findall(r"^<Subject (\d+)> [^\n]*?<Picture (\d+)>", definitions, re.M)]
    pictures = {int(p) for p in re.findall(r"<Picture (\d+)>", prompt)}
    subjects = {subject for subject, _ in expected}
    framing = ("A directed composition from the specified viewpoint" if score["directedView"] else
               f"A {shot.get('shotSize', 'medium')} composition from {shot.get('cameraAngle', 'eye_level')}")
    prior = f"<Picture {len(indices) + 1}> is the previous shot's near-final frame"
    if (actual != expected or pictures != set(range(1, len(indices) + int(anchor) + 1))
            or (prior in definitions) != anchor
            or any(suffix or int(i) not in subjects for i, suffix in SUBJECT_MARKER.findall(prompt))
            or score["hints"] not in detail):
        reject("reference", "reference or picture mismatch in final H3 text.")
    if framing not in detail:
        reject("framing", "framing mismatch in final H3 text.")
    if _VOICE[score["voice"]] not in detail or _MOUTH in detail.replace(scene, ""):
        reject("voice", "vocal cue mismatch in final H3 text.")
    if scene not in detail:
        reject("action", "approved action missing from final H3 text.")


def slice_audio(master, shot):
    """The author's controller PCM slicing, bound to our exact accepted slot."""
    rate = master["sample_rate"]
    start = round(shot["startSeconds"] * rate)
    end = round((shot["startSeconds"] + shot["durationSeconds"]) * rate)
    waveform = master["waveform"][..., start:end]
    if waveform.shape[-1] < 1:
        raise ValueError("A montage shot contains no source-song samples.")
    return {"waveform": waveform, "sample_rate": rate}


def previous_frame(path, torch, width, height, offset=3):
    """Author's count-3 anchor policy, streamed via the installed audited PyAV."""
    import av
    tail = deque(maxlen=offset)
    with av.open(str(path)) as source:
        if not source.streams.video:
            raise ValueError("The preceding montage clip has no video stream.")
        for frame in source.decode(source.streams.video[0]):
            if (frame.width, frame.height) != (width, height):
                raise ValueError("The preceding montage clip changed dimensions.")
            tail.append(frame.to_ndarray(format="rgb24"))
    if not tail:
        raise ValueError("The verified preceding montage clip could not be decoded.")
    return torch.from_numpy(tail[0].astype("float32") / 255)[None]


class NativeMontage(NativeMotion):
    def generate_shot(self, shot, audio, images, prompt, seed):
        with self.torch.no_grad():
            self.clip = self.nodes.CLIPLoader().load_clip(self.request["encoder"], "minimax", "default")[0]
            frame_plan = shot_frames(shot)
            conditioning, latent = tuple(self.encode.execute(self.clip, prompt, self.request["width"], self.request["height"],
                frame_plan["rawFrames"], "match", self.video_vae, self.audio_vae,
                ref_images={"ref_image_" + str(i): image for i, image in enumerate(images)},
                ref_audios={"ref_audio_0": audio}))
            self.clip = None
            self.memory.unload_all_models()
            gc.collect()
            self.memory.soft_empty_cache()
            model = self.nodes.UNETLoader().load_unet(self.request["model"], "default")[0]
            self.model = self.shift.execute(model, 12.0, 3.0)[0]
            noise = self.noise.get_noise(seed)[0]
            guider = self.guider.get_guider(self.model, conditioning)[0]
            sigmas = self.scheduler.get_sigmas(self.model, "simple", self.request.get("steps", 20), 1.0)[0]
            sampler = self.sampler_select.get_sampler("res_multistep")[0]
            result = self.sampler.sample(noise, guider, sampler, sigmas, latent)[0]
            return self.tensors(result)["video"]


def encode_shot(native, shot, video, destination):
    # Comfy's node executor normally supplies this guard. This offline adapter
    # must cover lazy VAE iteration and generator cleanup as well as sampling.
    with native.torch.no_grad():
        _encode_shot_without_gradients(native, shot, video, destination)


def _encode_shot_without_gradients(native, shot, video, destination):
    import av
    import numpy as np
    plan = shot_frames(shot)
    frames = native.streamer._generated_frame_generator(native.video_vae, [video], [plan["rawFrames"]], [0], 0, "lopata_any_song")
    written = 0
    try:
        with av.open(str(destination), "w", format="mp4") as output:
            stream = output.add_stream("libx264", rate=FPS)
            stream.width, stream.height = native.request["width"], native.request["height"]
            stream.pix_fmt = "yuv420p"
            stream.time_base = stream.codec_context.time_base = Fraction(1, FPS)
            stream.options = {"crf": str(max(10, min(35, round(36 - native.request.get("quality", 85) / 5)))), "preset": "medium"}
            for image in frames:
                if written >= plan["outputFrames"]:
                    break
                rgb = (image.clamp(0, 1).numpy() * 255).round().astype(np.uint8)
                frame = av.VideoFrame.from_ndarray(rgb, format="rgb24")
                frame.pts, frame.time_base = written, Fraction(1, FPS)
                for packet in stream.encode(frame):
                    output.mux(packet)
                del image, rgb, frame
                written += 1
            if written != plan["outputFrames"]:
                raise ValueError("The H3 montage shot did not cover its accepted slot.")
            for packet in stream.encode():
                output.mux(packet)
    finally:
        frames.close()
        gc.collect()
        native.memory.soft_empty_cache()


def verify_media(request, path, identity):
    result = subprocess.run([request["ffprobe"], "-v", "error", "-count_frames", "-select_streams", "v:0",
                             "-show_entries", "stream=width,height,avg_frame_rate,nb_read_frames,duration", "-of", "json", str(path)],
                            check=True, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, encoding="utf-8")
    stream = json.loads(result.stdout)["streams"][0]
    facts = {"width": int(stream["width"]), "height": int(stream["height"]),
             "frames": int(stream["nb_read_frames"]), "fps": str(stream["avg_frame_rate"])}
    if (facts["width"] != request["width"] or facts["height"] != request["height"]
            or facts["frames"] != identity["outputFrames"] or Fraction(facts["fps"]) != FPS):
        raise ValueError("The montage MP4 dimensions, frame count or frame rate do not match its receipt.")
    return facts


def assembly_command(request, joined, target, duration):
    return [request["ffmpeg"], "-nostdin", "-v", "error", "-y", "-i", str(joined),
            "-i", request["song"], "-map", "0:v:0", "-map", "1:a:0", "-map_metadata", "-1", "-map_chapters", "-1",
            "-c:v", "copy", "-c:a", "aac", "-b:a", "192k",
            "-t", format(duration, ".9f"), "-movflags", "+faststart+use_metadata_tags", str(target)]


def assemble(request, state, receipts, duration):
    joined = contained(state.root, "montage-joined.partial.mp4")
    scaled = contained(state.root, "montage-scaled.partial.mp4")
    staging, target = contained(state.root, "montage-raw.partial.mp4"), contained(state.root, "montage-raw.mp4")
    try:
        join_video([(state.data_path(item), item["identity"]["outputFrames"]) for item in receipts],
                   joined, FPS, request["width"], request["height"])
        width, height = request.get("outputWidth", request["width"]), request.get("outputHeight", request["height"])
        video = joined
        if (width, height) != (request["width"], request["height"]):
            scale_video(joined, scaled, FPS, width, height, request.get("quality", 85))
            video = scaled
        if shutil.disk_usage(state.root).free < video.stat().st_size:
            raise DiskSpaceError("The assembled video cannot be copied into the final container with the current free space.")
        result = subprocess.run(assembly_command(request, video, staging, duration), stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        if result.returncode:
            raise RuntimeError("Montage assembly failed: " + result.stderr.decode("utf-8", "replace")[-8000:])
        with staging.open("rb+") as stream:
            os.fsync(stream.fileno())
        reject_links(target)
        os.replace(staging, target)
    finally:
        for partial in (staging, joined, scaled):
            if partial.exists():
                partial.unlink()
    return target


def operation_identity(request, duration, files, facts):
    return {"generationMode": "montage", "sourceRevision": SOURCE_REVISION, "anySongSourceRevision": ANY_SONG_REVISION,
            **({"newDirection": True, "strictReferenceIndices": request["strictReferenceIndices"]}
               if request.get("newDirection") is True else {}),
            **({"scoreRender": request["scoreRender"]} if "scoreRender" in request else {}),
            "sourceSha256": {name: file_hash(path) for name, path in files.items()}, "pins": request["pins"],
            "songSha256": file_hash(request["song"]), "references": facts.get("referenceInputs", []),
            "montagePlan": request["montagePlan"], "referencePromptSha256": facts["referencePromptSha256"],
            "adapterSha256": file_hash(__file__),
            "stateAdapterSha256": file_hash(Path(__file__).with_name("song_clip_montage_state.py")),
            "mediaAdapterSha256": file_hash(Path(__file__).with_name("song_clip_montage_media.py")),
            "motionAdapterSha256": file_hash(Path(__file__).with_name("song_clip_motion.py")),
            "sharedStateSha256": file_hash(Path(__file__).with_name("song_clip_motion_state.py")),
            "duration": duration, "framesPerSecond": FPS,
            "settings": {key: request.get(key) for key in ("modelId", "model", "encoder", "videoVae", "audioVae", "width", "height",
                "outputWidth", "outputHeight", "quality", "steps", "seed", "device", "memoryMode", "vramReserveGb", "clipSeconds", "halfTime")}}


PRIOR_ADAPTERS = {
    "adapterSha256": "925c49c1e5dbd34dc4c77b642ebf1e8181e5dad8dfc85b651d63d449b0987f1c",
    "stateAdapterSha256": "69e1bd20bd7868da3cf0aa852d054b52f6ec534e402d227a15079cc1cab7d0a1",
    "mediaAdapterSha256": "4132875023b58ddeb1ee5a8df1775129964bebbeaf193f92e6f2225edeae815a",
    "motionAdapterSha256": "14bd9498c755b2aee2ce84ea2047bfa210f21b5d0d54ff74b8c0bc385f443f28",
}


PRE_TEXT_POLICY_ADAPTER_SHA256 = "09fed9805dc7c983a6009ece522eeb8ea220aae234cdb9a4f69946a5423c3a07"
PRE_STORAGE_MONTAGE_ADAPTER_SHA256 = "2302a708198e9d7741ff7236647c3e17d2e6fea2434fbdb89b84615db25af63a"
PRE_SUBJECT_VARIANTS_ADAPTERS = {
    "adapterSha256": "826e0e13eb9d4e92ac0df63286e85729291f3974090b90090477905c9c2a6f45",
    "stateAdapterSha256": "3df600bb7b9c11061ed9654f3a6d38e013a768ae1c6b4694910fc104306045ce",
}
PRE_DIRECTION_ADAPTER = "384303cab3a9dce83aa2e4ba2950495473509cc9e040f673f66fe49ba9969f2b"
PRE_SCORE_ADAPTER = "7dc7d0a6124435246996e1d2ef98f3a044f3dad48808c6449b1e29eaed81649c"
PRE_SCOPED_STYLE_ADAPTER = "5d546a3564c48dfa131cf80d322dc22ab7197e9ab3cd1cda965ca0d1ebbbf83f"
PRE_SINGLE_VIEW_ADAPTER = "0c7c8d1b506eda054bce1fd338f30e081478c66aae7c9da769b4aaeb66052831"
PRE_FRAME_COUNT_ADAPTER = "2f47ba648490809f2a7dc33bf2feb924a4cf9d3561a5a7d60ed538b7b16f152f"
PRE_LABEL_ADAPTER = "7d76e84295b95675cb527dd0685b9aeffc017c300d7615579142a81c1336c265"
PRE_SHARED_SUBJECT_ADAPTERS = {
    "adapterSha256": "e745be02a3b48a96bd92411fd6034fccf8b35d2955e94e7afdfccbc780711e8b",
    "stateAdapterSha256": "9d046aaad1d7a1ae84e1a76ced54996c5dbd675ba353a9cba8c98d95985320a6",
}
LEGACY_TEXT_POLICY_ADAPTERS = (
    PRE_TEXT_POLICY_ADAPTER_SHA256, PRE_STORAGE_MONTAGE_ADAPTER_SHA256, PRIOR_ADAPTERS["adapterSha256"],
)


def compatible_identity(stored, current):
    # A previous worker could only commit after all final prompts passed validation.
    # Require an exact match including every composed prompt digest.
    if stored == {**current, "adapterSha256": PRE_FRAME_COUNT_ADAPTER}:
        return stored
    if any("groupParts" in row for row in current.get("scoreRender", {}).get("shots", [])):
        return current
    if stored == {**current, "adapterSha256": PRE_LABEL_ADAPTER}:
        return stored
    if any("singleViews" in row for row in current.get("scoreRender", {}).get("shots", [])):
        return current
    if stored == {**current, "adapterSha256": PRE_SINGLE_VIEW_ADAPTER}:
        return stored
    if stored == {**current, "adapterSha256": PRE_SCOPED_STYLE_ADAPTER}:
        return stored
    if "scoreRender" in current:
        return current
    if stored == {**current, "adapterSha256": PRE_SCORE_ADAPTER}:
        return stored
    if current.get("newDirection") is True:
        return current
    if stored == {**current, "adapterSha256": PRE_DIRECTION_ADAPTER}:
        return stored
    variants = [derived_portrayals(shot) for shot in current.get("montagePlan", {}).get("shots", ())]
    pre_shared = {**current, **PRE_SHARED_SUBJECT_ADAPTERS}
    if any(variants):
        return pre_shared if stored == pre_shared and not any(any(items.values()) for items in variants) else current
    prior = {**current, **PRIOR_ADAPTERS}
    pre_variants = {**current, **PRE_SUBJECT_VARIANTS_ADAPTERS}
    pre_storage = {**pre_variants, "adapterSha256": PRE_STORAGE_MONTAGE_ADAPTER_SHA256,
                   "motionAdapterSha256": PRE_STORAGE_ADAPTER_SHA256}
    pre_text_policy = {**pre_variants, "adapterSha256": PRE_TEXT_POLICY_ADAPTER_SHA256}
    return stored if stored in (prior, pre_storage, pre_text_policy, pre_variants, pre_shared) else current


def output_frame_count(parts, duration):
    """Use the accepted shot grid. ffprobe rounds its audio duration to microseconds."""
    count = 0
    for part in parts:
        if (type(part.get("startFrame")) is not int or part["startFrame"] != count
                or type(part.get("outputFrames")) is not int or part["outputFrames"] < 1):
            raise ValueError("Invalid or discontinuous montage frame ranges.")
        count += part["outputFrames"]
    end = duration * FPS
    if count <= 0 or not math.isfinite(end) or end <= 0:
        raise ValueError("Invalid montage duration or frame count.")
    rounded = math.ceil(end)
    # Match validate_plan's 10 microsecond audio tolerance at an exact frame boundary.
    if rounded != count and (abs(rounded - count) != 1 or abs(end - min(count, rounded)) > FPS * .00001 + 1e-7):
        raise ValueError("The accepted shot frames do not cover the song.")
    return count


def verify_result(request, request_file, state, identity, actual_adapter, facts, receipts, previous_hash, duration):
    """Read-only acceptance of an already committed run; never re-mux or rewrite."""
    if request_file is None:
        raise ValueError("A source request file is required for montage receipt verification.")
    result = read_document(contained(state.root, "worker-result.json"), maximum=None)
    target = contained(state.root, "montage-raw.mp4")
    frames = output_frame_count((r["identity"] for r in receipts), duration)
    if isinstance(result, dict) and result.get("actualAdapterSha256") != actual_adapter:
        # Keep the original receipt byte for byte. Historical adapters reported
        # the ceiling of the rounded audio length. RTX reads the shot grid below.
        frames = math.ceil(duration * FPS)
    expected = {"output": str(target), "duration": duration, "frames": frames,
                "outputSha256": file_hash(target), "outputBytes": target.stat().st_size,
                "completedChunks": len(receipts), "completedShots": len(receipts),
                "inputHash": state.input_hash, "seed": state.seed, "sourceRevision": SOURCE_REVISION,
                "anySongSourceRevision": ANY_SONG_REVISION, "generationMode": "montage",
                "montagePlanInputHash": request["montagePlan"]["inputHash"],
                "montagePlanSha256": object_hash(request["montagePlan"]), "checkpointHash": previous_hash,
                "audioMuxRequired": False,
                "hostRequestSha256": file_hash(request_file), "shotReceipts": receipts, **facts}
    compatible = {identity["adapterSha256"], actual_adapter}
    if identity["adapterSha256"] != actual_adapter:
        # An older checkpoint may have been completed by the last worker.
        compatible.add(PRE_FRAME_COUNT_ADAPTER)
        compatible.add(PRE_LABEL_ADAPTER)
        compatible.add(PRE_SINGLE_VIEW_ADAPTER)
        compatible.add(PRE_SCOPED_STYLE_ADAPTER)
    if "scoreRender" not in request:
        compatible.add(PRE_SCORE_ADAPTER)
    if (not isinstance(result, dict) or result.get("actualAdapterSha256") not in compatible
            or any(canonical(result.get(key)) != canonical(value) for key, value in expected.items())
            or type(result.get("seconds")) not in (int, float) or not math.isfinite(result["seconds"]) or result["seconds"] < 0):
        raise ValueError("The completed montage receipt no longer matches its actual inputs, routes, prompts or artifacts.")
    return result


def run(request, request_file=None, verify_only=False):
    started = time.monotonic()
    validate_request(request)
    job = Path(request["job"]).absolute()
    if verify_only and (not job.is_dir() or not contained(job, "montage-state.json").is_file()):
        raise ValueError("The montage verification requires an existing committed state.")
    job.mkdir(parents=True, exist_ok=True)
    with operation_lock(job):
        duration = probe_audio_seconds(request)
        references = reference_inputs(request)
        shots = validate_plan(request.get("montagePlan"), duration, references)
        files = source_files(request)
        director = load_module("lopata_anysong_director", files["director_parser.py"])
        selector, composer = director.MiniMaxH3ReferenceSelector(), director.MiniMaxH3PromptComposer()
        routes = [route_shot(selector, shot, references) for shot in shots]
        state_path = contained(job, "montage-state.json")
        stored = read_document(state_path, maximum=None).get("identity") if state_path.exists() else None
        preserve_legacy_text_rules = (
            isinstance(stored, dict) and stored.get("adapterSha256") in LEGACY_TEXT_POLICY_ADAPTERS
        )
        strict = None
        if request.get("newDirection") is True:
            strict = request.get("strictReferenceIndices")
            if (not isinstance(strict, list) or any(type(i) is not int or i < 1 or i > len(references) for i in strict)
                    or strict != sorted(set(strict))):
                raise ValueError("Invalid reference fidelity selections.")
        prompts = []
        scores = score_rows(request, shots)
        for shot, route, score in zip(shots, routes, scores):
            prompt = compose_prompt(composer, request["montagePlan"], shot, references, route,
                                    preserve_legacy_text_rules=preserve_legacy_text_rules, strict_references=strict,
                                    **({"score": score} if score else {}))
            if score:
                verify_score_prompt(shot, references, route, score, prompt, total=len(shots), check_labels=False)
            prompts.append(prompt)
        facts = reference_receipt(request)
        facts["referencePromptSha256"] = [hashlib.sha256(prompt.encode("utf-8")).hexdigest() for prompt in prompts]
        current_identity = operation_identity(request, duration, files, facts)
        actual_adapter = current_identity["adapterSha256"]
        identity = compatible_identity(stored, current_identity)
        # A legacy job may have already rendered part of a malformed but immutable
        # script. Only exact historical identity (including every prompt hash) qualifies.
        if identity is current_identity:
            for shot, route, prompt in zip(shots, routes, prompts):
                verify_labels(shot, prompt, len(shots), route=route)
        state = MontageState(job, identity, request.get("seed", -1), read_only=verify_only)
        native = None
        receipts, previous_hash = [], state.input_hash
        completed_bytes, completed_frames = 0, 0
        total_frames = output_frame_count((shot_frames(s) for s in shots), duration)
        verify = lambda path, item: verify_media(request, path, item)
        emit("plan", inputHash=state.input_hash, seed=state.seed, total=len(shots), duration=duration,
             frames=total_frames, generationMode="montage")
        try:
            for shot, route, prompt, score in zip(shots, routes, prompts, scores):
                receipt = state.load(shot, previous_hash, verify)
                if receipt is None:
                    if verify_only:
                        raise ValueError("The montage verification found an incomplete shot; generation was not started.")
                    if native is None:
                        bytes_per_frame = completed_bytes / completed_frames if completed_frames else None
                        emit("space-estimate", availableBytes=shutil.disk_usage(job).free, totalFrames=total_frames,
                             cachedFrames=completed_frames, audioTargetBytes=math.ceil(duration * 192000 / 8),
                             projectedRemainingShotBytes=None if bytes_per_frame is None else
                             math.ceil(bytes_per_frame * (total_frames - completed_frames)))
                        native = NativeMontage(request, job)
                        native.chunk_count = len(shots)
                        master = decode_master_audio(request["song"], native.torch)
                        if file_hash(request["song"]) != identity["songSha256"]:
                            raise ValueError("The original song changed while decoding the montage soundtrack.")
                        native.load_vaes()
                    native.chunk_index = shot["index"]
                    images = []
                    import numpy as np
                    from PIL import Image, ImageOps
                    for index in route["referenceIndices"]:
                        path = Path(references[index - 1]["file"])
                        reject_links(path)
                        image_data = path.read_bytes()
                        if hashlib.sha256(image_data).hexdigest() != identity["references"][index - 1]["sha256"]:
                            raise ValueError("A reference changed before it could be used in a montage shot.")
                        with Image.open(io.BytesIO(image_data)) as image:
                            image = ImageOps.exif_transpose(image)
                            if score and (side := score.get("groupParts", {}).get(str(index))):
                                view = portrait_half(image, side)
                                emit("reference-view", index=shot["index"], picture=index, side=side,
                                     sourceSize=list(image.size), viewSize=list(view.size))
                                image = view
                            if score and index in score.get("singleViews", []):
                                view = single_view(image, np)
                                emit("reference-view", index=shot["index"], picture=index,
                                     sourceSize=list(image.size), viewSize=list(view.size))
                                image = view
                            image = image.convert("RGB")
                            image.thumbnail((2048, 2048))
                            images.append(native.torch.from_numpy(np.array(image).astype("float32") / 255)[None])
                    if route["previousFrame"]:
                        images.append(previous_frame(state.data_path(receipts[-1]), native.torch,
                                                     request["width"], request["height"]))
                    emit("chunk-start", index=shot["index"], total=len(shots), startFrame=shot_frames(shot)["startFrame"],
                         fraction=.08 + .77 * (shot["index"] - 1) / len(shots), message=route["description"])
                    video = native.generate_shot(shot, slice_audio(master, shot), images, prompt,
                                                 (state.seed + shot["index"] - 1) % 2**53)
                    native.release_sampling()
                    receipt = state.commit(shot, previous_hash, lambda path: encode_shot(native, shot, video, path), verify, route)
                    del video, images
                    emit("chunk", index=shot["index"], total=len(shots), checkpoint=receipt, files=state.files(receipt),
                         fraction=.08 + .77 * shot["index"] / len(shots))
                else:
                    if receipt["route"] != route:
                        raise ValueError("The completed montage shot has different routing facts.")
                    emit("cached", index=shot["index"], total=len(shots), checkpoint=receipt,
                         fraction=.08 + .77 * shot["index"] / len(shots))
                receipts.append(receipt)
                completed_bytes += receipt["data"]["size"]
                completed_frames += receipt["identity"]["outputFrames"]
                if not verify_only and len(receipts) == 1:
                    emit("space-estimate", availableBytes=shutil.disk_usage(job).free, totalFrames=total_frames,
                         cachedFrames=completed_frames, audioTargetBytes=math.ceil(duration * 192000 / 8),
                         projectedRemainingShotBytes=math.ceil(completed_bytes / completed_frames * (total_frames - completed_frames)))
                previous_hash = receipt["data"]["sha256"]
            if completed_frames != total_frames:
                raise ValueError("Completed shot length differs from the accepted montage plan.")
            if verify_only:
                result = verify_result(request, request_file, state, identity, actual_adapter, facts, receipts, previous_hash, duration)
                emit("verified", fraction=1, message="Existing montage checkpoints, prompts and result were verified", **result)
                return result
            emit("stage", stage="montage-assembly", fraction=.9, message="Assembling accepted montage shots with the complete original song")
            output = assemble(request, state, receipts, duration)
            if file_hash(request["song"]) != identity["songSha256"] or reference_receipt(request).get("referenceInputs", []) != identity["references"]:
                raise ValueError("A source attachment changed before the montage result was accepted.")
            if {name: file_hash(path) for name, path in files.items()} != identity["sourceSha256"]:
                raise ValueError("The audited Any Song helpers changed during montage generation.")
            result = {"output": str(output), "duration": duration, "frames": completed_frames,
                      "outputSha256": file_hash(output), "outputBytes": output.stat().st_size,
                      "seconds": time.monotonic() - started, "completedChunks": len(receipts), "completedShots": len(receipts),
                      "inputHash": state.input_hash, "seed": state.seed, "sourceRevision": SOURCE_REVISION,
                      "anySongSourceRevision": ANY_SONG_REVISION, "generationMode": "montage",
                      "montagePlanInputHash": request["montagePlan"]["inputHash"],
                      "montagePlanSha256": object_hash(request["montagePlan"]), "checkpointHash": previous_hash,
                      "audioMuxRequired": False, "actualAdapterSha256": actual_adapter,
                      "shotReceipts": receipts, **facts}
            if request_file is not None:
                result["hostRequestSha256"] = file_hash(request_file)
            atomic_json(contained(job, "worker-result.json"), result)
            emit("complete", fraction=1, message="The complete montage music video is ready", **result)
            return result
        finally:
            if native is not None:
                native.release_sampling()


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO, stream=sys.stderr, format="%(asctime)s %(levelname)s %(message)s", force=True)
    faulthandler.enable(file=sys.stderr)
    try:
        analysis_mode = len(sys.argv) == 3 and sys.argv[1] == "--analyze"
        verify_mode = len(sys.argv) == 3 and sys.argv[1] == "--verify"
        source = sys.argv[2] if analysis_mode or verify_mode else sys.argv[1]
        payload = json.loads(Path(source).read_text(encoding="utf-8-sig"))
        analyze(payload) if analysis_mode else run(payload, source, verify_only=verify_mode)
    except Exception as error:
        emit("error", fraction=0, message=str(error), type=type(error).__name__)
        logging.exception("H3 Any Song montage failed")
        sys.exit(1)
