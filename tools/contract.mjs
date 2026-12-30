// Сверяет ответы живого движка с типами интерфейса: node tools/contract.mjs <порт>
// Компилятор TypeScript проверяет настоящие ответы так, будто они написаны в коде руками.
import { execFileSync } from 'node:child_process'
import { mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'

const port = process.argv[2], tools = dirname(fileURLToPath(import.meta.url)), ui = join(tools, '..', 'ui'), folder = join(ui, 'node_modules', '.contract')
const ASK = [
  ['hello', 'Hello'], ['machine', 'Machine'], ['background', 'Program[]'], ['games', 'Game[]'], ['sessions', 'Session[]'], ['quarantine', 'Batch[]'],
  ...process.argv.slice(3).map(pair => pair.split('=')),
]
mkdirSync(folder, { recursive: true })
const ask = (cmd, args = '{}') => {
  const out = join(folder, 'answer.json'), sent = join(folder, 'args.json')
  writeFileSync(sent, args)
  execFileSync(process.execPath, [join(tools, 'ask.mjs'), port, cmd, '@' + sent, out], { stdio: 'pipe' })
  return JSON.parse(readFileSync(out, 'utf8'))
}
// Строки-перечисления сужаются до литералов, длинные списки до первых сотен элементов.
const trim = x => Array.isArray(x) ? x.slice(0, 300).map(trim) : x && typeof x === 'object' ? Object.fromEntries(Object.entries(x).map(([k, v]) => [k, trim(v)])) : x
const lines = ["import type { Batch, Game, Hello, Latency, Machine, Measurement, Program, Pulse, Session, Verdict } from '../../src/lib/types'", 'type Flight = { session: Session; verdict: Verdict; revision: string } | null']
let n = 0, all = {}
for (const [cmd, type] of ASK) {
  const data = all[cmd] = ask(cmd)
  lines.push(`export const x${n++}: ${type} = ${JSON.stringify(trim(data))}`)
}
if (all.sessions[0]) lines.push(`export const flight: Flight = ${JSON.stringify(trim(ask('session', JSON.stringify({ id: all.sessions[0].id }))))}`)
writeFileSync(join(folder, 'contract.ts'), lines.join('\n'))
writeFileSync(join(folder, 'tsconfig.json'), JSON.stringify({ extends: '../../tsconfig.json', compilerOptions: { noUnusedLocals: false }, contentMappers: [], include: ['contract.ts'] }))
try {
  execFileSync(process.execPath, [join(ui, 'node_modules', 'typescript', 'bin', 'tsc'), '-p', folder], { stdio: 'pipe' })
  console.log(`Контракт сходится: ${ASK.map(a => a[0]).join(', ')}${all.sessions[0] ? ', session' : ''}`)
} catch (e) { console.log(String(e.stdout).split('\n').map(l => l.slice(0, 600)).slice(0, 20).join('\n')); process.exitCode = 1 }
rmSync(folder, { recursive: true, force: true })
