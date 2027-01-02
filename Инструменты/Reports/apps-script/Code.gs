// Public entry point. There is intentionally no doGet or user-selected action.
const REPORTS = 'Reports_v2'
const RECEIPTS = 'Receipts_v2'
const REPORT_COLUMNS = ['receivedUtc','packetId','day','schema','sha256','packetJson']
const RECEIPT_COLUMNS = ['packetId','sha256']

function reply_(data) {
  return ContentService.createTextOutput(JSON.stringify(data))
    .setMimeType(ContentService.MimeType.JSON)
}

function sha256_(text) {
  return Utilities.computeDigest(Utilities.DigestAlgorithm.SHA_256, text, Utilities.Charset.UTF_8)
    .map(b => (b & 255).toString(16).padStart(2,'0')).join('')
}

function locked_(work) {
  const lock = LockService.getScriptLock()
  if (!lock.tryLock(5000)) throw new Error('busy')
  try { return work() }
  finally { lock.releaseLock() }
}

function exact_(row, expected) {
  return row.length === expected.length && row.every((cell,i) => cell === expected[i])
}

function read_(tab, row, count, width) {
  if (!count) return []
  const range = tab.getRange(row,1,count,width)
  if (range.getFormulas().some(cells => cells.some(Boolean))) throw new Error('formula')
  return range.getValues()
}

function checkedTab_(book, name, columns) {
  const tab = book.getSheetByName(name)
  if (!tab || tab.getLastColumn() !== columns.length ||
      !exact_(read_(tab,1,1,columns.length)[0],columns)) throw new Error('schema')
  return tab
}

function store_(sheetId) {
  if (!sheetId) throw new Error('configuration')
  const book = SpreadsheetApp.openById(sheetId)
  return {
    reports: checkedTab_(book,REPORTS,REPORT_COLUMNS),
    receipts: checkedTab_(book,RECEIPTS,RECEIPT_COLUMNS)
  }
}

function append_(tab, rows) {
  const n = tab.getLastRow(), max = tab.getMaxRows()
  if (n + rows.length > max) tab.insertRowsAfter(max,Math.max(100,n + rows.length - max))
  tab.getRange(n+1,1,rows.length,rows[0].length).setNumberFormat('@').setValues(rows)
  SpreadsheetApp.flush()
  if (!read_(tab,n+1,rows.length,rows[0].length).every((row,i) => exact_(row,rows[i])))
    throw new Error('write')
}

function find_(tab, column, id) {
  const n = tab.getLastRow()
  if (n < 2) return 0
  const match = tab.getRange(2,column,n-1,1).createTextFinder(id)
    .matchEntireCell(true).matchCase(true).findNext()
  return match ? match.getRow() : 0
}

function accept_(store, p, raw) {
  const id = p.packetId, digest = sha256_(raw)
  const ack = {ok:true,id:id}, conflict = {ok:false,error:'conflict'}
  const found = find_(store.reports,2,id)
  if (found) {
    const row = read_(store.reports,found,1,REPORT_COLUMNS.length)[0]
    return exact_(row.slice(1),[id,p.day,'2',digest,raw]) ? ack : conflict
  }
  const receipt = find_(store.receipts,1,id)
  if (receipt) {
    return exact_(read_(store.receipts,receipt,1,2)[0],[id,digest]) ? ack : conflict
  }
  append_(store.reports,[[new Date().toISOString(),id,p.day,'2',digest,raw]])
  return ack
}

function doPost(e) {
  const invalid = {ok:false,error:'invalid'}
  let ping = false, p
  try {
    const b = e && e.postData
    if (!b || !matches_(b.type,/^application\/json(?:\s*;\s*charset\s*=\s*"?utf-8"?)?\s*$/i))
      return reply_(invalid)
    p = decode_(b.contents)
    ping = keys_(p,['type','schema','packetId']) && p.type === 'ping' &&
      p.schema === 2 && matches_(p.packetId,PACKET_ID)
    if (!ping && !packet_(p)) return reply_(invalid)

    const result = locked_(() => {
      const props = PropertiesService.getScriptProperties()
      if (props.getProperty('ACCEPT_REPORTS') !== '1') {
        return ping ? {ok:true,id:p.packetId,ready:false} : {ok:false,error:'disabled'}
      }
      const store = store_(props.getProperty('SHEET_ID'))
      if (ping) return {ok:true,id:p.packetId,ready:true}
      return accept_(store,p,b.contents)
    })
    return reply_(result)
  } catch (_) {
    return reply_(ping ? {ok:true,id:p.packetId,ready:false} : {ok:false,error:'retry'})
  }
}
