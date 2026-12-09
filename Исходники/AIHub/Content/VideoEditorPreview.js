(() => {
  'use strict';
  const stage = document.getElementById('stage');
  let expanded = false;
  const expand = document.createElement('button'); expand.id = 'expandPreview'; expand.type = 'button';
  expand.style.cssText = 'position:fixed;right:12px;bottom:12px;width:38px;height:38px;border:1px solid #ffffff70;border-radius:7px;background:#101827b8;color:white;z-index:99;cursor:pointer;opacity:0;transition:opacity .15s;pointer-events:none';
  const expandStyle = document.createElement('style'); expandStyle.textContent = 'body:hover #expandPreview,#expandPreview:focus-visible{opacity:1!important;pointer-events:auto!important}#expandPreview:hover{background:#263c59e8!important}'; document.head.append(expandStyle); document.body.append(expand);
  expand.addEventListener('click', () => window.chrome.webview.postMessage({kind:'expanded',value:!expanded}));
  document.addEventListener('contextmenu', event => {
    event.preventDefault();
    window.chrome.webview.postMessage({kind:'previewMenu'});
  });
  document.addEventListener('keydown', e => {
    if (e.key === 'Escape' && expanded) {
      e.preventDefault();
      window.chrome.webview.postMessage({kind:'expanded', value:false});
    } else if (data && !e.shiftKey && !e.ctrlKey && !e.metaKey &&
        (e.key === 'ArrowLeft' || e.key === 'ArrowRight') &&
        !(e.target instanceof Element && e.target.closest('input, textarea, select, [contenteditable=true]'))) {
      e.preventDefault();
      window.chrome.webview.postMessage({kind:'frameStep', direction:e.key === 'ArrowLeft' ? -1 : 1});
    }
  });
  function setExpanded(value) {
    expanded=value.expanded; expand.title=value.title; expand.setAttribute('aria-label',value.title); expand.setAttribute('aria-pressed',String(expanded));
    expand.innerHTML='<svg width="22" height="22" viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="1.8"><path d="'+(expanded?'M3 9h6V3M15 3v6h6M21 15h-6v6M9 21v-6H3':'M9 3H3v6M15 3h6v6M21 15v6h-6M9 21H3v-6')+'"/></svg>';
  }
  let data, time = 0, playing = false, last = 0, nodes = [], lastPost = 0;
  let frameSeek = null, frameSeekAt = 0;
  let envelopePreview = new Map();
  let notifiedPlaying = false;
  function notifyPlayback() {
    if (notifiedPlaying !== playing) { notifiedPlaying = playing; window.chrome.webview.postMessage({kind:'playback',value:playing}); }
  }
  const context = new AudioContext();
  const mix = context.createGain(), meter = context.createAnalyser(); mix.connect(meter).connect(context.destination);
  function resize() {
    if (!data) return;
    const p = data.project, scale = Math.min(innerWidth / p.Width, innerHeight / p.Height);
    stage.style.width = p.Width + 'px'; stage.style.height = p.Height + 'px';
    stage.style.left = (innerWidth - p.Width * scale) / 2 + 'px'; stage.style.top = (innerHeight - p.Height * scale) / 2 + 'px';
    stage.style.transform = `scale(${scale})`;
    stage.style.outline = `${1 / scale}px solid ${data.framingClip ? '#38bdf8' : '#566174'}`;
    stage.style.cursor = data.framingEnabled ? 'grab' : 'default';
  }
  function layout(item) {
    const {clip:c, asset:a, crop, element} = item; if (!crop || !data) return;
    const p=data.project, cw=Math.max(1,Math.floor(a.Width*(1-c.CropLeft-c.CropRight))), ch=Math.max(1,Math.floor(a.Height*(1-c.CropTop-c.CropBottom)));
    const factor=Math.min(p.Width/cw,p.Height/ch)*c.Scale;
    const w=Math.max(2,Math.floor(cw*factor/2+.5)*2), h=Math.max(2,Math.floor(ch*factor/2+.5)*2);
    crop.style.width=w+'px'; crop.style.height=h+'px'; crop.style.transform=`translate(${c.X}px,${c.Y}px) rotate(${c.Rotation}deg)`;
    element.style.width=a.Width*w/cw+'px'; element.style.height=a.Height*h/ch+'px';
    element.style.left=-Math.floor(a.Width*c.CropLeft)*w/cw+'px'; element.style.top=-Math.floor(a.Height*c.CropTop)*h/ch+'px';
  }
  const framing = window.lopataCreateFraming(stage, () => ({data,nodes,time,playing}), layout);
  const clampGain = value => Math.max(0, Math.min(1, value));
  function fadeGain(elapsed, duration, rise, fall) {
    const incoming = rise > 0 ? clampGain(elapsed / rise) : 1;
    const outgoing = fall > 0 ? clampGain(1 - (elapsed - Math.max(0, duration - fall)) / fall) : 1;
    return incoming * outgoing;
  }
  function activeAt(clip, track, at) {
    // Clip boundaries calculated by the editor can differ by a rounding bit.
    return !track.Hidden && !track.Muted && at >= clip.Start - 1e-9 && at < clip.Start + clip.Duration - 1e-9;
  }
  const sourceTime = (clip, at) => clip.SourceIn + (clip.Freeze ? 0 : Math.max(0, at - clip.Start) * clip.Speed);
  function loadMedia(item) {
    if (!item.url || item.loaded) return;
    item.loaded = true;
    if (item.media) {
      item.media.preload = 'auto';
      if (item.track.Kind === 'audio') {
        item.audioSource ??= context.createMediaElementSource(item.media);
        item.gainNode ??= context.createGain();
        item.gainNode.gain.value = 0;
        item.audioSource.connect(item.gainNode).connect(mix);
      }
    }
    item.element.src = item.url;
  }
  function unloadMedia(item) {
    if (!item.loaded) return;
    item.loaded = false;
    item.audioSource?.disconnect();
    item.gainNode?.disconnect();
    if (item.media) {
      item.media.pause();
      item.media.preload = 'none';
    }
    item.element.removeAttribute('src');
    item.media?.load();
  }
  function sync() {
    if (!data) return;
    const upcoming = new Map();
    if (playing) {
      for (const item of nodes) {
        const {clip, track, media} = item;
        if (media && !track.Hidden && !track.Muted && clip.Start > time &&
            clip.Start <= time + .5 && !upcoming.has(track)) upcoming.set(track, item);
      }
    }
    for (const item of nodes) {
      const {clip: c, track: t, node, media} = item;
      const active = activeAt(c, t, time);
      const warm = upcoming.get(t) === item;
      if (active || warm || (frameSeek && activeAt(c, t, frameSeekAt))) loadMedia(item);
      else unloadMedia(item);
      const envelope = envelopePreview.get(c.Id) || c;
      const incoming = t.Kind === 'audio' ? Math.min(c.Duration, envelope.FadeIn) : envelope.FadeIn;
      const gain = fadeGain(time - c.Start, c.Duration, incoming, envelope.FadeOut);
      node.style.display = active ? 'flex' : 'none';
      if (media) {
        const target = sourceTime(c, time);
        if ((active || warm) && !frameSeek && !media.seeking && media.readyState >= 1 &&
            Math.abs(media.currentTime - target) > (active && playing ? .15 : .005)) media.currentTime = target;
        if (active && playing && !c.Freeze) {
          if (media.paused) media.play().catch(() => {});
        } else if (!media.paused) media.pause();
        if (item.gainNode) item.gainNode.gain.value = active ? envelope.Volume * t.Volume * gain : 0;
      }
      node.style.opacity = envelope.Opacity * gain;
    }
    framing.update();
    const sub = document.getElementById('sub');
    sub.textContent = data.subtitles ? data.project.Narration.filter(n => time >= n.Start && time < n.End).map(n => n.Text).join('\n') : '';
  }
  function cancelFrameSeek() {
    const pending = frameSeek;
    frameSeek = null;
    pending?.abort();
  }
  function decodeFrame(media, sourceAt, signal) {
    return new Promise(resolve => {
      const events = ['loadedmetadata', 'loadeddata', 'seeked', 'error'];
      let requested = false;
      const abort = () => complete(false);
      function complete(ready) {
        for (const event of events) media.removeEventListener(event, check);
        signal.removeEventListener('abort', abort);
        resolve(ready);
      }
      function check() {
        if (media.error || signal.aborted) { complete(false); return; }
        if (media.readyState < 1 || media.seeking) return;
        if (!requested) {
          requested = true;
          // A fractional source timestamp can round down to the preceding frame in the media clock.
          const insideFrame = sourceAt > 0 ? sourceAt + 2e-6 : 0;
          const target = Number.isFinite(media.duration)
            ? Math.min(insideFrame, Math.max(0, media.duration - 1e-6)) : insideFrame;
          try {
            if (Math.abs(media.currentTime - target) > 1e-6) media.currentTime = target;
          } catch {
            complete(false);
            return;
          }
        }
        if (!media.seeking && media.readyState >= 2) complete(true);
      }
      for (const event of events) media.addEventListener(event, check);
      signal.addEventListener('abort', abort);
      check();
    });
  }
  async function seekFrame(at, id) {
    cancelFrameSeek();
    const pending = new AbortController();
    frameSeek = pending;
    frameSeekAt = at;
    const timeout = setTimeout(() => pending.abort(), 8000);
    playing = false;
    sync();
    notifyPlayback();
    let ready = false;
    try {
      const visible = nodes.filter(({clip, track}) => activeAt(clip, track, at));
      const frames = visible.map(({media, clip, element}) => {
        if (media?.tagName === 'VIDEO') return decodeFrame(media, sourceTime(clip, at), pending.signal);
        if (element.tagName === 'IMG') return element.decode().then(() => true, () => false);
        return true;
      });
      const stopped = new Promise(resolve => pending.signal.addEventListener('abort', () => resolve(false), {once:true}));
      ready = await Promise.race([Promise.all(frames).then(results => results.every(Boolean)), stopped]);
    } finally {
      clearTimeout(timeout);
      if (frameSeek === pending) {
        if (ready) time = at;
        frameSeek = null;
        sync();
        window.chrome.webview.postMessage({kind:'frameSeek', id, ready});
      }
    }
  }
  function frame(now) {
    if (playing && data) { time = Math.min(data.project.Duration, time + Math.min(.25, (now - last) / 1000)); if (time >= data.project.Duration) playing = false; }
    last = now; sync(); notifyPlayback();
    if (now - lastPost > 100) { window.chrome.webview.postMessage(time); lastPost = now; }
    requestAnimationFrame(frame);
  }
  window.lopata = {
    expanded: setExpanded,
    load(next) {
      cancelFrameSeek();
      framing.reset();
      envelopePreview.clear();
      playing = false;
      nodes.forEach(unloadMedia);
      data = next; time = next.at; stage.replaceChildren(); nodes = [];
      const p = data.project;
      const defs = document.createElementNS('http://www.w3.org/2000/svg', 'svg'); defs.style.cssText = 'position:absolute;width:0;height:0'; stage.append(defs);
      for (const t of p.Tracks) for (const c of [...t.Clips].sort((a,b) => a.Start - b.Start)) {
        const a = p.Assets.find(a => a.Id === c.AssetId); if (!a && !c.Text) continue;
        const node = document.createElement('div'); stage.append(node); let media, crop, url;
        const element = document.createElement(c.Text ? 'span' : t.Kind === 'audio' ? 'audio' : a.Kind === 'video' ? 'video' : 'img');
        if (c.Text) { element.textContent = c.Text; element.style.cssText = `color:white;font:${Math.max(16,p.Height/20)}px 'Segoe UI';white-space:pre-wrap;text-align:center;-webkit-text-stroke:1px black;`; node.style.paddingTop = p.Height * .7 + 'px'; }
        else {
          element.crossOrigin = 'anonymous'; url = (t.Kind === 'audio' ? data.audioUrls?.[a.Id] : null) || data.urls[a.Id];
          if (t.Kind === 'audio' || a.Kind === 'video') {
            media = element; media.preload = 'none'; media.muted = t.Kind !== 'audio';
            media.playbackRate = Math.max(.0625, Math.min(16, c.Speed)); media.preservesPitch = true;
          }
          if (t.Kind !== 'audio') {
            crop = document.createElement('section'); crop.style.cssText = 'position:relative;overflow:hidden;flex-shrink:0;pointer-events:none';
            element.style.cssText = 'position:absolute;max-width:none;max-height:none';
            const ns = 'http://www.w3.org/2000/svg', f = document.createElementNS(ns,'filter'); f.id = 'color'+c.Id; f.setAttribute('color-interpolation-filters','sRGB');
            const transfer = document.createElementNS(ns,'feComponentTransfer');
            for (const channel of ['R','G','B']) { const func = document.createElementNS(ns,'feFunc'+channel); func.setAttribute('type','linear'); func.setAttribute('slope',c.Contrast); func.setAttribute('intercept',.5-.5*c.Contrast+c.Brightness); transfer.append(func); }
            const sat = document.createElementNS(ns,'feColorMatrix'); sat.setAttribute('type','saturate'); sat.setAttribute('values',c.Saturation); f.append(transfer,sat); defs.append(f); element.style.filter = `url(#${f.id})`;
            crop.append(element); node.append(crop);
          } else node.append(element);
        }
        if(c.Text) { node.style.transform = `translate(${c.X}px,${c.Y}px) scale(${c.Scale}) rotate(${c.Rotation}deg)`; node.append(element); }
        const item={clip:c,track:t,asset:a,node,media,crop,element,url,loaded:false}; nodes.push(item); layout(item);
      }
      const sub = document.createElement('aside'); sub.id='sub'; sub.style.fontSize=Math.max(6,p.Height/30)+'px'; stage.append(sub); resize(); sync();
    },
    seek(value) { cancelFrameSeek(); time = value; sync(); },
    seekFrame(value, id) { void seekFrame(value, id); },
    pauseForFrame() { playing = false; sync(); notifyPlayback(); return time; },
    framing(id,enabled) { if(data.framingClip!==id || !enabled) framing.reset(); data.framingClip=id; data.framingEnabled=enabled; resize(); framing.update(); },
    play(value) { cancelFrameSeek(); playing = value; if(value) context.resume(); last = performance.now(); sync(); notifyPlayback(); },
    volumes(value) { for (const n of nodes) { if (Object.hasOwn(value.tracks,n.track.Id)) n.track.Volume=value.tracks[n.track.Id]; if (Object.hasOwn(value.clips,n.clip.Id)) n.clip.Volume=value.clips[n.clip.Id]; } sync(); },
    envelopes(values) { envelopePreview = new Map(values.map(value => [value.Id, value])); sync(); },
    diagnostics() {
      const samples = new Float32Array(meter.fftSize);
      meter.getFloatTimeDomainData(samples);
      const loaded = nodes.filter(item => item.loaded && item.media);
      return {
        time, playing, audioState:context.state,
        audioRms:Math.sqrt(samples.reduce((sum,x) => sum + x*x, 0) / samples.length),
        mediaElements:nodes.filter(item => item.media).length,
        loadedMedia:loaded.length,
        readyVideo:loaded.filter(item => item.media.tagName === 'VIDEO' && item.media.readyState >= 2 && !item.media.seeking).length
      };
    }
  };
  new ResizeObserver(resize).observe(document.body); requestAnimationFrame(frame);
})();
