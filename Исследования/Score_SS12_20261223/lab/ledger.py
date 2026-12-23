"""Text-only experiment. A journal of accepted scenes and provable corrections.

Only temporary laboratory files are allowed as storage. Not a reader/writer
for the application's project format. All frame intervals are half-open.
"""
from collections import defaultdict
from copy import deepcopy
from dataclasses import dataclass
import hashlib
import json
import os
from pathlib import Path


def fingerprint(obj):
    raw = json.dumps(obj, sort_keys=True, ensure_ascii=False, allow_nan=False).encode("utf-8")
    return hashlib.sha256(raw).hexdigest()


def active_facts(scenes, frame, fixed=()):
    """Assess explicit state. Last update wins only within one authority.
    Never restore a superseded value when an unrelated hint is absent.
    """
    def changes():
        for command in fixed:
            yield command, "author", "author"
        for s in scenes:
            if s["lo"] > frame:
                break
            for event in s["effects"]:
                yield event, s["id"], fingerprint(s)

    groups = defaultdict(list)
    for event, origin, revision in changes():
        if event["at"] <= frame < event.get("until", float("inf")):
            key = event["entity"], event["property"]
            score = event["priority"], event["at"]
            groups[key].append((score, event["value"], origin, revision, event["source"]))
    result = {}
    for key, items in groups.items():
        rank = max(row[0] for row in items)
        latest = [row for row in items if row[0] == rank]
        values = {row[1] for row in latest}
        result[key] = dict(value=next(iter(values)) if len(values) == 1 else None,
                           conflict=len(values) > 1, evidence=[row[2:] for row in latest])
    return result


def lookup(scenes, frame, tokens):
    """Sparse search strictly inside the present version, before the cut."""
    hits = []
    for s in scenes:
        if s["hi"] > frame:
            break
        score = sum(t.casefold() in s["prompt"].casefold() for t in tokens)
        if score:
            hits.append((score, s["lo"], s["id"], fingerprint(s)))
    return sorted(hits, reverse=True)


@dataclass(frozen=True)
class Evidence:
    source: str
    quote: str
    cause: str
    observed: str
    rule: str


@dataclass(frozen=True)
class Fix:
    scene: int
    field: str
    before: object
    after: object
    evidence: Evidence


def replace_exact(value, old, new, *, text):
    if not text:
        if value != old:
            raise ValueError("the field was edited")
        return deepcopy(new)
    # A missing or ambiguous target cannot be changed by this experiment.
    if not old or value.count(old) != 1:
        raise ValueError("expected one literal anchor")
    return value.replace(old, new, 1)


def apply_delta(doc, items, marks=None, capture=False):
    scenes = {s["id"]: s for s in deepcopy(doc)}
    for item in items:
        scene, field = scenes[item["scene"]], item["field"]
        if field not in ("prompt", "referenceIndices", "performerVisible", "effects"):
            raise ValueError("immutable timeline")
        old, new = item["before"], item["after"]
        before = scene[field]
        scene[field] = replace_exact(before, old, new, text=field == "prompt")
        if marks is None:
            continue
        start = before.index(old) if field == "prompt" else 0
        for mark in marks:
            if (mark["scene"], mark["field"]) != (scene["id"], field):
                continue
            if field == "prompt":
                if start + len(old) <= mark["position"]:
                    mark["position"] += len(new) - len(old)
                    continue
                if start >= mark["position"] + mark["length"]:
                    continue
            raise ValueError("later edit intersects correction")
        if capture:
            mark = dict(scene=scene["id"], field=field)
            if field == "prompt":
                mark.update(position=start, length=len(new))
            marks.append(mark)
    return list(scenes.values())


def replay(data, track=None, omit=None):
    doc = data["original"]
    marks = []
    for entry in data["history"]:
        if entry["kind"] == "undo":
            continue
        key = entry.get("token")
        if key and (key == omit or key in data["cancelled"]):
            continue
        doc = apply_delta(doc, entry["items"], marks, capture=track is not None and key == track)
    if omit is None and doc != data["current"]:
        raise ValueError("history conflict")
    return doc, marks


class Journal:
    """Atomic corrections and selective rollback. No edits to past entries."""
    def __init__(self, path, check):
        self.path = Path(path)
        self.check = check
        if not self.path.name.endswith(".experiment.json"):
            raise ValueError("scratch files only")
        self.data = json.loads(self.path.read_text(encoding="utf-8"))
        self.digest = fingerprint(self.data)
        self.check(self.data["current"])

    @classmethod
    def create(cls, path, scenes, sources, check):
        if not Path(path).name.endswith(".experiment.json"):
            raise ValueError("scratch files only")
        check(scenes)
        with Path(path).open("x", encoding="utf-8") as file:
            json.dump(dict(original=scenes, current=scenes, sources=sources,
                           history=[], cancelled=[]), file, ensure_ascii=False)
        return cls(path, check)

    def commit(self, candidate, record, cancel=None):
        self.check(candidate)
        data = deepcopy(self.data)
        data["current"] = candidate
        data["history"].append(record)
        if cancel is not None:
            data["cancelled"].append(cancel)
        if self.digest != fingerprint(json.loads(self.path.read_text(encoding="utf-8"))):
            raise ValueError("stale revision")
        temp = self.path.with_suffix(".pending")
        with temp.open("x", encoding="utf-8") as file:
            json.dump(data, file, ensure_ascii=False, allow_nan=False)
            file.flush()
            os.fsync(file.fileno())
        os.replace(temp, self.path)
        self.data, self.digest = data, fingerprint(data)

    def correct(self, fixes, verify, expected):
        if not fixes or expected != self.digest:
            raise ValueError("stale or empty proposal")
        items = []
        scenes = {s["id"]: s for s in self.data["current"]}
        for fix in fixes:
            e = fix.evidence
            text = self.data["sources"].get(e.source, "")
            if not e.quote or e.quote not in text or not e.observed or not e.cause:
                raise ValueError("evidence missing")
            if fix.before == fix.after or not verify(fix, scenes, self.data["sources"]):
                raise ValueError("unproven conflict")
            items.append(dict(scene=fix.scene, field=fix.field, before=fix.before,
                              after=fix.after, evidence=vars(e)))
        token = fingerprint([{k: v for k, v in i.items() if k != "evidence"} for i in items])
        if token in self.data["cancelled"]:
            raise ValueError("previously declined")
        updated = apply_delta(self.data["current"], items, [], capture=True)
        self.commit(updated, dict(kind="correction", token=token, items=items))
        return token

    def manual(self, scene_id, field, before, after):
        item = dict(scene=scene_id, field=field, before=before, after=after)
        self.commit(apply_delta(self.data["current"], [item]), dict(kind="manual", items=[item]))

    def marks(self, token):
        if token in self.data["cancelled"]:
            raise ValueError("already undone")
        current, marks = replay(self.data, track=token)
        if not marks:
            raise ValueError("unknown correction")
        # TextBox positions in the Windows editor count UTF-16 code units.
        prompts = {s["id"]: s["prompt"] for s in current}
        for m in marks:
            if m["field"] == "prompt":
                text, start, size = prompts[m["scene"]], m["position"], m["length"]
                m["position"] = len(text[:start].encode("utf-16-le")) // 2
                m["length"] = len(text[start:start + size].encode("utf-16-le")) // 2
        return marks

    def undo(self, token):
        self.marks(token)  # Reject later overlapping edits before rebasing.
        entry = next(r for r in self.data["history"] if r.get("token") == token and r["kind"] == "correction")
        restored, _ = replay(self.data, omit=token)
        self.commit(restored, dict(kind="undo", token=token, items=entry["items"]), token)
