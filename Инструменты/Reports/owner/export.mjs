import { createHash } from 'node:crypto'
import { existsSync, readFileSync, realpathSync } from 'node:fs'
import { isAbsolute, resolve, dirname } from 'node:path'
import { createServer } from 'node:net'
import { once } from 'node:events'
import { archives, exportBatch } from './archive.mjs'
import { summarize } from './summary.mjs'
import { connect } from './google.mjs'

const errors = {
  conflict:'Данные в таблице изменились. Сверьте их с сохранённой партией.',
  verification:'Проверка содержимого не пройдена. Исходные данные требуют сверки.',
  google:'Не удалось подтвердить ответ Google. Проверьте права владельца и развёртывание API.',
  consent:'Разрешение не получено.', timeout:'Истекло время ожидания входа.',
  retry:'Приёмник занят или хранилище недоступно.',
  EADDRINUSE:'В этой папке уже идёт выгрузка.',
  ENOSPC:'На диске закончилось место.',
  configuration:'Проверьте закрытый файл настроек, каталог архива и файл OAuth.'
}

function settings(file) {
  const full = realpathSync(file)
  let current = dirname(full)
  while (dirname(current) !== current) {
    if (existsSync(resolve(current,'.git'))) throw new Error('configuration')
    current = dirname(current)
  }
  return full
}

const readJson = path => JSON.parse(readFileSync(path,'utf8').replace(/^\uFEFF/,''))

async function run() {
  const [file,mode='--preview',...extra] = process.argv.slice(2)
  const confirm = mode === '--confirm-pending'
  if (!file || (confirm ? extra.length !== 1 || !/^[a-f0-9]{64}$/.test(extra[0])
                         : extra.length || !['--preview','--commit','--summary'].includes(mode))) {
    console.error('Укажите файл настроек и действие --preview, --commit или --summary.')
    process.exitCode = 2
    return
  }
  const {folder,sheetId,apiDeploymentId,oauth,limit} = readJson(settings(file))
  if (!isAbsolute(folder) || !/^[a-zA-Z0-9_-]{20,256}$/.test(sheetId)) throw new Error('configuration')
  const path = settings(resolve(folder,'.'))
  if (existsSync(resolve(path,'.git')) || path.startsWith('\\\\')) throw new Error('configuration')
  if (mode === '--summary') {
    console.log(JSON.stringify(summarize(archives(path,sheetId)),null,2))
    return
  }
  // Release the OS lock on process exit, including a forced or crashed exit.
  const key = createHash('sha256').update(path.toLowerCase()).digest('hex')
  const lock = createServer(socket => socket.destroy())
  lock.listen('\\\\.\\pipe\\lopata-reports-' + key)
  await once(lock,'listening')
  try {
    const invoke = await connect(readJson(settings(oauth)).installed,apiDeploymentId)
    const result = await exportBatch({folder:path,sheetId,limit,commit:confirm || mode === '--commit',
      expectedBatch:confirm ? extra[0] : undefined},invoke)
    if (!result.saved) console.log('В таблице нет отчётов для выгрузки.')
    else {
      console.log('Проверено записей на диске — ' + result.saved + '. Файл ' + result.path)
      if (result.pending) console.log('Отчёты остались в Google. Для сверки и очистки выберите действие 2 в меню владельца.')
      else console.log('Очистка подтверждена. Осталось в таблице — ' + result.remaining + '.')
    }
  } finally { lock.close() }
}

run().catch(error => {
  console.error(errors[error.code] || errors[error.message] || 'Выгрузка не завершена. Проверьте файлы, права и сеть.')
  console.error('Не удаляйте локальную партию. Повторный запуск возобновит сверку.')
  process.exitCode = 1
})
