import test from 'node:test'
import assert from 'node:assert/strict'
import { google, sheetId, packet, id, manifest } from './google.mjs'

const invalid = {ok:false,error:'invalid'}, retry = {ok:false,error:'retry'}
const ack = p => ({ok:true,id:p.packetId})

test('256 permission vectors: both languages × alias absent/present × 64 selections', () => {
  const {post,state,owner} = google()
  const accepted = []
  let serial = 1
  for (const language of ['ru','en']) for (const alias of [true,false]) for (let mask=0;mask<64;mask++) {
    const p = packet(mask,serial++,alias,language)
    const raw = JSON.stringify(p)
    assert.deepEqual(post(raw),mask ? ack(p) : invalid)
    if (mask) {
      accepted.push(raw)
      assert.equal(state.reports.at(-1)[5],raw)
      assert.deepEqual(post(raw),ack(p))
    }
    assert.equal(state.reports.length,accepted.length+1)
  }
  assert.equal(accepted.length,252)
  assert.deepEqual(state.reports.slice(1).map(row => row[5]),accepted)
  assert.equal(owner({sheetId,limit:25}).total,252)
  assert.equal(state.locked,false)
})

test('ping returns readiness only, no write or admin action, receiver disabled and sheet unavailable', () => {
  const {post,state,context} = google()
  assert.equal(manifest.executionApi.access,'MYSELF')
  assert.equal(manifest.webapp.access,'ANYONE_ANONYMOUS')
  assert.deepEqual(manifest.oauthScopes,['https://www.googleapis.com/auth/spreadsheets'])
  const ping = {type:'ping',schema:2,packetId:id(19)}
  const data = {ok:true,id:ping.packetId,ready:true}
  assert.deepEqual(post(ping),data)
  assert.deepEqual(post({...ping,alias:'Example'}),invalid)
  assert.deepEqual(post({sheetId,limit:5}),invalid)
  assert.deepEqual(post({sheetId,confirmed:[]}),invalid)
  assert.deepEqual(post({...ping,type:'ownerArchive'}),invalid)
  state.properties.ACCEPT_REPORTS = '0'
  assert.deepEqual(post(ping),{...data,ready:false})
  assert.deepEqual(post(packet()),{ok:false,error:'disabled'})
  state.properties.ACCEPT_REPORTS = 'yes'
  assert.deepEqual(post(packet()),{ok:false,error:'disabled'})
  assert.throws(() => context.prepareReports())
  state.properties.ACCEPT_REPORTS = '1'
  for (const tab of [state.receipts,state.reports]) {
    const name = tab[0][1]
    tab[0][1] = 'v1'
    assert.deepEqual(post(ping),{...data,ready:false})
    assert.deepEqual(post(packet()),retry)
    tab[0][1] = name
  }
  state.fail = phase => { if (phase === 'open') throw new Error('private data') }
  assert.deepEqual(post(ping),{...data,ready:false})
  assert.deepEqual(post(packet()),retry)
  assert.equal(state.reports.length,1)
  assert.equal(state.receipts.length,1)
  assert.equal(state.locked,false)
})

test('invalid input, nested duplicates, formula and unexpected fields, wrong version or limits', () => {
  const {post,state,context} = google()
  const raw = JSON.stringify(packet())
  assert.deepEqual(context.doPost(),invalid)
  for (const type of ['text/plain','application/jsonp','application/json; charset=utf16','']) {
    assert.deepEqual(post(raw,type),invalid)
  }
  for (const s of ['',null,'not JSON','{','[]','{}','[[]]','1','null','"hello"',
    raw.replace('"schema":2','"schema":1,"schema":2'),
    raw.replace('"cpu":','"c\\u0070u":"personal info","cpu":'),
    raw.replace('{"song":3','{"__proto__":{},"song":3')]) assert.deepEqual(post(s),invalid)
  for (const change of [
    p => p.schema = 1, p => p.packetId = id(1)+'a', p => p.day = '2027-02-29',
    p => p.day = '2027-01-02T02:00:00Z', p => p.name = 'secret', p => p.alias = '=EXAMPLE',
    p => p.alias = '+1', p => p.alias = ' @', p=>p.alias='.', p=>p.alias='x'.repeat(33),
    p => p.alias = 'Name\n', p => p.alias = null, p => p.alias = '',
    p => p.general.version = '0.11.80-dev', p => p.general.lang = 'de',
    p => p.general.os = 'home', p => p.general.installId = 'Windows account',
    p => p.hardware.gpu = '@formula', p => p.hardware.cpu = 'H:\\secret',
    p => p.hardware.ramGiB = '1', p => p.hardware.vramGiB = -1,
    p => Object.keys(p.hardware).forEach(k => p.hardware[k] = null),
    p => p.usage = {}, p => p.usage.something = 1,p => p.usage.clip = 0,p => p.usage.clip = 1000001,
    p => p.performance = [],p => p.performance[0].engine = 'custom',
    p => p.performance[0].mode = 'my project', p => p.performance[0].jobs = 1.5,
    p => p.performance[0].result = 'pending',p => p.performance[0].result = 'failed',
    p => p.performance[0].output = '0x0',p => p.performance[0].activeSec = 0.0001,
    p => p.errors[0].code = 'ERROR',p => p.errors[0].code = 'GPU_OOM',
    p => p.errors[0].recovery = 'ok with file',p => p.errors[0].stage = 'upload',
    p => p.timings[0].scenario = 'personal project',p => p.timings[0].hadPause = 1,
    p => p.timings[0].activeSec = 0,p => p.timings[0].id = id(2),
    p => p.timings[0].references = Array(129).fill({type:'image'}),
    p => p.timings[0].references[0].path = 'C:\\private',p => p.timings[0].references[0].durationSec = 1,
    p => p.timings[0].references[1].height = 131073,p=>p.timings[0].references[2].width = 1,
    p => p.timings[0].references[2].durationSec = 31536001,
    p => p.timings = Array(257).fill({scenario:'clip',activeSec:1,hadPause:false,references:[]})
  ]) {
    const p = packet()
    change(p)
    assert.deepEqual(post(p),invalid,String(change))
  }
  const exact = raw + ' '.repeat(32768-Buffer.byteLength(raw))
  assert.ok((exact+' ').length < 32768)
  assert.deepEqual(post(exact+' '),invalid)
  assert.equal(state.reports.length,1)
  assert.deepEqual(post(exact),ack(packet()))
})

test('mutual exclusion, response loss, two numbers, same-number conflict, no payload echoed', () => {
  const {post,state} = google()
  const a = packet(), b = packet(1,2)
  let attempts = 0
  state.fail = phase => {
    if (phase !== 'after-write') return
    attempts++
    assert.deepEqual(post(a),retry)
    assert.deepEqual(post(b),retry)
    throw new Error('private contents')
  }
  assert.deepEqual(post(a),retry)
  assert.equal(attempts,1)
  state.fail = () => {}
  assert.deepEqual(post(a),ack(a))
  assert.deepEqual(post(JSON.stringify(a)+' '),{ok:false,error:'conflict'})
  assert.deepEqual(post({...a,day:'2027-01-01'}),{ok:false,error:'conflict'})
  assert.equal(state.reports[1][5],JSON.stringify(a))
  assert.deepEqual(post(b),ack(b))
  assert.equal(state.reports.length,3)
})

test('four ULTRA modes distinct, canceled and unknown durations, four STOP codes, reference types', () => {
  const {post} = google()
  const p = packet()
  p.day = '2028-02-29'
  p.performance = ['speed','balance','detail','detail_plus','mixed','other'].map((mode,i) => ({
    ...p.performance[0],mode,output:['1280x720','1080p','720p','4K','8K','unknown'][i]}))
  delete p.performance[4].clipSec
  p.performance[4].result = 'canceled'
  p.errors = ['STOP_TIMEOUT','STOP_CHILD','STOP_SAVE','STOP_LOCK'].map(code => ({...p.errors[0],code}))
  p.timings.push({scenario:'chat',activeSec:0.001,hadPause:false,references:[]})
  p.timings[0].references.push({type:'image'})
  assert.deepEqual(post(p),ack(p))
})

test('lyrics sync only accepts audio/song, sanitized failure codes and lifecycle outcomes', () => {
  const {post} = google()
  let serial = 0
  for (const tool of ['song','audio']) {
    const p = packet(16,++serial)
    p.errors = ['OTHER','EXIT'].flatMap(code =>
      ['pending','resolved_ok','resolved_failed','resolved_unknown'].map(recovery =>
        ({tool,stage:'lyrics_sync',code,recovery,count:1})))
    assert.deepEqual(post(p),ack(p))
    assert.deepEqual(post(p),ack(p))
    for (const wrong of [{tool:'image'}, {code:'WRITE'}, {code:'STOP_SAVE'}, {lyrics:'private'}])
      assert.deepEqual(post({...p,errors:[{...p.errors[0],...wrong}]}),invalid)
  }
})

test('job incident and resolution codes are accepted only outside STOP', () => {
  const {post,owner} = google()
  const legacy = ['ok','failed','unknown']
  const lifecycle = ['pending','resolved_ok','resolved_failed','resolved_unknown']
  const codes = ['GPU_OOM','RAM_OOM','BUDGET','EXIT','WRITE','OTHER']
  let serial = 0
  for (const stage of ['generation','upscale','save','stop']) {
    const p = packet(16,++serial)
    const stop = stage === 'stop'
    const values = stop ? legacy : [...legacy,...lifecycle]
    p.errors = (stop ? ['STOP_TIMEOUT','STOP_CHILD','STOP_SAVE','STOP_LOCK'] : codes)
      .flatMap(code => values.map(recovery => ({tool:'song',stage,code,recovery,count:1})))
    assert.deepEqual(post(p),ack(p))
    assert.deepEqual(post(p),ack(p))
    for (const recovery of ['resolved','resolved_canceled','pending_ok','PENDING',null,
      ...(stop ? lifecycle : [])]) {
      assert.deepEqual(post({...p,errors:[{...p.errors[0],recovery}]}),invalid)
    }
    const error = {...p.errors[0],recovery:'pending',code:stop ? 'WRITE' : 'STOP_SAVE'}
    assert.deepEqual(post({...p,errors:[error]}),invalid)
  }
  assert.equal(owner({sheetId,limit:25}).total,serial)
})

test('local last-id lookup over growing journal, no false duplicate', t => {
  for (const n of [10,1000,10000]) {
    const {state,post} = google()
    const p = packet(4,n)
    for (let i=1;i<n;i++) state.reports.push(['',id(i),'','','',''])
    state.tabs.get('Reports_v2').max = n
    assert.deepEqual(post(p),ack(p))
    const start = performance.now()
    for (let i=0;i<20;i++) assert.deepEqual(post(p),ack(p))
    assert.equal(state.reports.length,n+1)
    assert.equal(state.scanned,21*n-1)
    t.diagnostic('rows=' + n + ' lookups=20 cells=' + 20*n + ' mock_ms=' + (performance.now()-start).toFixed(2))
  }
})
