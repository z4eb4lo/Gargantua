// Проверяем запрет на стороне хоста, в том числе когда команда обходит кнопку.
// Все запросы намеренно без целей. Запускать только с Debug --debug-port.
import { execFileSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import assert from 'node:assert/strict'

const port = process.argv[2] ?? '9444'
const ask = (cmd, args = {}) => execFileSync(process.execPath, [
  fileURLToPath(new URL('./ask.mjs', import.meta.url)), port, cmd, JSON.stringify(args),
], { encoding: 'utf8', timeout: 15000 })

const hello = JSON.parse(ask('hello'))
assert.equal(hello.preview, true, 'Отладочный порт открыл окно с разрешением на изменения')
for (const cmd of ['devour', 'restore', 'purge', 'repair', 'unrepair', 'ignore', 'forget', 'autostart']) {
  assert.throws(() => ask(cmd, { ids: [], id: '' }), e => e.status === 1 && /режим просмотра/i.test(e.stdout), cmd)
}
console.log('Режим просмотра: хост отклонил 8 команд изменения')
