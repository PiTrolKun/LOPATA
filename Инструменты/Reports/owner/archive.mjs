// Private PC utility only. No credentials in snapshots, summaries or logs.
import { createHash, randomUUID } from 'node:crypto'
import { existsSync, linkSync, lstatSync, readFileSync, readdirSync, unlinkSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'

const header = ['receivedUtc','packetId','day','schema','sha256','packetJson']
const hash = text => createHash('sha256').update(text,'utf8').digest('hex')
const equal = (a,b) => JSON.stringify(a) === JSON.stringify(b)
const check = ok => { if (!ok) throw new Error('verification') }
const ownFile = path => { check(lstatSync(path).isFile()); return path }
const bytes = path => readFileSync(ownFile(path))
const parse = path => JSON.parse(new TextDecoder('utf-8',{fatal:true}).decode(bytes(path)))

function checkRows(rows) {
  check(Array.isArray(rows) && rows.length <= 25 && new Set(rows.map(r => r[1])).size === rows.length)
  for (const row of rows) {
    check(Array.isArray(row) && row.length === header.length && row.every(t => typeof t === 'string'))
    const [stamp,id,day,schema,digest,raw] = row
    check(schema === '2' && new Date(stamp).toISOString() === stamp && /^[a-f0-9]{32}$/.test(id))
    check(Buffer.byteLength(raw,'utf8') <= 32768 && hash(raw) === digest)
    const p = JSON.parse(raw)
    check(p.schema === 2 && p.packetId === id && p.day === day)
  }
}

function seal(source,rows) {
  checkRows(rows)
  const data = {schema:2,source,columns:header,rows}
  return {...data,sha256:hash(JSON.stringify(data))}
}

function readBack(path,source) {
  const snapshot = parse(path)
  check(snapshot.rows.length && equal(snapshot,seal(source,snapshot.rows)))
  return snapshot
}

// Publish an entire flushed file without replacing an earlier valid archive.
// The folder must be local and support hard links (e.g. NTFS).
function persist(file,data) {
  const tmp = file + '.' + randomUUID() + '.tmp'
  const buffer = Buffer.from(JSON.stringify(data) + '\n','utf8')
  try {
    writeFileSync(tmp,buffer,{flag:'wx',flush:true,mode:0o600})
    try { linkSync(tmp,file) }
    catch (error) { if (error.code !== 'EEXIST') throw error }
    check(buffer.equals(bytes(file)))
  } finally { if (existsSync(tmp)) unlinkSync(tmp) }
}

export function archives(folder,sheetId) {
  const source = hash(sheetId)
  return readdirSync(folder).filter(name => /^reports-v2-[a-f0-9]{64}\.json$/.test(name))
    .sort().map(name => {
      const data = readBack(join(folder,name),source)
      check(name === 'reports-v2-' + data.sha256 + '.json')
      return data
    })
}

export async function exportBatch({folder,sheetId,limit=25,commit=false,expectedBatch},invoke) {
  check(Number.isSafeInteger(limit) && limit >= 1 && limit <= 25 && typeof sheetId === 'string' && sheetId)
  const source = hash(sheetId)
  const pending = join(folder,'reports-v2-' + source + '.pending')
  if (!existsSync(pending)) {
    check(expectedBatch === undefined)
    const snapshot = await invoke({sheetId,limit})
    check(snapshot.ok === true && snapshot.schema === 2 && equal(snapshot.columns,header))
    check(Number.isSafeInteger(snapshot.total) && snapshot.total >= 0 &&
      snapshot.rows.length === Math.min(limit,snapshot.total))
    if (snapshot.total === 0) return {saved:0,remaining:0}
    // An interrupted export resumes the exact previous batch, even if the
    // remote sheet received new records or a cleanup acknowledgement was lost.
    persist(pending,seal(source,snapshot.rows))
  }
  const data = readBack(pending,source)
  check(expectedBatch === undefined || data.sha256 === expectedBatch)
  const path = join(folder,'reports-v2-' + data.sha256 + '.json')
  persist(path,data)
  const checked = readBack(path,source)
  check(equal(checked,data))
  const saved = checked.rows.length
  if (!commit) return {saved,path,pending:true}

  const confirmed = checked.rows.map(([receivedUtc,id,,,sha256]) => ({id,receivedUtc,sha256}))
  const result = await invoke({sheetId,confirmed})
  check(result.ok === true && result.verified === saved && Number.isSafeInteger(result.remaining) && result.remaining >= 0)
  check(equal(readBack(path,source),data) && equal(readBack(pending,source),data))
  unlinkSync(pending)
  return {saved,path,remaining:result.remaining}
}
