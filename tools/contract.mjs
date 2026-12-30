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
const lines = ["import type { Batch, Game, Hello, Latency, Machine, Measurement, Program, Pulse, Session, Target, Verdict } from '../../src/lib/types'", 'type Flight = { session: Session; verdict: Verdict; revision: string } | null']
let n = 0, all = {}
function check(cmd, type, args) {
  const data = all[cmd] = ask(cmd, JSON.stringify(args))
  lines.push(`export const x${n++}: ${type} = ${JSON.stringify(trim(data))}`)
}
for (const [cmd, type] of ASK) check(cmd, type)
if (all.sessions[0]) check('session', 'Flight', { id: all.sessions[0].id })
const batch = all.quarantine.find(b => b.count > b.items.length) ?? all.quarantine.find(b => b.count)
if (batch) check('batchItems', 'string[]', { id: batch.id, revision: batch.revision, offset: batch.count > batch.items.length ? batch.items.length : 0 })
const scan = all.hello.scan
const finding = scan?.findings.find(f => f.targetCount > f.targets.length) ?? scan?.findings.find(f => f.targetCount)
if (finding) check('targets', 'Target[]', { id: finding.id, scanAt: scan.at, offset: finding.targetCount > finding.targets.length ? finding.targets.length : 0 })
writeFileSync(join(folder, 'contract.ts'), lines.join('\n'))
writeFileSync(join(folder, 'tsconfig.json'), JSON.stringify({ extends: '../../tsconfig.json', compilerOptions: { noUnusedLocals: false }, contentMappers: [], include: ['contract.ts'] }))
try {
  execFileSync(process.execPath, [join(ui, 'node_modules', 'typescript', 'bin', 'tsc'), '-p', folder], { stdio: 'pipe' })
  console.log(`Контракт сходится: ${Object.keys(all).join(', ')}`)
} catch (e) { console.log(String(e.stdout).split('\n').map(l => l.slice(0, 600)).slice(0, 20).join('\n')); process.exitCode = 1 }
rmSync(folder, { recursive: true, force: true })
