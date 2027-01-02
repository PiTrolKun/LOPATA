// Run the actual .gs source, with deterministic local substitutes for Google.
import { createHash } from 'node:crypto'
import { readFileSync } from 'node:fs'
import { createContext, runInContext } from 'node:vm'
import assert from 'node:assert/strict'

const root = new URL('../../Инструменты/Reports/apps-script/',import.meta.url)
export const manifest = JSON.parse(readFileSync(new URL('appsscript.json',root),'utf8'))
const code = ['Schema.gs','Code.gs','Owner.gs'].map(name => readFileSync(new URL(name,root),'utf8')).join('\n')
export const sheetId = 'synthetic-only-reports-v2'
export const id = n => n.toString(16).padStart(32,'0')
export const groups = ['general','hardware','usage','performance','errors','timings']
export const packet = (mask=63,n=1,alias=true,lang='ru') => {
  const values = [
    {version:'0.11.80-beta',os:'Windows 11',lang,installId:id(1000)},
    {cpu:'13th Gen Intel(R) Core(TM) i9 @ 3.4GHz',gpu:'AMD Radeon',ramGiB:64,vramGiB:24},
    {song:3,clip:1},
    [{tool:'clip',engine:'H3',mode:'detail_plus',output:'4K',result:'ok',jobs:1,activeSec:60,clipSec:12}],
    [{tool:'clip',stage:'stop',code:'STOP_TIMEOUT',recovery:'ok',count:1}],
    [{scenario:'clip',activeSec:60,hadPause:true,references:[
      {type:'image',width:1920,height:1080},{type:'video',width:1280,height:720,durationSec:8},
      {type:'audio',durationSec:180.125}]}]
  ]
  const p = {schema:2,packetId:id(n),day:'2027-01-02'}
  if (alias) p.alias = 'Проба 1'
  groups.forEach((name,i) => { if (mask & 1<<i) p[name] = values[i] })
  return p
}

class Sheet {
  constructor(state,name) {
    this.state = state
    this.name = name
    this.rows = []
    this.max = 2
  }
  getLastRow() { return this.rows.length }
  getLastColumn() { return this.rows[0]?.length ?? 0 }
  getMaxRows() { return this.max }
  insertRowsAfter(n,count) { assert.equal(n,this.max); this.max += count }
  deleteRows(row,count) {
    this.state.fail('before-delete',this)
    this.rows.splice(row-1,count)
    this.max -= count
    this.state.fail('after-delete',this)
  }
  getRange(r,c,n=1,w=1) {
    assert.ok(r >= 1 && c >= 1 && n >= 1 && w >= 1 && r+n-1 <= this.max)
    const sheet = this
    const values = () => this.rows.slice(r-1,r-1+n).map(row => row.slice(c-1,c-1+w))
    return {
      getRow:() => r,
      getValue:() => this.rows[r-1][c-1],
      getFormulas:() => values().map(row => row.map(cell => cell.startsWith('=') ? cell : '')),
      getValues:values,
      setNumberFormat(format) { assert.equal(format,'@'); return this },
      setValues(rows) {
        assert.equal(sheet.rows.length,r-1)
        assert.equal(c,1)
        assert.equal(rows.length,n)
        assert.ok(rows.every(row => row.length === w && row.every(t => typeof t === 'string')))
        sheet.state.fail('before-write',sheet)
        sheet.rows.push(...structuredClone(rows))
        sheet.state.fail('after-write',sheet)
      },
      createTextFinder(pattern) {
        let regex = false
        function* hits() {
          const re = regex && new RegExp(pattern)
          sheet.state.searches++
          for (let i=r-1; i<r-1+n; i++) {
            sheet.state.scanned++
            const value = sheet.rows[i][c-1]
            if (regex ? re.test(value) : value === pattern) yield sheet.getRange(i+1,c)
          }
        }
        return {
          matchEntireCell(v) { assert.equal(v,true); return this },
          matchCase(v) { assert.equal(v,true); return this },
          useRegularExpression(v) { regex = v; return this },
          findNext:() => hits().next().value,
          findAll:() => Array.from(hits())
        }
      }
    }
  }
}

export function google() {
  const state = {properties:{SHEET_ID:sheetId,ACCEPT_REPORTS:'0'},tabs:new Map(),
    searches:0,scanned:0,locked:false,fail(){}}
  const book = {getSheetByName:n => n === 'Обзор' ? {getRange:cell => {
    assert.equal(cell,'B2')
    return {getValue:() => state.overview}
  }} : state.tabs.get(n),
    insertSheet(name) {
      assert.ok(!state.tabs.has(name))
      const tab = new Sheet(state,name)
      state.tabs.set(name,tab)
      return tab
    }}
  const clock = class extends Date {
    constructor(...args) { super(...(args.length ? args : [clock.now()])) }
    static now() { return Date.parse('2027-01-02T00:00:00.000Z') + (state.days || 0)*86400000 }
  }
  const context = createContext({
    Date:clock,
    SpreadsheetApp:{
      openById(id) { assert.ok(state.locked); state.fail('open'); assert.equal(id,sheetId); return book },
      flush() { state.fail('flush') }},
    ContentService:{MimeType:{JSON:'application/json'},createTextOutput(text) {
      return {setMimeType(m) { assert.equal(m,'application/json'); return JSON.parse(text) }}
    }},
    LockService:{getScriptLock() { return {
      tryLock(ms) { assert.equal(ms,5000); if (state.locked) return false; state.locked=true; return true },
      releaseLock() { assert.ok(state.locked); state.locked = false }
    }}},
    ScriptApp:{getScriptId() { return 'synthetic_script_000001' }},
    PropertiesService:{getScriptProperties() { return {
      getProperty:key => state.properties[key],
      setProperty:(key,value) => {state.properties[key] = value},
      setProperties:values => Object.assign(state.properties,values)
    } }},
    Utilities:{newBlob:s => ({getBytes:() => Buffer.from(s)}),DigestAlgorithm:{SHA_256:'sha256'},
      Charset:{UTF_8:'utf8'},computeDigest:(alg,s,enc) => Array.from(new Int8Array(createHash(alg).update(s,enc).digest()))}
  })
  runInContext(code,context)
  assert.equal(typeof context.doGet,'undefined')
  context.prepareReports()
  state.properties.ACCEPT_REPORTS = '1'
  state.reports = state.tabs.get('Reports_v2').rows
  state.receipts = state.tabs.get('Receipts_v2').rows
  const post = (body,type='application/json; charset=utf-8') => context.doPost({postData:{
    type,contents:typeof body === 'string' ? body : JSON.stringify(body)}})
  const owner = request => structuredClone(context.ownerArchive(request))
  return {state,post,owner,context}
}
