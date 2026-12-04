"""Geekatplay: beat analysis -> N+1 SDXL cards -> H3 FL2VA -> original song.

No web server, auto-downloader or second diffusion implementation. The author
builds both inference graphs; the desktop executes their approved nodes and owns
atomic PNG/MP4 commits. The bundled PyAV encoder replaces UI video-save nodes.
"""
import faulthandler
from fractions import Fraction
import hashlib
import json
import math
import os
from pathlib import Path
import re
import subprocess
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))
from song_clip_motion_state import atomic_json, canonical, contained, file_hash, operation_lock, reject_links
from song_clip_geek_state import GeekState, object_hash
from song_clip_geek_native import NativeGeek, load_author
from song_clip_montage_media import join_video, scale_video

REVISION = '0482233d865c23e888e3046c592c40cf61fd5c57'
MODEL = 'geekatplay_music_video'
PI_H3 = 'pi_h3_dwd'
FPS = 24


def emit(kind, **data):
    print('@motion ' + json.dumps(dict(kind=kind, **data), ensure_ascii=False, allow_nan=False), flush=True)


def validate(request):
    model = request.get('modelId')
    if request.get('geekRevision') != REVISION or model not in (MODEL, PI_H3):
        raise ValueError('Invalid Geekatplay revision or model.')
    for name in ['libraries', 'analysisLibraries', 'comfy', 'geekSource', 'sdxl', 'song', 'ffmpeg', 'ffprobe', 'job']:
        path = Path(request[name])
        if not path.is_absolute(): raise ValueError('An absolute owned component/input path is required.')
        reject_links(path)
        if not path.exists(): raise FileNotFoundError(name)
    for key, low, high in [('width', 256, 1536), ('height', 256, 1536),
                            ('cardSteps', 8, 40), ('clipSeconds', 5, 10), ('seed', 0, 2**53-1),
                            ('outputWidth', 256, 3840), ('outputHeight', 256, 2160), ('quality', 1, 100)]:
        if type(request.get(key)) is not int or not low <= request[key] <= high:
            raise ValueError('Invalid Geekatplay setting: ' + key)
    steps = request.get('steps')
    if type(steps) is not int or (steps not in (2, 4) if model == PI_H3 else not 8 <= steps <= 50):
        raise ValueError('Invalid Geekatplay setting: steps')
    if model == PI_H3:
        pi = request['piH3']
        for key in ('extension', 'libraries'):
            path = Path(pi[key])
            if not path.is_absolute() or not path.is_dir(): raise ValueError('Missing pi-H3 runtime.')
            reject_links(path)
        if pi['adapter'] != f'pi_h3_{steps}step_dwd_adapter_int8_convrot.safetensors':
            raise ValueError('The pi-H3 adapter must match the step count.')
    if request['width'] % 32 or request['height'] % 32 or request['outputWidth'] % 2 or request['outputHeight'] % 2:
        raise ValueError('Invalid Geekatplay canvas grid.')
    if not isinstance(request.get('pins'), dict) or not request['pins']:
        raise ValueError('The audited model/runtime pins are required.')
    strength = request.get('referenceStrength')
    if isinstance(strength, bool) or not isinstance(strength, (int, float)) or not math.isfinite(strength) or not 0 <= strength <= 1:
        raise ValueError('Invalid reference strength.')
    refs = request.get('references', [])
    if not isinstance(refs, list) or len(refs) > 9: raise ValueError('Invalid references.')
    storage = request.get('referenceStorage')
    if 'referenceStorage' in request:
        if (not isinstance(storage, dict) or not isinstance(storage.get('project'), str)
                or not Path(storage['project']).is_absolute() or not isinstance(storage.get('files'), list)
                or len(storage['files']) != len(refs)):
            raise ValueError('Invalid Geekatplay reference storage.')
        project = Path(storage['project'])
        reject_links(project)
    else:
        project = Path(request['job']).resolve().parent.parent
    for index, ref in enumerate(refs):
        if (not isinstance(ref, dict) or ref.get('kind') not in ('performer', 'world', 'object')
                or not isinstance(ref.get('description'), str) or not ref['description'].strip()
                or not isinstance(ref.get('file'), str) or not Path(ref['file']).is_absolute()):
            raise ValueError('Reference must be a typed owned project image.')
        path = Path(ref['file'])
        reject_links(path)
        if not path.is_file():
            raise ValueError('Reference must be a typed owned project image.')
        path = path.resolve()
        matches = (path.is_relative_to(project) if storage is None
                   else matches_project_reference(path, project, storage['files'][index]))
        if not matches:
            raise ValueError('Reference must be a typed owned project image.')


def matches_project_reference(path, project, name):
    if not isinstance(name, str):
        return False
    if re.fullmatch(r'sources/[0-9a-f]{64}\.json', name):
        entry = contained(project, name)
        if not entry.is_file() or entry.stat().st_size > 65536:
            return False
        source = json.loads(entry.read_text(encoding='utf-8'))
        return isinstance(source, str) and Path(source).is_absolute() and Path(source).resolve() == path
    if name.startswith('attachments/'):
        return contained(project, name) == path
    return False


def identity(request, plan=True):
    data = dict(request)
    if not plan: data.pop('visualPlan', None)
    scripts = ['song_clip_geek.py', 'song_clip_geek_native.py', 'song_clip_geek_state.py',
               'song_clip_motion_state.py', 'song_clip_montage_media.py', 'h3_memory.py']
    if request['modelId'] == PI_H3:
        scripts.append('song_clip_pi_h3.py')
    return {'request': object_hash(data), 'song': file_hash(request['song']),
            'references': [file_hash(ref['file']) for ref in request.get('references', [])],
            'source': file_hash(Path(request['geekSource']) / 'nodes.py'),
            'adapters': {name: file_hash(Path(__file__).parent / name) for name in scripts}}


PRIOR_MEDIA = {
    'song_clip_montage_media.py': '4132875023b58ddeb1ee5a8df1775129964bebbeaf193f92e6f2225edeae815a',
    'song_clip_geek.py': '19c3d4306e49040d4cdb260248284ef5a2d469da7c651f805c2123f640ba074c',
    'song_clip_geek_native.py': '9d05867ea43978783d2390852e4b06539ca4788b55828541b635955e53ea303f',
}
PRIOR_ADAPTERS = {
    **PRIOR_MEDIA,
    'song_clip_geek.py': '77c44af452b7b7f60b4f8bed14703ad87735a984874d3c7f7179318fca5023f1',
    'song_clip_geek_native.py': 'efbb219a256a134256672867ce8b01591066714535cf6cc355c244f8daec2c91',
}
BEFORE_PI_H3 = {
    'song_clip_geek.py': '6ec05cb1db6b0016039cb8b6da7cb6a8219edd6e7e5044352ca9393fa6a54044',
    'song_clip_geek_native.py': '5800f4aa1cb2cacfb825f555a8d27a2df1aa5c6f2b1645cda0647f178d66d27b',
}


BEFORE_REFERENCE_STORAGE = {
    'song_clip_geek.py': 'c1952ea5e3b7d7fca7cea0c2f448c0f011ef7317e44ae97dbd22f7c61eb03571',
}


def checkpoint_identity(recorded, current):
    if recorded == current:
        return current
    compatible = (BEFORE_REFERENCE_STORAGE,)
    if 'song_clip_pi_h3.py' not in current['adapters']:
        compatible += (BEFORE_PI_H3, PRIOR_MEDIA, PRIOR_ADAPTERS)
    for adapters in compatible:
        prior = {**current, 'adapters': {**current['adapters'], **adapters}}
        if recorded == prior:
            return prior
    raise ValueError('Geekatplay checkpoint inputs changed; start a new attempt.')


def producing_version(request):
    return os.environ.get('LOPATA_GEEK_PROGRAM_VERSION') or request['programVersion']


def duration(request):
    result = subprocess.run([request['ffprobe'], '-v', 'error', '-show_entries', 'format=duration',
        '-of', 'json', request['song']], capture_output=True, text=True, check=True,
        creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
    seconds = float(json.loads(result.stdout)['format']['duration'])
    if not math.isfinite(seconds) or not 0 < seconds <= (2**31 - 1) / FPS: raise ValueError('Invalid song duration.')
    return seconds


def analyze(request):
    job = Path(request['job'])
    expected = identity(request, plan=False)
    path = contained(job, 'geek-analysis.json')
    if path.exists():
        data = json.loads(path.read_text(encoding='utf-8'))
        checkpoint_identity(data.get('identity'), expected)
        return data
    os.environ['NUMBA_CACHE_DIR'] = str(contained(job, 'numba-cache'))
    os.environ['PATH'] = str(Path(request['ffprobe']).parent) + os.pathsep + os.environ.get('PATH', '')
    sys.path[:0] = [request['analysisLibraries'], request['libraries']]
    emit('stage', stage='geek-analysis', fraction=.01)
    author = load_author(request)
    board = json.loads(author.AudioLyricsSegmenter().segment_audio(request['clipSeconds'],
        'none (auto-split by duration & custom lyrics)', audio_path=request['song'], custom_lyrics='', force_rerun=False)[0])
    seconds = duration(request)
    segments = board.get('segments', [])
    if not segments: raise ValueError('The song has no storyboard segments.')
    # Quantize beat boundaries once to the actual 24 fps. Preserve the final tail,
    # including sub-centisecond source duration rounded in upstream's UI JSON.
    bounds = [0] + [round(float(seg['start_time']) * FPS) for seg in segments[1:]] + [math.ceil(seconds * FPS)]
    if any(b <= a for a, b in zip(bounds, bounds[1:])): raise ValueError('Invalid beat-aligned segment order.')
    slots = []
    for index, (a, b) in enumerate(zip(bounds, bounds[1:]), 1):
        if (b - a) / FPS > 15: raise ValueError('A Geekatplay segment exceeds the H3 clip window.')
        slots.append(dict(index=index, startSeconds=a/FPS, endSeconds=b/FPS, frames=b-a))
    data = dict(schema=1, identity=expected, durationSeconds=seconds, slots=slots, storyboard=board)
    atomic_json(path, data)
    emit('analysis', slots=slots, fraction=.04)
    return data


def validate_plan(request, analysis):
    plan = request.get('visualPlan')
    slots = analysis['slots']
    if (not isinstance(plan, dict) or plan.get('version') != 1 or not plan.get('globalStyle', '').strip()
            or not isinstance(plan.get('scenes'), list) or len(plan['scenes']) != len(slots)
            or not plan.get('assistants')):
        raise ValueError('A complete approved Qwen scene plan is required.')
    for scene, slot in zip(plan['scenes'], slots):
        if (scene.get('index') != slot['index'] or abs(scene['startSeconds'] - slot['startSeconds']) > .05
                or abs(scene['endSeconds'] - min(analysis['durationSeconds'], slot['endSeconds'])) > .05
                or not scene.get('prompt', '').strip()):
            raise ValueError('The scene plan does not match the accepted music analysis.')
    roles = plan.get('referenceRoles') or []
    if len(roles) != len(request.get('references', [])): raise ValueError('Missing reference role translation.')
    for index, (role, ref) in enumerate(zip(roles, request.get('references', [])), 1):
        if role.get('index') != index or role.get('kind') != ref['kind'] or not role.get('description', '').strip():
            raise ValueError('Reference role mismatch.')
    return plan


def card_spec(request, plan, index):
    scenes = plan['scenes']; scene = scenes[min(index, len(scenes)-1)]
    text = plan['globalStyle'] + '\n' + scene['prompt']
    reference = None
    roles = plan.get('referenceRoles') or []
    for offset, role in enumerate(roles, 1):
        if re.search(r'<Subject\s+' + str(offset) + r'>', scene['prompt'], re.I) and reference is None:
            reference = request['references'][offset-1]
        text = re.sub(r'<Subject\s+' + str(offset) + r'>', role['description'], text, flags=re.I)
    # SDXL receives a visible photographic moment, not a multi-action video script.
    cue = 'Opening cinematic keyframe. ' if index < len(scenes) else 'Closing cinematic keyframe showing the completed final action. '
    return cue + text + '\nSingle coherent image, no text or reference-sheet panels.', reference


def facts(request, plan, index=None, stage='transitions'):
    pi = request['modelId'] == PI_H3
    model_keys = {'song-clip-glitch-sdxl'}
    if stage != 'cards':
        model_keys.update(('song-clip-geek-models', 'song-clip-geek-shared-models'))
        if pi:
            model_keys.add('song-clip-pi-h3-adapters')
    data = dict(program='LOPATA', programVersion=producing_version(request),
        scenario='song-to-clip/pi-h3-dwd' if pi else 'song-to-clip/geekatplay',
        operation=Path(request['job']).name,
        createdUtc=__import__('datetime').datetime.now(__import__('datetime').timezone.utc).isoformat(),
        models={key: value for key, value in request['pins'].items() if key in model_keys},
        components=request['pins'], assistants=plan['assistants'], stage=stage, index=index)
    if pi and stage != 'cards':
        data.update(adapter=request['piH3']['adapter'], steps=request['steps'])
    return data


def save_png(tensor, path, facts):
    from PIL import Image, PngImagePlugin
    import numpy as np
    values = tensor[0].numpy()
    if not np.isfinite(values).all(): raise ValueError('A generated keyframe contains non-finite pixels.')
    pixels = np.clip(values * 255, 0, 255).astype('uint8')
    tags = PngImagePlugin.PngInfo(); tags.add_text('LOPATA', canonical(facts))
    temporary = path.with_suffix('.installing.png')
    path.parent.mkdir(exist_ok=True)
    Image.fromarray(pixels).save(temporary, pnginfo=tags)
    os.replace(temporary, path)


def encode_shot(tensor, target, count, width, height, provenance):
    import av
    import numpy as np
    if len(tensor) < 1: raise ValueError('No decoded H3 frames.')
    if not np.isfinite(tensor.numpy()).all(): raise ValueError('H3 decoded non-finite pixels.')
    temporary = target.with_suffix('.installing.mp4'); target.parent.mkdir(exist_ok=True)
    with av.open(str(temporary), 'w', format='mp4', options={'movflags': '+faststart+use_metadata_tags'}) as output:
        output.metadata.update(encoded_by='LOPATA ' + provenance['programVersion'], LOPATA_VIDEO=canonical(provenance))
        stream = output.add_stream('libx264', rate=FPS)
        stream.width, stream.height, stream.pix_fmt = width, height, 'yuv420p'
        stream.time_base = stream.codec_context.time_base = Fraction(1, FPS)
        stream.options = {'crf': '18', 'preset': 'medium'}
        for index in range(count):
            pixels = np.clip(tensor[min(index, len(tensor)-1)].numpy() * 255, 0, 255).astype('uint8')
            frame = av.VideoFrame.from_ndarray(pixels, format='rgb24')
            frame.pts, frame.time_base = index, Fraction(1, FPS)
            for packet in stream.encode(frame): output.mux(packet)
        for packet in stream.encode(): output.mux(packet)
    with av.open(str(temporary)) as check:
        if sum(1 for _ in check.decode(video=0)) != count: raise ValueError('Incomplete encoded H3 segment.')
    os.replace(temporary, target)


def last_encoded_frame(path, expected_count, torch):
    # The next shot follows the frame that survived MP4 encoding, not a raw
    # tensor beyond the final trim point. No new image model is involved.
    import av
    import numpy as np
    final, count = None, 0
    with av.open(str(path)) as source:
        for frame in source.decode(video=0):
            final = frame.to_ndarray(format='rgb24'); count += 1
    if count != expected_count or final is None: raise ValueError('Invalid handoff frame sequence.')
    return torch.from_numpy(final.astype(np.float32) / 255)[None]


def run(request, action):
    validate(request)
    job = Path(request['job'])
    with operation_lock(job):
        analysis = analyze(request)
        if action == '--analyze': return
        plan = validate_plan(request, analysis)
        binding = identity(request)
        state_path = contained(job, 'geek-state.json')
        if state_path.exists():
            saved = json.loads(state_path.read_text(encoding='utf-8'))
            binding = checkpoint_identity(saved.get('identity'), binding)
        state = GeekState(job, binding)
        slots = analysis['slots']; count = len(slots)
        state.validate_counts(count+1, count)
        worker = NativeGeek
        if request['modelId'] == PI_H3:
            from song_clip_pi_h3 import NativePiH3
            worker = NativePiH3
        native = None
        for index in range(count+1):
            prompt, ref = card_spec(request, plan, index)
            expected = object_hash(dict(prompt=prompt, reference=file_hash(ref['file']) if ref else None, index=index))
            if state.accepted('cards', index, expected): continue
            if action == '--verify': raise ValueError('Missing accepted storyboard card.')
            native = native or worker(request, job, emit)
            emit('stage', stage='geek-cards', fraction=.1+.22*index/(count+1))
            image = native.card(prompt, ref, index, count+1)
            relative = f'cards/card_{index:03d}.png'; path = contained(job, relative)
            save_png(image, path, facts(request, plan, index, stage='cards'))
            state.commit('cards', index, expected, [relative]); del image
        if action == '--cards': return
        for index, slot in enumerate(slots):
            first = f'cards/card_{index:03d}.png' if index == 0 else f'clips/handoff_{index-1:03d}.png'
            last = f'cards/card_{index+1:03d}.png'
            prompt = plan['globalStyle'] + '\n' + plan['scenes'][index]['prompt']
            for offset, role in enumerate(plan.get('referenceRoles') or [], 1):
                prompt = re.sub(r'<Subject\s+' + str(offset) + r'>', role['description'], prompt, flags=re.I)
            expected = object_hash(dict(index=index, slot=slot, prompt=prompt, first=file_hash(contained(job, first)), last=file_hash(contained(job,last))))
            if state.accepted('clips', index, expected):
                emit('cached', index=index+1, total=count, fraction=.33+.58*(index+1)/count); continue
            if action == '--verify': raise ValueError('Missing accepted video segment.')
            native = native or worker(request, job, emit)
            emit('chunk-start', index=index+1, total=count, fraction=.33+.58*index/count)
            decoded = native.segment(contained(job,first), contained(job,last), prompt, slot['frames']/FPS, index, count)
            video = f'clips/clip_{index:03d}.mp4'; handoff = f'clips/handoff_{index:03d}.png'
            encode_shot(decoded, contained(job,video), slot['frames'], request['width'], request['height'], facts(request, plan, index))
            final = last_encoded_frame(contained(job,video), slot['frames'], native.torch)
            save_png(final, contained(job,handoff), facts(request, plan, index))
            state.commit('clips', index, expected, [video,handoff], frames=slot['frames'], first=first, last=last)
            del decoded, final
            emit('chunk', index=index+1, total=count, fraction=.33+.58*(index+1)/count)
        if native is not None: native.reset()
        output = contained(job,'geek-raw.mp4'); receipt = contained(job,'worker-result.json')
        if receipt.exists():
            saved = json.loads(receipt.read_text(encoding='utf-8'))
            if saved.get('identity') != state.identity or saved.get('sha256') != file_hash(output):
                raise ValueError('Completed Geekatplay result changed.')
            emit('complete', fraction=.98); return
        if action == '--verify': raise ValueError('Missing completed Geekatplay result.')
        emit('stage', stage='geek-assembly', fraction=.93)
        joined = contained(job,'joined.installing.mp4')
        join_video([(contained(job,f'clips/clip_{index:03d}.mp4'),slot['frames']) for index,slot in enumerate(slots)],
            joined,FPS,request['width'],request['height'])
        scaled = contained(job,'scaled.installing.mp4')
        scale_video(joined, scaled, FPS, request['outputWidth'], request['outputHeight'],request['quality'])
        temporary = contained(job,'geek-raw.installing.mp4')
        subprocess.run([request['ffmpeg'],'-nostdin','-v','error','-y','-i',str(scaled),'-i',request['song'],
            '-map','0:v:0','-map','1:a:0','-c:v','copy','-c:a','aac','-b:a','256k',
            '-metadata','encoded_by=LOPATA ' + producing_version(request),'-metadata','LOPATA_OPERATION='+job.name,
            '-metadata','LOPATA_VIDEO='+canonical(facts(request, plan)),
            '-movflags','+faststart+use_metadata_tags',str(temporary)],check=True,
            creationflags=getattr(subprocess,'CREATE_NO_WINDOW',0))
        os.replace(temporary, output)
        atomic_json(receipt,dict(schema=1,modelId=request['modelId'],sourceRevision=REVISION,identity=state.identity,
            requestSha256=file_hash(contained(job,'request.json')),output=str(output),sha256=file_hash(output),
            cards=count+1,clips=count,frames=sum(slot['frames'] for slot in slots)))
        emit('complete',fraction=.98)


if __name__ == '__main__':
    faulthandler.enable(); sys.dont_write_bytecode=True
    action = sys.argv[1] if len(sys.argv)==3 else '--run'
    if action not in ('--run','--analyze','--cards','--verify'): raise ValueError('Unknown worker action.')
    request = json.loads(Path(sys.argv[-1]).read_text(encoding='utf-8-sig'))
    try: run(request,action)
    except Exception as error:
        emit('error',message=str(error),type=type(error).__name__); raise
