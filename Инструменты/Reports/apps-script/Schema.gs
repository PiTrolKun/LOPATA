// Wire v2. Reject unknown keys even inside objects and do not coerce strings.
const PACKET_ID = /^[0-9a-f]{32}$/
const DIGEST = /^[0-9a-f]{64}$/
const DEVICE = /^(?:\d{1,2}(?:th|st|nd|rd) Gen )?(?:Intel|AMD|NVIDIA|Qualcomm|Snapdragon|Apple|ARM|Radeon|GeForce|Microsoft Basic)\b[A-Za-z0-9 ()+.\/@_-]*$/
const ALIAS = /^[A-Za-zА-Яа-яЁё0-9][A-Za-zА-Яа-яЁё0-9 ._-]{0,31}$/
const CATEGORIES = ['general','hardware','usage','performance','errors','timings']
const TOOLS = ('clip song image pro_image video video_repair shorts video_editor video_prepare ' +
  'video_convert video_upscale cover music_video vector animated game visual character3d ' +
  'character2d chat literature voice audio code other').split(' ')
const STOP_CODES = ['STOP_TIMEOUT','STOP_CHILD','STOP_SAVE','STOP_LOCK']
const JOB_CODES = ['GPU_OOM','RAM_OOM','BUDGET','EXIT','WRITE','OTHER']
const STOP_RECOVERY = ['ok','failed','unknown']
const JOB_RECOVERY = STOP_RECOVERY.concat('pending','resolved_ok','resolved_failed','resolved_unknown')

function keys_(value, allowed, required = allowed) {
  return !!value && typeof value === 'object' && !Array.isArray(value) &&
    Object.keys(value).every(k => allowed.includes(k)) &&
    required.every(k => has_(value, k))
}

function has_(value, key) { return Object.prototype.hasOwnProperty.call(value, key) }
function matches_(value, re) { return typeof value === 'string' && re.test(value) }
function list_(a, test) { return Array.isArray(a) && a.length >= 1 && a.length <= 256 && a.every(test) }
function integer_(n, max = 1000000, min = 1) { return Number.isSafeInteger(n) && n >= min && n <= max }

function seconds_(n) {
  return Number.isFinite(n) && n > 0 && n <= 31536000 && Math.round(n * 1000) / 1000 === n
}

function day_(s) {
  if (!matches_(s, /^20\d\d-\d\d-\d\d$/)) return false
  const d = new Date(s + 'T00:00:00Z')
  return Number.isFinite(d.getTime()) && d.toISOString().slice(0, 10) === s
}

function output_(s) {
  if (s === 'unknown' || matches_(s, /^(?:[1-9]\d{0,4}p|[1-9]\d?K)$/)) return true
  return matches_(s, /^[1-9]\d{0,5}x[1-9]\d{0,5}$/) &&
    s.split('x').every(size => integer_(Number(size), 131072))
}

function performance_(m) {
  const keys = ['tool','engine','mode','output','result','jobs','activeSec']
  return keys_(m, keys.concat('clipSec'), keys) && TOOLS.includes(m.tool) &&
    ['H3','ACE','VACE','other'].includes(m.engine) &&
    ['speed','balance','detail','detail_plus','mixed','other'].includes(m.mode) &&
    output_(m.output) && ['ok','failed','canceled'].includes(m.result) &&
    integer_(m.jobs) && seconds_(m.activeSec) &&
    (!has_(m,'clipSec') || (m.result === 'ok' && seconds_(m.clipSec)))
}

function error_(x) {
  return keys_(x, ['tool','stage','code','recovery','count']) &&
    TOOLS.includes(x.tool) && ['stop','generation','upscale','save','lyrics_sync'].includes(x.stage) &&
    (x.stage !== 'lyrics_sync' || (['song','audio'].includes(x.tool) && ['OTHER','EXIT'].includes(x.code))) &&
    (x.stage === 'stop' ? STOP_CODES : JOB_CODES).includes(x.code) &&
    (x.stage === 'stop' ? STOP_RECOVERY : JOB_RECOVERY).includes(x.recovery) && integer_(x.count)
}

function reference_(r) {
  return keys_(r, ['type','width','height','durationSec'], ['type']) &&
    ['image','audio','video'].includes(r.type) &&
    ['width','height'].every(k => !has_(r,k) || (r.type !== 'audio' && integer_(r[k],131072))) &&
    (!has_(r,'durationSec') || (r.type !== 'image' && seconds_(r.durationSec)))
}

function timing_(t) {
  return keys_(t, ['scenario','activeSec','hadPause','references']) &&
    TOOLS.includes(t.scenario) && seconds_(t.activeSec) && typeof t.hadPause === 'boolean' &&
    Array.isArray(t.references) && t.references.length <= 128 && t.references.every(reference_)
}

function packet_(p) {
  const base = ['schema','packetId','day']
  if (!keys_(p, base.concat('alias',CATEGORIES), base) || p.schema !== 2 ||
      !matches_(p.packetId,PACKET_ID) || !day_(p.day) ||
      !CATEGORIES.some(k => has_(p,k)) || (has_(p,'alias') && !matches_(p.alias,ALIAS))) return false

  if (has_(p,'general')) {
    const g = p.general
    if (!keys_(g, ['version','os','lang','installId']) ||
        !matches_(g.version,/^\d{1,4}\.\d{1,4}\.\d{1,5}(-beta|-stable)?$/) ||
        !['Windows 10','Windows 11','Windows'].includes(g.os) ||
        !['ru','en'].includes(g.lang) || !matches_(g.installId,PACKET_ID)) return false
  }
  if (has_(p,'hardware')) {
    const h = p.hardware
    if (!keys_(h, ['cpu','gpu','ramGiB','vramGiB']) ||
        ![h.cpu,h.gpu].every(s => s === null || (matches_(s,DEVICE) && s.length <= 100)) ||
        ![h.ramGiB,h.vramGiB].every(n => n === null || integer_(n,65536,0)) ||
        Object.values(h).every(v => v === null)) return false
  }
  if (has_(p,'usage') && (!keys_(p.usage, TOOLS, []) ||
      !Object.keys(p.usage).length || !Object.values(p.usage).every(n => integer_(n)))) return false
  return (!has_(p,'performance') || list_(p.performance, performance_)) &&
    (!has_(p,'errors') || list_(p.errors, error_)) &&
    (!has_(p,'timings') || list_(p.timings, timing_))
}

// JSON.parse keeps the last value for duplicate keys. Compare structural colon
// count with actual object member count, including escaped duplicate names.
function decode_(raw) {
  if (typeof raw !== 'string' || raw.length > 32768 || !/^\s*\{/.test(raw) ||
      Utilities.newBlob(raw).getBytes().length > 32768) return null
  let members = 0, depth = 0
  for (const token of raw.replace(/"(?:\\.|[^"\\])*"/g, '""')) {
    if (token === ':') members++
    if (token === '}' || token === ']') depth--
    if ((token === '{' || token === '[') && ++depth > 8) return null
  }
  try {
    const p = JSON.parse(raw, (key, value) => {
      if (value && typeof value === 'object' && !Array.isArray(value)) members -= Object.keys(value).length
      return value
    })
    return members === 0 ? p : null
  } catch (_) { return null }
}
