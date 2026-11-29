"""Pinned, offline GigaAM Multilingual v2 worker for performed lyrics."""
import argparse
from difflib import SequenceMatcher
import hashlib
import json
import os
from pathlib import Path
import re
import sys
import time
import wave

PROVIDER = 'GigaAM-Multilingual-v2-RNNT'
VERSION = 'multilingual_v2_rnnt@e9bbf2e773eedd217c6f0d3b89b9728c41332b7d/full-mix-1'
MODEL = 'multilingual_v2_rnnt'
WEIGHTS = MODEL + '.ckpt'
UPSTREAM_MD5 = '4c24acddcf2f81d512563067b40ca36d'
ASSETS = {
    WEIGHTS: 'dc962fb3c9f975bf3add59820a516256aa6f8dac29d4d2274120f6b2df360464',
    MODEL + '_raw_tokenizer.model': 'c51fe228b747218891e3facdaeda12957065f4238452c377f38f76d3c2d4c423',
    MODEL + '_e2e_tokenizer.model': '3b049685e51a893350452f31613b47f4bd7640857f53facdf32266de82df3c0a',
    'vad.ckpt': 'b0673c0184bc30c4839e6e878d1a9d70c86fa538a29e55b24c382ddcb9afb2bf',
}
RATE = 16000
CORE = 23 * RATE
PAD = 3 * RATE


def approved_assets(request):
    if set(request['assets']) != set(ASSETS):
        raise ValueError('Incomplete GigaAM asset list.')
    locations = {}
    for name, expected in ASSETS.items():
        path = Path(request['assets'][name]).resolve(strict=True)
        if path.name != name or not path.is_file():
            raise ValueError('Invalid GigaAM asset: ' + name)
        if request.get('component_audit_prepared') is not True:
            with path.open('rb') as stream:
                if hashlib.file_digest(stream, 'sha256').hexdigest() != expected:
                    raise ValueError('Invalid GigaAM asset hash: ' + name)
        locations[name] = path
    return locations


def local_upstream(gigaam, assets):
    """Bind the official loader to host-audited local files and its shared audit."""
    import urllib.request

    def offline(*args, **kwargs):
        raise RuntimeError('Network access is forbidden in the lyrics worker.')

    def file_path(url, path, *args, **kwargs):
        name = Path(path).name
        if url.rsplit('/', 1)[-1] != name or name not in assets:
            raise ValueError('Unknown local GigaAM asset.')
        return str(assets[name])

    def audited_hash(path):
        if Path(path).resolve() != assets[WEIGHTS]:
            raise ValueError('Unexpected checkpoint requested by GigaAM.')
        return UPSTREAM_MD5  # The host SHA-256 audit (or standalone verification) already authenticated this file.

    urllib.request.urlopen = offline
    gigaam._download_file = file_path
    gigaam.hash_path = audited_hash


def audio(path, np):
    with wave.open(path, 'rb') as stream:
        if (stream.getnchannels(), stream.getsampwidth(), stream.getframerate()) != (1, 2, RATE):
            raise ValueError('Expected mono PCM16/16 kHz input.')
        return np.frombuffer(stream.readframes(stream.getnframes()), dtype='<i2').astype(np.float32) / 32768


def word_row(word, offset, duration):
    return {'text': word.text, 'start': round(max(0, min(duration, word.start + offset)), 4),
            'end': round(max(0, min(duration, word.end + offset)), 4)}


def fixed_windows(model, samples, torch, device, progress=False):
    duration = len(samples) / RATE
    frames = [(a, min(a + CORE, len(samples)), max(0, a - PAD), min(len(samples), a + CORE + PAD))
              for a in range(0, len(samples), CORE)]
    if len(frames) > 1 and frames[-1][1] - frames[-1][0] < RATE // 5:
        frames.pop()
    words = {'raw': [], 'e2e': []}
    for i in range(0, len(frames), 3):
        region = frames[i:i + 3]
        inputs = [torch.from_numpy(samples[lo:hi]) for _, _, lo, hi in region]
        batch = torch.nn.utils.rnn.pad_sequence(inputs, batch_first=True).to(device)
        lengths = torch.tensor([len(item) for item in inputs], device=device)
        encoded, length = model(batch, lengths, language=None)
        decoded = model._decode(encoded, length, lengths, True)
        for j, (a, b, lo, _) in enumerate(region):
            for head in words:
                rows = [word_row(word, lo / RATE, duration) for word in (decoded[head][j][1] or [])]
                words[head].extend(row for row in rows if a / RATE <= (row['start'] + row['end']) / 2 < b / RATE)
        if progress:
            print(f'[Lyrics] Acoustic frames: {region[-1][1] / RATE:.1f}/{duration:.1f}s; {device}', flush=True)
    return {head: sorted(rows, key=lambda row: (row['start'], row['end'])) for head, rows in words.items()}


def speech_pass(model, path, samples, torch, assets):
    from gigaam import vad_utils
    vad_utils.load_audio = lambda unused: torch.from_numpy(samples)
    result = model.transcribe_longform(path, word_timestamps=True, fr_batch_size=2,
                                       fr_num_workers=0, vad_model_path=str(assets['vad.ckpt']))
    return sorted((word_row(word, 0, len(samples) / RATE)
                   for segment in (result['raw'].segments or []) for word in (segment.words or [])),
                  key=lambda row: (row['start'], row['end']))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--request', required=True)
    args = parser.parse_args()
    request = json.loads(Path(args.request).read_text(encoding='utf-8-sig'))
    if (request['schema'], request['provider'], request['version']) != (2, PROVIDER, VERSION):
        raise ValueError('Unsupported lyrics request protocol.')
    device = request['device']
    if not re.fullmatch(r'cpu|(?:cuda|xpu):[0-9]{1,2}', device):
        raise ValueError('Unsupported managed acoustic device.')
    assets = approved_assets(request)
    roots = [str(Path(path).resolve(strict=True)) for path in request['import_roots']]
    if any(not Path(path).is_dir() for path in roots):
        raise ValueError('Managed GigaAM import directory is missing.')
    sys.path[:0] = roots
    import numpy as np
    import torch
    import gigaam

    torch.set_num_threads(max(1, min(8, request['threads'])))
    samples = audio(request['audio'], np)
    duration = len(samples) / RATE
    if not 0 < duration <= 1800 or abs(duration - request['duration_seconds']) > .25:
        raise ValueError('Decoded song duration does not match the host.')
    local_upstream(gigaam, assets)
    start = time.perf_counter()
    print(f'[Lyrics] Load GigaAM Multilingual v2; device={device}', flush=True)
    with torch.inference_mode():
        model = gigaam.load_model(MODEL, device=device, use_flash=False,
                                  fp16_encoder=device != 'cpu', download_root=str(assets[WEIGHTS].parent))
        heads = fixed_windows(model, samples, torch, device, progress=True)
        words = [[word['text'].casefold() for word in heads[key]] for key in ('raw', 'e2e')]
        if max(map(len, words)) >= 3 and SequenceMatcher(None, *words, autojunk=False).ratio() < .85:
            print('[Lyrics] Compare speech intervals for uncertain words.', flush=True)
            try:
                heads['speech'] = speech_pass(model, request['audio'], samples, torch, assets)
            except (OSError, RuntimeError, ValueError) as error:
                print(f'[Lyrics] Speech interval check unavailable: {type(error).__name__}.', flush=True)
            if request.get('voice'):
                try:
                    voice = audio(request['voice'], np)
                    if abs(len(voice) - len(samples)) <= RATE // 50:
                        heads['voice'] = fixed_windows(model, voice, torch, device)['raw']
                except (OSError, RuntimeError, ValueError) as error:
                    print(f'[Lyrics] Isolated vocal check unavailable: {type(error).__name__}.', flush=True)

    peak = 0 if device == 'cpu' else int(getattr(torch, device.split(':')[0]).max_memory_allocated())
    result = {'schema': 2, 'provider': PROVIDER, 'version': VERSION, 'source_hash': request['source_hash'],
              'duration_seconds': request['duration_seconds'], 'heads': heads, 'device': device,
              'elapsed_seconds': time.perf_counter() - start, 'peak_device_allocated_bytes': peak}
    destination = Path(request['output'])
    temporary = destination.with_suffix('.tmp')
    temporary.write_text(json.dumps(result, ensure_ascii=False, allow_nan=False), encoding='utf-8')
    os.replace(temporary, destination)
    print(f'[Lyrics] Recognized {len(heads["raw"])} raw words.', flush=True)


if __name__ == '__main__':
    try:
        main()
    except RuntimeError as error:
        message = str(error)
        markers = ('out of memory', 'failed to allocate', 'unsupported operation',
                   'no kernel image is available', 'invalid device function',
                   'hipErrorNoBinaryForGpu', 'ZE_RESULT_ERROR_OUT_OF_DEVICE_MEMORY',
                   'ZE_RESULT_ERROR_UNSUPPORTED_FEATURE')
        if 'DefaultCPUAllocator' not in message and any(m.lower() in message.lower() for m in markers):
            print('[Lyrics hardware] ' + message, file=sys.stderr, flush=True)
            sys.exit(42)
        raise
