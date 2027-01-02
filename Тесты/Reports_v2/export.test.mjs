import test from 'node:test'
import assert from 'node:assert/strict'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import fs, { mkdtempSync, rmdirSync, readdirSync, readFileSync, writeFileSync, unlinkSync } from 'node:fs'
import { syncBuiltinESMExports } from 'node:module'
import { google, sheetId, packet, id } from './google.mjs'
import { exportBatch, archives } from '../../Инструменты/Reports/owner/archive.mjs'
import { summarize } from '../../Инструменты/Reports/owner/summary.mjs'

function stand(t,n=1) {
  const local = google()
  const folder = mkdtempSync(join(tmpdir(),'lopata-synthetic-reports-'))
  t.after(() => {
    for (const name of readdirSync(folder)) {
      assert.match(name,/^reports-v2-[a-f0-9]{64}\.(json|pending)$/)
      unlinkSync(join(folder,name))
    }
    rmdirSync(folder)
  })
  for (let i=1;i<=n;i++) assert.equal(local.post(packet(63,i)).ok,true)
  const options = {folder,sheetId,commit:true}
  return {...local,folder,options,run:(override={},invoke=local.owner) => exportBatch({...options,...override},invoke)}
}

test('menu confirmation never switches to a different batch', async t => {
  const s = stand(t,2)
  const expectedBatch = 'a'.repeat(64)
  await assert.rejects(s.run({expectedBatch}))
  const first = await s.run({limit:1,commit:false})
  const digest = JSON.parse(readFileSync(first.path,'utf8')).sha256
  await assert.rejects(s.run({expectedBatch}))
  assert.equal((await s.run({expectedBatch:digest})).remaining,1)
  await assert.rejects(s.run({expectedBatch:digest}))
  assert.equal((await s.run()).saved,1)
})

test('snapshot, verified archive, concurrent append, receipt and replay', async t => {
  const {post,owner,state,folder,run} = stand(t,2)
  const first = structuredClone(state.reports)
  const preview = await run({commit:false})
  assert.deepEqual(state.reports,first)
  assert.equal(preview.saved,2)
  assert.equal(preview.pending,true)
  assert.equal((await run({commit:false})).path,preview.path)
  const local = JSON.parse(readFileSync(preview.path,'utf8'))
  assert.deepEqual([local.columns,...local.rows],first)
  assert.equal(local.schema,2)
  assert.match(local.sha256,/^[a-f0-9]{64}$/)
  assert.equal(post(packet(4,3)).ok,true)
  let delayed
  state.fail = phase => { if (phase === 'before-delete') delayed = post(packet(4,4)) }
  const done = await run()
  assert.deepEqual(delayed,{ok:false,error:'retry'})
  assert.deepEqual(done,{saved:2,remaining:1,path:preview.path})
  assert.equal(state.reports[1][1],id(3))
  assert.equal(post(packet(4,4)).ok,true)
  assert.equal(state.receipts.length,4)
  assert.ok(!JSON.stringify(state.receipts).includes(id(1000)))
  assert.deepEqual(post(packet()),{ok:true,id:id(1)})
  assert.deepEqual(post(packet(4,2)),{ok:false,error:'conflict'})
  assert.equal(state.reports.length,3)
  assert.equal(archives(folder,sheetId).length,1)
  assert.deepEqual(owner({sheetId:'wrong',limit:1}),{ok:false,error:'configuration'})
  assert.deepEqual(owner({sheetId,confirmed:[]}),{ok:false,error:'invalid'})
})

test('interruption before upload confirmation resumes exactly once', async t => {
  const {run,folder,state} = stand(t,3)
  await assert.rejects(run({limit:2},req => {
    if (req.confirmed) throw new Error('offline')
    return {ok:true,schema:2,columns:state.reports[0],rows:state.reports.slice(1,3),total:3}
  }),/offline/)
  assert.equal(state.reports.length,4)
  assert.equal(archives(folder,sheetId).length,1)
  assert.equal((await run()).remaining,1)
  assert.equal((await run()).remaining,0)
  assert.equal(archives(folder,sheetId).length,2)
  assert.equal(summarize(archives(folder,sheetId)).packets,3)
  assert.deepEqual(await run(),{saved:0,remaining:0})
})

for (const stage of ['before-write','after-write','before-delete','after-delete','after-ack']) {
  test('resume interrupted cleanup at ' + stage,async t => {
    const {post,owner,state,folder,run} = stand(t,2)
    state.fail = (phase,sheet) => {
      if (phase === stage && (sheet.name === 'Receipts_v2' || phase.includes('delete'))) throw new Error('interrupted')
    }
    await assert.rejects(run({},req => {
      const result = owner(req)
      if (req.confirmed && stage === 'after-ack') throw new Error('ack lost')
      return result
    }))
    assert.equal(state.locked,false)
    assert.equal(archives(folder,sheetId).length,1)
    state.fail = () => {}
    assert.equal(post(packet(8,3)).ok,true)
    assert.deepEqual(post(packet()),{ok:true,id:id(1)})
    const resumed = await run()
    assert.equal(resumed.saved,2)
    assert.equal(resumed.remaining,1)
    assert.equal(state.reports[1][1],id(3))
    assert.equal(state.receipts.length,4)
    assert.equal(archives(folder,sheetId).length,1)
  })
}

test('failure writing disk or reading incomplete data never authorizes removal', async t => {
  const {run,state,folder,owner} = stand(t)
  const original = fs.writeFileSync
  let commits = 0
  try {
    fs.writeFileSync = () => { throw Object.assign(new Error('space'),{code:'ENOSPC'}) }
    syncBuiltinESMExports()
    await assert.rejects(run({},req => {
      if (req.confirmed) commits++
      return owner(req)
    }),{code:'ENOSPC'})
  } finally { fs.writeFileSync=original; syncBuiltinESMExports() }
  assert.equal(commits,0)
  assert.deepEqual(readdirSync(folder),[])
  const preview = await run({commit:false})
  writeFileSync(preview.path,'truncated')
  await assert.rejects(run())
  assert.equal(state.reports.length,2)
  assert.equal(state.receipts.length,1)
})

test('edited row, formula and conflicting snapshot all fail closed', async t => {
  const {state,run,owner} = stand(t,2)
  const preview = await run({commit:false})
  const saved = JSON.parse(readFileSync(preview.path,'utf8'))
  state.reports[1][0] = '2027-01-03T00:00:00.000Z'
  await assert.rejects(run())
  assert.equal(state.reports.length,3)
  assert.equal(state.receipts.length,1)
  state.reports[1][0] = '=TODAY()'
  assert.equal(owner({sheetId,limit:10}).ok,false)
  state.reports[1] = saved.rows[0]
  state.reports[2][5] += ' '
  await assert.rejects(run())
  assert.equal(state.reports.length,3)
  assert.equal(state.receipts.length,1)
})

test('receipts remain for 14 days while raw reports are never expired', async t => {
  const {run,state,post} = stand(t,3)
  await run({limit:1})
  state.days = 14
  assert.deepEqual(post(packet()),{ok:true,id:id(1)})
  assert.equal(state.reports.length,3)
  await run({limit:1})
  assert.equal(state.receipts.length,5)
  state.days = 16
  assert.equal(post(packet(2,4)).ok,true)
  await run({limit:1})
  assert.equal(state.reports[1][1],id(4))
  assert.deepEqual(state.receipts.filter(r => r[1]).slice(1).map(r=>r[0]),[id(2),id(3)])
})

test('all 252 accepted permission packets survive archive and cleanup', async t => {
  const {run,state,post,folder} = stand(t,0)
  const raw = new Map()
  for (const lang of ['ru','en']) for (const alias of [true,false]) for (let mask=1;mask<64;mask++) {
    const p = packet(mask,raw.size+1,alias,lang)
    raw.set(p.packetId,JSON.stringify(p))
    assert.equal(post(p).ok,true)
  }
  let n = 0
  do { n += (await run()).saved } while (n < raw.size)
  assert.equal(n,252)
  assert.equal(state.reports.length,1)
  const batches = archives(folder,sheetId)
  assert.equal(batches.length,11)
  for (const b of batches) for (const row of b.rows) {
    assert.equal(raw.get(row[1]),row[5])
    assert.equal(post(row[5]).ok,true)
  }
  assert.equal(state.reports.length,1)
  const summary = summarize([...batches,...batches])
  assert.equal(summary.packets,252)
  assert.equal(summary.performance[0].ok,128)
  assert.equal(summary.performance[0].activeSec,128*60)
  assert.equal(summary.timings[0].activeSec,128*60)
  assert.equal(summary.performance[0].minutesPerClipMinute,5)
  assert.equal(summary.performance[0].failureRate,0)
  assert.equal(summary.errors[0].count,128)
  assert.equal(JSON.stringify(summary).includes('Проба'),false)
})

test('separate lifecycle totals survive late, duplicate and out-of-order batches alongside legacy incidents',async t => {
  const {run,folder,post} = stand(t,0)
  let n = 0
  const incident = (recovery,count=1) => ({tool:'song',stage:'generation',code:'EXIT',recovery,count})
  const save = async errors => {
    const p = {...packet(16,++n),errors}
    assert.equal(post(p).ok,true)
    assert.equal((await run()).saved,1)
    assert.equal(post(p).ok,true)
  }
  await save([incident('resolved_ok',2)])
  const first = summarize(archives(folder,sheetId))
  assert.deepEqual(first.errors,[])
  assert.deepEqual(first.resolutions,[incident('resolved_ok',2)])
  await save([incident('pending',4),incident('ok'),incident('failed'),incident('unknown'),packet().errors[0]])
  await save([incident('resolved_ok'),incident('resolved_failed'),incident('resolved_unknown'),incident('pending')])
  const batches = archives(folder,sheetId)
  const summary = summarize([...batches,...batches.reverse()])
  assert.equal(summary.packets,3)
  assert.equal(summary.errors.reduce((total,row) => total + row.count,0),9)
  assert.equal(summary.errors.find(row => row.recovery === 'pending').count,5)
  assert.deepEqual(summary.resolutions.sort((a,b) => a.recovery.localeCompare(b.recovery)),
    [incident('resolved_failed'),incident('resolved_ok',3),incident('resolved_unknown')])
  assert.deepEqual(summary.performance,[])
  assert.deepEqual(summary.timings,[])
})

test('failure rate excludes cancellations and stays undefined for empty groups',async t => {
  const {run,folder,post} = stand(t,0)
  const p = packet(8)
  const {clipSec,...m} = p.performance[0]
  p.performance.push({...m,result:'failed',jobs:3},{...m,result:'canceled',jobs:5},
    {...m,result:'canceled',mode:'speed'})
  assert.equal(post(p).ok,true)
  await run()
  const results = summarize(archives(folder,sheetId)).performance
  assert.equal(results[0].failureRate,0.75)
  assert.equal(results[1].failureRate,'Нет данных')
  assert.equal(results[1].minutesPerClipMinute,'Нет данных')
})
