// Подставной движок для стенда разработчика: ответы сняты с живой машины, долгие работы разыгрываются по секундам.
// В сборку программы не попадает.
import { emit } from './bridge'
import type { Batch, Finding, Game, Hello, Latency, Machine, Meal, Measurement, Outcome, Program, Quasar, Sample, Scan, Session, Settings, TuneStep, Verdict } from './types'

const load = async <T>(name: string): Promise<T> => (await fetch(`/mock/${name}.json`)).json()
const sleep = (ms: number) => new Promise(r => setTimeout(r, ms))
const speed = Number(new URLSearchParams(location.search).get('speed') ?? 1)
const seeded = new URLSearchParams(location.search).get('with')?.split(',') ?? []

let hello: Hello, scan: Scan, settings: Settings, quasar: Quasar, batches: Batch[] = [], stopped = false
let sessions: Session[] = []

const wave = (t: number, p: number, a = 1) => a * Math.sin(t / p)
function flight(id: string, days: number, seconds: number, boosted: boolean): Session {
  const samples: Sample[] = []
  let load_ = 0.8
  for (let t = 0; t < seconds; t++) {
    const city = Math.max(0, Math.sin(t / 190 + days)) ** 3, hitch = Math.random() < 0.012 + city * 0.03
    load_ += (0.86 + 0.1 * Math.random() - load_) * 0.2
    const fps = (boosted ? 214 : 176) * (1 - 0.36 * city) + wave(t, 13, 8) + (Math.random() - 0.5) * 14
    samples.push({
      quasar: boosted,
      t, fps, worst: 1000 / fps * (hitch ? 4 + Math.random() * 5 : 1.5 + Math.random() * 0.8), gpuLoad: Math.round(100 * Math.min(1, load_ * (1 - 0.18 * city))), gpuWatts: (boosted ? 132 : 122) * load_, gpuTemp: Math.min(71, 50 + t / 16) + wave(t, 40),
      gpuMhz: 2790 + wave(t, 30, 20), vram: Math.round(5500 + t * 0.3), brakes: load_ > 0.93 ? 'powerCap' : 'none', cpuLoad: Math.round(46 + 12 * city), cpuPeak: Math.round(83 + 15 * city), cpuMhz: 4190, freeRam: 17600, front: t % 700 < 670,
    })
  }
  const by = samples.filter(s => s.front).map(s => s.fps).sort((a, b) => a - b), mean = by.reduce((a, b) => a + b) / by.length
  return {
    id, gameId: 'genshin', gameName: 'Genshin Impact', started: new Date(Date.now() - days * 864e5).toISOString(), seconds, quasar: boosted, gpuLimit: boosted ? 140 : 130, vramTotal: 8151, refreshHz: 260, fpsCap: 0,
    activeSeconds: by.length, mixed: false,
    summary: { frames: Math.round(mean * by.length), fps: mean, low1: mean * (boosted ? 0.68 : 0.56), low01: mean * (boosted ? 0.44 : 0.3), worst: 61.4, stutters: boosted ? 14 : 57 }, samples,
  }
}

const start = (async () => {
  hello = await load<Hello>('hello'); scan = await load<Scan>('scan')
  settings = structuredClone(hello.settings); quasar = structuredClone(hello.quasar)
  // В старых снимках стенда есть ступени, больше не поддерживаемые движком.
  quasar.stages = quasar.stages.filter(s => Object.hasOwn(REPORT, s.id))
  if (seeded.includes('sessions')) sessions = [flight('s1', 0.1, 2460, true), flight('s2', 1.2, 3380, true), flight('s3', 2.1, 1900, false), flight('s4', 4.3, 5200, false)]
  if (seeded.includes('quarantine')) batches = scan.findings.filter(f => f.method === 'quarantine').slice(0, 6).map((f, i) => batch(f, i * 1.3))
  if (seeded.includes('quasar')) { settings.quasar.off = []; await shine() }
  setInterval(pulse, 1000)
})()

const batch = (f: Finding, days = 0): Batch => ({ id: 'b' + f.id, revision: 'v' + f.id, kind: f.kind, title: f.title, at: new Date(Date.now() - days * 864e5).toISOString(), pending: false, partial: false, bytes: f.gain, files: f.files, items: f.targets.map(t => t.path), count: f.targetCount })

let beat = 0
function pulse() {
  beat++
  const hot = quasar.mood === 'on', load_ = Math.round(hot ? 93 + 5 * Math.random() : 2 + 3 * Math.random())
  const threads = Array.from({ length: 12 }, (_, i) => Math.round(100 * Math.min(1, (hot ? 0.5 : 0.06) + 0.3 * Math.random() ** 2 + (hot && i === 4 ? 0.4 : 0))))
  emit('pulse', {
    cpu: { load: Math.round(threads.reduce((a, b) => a + b) / 12), peak: Math.max(...threads), mhz: hot ? 4190 : 1240 + 900 * Math.random(), threads },
    gpu: { temperature: hot ? 68 : 51, watts: hot ? 128 + 10 * Math.random() : 50.6 + Math.random(), coreMhz: hot ? 2820 : 2640, memoryMhz: 10001, load: load_, memoryLoad: load_ / 2, vramUsed: (hot ? 5.9 : 1.6) * 1024 ** 3, vramTotal: 8 * 1024 ** 3, pState: 0, fan: hot ? 58 : 32, brakes: 'none' },
    memory: { total: 34257244160, available: 22.4 * 1024 ** 3 + 2e8 * Math.sin(beat / 9), standby: 19 * 1024 ** 3 },
    live: hot && quasar.game ? { fps: 214 + 12 * Math.sin(beat / 5), worst: 7.2 + 4 * Math.random(), seconds: beat } : null,
  })
}

const REPORT: Record<string, [string, 'applied' | 'skipped']> = {
  power: ['Сбалансированная → Квазар', 'applied'], 'gpu-power': ['130 → 140 Вт', 'applied'], 'gpu-clocks': ['ядро +120, память +900 МГц', 'applied'], screen: ['уже 260 Гц', 'skipped'],
}
async function shine() {
  quasar = { ...quasar, mood: 'igniting', byHand: true, since: new Date().toISOString(), report: [] }
  emit('quasar', quasar)
  for (const s of quasar.stages) {
    if (settings.quasar.off.includes(s.id)) continue
    await sleep(260 / speed)
    const [detail, status] = REPORT[s.id] ?? ['сделано', 'applied']
    quasar = { ...quasar, report: [...quasar.report, { id: s.id, title: s.title, status, detail }] }
    emit('quasar', quasar)
  }
  quasar = { ...quasar, mood: 'on' }
  emit('quasar', quasar)
  return quasar
}

async function runScan() {
  stopped = false
  const all = scan.findings, total = 5200 / speed, t0 = performance.now()
  let shown = 0
  for (;;) {
    const x = Math.min(1, (performance.now() - t0) / total)
    if (stopped) throw new Error('остановлено')
    const drives = { C: Math.min(1, x * 3), D: Math.min(1, x * 1.4), E: Math.min(1, x * 6) }
    const want = Math.floor(Math.max(0, (x - 0.35) / 0.6) * all.length)
    while (shown < Math.min(want, all.length)) emit('scan', { fraction: x, stage: 'Ищу двойников', files: scan.files, drives, found: all[shown++] })
    emit('scan', { fraction: x, stage: x < 0.7 ? 'Читаю таблицу файлов диска D' : 'Прикидываю сжатие на живых образцах', files: Math.round(scan.files * Math.min(1, x * 1.4)), drives, found: null })
    if (x >= 1) return scan
    await sleep(60)
  }
}

async function devour(ids: string[]) {
  stopped = false
  const list = scan.findings.filter(f => ids.includes(f.id)), outcomes: Outcome[] = []
  for (const f of list) {
    if (stopped) break
    const steps = Math.max(2, Math.min(9, Math.round(Math.cbrt(f.gain / 1e8)))), busy = f.kind === 'cache-app' || /Chrome/.test(f.title)
    for (let i = 0; i < steps; i++) {
      emit('devour', { findingId: f.id, stage: f.targets.some(t => t.twin) && !i ? 'Сверяю с живой копией' : 'Поглощаю', path: f.targets[i % f.targets.length]?.path ?? f.anchor, bytes: f.gain * i / steps, files: Math.round(f.files * i / steps), done: false })
      await sleep(90 / speed)
    }
    emit('devour', { findingId: f.id, stage: 'Готово', path: null, bytes: f.gain, files: f.files, done: true })
    outcomes.push({ findingId: f.id, title: f.title, method: f.method, bytes: f.gain, files: f.files, skippedCount: busy ? 3 : 0, skipped: busy ? [{ path: 'C:\\Users\\user\\AppData\\Local\\Google\\Chrome\\User Data\\Default\\Cache\\Cache_Data\\data_1', reason: 'занят: chrome' }] : [], quarantineId: f.method === 'quarantine' ? 'b' + f.id : null })
    if (f.method === 'quarantine') batches = [batch(f), ...batches]
  }
  const sum = (m: string[]) => outcomes.filter(o => m.includes(o.method)).reduce((a, o) => a + o.bytes, 0)
  const freed = sum(['delete', 'squeeze']), held = sum(['quarantine'])
  const report: Meal = { at: new Date().toISOString(), seconds: 184, freed, held, eaten: freed + held, outcomes, drives: scan.drives.map(d => ({ letter: d.letter, before: d.free, after: d.free + freed * ({ C: 0.2, D: 0.55, E: 0.25 }[d.letter] ?? 0), total: d.total })) }
  const done = new Set(outcomes.map(o => o.findingId))
  scan = { ...scan, findings: scan.findings.filter(f => !done.has(f.id)), drives: scan.drives.map(d => ({ ...d, free: report.drives.find(x => x.letter === d.letter)!.after })) }
  return { report, scan, quarantine: batches, quarantineIncomplete: false }
}

async function tune() {
  const steps: TuneStep[] = []
  const say = async (s: TuneStep) => { steps.push(s); emit('tune', s); await sleep(420 / speed) }
  const trial = (core: number, memory: number, errors = 0) => ({ errors, compute: 1 + core / 2900 * 0.9, bandwidth: 285 * (1 + memory / 20000 * 1.15 - Math.max(0, memory - 1500) / 14000), temperature: 61 + core / 40, watts: 126 + core / 20, mhz: 2790 + core })
  await say({ phase: 'baseline', core: 0, memory: 0, ok: true, note: 'Меряю, как есть', fraction: 0.05, trial: trial(0, 0) })
  for (let c = 30; c <= 240; c += 30) await say({ phase: 'core', core: c, memory: 0, ok: c < 240, note: c < 240 ? 'держит' : 'ошибка в вычислениях', fraction: 0.05 + c / 600, trial: trial(c, 0, c < 240 ? 0 : 7) })
  for (let m = 200; m <= 1800; m += 200) await say({ phase: 'memory', core: 165, memory: m, ok: m < 1800, note: m < 1800 ? 'держит' : 'скорость падает: память чинит ошибки', fraction: 0.45 + m / 4500, trial: trial(165, m) })
  await say({ phase: 'proof', core: 165, memory: 1300, ok: true, note: 'Долгая проверка', fraction: 0.95, trial: trial(165, 1300) })
  settings = { ...settings, quasar: { ...settings.quasar, coreOffset: 165, memoryOffset: 1300 } }
  return { result: { core: 165, memory: 1300, computeGain: 0.051, bandwidthGain: 0.066, resets: 0, steps, seconds: 212 }, settings }
}

const verdict: Verdict = {
  bottleneck: 'cpu', headline: 'Упёрлись в процессор', detail: 'Карта была загружена на 84 %, зато один поток процессора почти всё время стоял на пределе. Genshin считает мир в один поток, и на i5-11400F это потолок.',
  notes: [{ kind: 'calm', text: 'Видеокарта не перегревалась: максимум 71 °C.' }, { kind: 'hitch', text: 'Рывки были в 14 секундах из 2400. Почти всегда в этот миг был забит процессор: так подгружается мир.' }, { kind: 'power', text: 'Видеокарта упиралась в лимит 140 Вт 22 % времени.' }],
}

const commands: Record<string, (x: any) => unknown> = {
  hello: () => ({ ...hello, preview: false, canExtinguish: true, settings, settingsError: null, quasar, sessions: sessions.map(s => ({ ...s, samples: [] })), quarantine: batches, quarantineIncomplete: false, scan: seeded.includes('scan') ? scan : null, bench: hello.bench }),
  machine: () => load<Machine>('machine'),
  background: () => load<Program[]>('background'),
  games: () => load<Game[]>('games'),
  scan: runScan,
  devour: x => devour(x.ids),
  stop: () => { stopped = true },
  ignore: x => settings = { ...settings, ignored: [...settings.ignored, x.id] },
  forgive: () => settings = { ...settings, ignored: [] },
  restore: x => { batches = batches.filter(b => b.id !== x.id); return { returned: 1, renamed: 0, firstRename: null, failed: [], quarantine: batches, quarantineIncomplete: false, drives: scan.drives } },
  purge: async x => { await sleep(500); const files = batches.find(b => b.id === x.id)?.files ?? 0; batches = batches.filter(b => b.id !== x.id); return { files, skippedCount: 0, skipped: [], quarantine: batches, quarantineIncomplete: false, drives: scan.drives } },
  ignite: () => shine(),
  extinguish: async () => { quasar = { ...quasar, mood: 'extinguishing' }; emit('quasar', quasar); await sleep(700); return quasar = { ...quasar, mood: 'off', byHand: false, since: null, report: [] } },
  settings: x => settings = { ...settings, ...x, quasar: { ...settings.quasar, ...x.quasar } },
  autostart: x => x.on,
  repair: async x => { const m = await load<Machine>('machine'); return { ...m, checks: m.checks.map(c => c.id === x.id ? { ...c, grade: 'good', value: 'исправлено', fix: null, canUndo: true } : c) } },
  unrepair: () => load<Machine>('machine'),
  bench: async () => { for (const [i, s] of ['Задержка памяти', 'Полоса памяти', 'Процессор', 'Диск C', 'Диск D', 'Диск E'].entries()) { emit('bench', { stage: s, fraction: i / 6 }); await sleep(600 / speed) } const [b] = await load<Measurement[]>('bench'), k = 0.9 + 0.2 * Math.random(); return hello.bench = [{ ...b, at: new Date().toISOString(), memory: { ...b.memory, ram: b.memory.ram * k, l3: b.memory.l3 * k } }, ...hello.bench] },
  tune,
  xray: async () => { const l = await load<Latency>('xray'); await sleep(1500 / speed); emit('xray', l); return l },
  sessions: () => sessions,
  session: x => { const s = sessions.find(s => s.id === x.id); return s ? { session: s, verdict, revision: s.started } : null },
  forget: x => sessions = sessions.filter(s => s.id !== x.id || s.started !== x.revision),
  open: () => null, reveal: () => null,
  window: x => { if (x.action === 'fullscreen') document.fullscreenElement ? void document.exitFullscreen() : void document.documentElement.requestFullscreen() },
}

export async function answer(cmd: string, args?: object) {
  await start
  const run = commands[cmd]
  if (!run) throw new Error('Неизвестная команда ' + cmd)
  return structuredClone(await run(args ?? {}) ?? null)
}
