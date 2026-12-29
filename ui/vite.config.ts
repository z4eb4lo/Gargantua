import { createReadStream, existsSync } from 'node:fs'
import { join, normalize } from 'node:path'
import { svelte } from '@sveltejs/vite-plugin-svelte'
import { defineConfig, type Plugin } from 'vite'

/** Ответы движка, снятые с живой машины. В репозиторий не попадают: в них пути хозяина. */
const mock = (folder: string | undefined): Plugin => ({
  name: 'mock',
  configureServer(server) {
    if (!folder) return
    server.middlewares.use('/mock', (request, response, next) => {
      const file = join(folder, normalize((request.url ?? '').split('?')[0]).replace(/^[\\/.]+/, ''))
      if (!existsSync(file)) return next()
      response.setHeader('Content-Type', 'application/json; charset=utf-8')
      createReadStream(file).pipe(response)
    })
  },
})

export default defineConfig({
  plugins: [svelte(), mock(process.env.GARGANTUA_MOCK)],
  base: './',
  build: {
    target: 'chrome140',
    assetsInlineLimit: 0,
    chunkSizeWarningLimit: 2000,
    modulePreload: { polyfill: false },
  },
  server: { port: 5199, strictPort: true },
})