// Called from the project editor once, with reception explicitly disabled.
// Existing tabs are checked but never overwritten.
function prepareReports() {
  return locked_(() => {
    const props = PropertiesService.getScriptProperties(), id = props.getProperty('SHEET_ID')
    if (!id || props.getProperty('ACCEPT_REPORTS') !== '0') throw new Error('configuration')
    const book = SpreadsheetApp.openById(id)
    for (const [name,columns] of [[REPORTS,REPORT_COLUMNS],[RECEIPTS,RECEIPT_COLUMNS]]) {
      const tab = book.getSheetByName(name) || book.insertSheet(name)
      if (!tab.getLastRow()) append_(tab,[columns])
      checkedTab_(book,name,columns)
    }
    return {ok:true,schema:2}
  })
}

function validRow_(row) {
  const [stamp,id,day,schema,digest,raw] = row
  if (row.length !== REPORT_COLUMNS.length || schema !== '2' ||
      !matches_(stamp,/^20\d\d-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z$/) ||
      new Date(stamp).toISOString() !== stamp || !matches_(digest,DIGEST)) return false
  const p = decode_(raw)
  return packet_(p) && p.packetId === id && p.day === day && sha256_(raw) === digest
}

function head_(tab, n) {
  const rows = read_(tab,2,Math.min(n,tab.getLastRow()-1),REPORT_COLUMNS.length)
  if (!rows.every(validRow_) || new Set(rows.map(r => r[1])).size !== rows.length)
    throw new Error('data')
  return rows
}

// A marker applies to the following contiguous receipts only. Keep at least
// 14 full days after export. Expiry never touches the raw report journal.
function trimReceipts_(tab) {
  const n = tab.getLastRow()
  if (n < 2) return
  const today = new Date().toISOString().slice(0,10)
  const markers = tab.getRange(2,1,n-1,1).createTextFinder('^until 20[0-9]{2}-[0-9]{2}-[0-9]{2}$')
    .useRegularExpression(true).matchCase(true).findAll().sort((a,b) => a.getRow()-b.getRow())
  if (!markers.length || markers[0].getRow() !== 2) throw new Error('receipts')
  let keep = n+1
  for (const marker of markers) {
    const day = marker.getValue().slice(6)
    if (!day_(day)) throw new Error('receipts')
    if (day > today) { keep = marker.getRow(); break }
  }
  if (keep > 2) {
    tab.deleteRows(2,keep-2)
    SpreadsheetApp.flush()
  }
}

function matchesBatch_(tab,column,keys) {
  const n = tab.getLastRow()
  if (n < 2) return []
  return tab.getRange(2,column,n-1,1)
    .createTextFinder('^(' + keys.map(k => k.id).join('|') + ')$')
    .useRegularExpression(true).matchCase(true).findAll()
}

function confirm_(store, keys) {
  const reports = store.reports, receipts = store.receipts
  if (!Array.isArray(keys) || keys.length < 1 || keys.length > 25 ||
      !keys.every(k => keys_(k,['id','receivedUtc','sha256']) && matches_(k.id,PACKET_ID) &&
        matches_(k.sha256,DIGEST) && typeof k.receivedUtc === 'string') ||
      new Set(keys.map(k => k.id)).size !== keys.length) return {ok:false,error:'invalid'}

  const existing = matchesBatch_(receipts,1,keys)
  if (existing.length && (existing.length !== keys.length || existing.some(cell => {
    const row = read_(receipts,cell.getRow(),1,2)[0]
    return !keys.some(k => k.id === row[0] && k.sha256 === row[1])
  }))) return {ok:false,error:'conflict'}

  const current = matchesBatch_(reports,2,keys)
  const n = reports.getLastRow()-1
  // Retry after the response to a completed cleanup was lost.
  if (!current.length && existing.length === keys.length)
    return {ok:true,verified:keys.length,remaining:n}

  // Only an unchanged contiguous prefix may be removed. Appends are safe.
  if (current.length !== keys.length || !head_(reports,keys.length).every((r,i) =>
      r[0] === keys[i].receivedUtc && r[1] === keys[i].id && r[4] === keys[i].sha256))
    return {ok:false,error:'conflict'}

  // A crash between the two writes leaves the reports recoverable. A retry
  // recognizes matching receipts and finishes deleting the original prefix.
  if (!existing.length) {
    const expiry = new Date(Date.now() + 15 * 86400000).toISOString().slice(0,10)
    append_(receipts,[['until ' + expiry,''],...keys.map(k => [k.id,k.sha256])])
  }
  reports.deleteRows(2,keys.length)
  SpreadsheetApp.flush()
  const remaining = reports.getLastRow()-1
  if (remaining !== n-keys.length || matchesBatch_(reports,2,keys).length)
    throw new Error('verification')
  trimReceipts_(receipts)
  return {ok:true,verified:keys.length,remaining:remaining}
}

// API executable with MYSELF access only, never dispatched by doPost.
function ownerArchive(request) {
  try {
    return locked_(() => {
      const id = PropertiesService.getScriptProperties().getProperty('SHEET_ID')
      if (!id || !request || request.sheetId !== id) return {ok:false,error:'configuration'}
      const store = store_(id)
      if (keys_(request,['sheetId','limit']) && integer_(request.limit,25)) {
        return {ok:true,schema:2,columns:REPORT_COLUMNS,rows:head_(store.reports,request.limit),
          total:store.reports.getLastRow()-1}
      }
      if (keys_(request,['sheetId','confirmed'])) return confirm_(store,request.confirmed)
      return {ok:false,error:'invalid'}
    })
  } catch (_) { return {ok:false,error:'retry'} }
}
