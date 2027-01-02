// Recompute on demand. One item in timings never counts as a second job.
export function summarize(batches) {
  const seen = new Map(), versions = new Map(), hardware = new Map(), usage = new Map()
  const metrics = new Map(), errors = new Map(), resolutions = new Map(), timings = new Map()
  function group(table,fields,initial) {
    const key = JSON.stringify(fields)
    if (!table.has(key)) table.set(key,{...fields,...initial})
    return table.get(key)
  }
  for (const batch of batches) for (const [,id,,,digest,raw] of batch.rows) {
    if (seen.has(id)) {
      if (seen.get(id) !== digest) throw new Error('conflict')
      continue
    }
    seen.set(id,digest)
    const p = JSON.parse(raw)
    if (p.general) {
      const {version,os,lang} = p.general
      group(versions,{version,os,lang},{packets:0}).packets++
    }
    if (p.hardware) {
      const {cpu,gpu,ramGiB,vramGiB} = p.hardware
      group(hardware,{cpu,gpu,ramGiB,vramGiB},{packets:0}).packets++
    }
    for (const [tool,n] of Object.entries(p.usage || {}))
      group(usage,{tool},{starts:0}).starts += n
    for (const {tool,engine,mode,output,result,jobs,activeSec,clipSec} of p.performance || []) {
      const m = group(metrics,{tool,engine,mode,output},{ok:0,failed:0,canceled:0,activeSec:0,clipSec:0,clipActiveSec:0})
      m[result] += jobs
      m.activeSec += activeSec
      if (clipSec) {
        m.clipSec += clipSec
        m.clipActiveSec += activeSec
      }
    }
    // A follow-up can arrive first or in a later archive. No operation ID is
    // shared, so keep the two counts separate and never infer individual pairs.
    for (const {tool,stage,code,recovery,count} of p.errors || []) {
      const followUp = ['resolved_ok','resolved_failed','resolved_unknown'].includes(recovery)
      group(followUp ? resolutions : errors,{tool,stage,code,recovery},{count:0}).count += count
    }
    for (const {scenario,activeSec,hadPause,references} of p.timings || []) {
      const t = group(timings,{scenario},{entries:0,activeSec:0,paused:0,references:0})
      t.entries++
      t.activeSec += activeSec
      if (hadPause) t.paused++
      t.references += references.length
    }
  }
  for (const m of metrics.values()) {
    m.failureRate = m.ok+m.failed ? m.failed / (m.ok+m.failed) : 'Нет данных'
    m.minutesPerClipMinute = m.clipSec ? m.clipActiveSec / m.clipSec : 'Нет данных'
  }
  return {packets:seen.size,versions:[...versions.values()],hardware:[...hardware.values()],
    usage:[...usage.values()],performance:[...metrics.values()],errors:[...errors.values()],
    resolutions:[...resolutions.values()],timings:[...timings.values()]}
}
