"""Offline Qwen3 song transcription and timestamp verification for LOPATA."""
import argparse
from dataclasses import dataclass
import gc
import json
import math
import os
from pathlib import Path
import re
from statistics import median
import sys
import tempfile
import wave

RATE = 16000
MAX_SECONDS = 300  # ForcedAligner context. The host routes longer tracks separately.
HAN = re.compile(r'[\u3400-\u4dbf\u4e00-\u9fff\uf900-\ufaff\U00020000-\U000323af]')


def read_audio(path):
    with wave.open(str(path), 'rb') as stream:
        if (stream.getnchannels(), stream.getsampwidth(), stream.getframerate()) != (1, 2, RATE):
            raise ValueError('Expected mono PCM16/16 kHz audio.')
        frames = stream.getnframes()
        if frames > RATE * MAX_SECONDS:
            return None
        data = stream.readframes(frames)
        if len(data) != frames * 2:
            raise ValueError('Truncated PCM data.')
    return np.frombuffer(data, '<i2').astype(np.float32) / 32768.


def activity(audio):
    # A model can supply plausible-looking timestamps even for all-zero input.
    n = RATE // 25
    frames = audio[:len(audio) // n * n].reshape(-1, n)
    rms = np.mean(frames * frames, axis=1) ** .5
    return rms > max(.00015, .01 * np.percentile(rms, 95))


def audible(active, start, end):
    section = active[int(start * 25):math.ceil(end * 25)]
    if not len(section) or not section[:6].any() or not section[-6:].any():
        return False
    return np.diff(np.flatnonzero(section)).max(initial=0) < 30 and section.mean() >= .5


def load_model(folder, transcribe, device):
    folder = Path(folder).resolve(strict=True)
    if not folder.is_dir():
        raise ValueError('Missing model directory.')
    processor = tf.AutoProcessor.from_pretrained(folder, local_files_only=True, trust_remote_code=False)
    cls = tf.AutoModelForMultimodalLM if transcribe else tf.AutoModelForTokenClassification
    dtype = torch.bfloat16 if device.startswith('cuda:') and torch.cuda.is_bf16_supported() else torch.float32
    model = cls.from_pretrained(folder, local_files_only=True, trust_remote_code=False,
                                use_safetensors=True, dtype=dtype).eval().to(device)
    return processor, model


def recognize(folder, device, audio):
    p, model = load_model(folder, True, device)
    # Let the recording confirm the language. Forcing zh would also transcribe unrelated sounds.
    x = p.apply_transcription_request(audio=audio, language=None, return_tensors='pt')
    x = x.to(device=model.device, dtype=model.dtype)
    result = model.generate(**x, do_sample=False, max_new_tokens=2048)
    ids = result[:, x.input_ids.shape[1]:]
    if ids.shape[1] >= 2048:
        return 'unreliable', []
    answer = p.decode(ids, return_format='parsed')[0]
    text = answer['transcription'].strip()
    if not text:
        return 'unreliable', []
    if (answer['language'] or '').lower() not in ('chinese', 'cantonese', 'zh', 'yue'):
        return 'not_chinese', []
    phrases = [s.strip() for s in re.split(r'[\r\n，。！？；、,.!?;]+', text) if s.strip()]
    return 'ok', [s for s in phrases if HAN.search(s) and not re.search(
        r'^(?:字幕|感谢观看|谢谢观看|请勿模仿|订阅频道)|(.)(?:\1){7,}', s)]


@dataclass
class Probe:
    # Corrected positions are used only for choosing which audio to inspect again.
    # Votes use observed markers exclusively, never the processor's interpolations.
    start: float
    end: float
    head: float
    tail: float
    middle: float
    changes: int
    scores: list
    first: float
    last: float
    votes_start: bool
    votes_end: bool
    lo: float
    hi: float
    kind: str

    @property
    def confidence(self):
        return sum(self.scores) / len(self.scores)


def align(p, model, audio, lines, lo=0., shift=0., kind='full'):
    groups = [p.split_words_for_alignment(line, language='zh') for line in lines]
    x, words = p.prepare_forced_aligner_inputs(audio=audio, transcript=' '.join(lines),
                                              language='zh', return_tensors='pt')
    if not all(groups) or words[0] != [word for group in groups for word in group]:
        raise ValueError('Unexpected alignment tokenization.')
    x = x.to(device=model.device, dtype=model.dtype)
    marker = model.config.timestamp_token_id
    mask = x.input_ids[0] == marker
    if int(mask.sum()) != 2 * len(words[0]):
        raise ValueError('Missing alignment markers.')
    logits = model(**x, use_cache=False).logits
    probs, ids = logits[0, mask].float().softmax(-1).max(dim=-1)
    raw = [round(t * p.timestamp_segment_time / 1000, 3) for t in ids.tolist()]
    confidence = probs.tolist()
    if not all(math.isfinite(value) for value in confidence):
        raise DeviceUnavailable('Non-finite alignment scores.')
    decoded = p.decode_forced_alignment(logits, x.input_ids, words, marker)[0]
    bounded = [unit[key] for unit in decoded for key in ('start_time', 'end_time')]
    rows, offset = [], 0
    hi = len(audio) / RATE + shift
    for group in groups:
        stop = offset + len(group) * 2
        times = raw[offset:stop]
        fixed = bounded[offset:stop]
        changes = sum(a != b for a, b in zip(times, fixed))
        start, end = round(times[0]+shift, 3), round(times[-1]+shift, 3)
        rows.append(Probe(fixed[0]+shift, fixed[-1]+shift,
                          median(fixed[::2])+shift, median(fixed[1::2])+shift,
                          median(times[::2])+shift, changes, confidence[offset:stop:2],
                          start, end, times[0] == fixed[0] and (len(group) == 1 or abs(times[0]-times[2]) < 3),
                          times[-1] == fixed[-1], lo, hi, kind))
        offset = stop
    return rows


def recheck(p, model, audio, lines, rows):
    """Gather independent views of each line under different neighbouring lyrics and crop boundaries."""
    duration = len(audio) / RATE
    checks = [[] for _ in rows]
    seen = set()
    for size, stride in ((5, 2), (8, 3)):
        for i in sorted(set(range(0, len(rows)-size+1, stride)) | {max(0, len(rows)-size)}):
            batch = rows[i:i+size]
            a, b = batch[0], batch[-1]
            start = max(0, min(a.head-2.5, max(a.start-1.5, a.head-6)))
            end = min(duration, max(b.tail+2.5, min(b.end+1.5, b.tail+6)))
            start = round(start * 25) / 25
            key = i, len(batch), start, end
            if end-start < 1 or key in seen or (start == 0 and end == duration and len(batch) == len(rows)):
                continue
            seen.add(key)
            wave_part = audio[round(start*RATE):round(end*RATE)]
            for j, probe in enumerate(align(p, model, wave_part, lines[i:i+size], start, start, 'window')):
                checks[i+j].append(probe)

    # A first token may stick to the edge of a cropped recording. Supply a short
    # confident phrase from this same song before the crop and discard it afterwards.
    anchors = sorted((i for i, r in enumerate(rows) if r.changes == 0 and 2 <= r.end-r.start <= 6),
                     key=lambda j: -median(rows[j].scores))[:3]
    for i, (row, group) in enumerate(zip(rows, checks)):
        real = [r.first for r in group if r.lo+.15 < r.first < r.hi-.15]
        if (real and row.votes_start and abs(median(real)-row.start) <= .55 and
                row.scores[0] >= .15 and row.end-row.start <= 9):
            continue
        center = median(r.middle for r in group) if group else row.head
        target = lines[i:i+2]
        end = min(duration, max(center+6, min(rows[i+len(target)-1].head+4, center+14)))
        for pad, j in zip((6, 8, 10), anchors):
            context = rows[j]
            head = max(0, round((center-pad)*RATE))
            tail = round(end*RATE)
            if tail-head < RATE:
                continue
            pre = audio[max(0, round((context.start-.16)*RATE)):round((context.end+.16)*RATE)]
            pre = np.concatenate((pre, np.zeros(4800, dtype=np.float32)))
            crop = np.concatenate((pre, audio[head:tail]))
            shift = (head-len(pre)) / RATE
            probe = align(p, model, crop, [lines[j]]+target, head/RATE, shift, 'context')[1]
            group.append(probe)
    return checks


def votes(probes, start, lower, upper, *, supplied=True):
    candidates = []
    for r in probes:
        value, valid = (r.first, r.votes_start) if start else (r.last, r.votes_end)
        if not valid or not lower <= value <= upper:
            continue
        if r.kind != 'full' and not r.lo+.3 < value < r.hi-.3:
            continue
        candidates.append((value, r))
    if not candidates:
        return None
    tolerance = .28 if start else .4
    groups = [[x for x in candidates if abs(x[0]-t) <= tolerance] for t, _ in candidates]
    best = max(groups, key=lambda group: (len(group), len({r.kind for _, r in group})))
    # Return an observed marker, including when there are two different estimates.
    center = median(value for value, _ in best)
    chosen = min(best, key=lambda x: (abs(x[0]-center), -x[1].confidence))
    if len(best) < 2:
        # The end of a sustained final syllable may shift across windows.
        # Require a strongly supported local reading and a nearby second ending.
        if start or chosen[1].confidence < .1 or not any(
                other is not chosen[1] and abs(t-chosen[0]) <= 1.4 for t, other in candidates):
            return None
    if max(r.confidence for _, r in best) < .105:
        return None
    if start and supplied and not any(r.changes <= max(2, len(r.scores) // 4) and r.confidence >= .105
                                      for _, r in best):
        # Supplied text has no corroborating recognition pass. An unrelated line
        # can borrow surrounding times even though its syllables do not match.
        return None
    return chosen[0]


def check_repeats(p, model, audio, lines, probes, starts):
    """Consecutive identical lines can be assigned to the same sung phrase."""
    duration = len(audio) / RATE
    for i in range(len(lines)-1):
        if lines[i] != lines[i+1]:
            continue
        left, right = starts[i:i+2]
        if left is not None and right is not None and right-left > .3:
            continue
        origin = left if left is not None else right
        if origin is None:
            continue
        stop = min(len(lines), i+4)
        limit = starts[stop] if stop < len(lines) else duration
        if limit is None or limit-origin > 25 or limit-origin < 1:
            continue
        local = [[] for _ in lines[i:stop]]
        # Keep crops on a 40 ms grid, as for the other local windows.
        for pad in (.48, .8, 1., 1.28, 2., 4.):
            lo = max(0, round((math.floor(origin*25)/25-pad)*RATE))
            if lo == 0:
                break
            clip = audio[lo:round((limit+.4)*RATE)]
            for group, row in zip(local, align(p, model, clip, lines[i:stop], lo/RATE, lo/RATE, 'repeat')):
                group.append(row)
        candidates = [votes(g, True, 0, limit) for g in local]
        a, b = candidates[:2]
        if a is None or b is None or b-a <= .3 or abs(a-origin) > .3:
            continue
        if votes(local[0], False, a+.08, b) is None:
            continue
        for j, (group, t) in enumerate(zip(local, candidates), i):
            if t is not None and (j <= i+1 or starts[j] is None):
                probes[j], starts[j] = group, t


def verify(p, model, audio, indexed, active):
    lines = [text for _, text in indexed]
    full = align(p, model, audio, lines)
    scores = [s for row in full for s in row.scores]
    # Reject globally incompatible lyrics before looking for favourable local crops.
    if median(scores) < .09 or sum(r.changes for r in full) > .95 * len(scores):
        return []
    checks = recheck(p, model, audio, lines, full)
    duration = len(audio) / RATE
    if len(lines) < 5:
        # A short clip can otherwise give the identical context several times.
        for pad in (.64, 1.12):
            if duration + 2 * pad > MAX_SECONDS:
                continue
            padded = np.pad(audio, round(pad*RATE))
            for i, probe in enumerate(align(p, model, padded, lines, -pad, -pad, 'padded')):
                checks[i].append(probe)
    probes = [group+[row] for row, group in zip(full, checks)]
    starts = [votes(group, True, 0, duration, supplied=index >= 0)
              for group, (index, _) in zip(probes, indexed)]
    check_repeats(p, model, audio, lines, probes, starts)
    result = []
    for i, ((index, text), start) in enumerate(zip(indexed, starts)):
        if start is None or (result and start < result[-1]['end']):
            continue
        limit = next((t for t in starts[i+1:] if t is not None), duration)
        latest = min(start+20, limit, duration)
        end = votes(probes[i], False, start+.08, latest)
        if end is None:
            # One independent crop with extra lead-in for ambiguous sustained syllables.
            lo, hi = max(0, i-3), min(len(lines), i+3)
            head = max(0, round((full[lo].head-4)*RATE))
            tail = min(len(audio), round((full[hi-1].tail+4)*RATE))
            if head < start*RATE < tail and tail-head < len(audio):
                boundary = align(p, model, audio[head:tail], lines[lo:hi], head/RATE, head/RATE, 'boundary')[i-lo]
                if boundary.votes_start and abs(start-boundary.first) <= .28:
                    end = votes(probes[i]+[boundary], False, start+.08, latest)
        if end is None or not audible(active, start, end):
            continue
        result.append(dict(index=index, text=text, start=start, end=end))
    return result


def run(request):
    audio = read_audio(request['input'])
    if audio is None:
        return 'too_long', []
    if len(audio) < RATE // 2:
        return 'silence' if not np.any(audio) else 'unreliable', []
    active = activity(audio)
    if active.sum() < 5:
        return 'silence', []
    lines = request['lyrics']
    device = request['device']
    if device != 'cpu':
        if not torch.cuda.is_available() or int(device.split(':')[1]) >= torch.cuda.device_count():
            raise DeviceUnavailable('Requested device unavailable.')
        torch.cuda.set_device(device)
    supplied = bool(lines)
    if not supplied:
        print('[Lyrics] Transcribe and detect language.', flush=True)
        status, lines = recognize(request['asr'], device, audio)
        if status != 'ok':
            return status, []
        # The ASR and alignment networks are never needed in memory together.
        gc.collect()
        if device != 'cpu':
            torch.cuda.empty_cache()
    if not lines:
        return 'unreliable', []
    if not any(HAN.search(s) for s in lines):
        return 'not_chinese', []
    if len(lines) > 500 or sum(map(len, lines)) > 12000:
        return 'unreliable', []
    print('[Lyrics] Align and verify phrases.', flush=True)
    p, model = load_model(request['aligner'], False, device)
    indexed = [(i if supplied else -1, line) for i, line in enumerate(lines)
               if p.split_words_for_alignment(line, language='zh')]
    if len(indexed) * 2 < len(lines) or sum(len(p.split_words_for_alignment(t, language='zh')) for _, t in indexed) > 2000:
        return 'unreliable', []
    entries = verify(p, model, audio, indexed, active)
    # Count against the original request, including rows without alignable units.
    return ('ok', entries) if len(entries) * 2 >= len(lines) else ('unreliable', [])


class DeviceUnavailable(RuntimeError):
    pass


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('path', nargs='?')
    parser.add_argument('--request')
    args = parser.parse_args()
    if bool(args.path) == bool(args.request):
        parser.error('Specify one request JSON.')
    path = Path(args.path or args.request)
    req = json.loads(path.read_text(encoding='utf-8-sig'))
    if (req['schema'] != 1 or not re.fullmatch(r'cpu|cuda:[0-9]{1,2}', req['device'])
            or not isinstance(req['lyrics'], list)
            or any(not isinstance(s, str) or not s.strip() or any(ord(c) < 32 for c in s)
                   for s in req['lyrics'])):
        raise ValueError('Invalid Qwen lyrics request.')
    output = Path(req['output'])
    if output.resolve() in (path.resolve(), Path(req['input']).resolve()):
        raise ValueError('Invalid result destination.')
    roots, directories = ([str(Path(p).resolve(strict=True)) for p in req[name]]
                          for name in ('import_roots', 'dll_directories'))
    if any(not Path(p).is_dir() for p in roots+directories):
        raise ValueError('Missing managed library directory.')
    sys.path[:0] = roots
    dll_handles = [os.add_dll_directory(p) for p in directories]
    os.environ.update(HF_HUB_OFFLINE='1', HF_HUB_DISABLE_TELEMETRY='1',
                      HF_HUB_DISABLE_PROGRESS_BARS='1', TOKENIZERS_PARALLELISM='false')
    global np, torch, tf
    import numpy as np
    import torch
    import transformers as tf
    torch.set_num_threads(max(1, min(8, os.cpu_count() or 1)))
    try:
        with torch.inference_mode():
            status, entries = run(req)
    except (RuntimeError, AssertionError, OSError) as exc:
        message = str(exc).lower()
        if req['device'] != 'cpu' and (isinstance(exc, DeviceUnavailable) or any(t in message for t in (
                'cuda', 'cublas', 'cudnn', 'hip error', 'no kernel image', 'invalid device',
                'out of memory', 'unsupported operation', 'device-side assert'))):
            print('[Lyrics hardware] ' + str(exc), file=sys.stderr, flush=True)
            return 75
        raise
    result = dict(schema=1, status=status, entries=entries)
    with tempfile.NamedTemporaryFile(mode='w', encoding='utf-8', dir=output.parent, delete=False) as tmp:
        json.dump(result, tmp, ensure_ascii=False, allow_nan=False)
    os.replace(tmp.name, output)
    print(f'[Lyrics] {status}, accepted={len(entries)}', flush=True)
    return 0


if __name__ == '__main__':
    sys.exit(main())
