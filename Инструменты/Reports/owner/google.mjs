// Installed-app sign-in for the private owner account. Access tokens live in
// memory only. Do not mix this CLI with the anonymous web app transport.
import { randomBytes, createHash } from 'node:crypto'
import { createServer } from 'node:http'
import { once } from 'node:events'

async function json(url,options) {
  const response = await fetch(url,{...options,method:'POST',redirect:'error',signal:AbortSignal.timeout(60000)})
  if (!response.ok) throw new Error('google')
  return response.json()
}

async function consent(clientId) {
  const verifier = randomBytes(48).toString('base64url'), state = randomBytes(24).toString('hex')
  const server = createServer()
  server.listen(0,'127.0.0.1')
  await once(server,'listening')
  const redirect = 'http://127.0.0.1:' + server.address().port + '/'
  try {
    const query = new URLSearchParams({
      client_id:clientId,redirect_uri:redirect,response_type:'code',state,
      scope:'https://www.googleapis.com/auth/spreadsheets',
      code_challenge:createHash('sha256').update(verifier).digest('base64url'),code_challenge_method:'S256'
    })
    const code = await new Promise((resolve,reject) => {
      const timeout = setTimeout(() => reject(new Error('timeout')),180000)
      server.on('request',(request,response) => {
        response.setHeader('Cache-Control','no-store')
        response.setHeader('Referrer-Policy','no-referrer')
        let url
        try { url = new URL(request.url,redirect) }
        catch { response.writeHead(400).end(); return }
        if (request.method !== 'GET' || url.origin + url.pathname !== redirect || url.searchParams.get('state') !== state) {
          response.writeHead(400).end()
          return
        }
        clearTimeout(timeout)
        response.writeHead(200,{'Content-Type':'text/plain; charset=utf-8'})
        response.end('Вернитесь в окно выгрузки ЛОПАТЫ. Эту вкладку можно закрыть.')
        const code = url.searchParams.get('code')
        if (code) resolve(code)
        else reject(new Error('consent'))
      })
      console.log('В течение трёх минут откройте ссылку в браузере на этом ПК и выберите аккаунт владельца.')
      console.log('https://accounts.google.com/o/oauth2/v2/auth?' + query)
    })
    return {code,code_verifier:verifier,redirect_uri:redirect}
  } finally { server.close(); server.closeAllConnections() }
}

export async function connect(installed,deployment) {
  if (!installed || !installed.client_id || !installed.client_secret ||
      typeof deployment !== 'string' || !/^[a-zA-Z0-9_-]{20,256}$/.test(deployment))
    throw new Error('configuration')
  const grant = await consent(installed.client_id)
  const {access_token:token} = await json('https://oauth2.googleapis.com/token',{
    body:new URLSearchParams({...grant,grant_type:'authorization_code',
      client_id:installed.client_id,client_secret:installed.client_secret})
  })
  if (!token) throw new Error('consent')
  return async request => {
    const reply = await json('https://script.googleapis.com/v1/scripts/' + deployment + ':run',{
      headers:{'Authorization':'Bearer ' + token,'Content-Type':'application/json'},
      body:JSON.stringify({function:'ownerArchive',parameters:[request],devMode:false})
    })
    const result = reply.response?.result
    if (!reply.done || reply.error || !result) throw new Error('google')
    if (!result.ok) throw new Error(['configuration','conflict','retry'].includes(result.error) ? result.error : 'verification')
    return result
  }
}
