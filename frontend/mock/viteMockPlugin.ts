import type { IncomingMessage, ServerResponse } from 'node:http'
import type { Plugin } from 'vite'
import { createImportMockRuntime, DEMO_SCENARIOS } from './importMock.ts'

function sendJson(response: ServerResponse, status: number, body: unknown) {
  response.statusCode = status
  response.setHeader('Content-Type', 'application/json; charset=utf-8')
  response.setHeader('Cache-Control', 'no-store')
  response.end(JSON.stringify(body))
}

async function readJson(request: IncomingMessage): Promise<unknown> {
  const chunks: Buffer[] = []
  let bytes = 0
  for await (const chunk of request) {
    const data = Buffer.isBuffer(chunk) ? chunk : Buffer.from(chunk)
    bytes += data.length
    if (bytes > 4096) throw new Error('El control mock solo acepta mensajes pequeños.')
    chunks.push(data)
  }
  return JSON.parse(Buffer.concat(chunks).toString('utf8')) as unknown
}

export function importMockPlugin(): Plugin {
  const runtime = createImportMockRuntime()
  const validScenarios = new Set<string>(DEMO_SCENARIOS.map(x => x.id))

  return {
    name: 'tfg-import-api-mock',
    configResolved(config) {
      if (process.env.npm_lifecycle_event !== 'dev:mock' || config.command !== 'serve' || config.mode !== 'mock') {
        throw new Error('El simulador solo puede ejecutarse con npm run dev:mock.')
      }
    },
    configureServer(server) {
      server.middlewares.use(async (request, response, next) => {
        if (!request.url) return next()
        const url = new URL(request.url, 'http://vite.local')

        if (url.pathname === '/__mock/state' && request.method === 'GET') {
          return sendJson(response, 200, { activeScenario: runtime.getScenario(), scenarios: DEMO_SCENARIOS })
        }
        if (url.pathname === '/__mock/scenario' && request.method === 'POST') {
          try {
            const payload = await readJson(request) as { scenario?: unknown }
            if (typeof payload.scenario !== 'string' || !validScenarios.has(payload.scenario)) {
              return sendJson(response, 400, { error: 'scenario_not_supported' })
            }
            runtime.reset(payload.scenario as Parameters<typeof runtime.reset>[0])
            return sendJson(response, 200, { activeScenario: runtime.getScenario() })
          } catch {
            return sendJson(response, 400, { error: 'invalid_mock_control_request' })
          }
        }

        if (url.pathname.startsWith('/api/')) {
          // Consumimos los datos de la petición sin analizar ni conservar el archivo seleccionado.
          request.resume()
          const result = runtime.handle(request.method ?? 'GET', url.pathname, url.search)
          return sendJson(response, result.status, result.body)
        }
        return next()
      })
    },
  }
}
