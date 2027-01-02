import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { runInContext } from 'node:vm'
import { google, sheetId, packet } from './google.mjs'

const template = readFileSync(new URL('../../Инструменты/Reports/owner/Binding.template',import.meta.url),'utf8')

for (const env of ['Production','Test']) {
  test(env + ' owner setup checks script, title and sheet before enabling reception',() => {
    const {state,post,context} = google()
    const source = template.replace('__SHEET_ID__',sheetId).replace('__ENVIRONMENT__',env)
    state.properties = {}
    state.overview = env === 'Test' ? 'Рабочий журнал ЛОПАТЫ' : 'Тестовый журнал ЛОПАТЫ'
    runInContext(source.replace('__SCRIPT_ID__','wrong'),context)
    assert.throws(() => context.configureClosed(),/wrong script/)
    runInContext(source.replace('__SCRIPT_ID__','synthetic_script_000001'),context)
    assert.throws(() => context.configureClosed(),/wrong database/)
    state.overview = env === 'Test' ? 'Тестовый журнал ЛОПАТЫ' : 'Рабочий журнал ЛОПАТЫ'
    state.properties.SHEET_ID = 'unknown'
    assert.throws(() => context.configureClosed(),/already configured/)
    state.properties = {}
    assert.throws(() => context.enableTestOnly(),/test only/)
    assert.throws(() => context.enableProduction(),/production only/)
    context.configureClosed()
    assert.deepEqual(state.properties,{SHEET_ID:sheetId,ENVIRONMENT:env,ACCEPT_REPORTS:'0'})
    assert.deepEqual(post(packet()),{ok:false,error:'disabled'})
    if (env === 'Test') {
      assert.throws(() => context.enableProduction(),/production only/)
      context.enableTestOnly()
      assert.equal(post(packet()).ok,true)
      assert.throws(() => context.configureClosed(),/already active/)
    } else {
      assert.throws(() => context.enableTestOnly(),/test only/)
      assert.equal(post(packet()).ok,false)
      context.enableProduction()
      assert.equal(post(packet()).ok,true)
      assert.throws(() => context.configureClosed(),/already active/)
    }
    context.stopReception()
    assert.equal(post(packet()).ok,false)
    assert.equal(state.locked,false)
  })
}
