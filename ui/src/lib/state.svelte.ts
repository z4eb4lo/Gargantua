import { tick } from 'svelte'
import { SvelteMap, SvelteSet } from 'svelte/reactivity'
import { ask, on } from './bridge'
import { director } from './director'
import { clamp, files, knownBytes, trail } from './format'
import { sound } from './sound'
import type { Rank } from '../scene/comet'
import type { PartId } from '../scene/twin'
import type {
    Batch, Check, DevourStep, Drive, Finding, Game, Hello, Latency, Machine, Meal, Measurement, Program, Pulse, Quasar, QuasarSettings, Scan, ScanStep, Section, Session, Settings, Skip, TuneResult, TuneStep, Vault, Verdict,
} from './types'

export type Job = 'scan' | 'devour' | 'ignore' | 'bench' | 'tune' | 'xray' | 'quarantine'
export type Course = 'waiting' | 'eating' | 'done' | 'kept'

export const SECTIONS: { id: Section; name: string }[] = [
  { id: 'horizon', name: 'Горизонт' }, { id: 'accretion', name: 'Аккреция' }, { id: 'quasar', name: 'Квазар' },
  { id: 'iron', name: 'Железо' }, { id: 'blackbox', name: 'Чёрный ящик' }, { id: 'hawking', name: 'Излучение' },
]

const GIB = 1024 ** 3
export const rankOf = (bytes: number): Rank => bytes > 10 * GIB ? 2 : bytes > GIB ? 1 : 0
const PAST = 90

/** Всё, что знает интерфейс. Большие ответы движка хранятся как есть, без глубоких прокси. */
class App {
  ready = $state(false)
  preview = $state(false)
  private canExtinguish = $state(false)
  settingsError = $state<string | null>(null)
  systemCalm = $state(matchMedia('(prefers-reduced-motion: reduce)').matches)
  section = $state<Section>('horizon')
  visible = $state(true)
  maximized = $state(false)
  version = $state('')
  settings = $state.raw<Settings>({ quasar: { off: [], auto: [], gpuWatts: 0, coreOffset: 0, memoryOffset: 0, record: true }, ignored: [], sound: true, reducedMotion: false })
  readonly calm = $derived(this.systemCalm || this.settings.reducedMotion)
  autostart = $state(false)
  settingAutostart = $state(false)
  drives = $state.raw<Drive[]>([])
  games = $state.raw<Game[]>([])
  quasar = $state.raw<Quasar>({ mood: 'off', byHand: false, since: null, game: null, report: [], stages: [] })
  sessions = $state.raw<Session[]>([])
  batches = $state.raw<Batch[]>([])
  quarantineIncomplete = $state(false)
  readonly held = $derived(this.batches.reduce((s, b) => s + b.bytes, 0))
  readonly interrupted = $derived(this.batches.some(b => b.pending || b.partial))
  bench = $state.raw<Measurement[]>([])
  machine = $state.raw<Machine | null>(null)
  readonly gpuPower = $derived.by(() => {
    const p = this.machine?.gpuPower
    if (!this.machine?.gpu || !p || p.minWatts <= 0) return null
    if (![p.defaultWatts, p.currentWatts].every(v => v >= p.minWatts && v <= p.maxWatts)) return null
    return { ...p, targetWatts: clamp(this.settings.quasar.gpuWatts || p.maxWatts, p.minWatts, p.maxWatts) }
  })
  readonly ignition = $derived({ state: this.quasar, profile: this.settings.quasar, power: this.gpuPower })
  programs = $state.raw<Program[] | null>(null)
  pulse = $state.raw<Pulse | null>(null)
  /** Последние полторы минуты датчиков: рисуются на холсте, поэтому без реактивности. */
  readonly past = { gpu: [] as (number | null)[], cpu: [] as (number | null)[], ram: [] as (number | null)[], watts: [] as number[] }

  job = $state<Job | null>(null)
  readonly measuring = $derived(this.job === 'tune' || this.job === 'bench' || this.job === 'xray')
  saving = $state(0)
  notice = $state.raw<{ text: string; bad: boolean; key: number } | null>(null)

  scan = $state.raw<Scan | null>(null)
  readonly picked = new SvelteSet<string>()
  scanStep = $state.raw<ScanStep | null>(null)
  found = $state.raw<Finding[]>([])
  hovered = $state<string | null>(null)
  opened = $state<string | null>(null)
  /** Наведение пришло из сцены, а не из списка: телу нужна подпись. */
  pointed = $state(false)

  readonly courses = new SvelteMap<string, Course>()
  devourStep = $state.raw<DevourStep | null>(null)
  eaten = $state(0)
  meal = $state.raw<Meal | null>(null)
  /** Для сжатия движок сообщает экономию, а не исходный размер файлов. */
  readonly squeezed = $derived(this.meal?.outcomes.reduce((sum, o) => sum + (o.method === 'squeeze' ? o.bytes : 0), 0) ?? 0)
  /** Комета летит: список уже ушёл, итог ещё не показан. */
  flying = $state(false)

  benchStep = $state.raw<{ stage: string; fraction: number } | null>(null)
  tuneSteps = $state.raw<TuneStep[]>([])
  tuned = $state.raw<TuneResult | null>(null)
  latency = $state.raw<Latency | null>(null)
  /** Деталь железа: выбранная для крупного плана и та, на которую навели. */
  part = $state<PartId | null>(null)
  aimed = $state<PartId | null>(null)

  readonly selection = $derived((this.scan?.findings ?? []).filter(f => this.picked.has(f.id)))
  readonly gain = $derived(this.selection.reduce((sum, f) => sum + f.gain, 0))
  readonly deletions = $derived(this.selection.filter(f => f.method === 'delete'))
  readonly canScan = $derived(this.visible && !this.job && !this.quasar.game)
  readonly canClean = $derived(this.section === 'accretion' && this.canScan && !this.meal && this.gain > 0 && !this.preview && !this.quarantineIncomplete)
  private reviewed = $state.raw<Finding[] | null>(null)
  readonly reviewing = $derived(this.canClean && this.reviewed === this.selection)
  readonly needsReview = $derived(this.deletions.length > 0 && !this.reviewing)
  readonly burning = $derived(this.quasar.mood === 'on' || this.quasar.mood === 'igniting')
  readonly canToggleQuasar = $derived(this.quasar.mood === 'on'
    ? !this.preview || (!!this.settingsError && this.canExtinguish)
    : this.quasar.mood === 'off' && !this.preview && !this.job && !this.saving)

  async init() {
    on<ScanStep>('scan', s => this.scanned(s))
    on<DevourStep>('devour', s => this.devoured(s))
    on<{ stage: string; fraction: number }>('bench', s => { this.benchStep = s })
    on<TuneStep>('tune', s => { this.tuneSteps = [...this.tuneSteps, s] })
    on<Latency>('xray', l => { this.latency = l })
    on<Quasar>('quasar', q => this.shine(q))
    on<{ settings: Settings; settingsError: string }>('settingsLost', data => {
      if (this.settingsError) return
      this.preview = true
      this.acceptSettings(data.settings)
      this.settingsError = data.settingsError
      if (this.ready) this.say(data.settingsError, true)
    })
    on<Session>('session', s => this.archive(this.sessions, [s]))
    on<Pulse>('pulse', p => this.beat(p))
    on<boolean>('visible', v => {
      const restored = v && !this.visible
      this.visible = v
      if (restored && this.ready) void this.inspect()
    })
    on<boolean>('maximized', v => { this.maximized = v })
    on<Section>('section', s => this.go(s))

    const initial = this.quasar
    const h = await ask<Hello>('hello')
    Object.assign(this, { version: h.version, autostart: h.autostart, games: h.games, bench: h.bench })
    // Пока читаются описи и библиотека, игра может запуститься или завершиться.
    this.archive(h.sessions, this.sessions)
    if (this.quasar === initial) this.quasar = h.quasar
    this.canExtinguish = h.canExtinguish
    this.preview = h.preview || !!this.settingsError
    this.acceptSettings(h.settings)
    this.settingsError ??= h.settingsError ?? null
    if (this.settingsError && this.section !== 'horizon' && this.section !== 'quasar') this.say(this.settingsError, true)
    // После выгрузки окна нет сведений о снятых галочках. Рекомендации отмечаем лишь при новом поиске.
    if (h.scan) this.adopt(h.scan, true)
    this.meal = h.lastMeal ?? null
    this.vault(h)
    this.ready = true
    this.inspect()
  }

  go(section: Section) {
    if (section === this.section) return
    this.cancelReview()
    this.section = section
    this.hovered = null
    sound.fly()
  }

  say(text: string, bad = false) {
    const key = Date.now()
    this.notice = { text, bad, key }
    if (bad) sound.fail()
    else setTimeout(() => { if (this.notice?.key === key) this.notice = null }, 5000)
  }

  /** Одна тяжёлая работа за раз. Ошибка показывается человеку, а не теряется. */
  private async run<T>(job: Job, work: () => Promise<T>) {
    if (this.job) return
    this.job = job
    try {
      if (this.measuring) await tick() // дать сцене остановиться до первой пробы
      return await work()
    }
    catch (e) { if ((e as Error).message !== 'остановлено') this.say((e as Error).message, true) }
    finally { this.job = null }
  }
  async attempt<T>(work: () => Promise<T>) {
    try { return await work() } catch (e) { this.say((e as Error).message, true) }
  }
  stop() { void ask('stop') }

  private beat(p: Pulse) {
    const was = this.pulse?.screen ?? this.machine?.screen, screen = p.screen
    this.pulse = p
    // Удалённый сеанс может закончиться, пока окно остаётся открытым.
    if (screen && this.visible && this.ready && (!was || screen.remote !== was.remote || screen.hz !== was.hz ||
        screen.width !== was.width || screen.height !== was.height)) void this.inspect()
    const push = <T>(list: T[], v: T) => { list.push(v); if (list.length > PAST) list.shift() }
    const { total, available } = p.memory
    push(this.past.cpu, p.cpu.load)
    push(this.past.ram, knownBytes(total, available) ? 1 - available / total : null)
    push(this.past.gpu, p.gpu?.load ?? null)
    if (p.gpu) push(this.past.watts, p.gpu.watts)
  }

  // Аккреция

  startScan() {
    if (!this.canScan) return
    this.cancelReview()
    this.opened = null
    this.section = 'accretion'
    this.meal = null
    this.found = []
    this.scan = null
    this.picked.clear()
    this.scanStep = { fraction: 0, stage: 'Открываю диски', files: 0, drives: {}, found: null }
    sound.fly()
    void this.run('scan', async () => { this.adopt(await ask<Scan>('scan')); sound.back() }).finally(() => { this.scanStep = null })
  }

  private scanned(s: ScanStep) {
    this.scanStep = s
    if (s.found) this.found = [...this.found, s.found]
  }

  /** keep: список тот же, только короче, поэтому галочки человека остаются как были. */
  private adopt(scan: Scan, keep = false) {
    this.scan = scan
    this.drives = scan.drives
    if (keep) {
      const left = new Set(scan.findings.map(f => f.id))
      for (const id of [...this.picked]) if (!left.has(id)) this.picked.delete(id)
      return
    }
    this.picked.clear()
    for (const f of scan.findings) if (f.selected) this.picked.add(f.id)
  }

  toggle(f: Finding, to = !this.picked.has(f.id)) {
    if (f.method === 'advice' || this.job) return
    this.cancelReview()
    if (to) this.picked.add(f.id); else this.picked.delete(f.id)
  }

  async ignore(f: Finding) {
    const scan = this.scan
    if (!scan || this.job || this.reviewing || this.preview) return
    await this.run('ignore', async () => {
      if (!await this.save(() => ask<Settings>('ignore', { id: f.id }))) return
      if (this.opened === f.id) this.opened = null
      this.picked.delete(f.id)
      this.scan = { ...scan, findings: scan.findings.filter(x => x.id !== f.id) }
      this.say(`«${f.title}» в исключениях. Вернуть можно в конце списка.`)
    })
  }

  async forgive() {
    if (this.preview || !this.visible || this.section !== 'accretion' || this.reviewing || !this.settings.ignored.length) return
    await this.run('ignore', async () => {
      if (!await this.save(() => ask<Settings>('forgive'))) return
      this.say('Исключения сброшены. Эти находки снова проверю при следующем поиске.')
    })
  }

  review() {
    if (!this.canClean || !this.needsReview) return
    this.hovered = this.opened = null
    this.reviewed = this.selection
  }
  cancelReview() {
    if (this.reviewed) this.opened = null
    this.reviewed = null
  }

  devour() {
    if (!this.scan || !this.canClean || this.needsReview || document.hidden) return
    const scanAt = this.scan.at
    const ids = this.selection.map(f => f.id)
    const deleteIds = this.deletions.map(f => f.id)
    this.cancelReview()
    this.courses.clear()
    for (const id of ids) this.courses.set(id, 'waiting')
    this.eaten = 0
    this.settled = 0
    void this.run('devour', async () => {
      const r = await ask<Vault & { report: Meal; scan: Scan | null }>('devour', { scanAt, ids, deleteIds })
      this.vault(r)
      if (r.report.eaten > 0 && this.visible && this.section === 'accretion' && director.stage?.animating) {
        await director.settled()
        if (this.visible && this.section === 'accretion' && director.stage?.animating) {
          this.flying = true
          const rank = rankOf(r.report.eaten)
          sound.streak(1.7)
          await new Promise<void>(land => director.comet(rank, land))
          if (this.visible && this.section === 'accretion' && director.stage?.animating) sound.impact(rank)
        }
      }
      this.meal = r.report
      if (r.scan) this.adopt(r.scan, true)
      this.drives = r.report.drives.map(d => ({ letter: d.letter, total: d.total, free: d.after }))
      this.flying = false
    }).finally(() => { this.devourStep = null; this.flying = false; this.courses.clear() })
  }

  private settled = 0
  private devoured(s: DevourStep) {
    this.devourStep = s
    const f = this.scan?.findings.find(x => x.id === s.findingId)
    if (!f) return
    if (!s.done) {
      this.courses.set(f.id, 'eating')
      this.eaten = this.settled + s.bytes
      director.pull(f.id, Math.min(0.95, 0.12 + s.bytes / Math.max(1, f.gain)))
    } else {
      this.settled += s.bytes
      this.eaten = this.settled
      const gone = s.bytes > 0 || s.files > 0
      this.courses.set(f.id, gone ? 'done' : 'kept')
      if (gone) director.pull(f.id, 1); else director.spare(f.id)
    }
  }

  private vault(r: Vault & { drives?: Drive[] }) {
    this.batches = r.quarantine
    this.quarantineIncomplete = r.quarantineIncomplete
    if (r.drives) this.drives = r.drives
  }
  async restore(b: Batch) {
    if (!b.revision || this.preview || !this.visible || this.section !== 'hawking') return
    const r = await this.run('quarantine', () => ask<Vault & { returned: number; renamed: number; firstRename: string | null; failed: Skip[] }>('restore', { id: b.id, revision: b.revision }))
    if (!r) return
    this.vault(r)
    const renamed = r.firstRename ? ` Новый путь: ${trail(r.firstRename, 80)}${r.renamed > 1 ? ` и ещё ${r.renamed - 1}` : ''}.` : ''
    if (r.failed.length) this.say(`Возвращено: ${r.returned}.${renamed} ${r.failed.map(f => f.reason).slice(0, 2).join('. ')}`, true)
    else { sound.back(); this.say(`«${b.title}» снова на месте.${renamed}`) }
  }
  async purge(b: Batch) {
    if (!b.revision || b.pending || this.quarantineIncomplete || this.preview || !this.visible || this.quasar.game || this.section !== 'hawking') return false
    const r = await this.run('quarantine', () => ask<Vault & { files: number; skippedCount: number; skipped: Skip[] }>('purge', { id: b.id, revision: b.revision }))
    if (!r) return false
    this.vault(r)
    if (r.skippedCount) {
      this.say(`Удалено: ${files(r.files)}. Пропущено: ${r.skippedCount}. ${r.skipped[0]?.reason ?? ''}`, true)
      return false
    }
    sound.gulp(0.7)
    this.say(`Из карантина удалено: ${files(r.files)}.`)
    return !r.quarantineIncomplete
  }

  // Квазар

  private shine(q: Quasar) {
    const was = this.quasar.mood
    if (q.game) this.cancelReview()
    this.quasar = q
    if (was !== q.mood && (q.mood === 'on' || q.mood === 'off') && this.visible && this.ready) void this.inspect()
    if (was !== q.mood && q.mood === 'on') sound.ignite()
    if (was === 'on' && q.mood !== 'on') sound.quench()
  }
  private async switchMode(command: 'ignite' | 'extinguish') {
    const before = this.quasar
    const q = await this.attempt(() => ask<Quasar>(command))
    // Агент присылает итог и отдельным событием. С тех пор могла смениться игра.
    const pending = command === 'ignite' ? 'igniting' : 'extinguishing'
    if (q && (this.quasar === before || (this.quasar.mood === pending && this.quasar.game?.id === before.game?.id))) this.shine(q)
  }
  ignite() { return this.switchMode('ignite') }
  extinguish() { return this.switchMode('extinguish') }

  // Ответ на предыдущую команду может прийти уже после перехода в режим просмотра.
  private acceptSettings(s: Settings) {
    if (this.settingsError) return false
    this.settings = s
    sound.on = s.sound
    return true
  }
  // Движок принимает команды на разных потоках. Применяем их по очереди, каждый раз к подтверждённым настройкам.
  private writes = Promise.resolve()
  private save(edit: () => Promise<Settings | undefined>) {
    this.saving++
    const saved = this.writes.then(async () => {
      if (this.preview) return false
      const s = await this.attempt(edit)
      return !!s && this.acceptSettings(s)
    }).finally(() => { this.saving-- })
    this.writes = saved.then(() => {})
    return saved
  }
  change(part: Partial<Omit<Settings, 'quasar'>> & { quasar?: Partial<QuasarSettings> }) {
    return this.save(() => ask<Settings>('settings', part))
  }
  flip(list: 'off' | 'auto', id: string) {
    // Учитываем состояние переключателя, которое человек видел при нажатии.
    const add = !this.settings.quasar[list].includes(id)
    return this.save(async () => {
      const now = this.settings.quasar[list]
      if (now.includes(id) === add) return
      if (list === 'off' && !add && (id === 'gpu-power' || id === 'gpu-clocks') && !this.gpuPower)
        throw Error('Нет данных о лимитах видеокарты. Ступень осталась выключенной.')
      return ask<Settings>('settings', { quasar: { [list]: add ? [...now, id] : now.filter(x => x !== id) } })
    }).then(saved => { if (saved) sound.tap(list === 'off' ? !add : add) })
  }
  async setAutostart(onNow: boolean) {
    if (this.settingAutostart || this.preview || this.autostart === onNow) return
    this.settingAutostart = true
    try {
      const r = await this.attempt(() => ask<boolean>('autostart', { on: onNow }))
      if (r !== undefined) { this.autostart = r; sound.tap(r) }
    } finally { this.settingAutostart = false }
  }
  async lookAround() { this.programs = await this.attempt(() => ask<Program[]>('background')) ?? this.programs }
  tune() {
    if (this.preview || this.job || this.saving || this.quasar.mood !== 'off' || this.quasar.game) return
    this.tuneSteps = []
    this.tuned = null
    return this.run('tune', async () => {
      const r = await ask<{ result: TuneResult; settings: Settings }>('tune')
      // Пока карта проходила пробы, звук и запись могли измениться. Поставим в очередь
      // только две уже сохранённые калибровкой частоты, без повторной записи на диск.
      const { coreOffset, memoryOffset } = r.settings.quasar
      const confirmed = await this.save(async () => ({
        ...this.settings, quasar: { ...this.settings.quasar, coreOffset, memoryOffset },
      }))
      if (confirmed) this.tuned = r.result
    })
  }

  // Железо

  private inspecting = false
  private inspectAgain = false
  async inspect() {
    // Объединяем частые смены режима. Запоздалый отчёт не должен заменить итог починки.
    if (this.inspecting) { this.inspectAgain = true; return }
    this.inspecting = true
    try {
      do {
        this.inspectAgain = false
        const before = this.machine
        const m = await this.attempt(() => ask<Machine>('machine'))
        if (m && !this.inspectAgain && this.machine === before) this.machine = m
      } while (this.inspectAgain && this.visible)
    } finally { this.inspecting = false }
  }
  async repair(c: Check, undo = false) {
    const m = await this.attempt(() => ask<Machine>(undo ? 'unrepair' : 'repair', { id: c.id }))
    // Копия могла сохраниться ещё до отказа устройства. Перечитываем доступные действия.
    if (!m) { await this.inspect(); return }
    this.machine = m
    sound.tap(!undo)
    this.say(undo ? `${c.title}: вернул как было` : c.restart ? `${c.title}: сделано, подействует после перезагрузки` : `${c.title}: сделано`)
  }
  measure() {
    return this.run('bench', async () => { this.benchStep = { stage: 'Готовлюсь', fraction: 0 }; this.bench = await ask<Measurement[]>('bench') }).finally(() => { this.benchStep = null })
  }
  listen(seconds: number) { this.latency = null; return this.run('xray', async () => { this.latency = await ask<Latency>('xray', { seconds }) }) }

  // Чёрный ящик

  /** Записи, полученные во время запроса, новее его ответа. Время в «Играх» считаем по тому же списку. */
  private archive(list: Session[], received: Session[]) {
    const ids = new Set(received.map(s => s.id))
    this.sessions = [...received, ...list.filter(s => !ids.has(s.id))]
    const played = new Map<string, number>()
    for (const s of this.sessions) played.set(s.gameId, (played.get(s.gameId) ?? 0) + s.activeSeconds)
    this.games = this.games.map(g => ({ ...g, seconds: played.get(g.id) ?? 0 }))
  }

  session(id: string) { return this.attempt(() => ask<{ session: Session; verdict: Verdict; revision: string } | null>('session', { id })) }
  async forget(id: string, revision: string) {
    if (!revision || this.preview || !this.visible || this.section !== 'blackbox') return false
    const previous = new Set(this.sessions)
    const list = await this.attempt(() => ask<Session[]>('forget', { id, revision }))
    if (!list) return false
    this.archive(list, this.sessions.filter(s => !previous.has(s)))
    this.say('Запись удалена.')
    return true
  }

  reveal(path: string) { if (!this.preview) void this.attempt(() => ask('reveal', { path })) }
  open(what: 'features' | 'log' | 'home') { void this.attempt(() => ask('open', { what })) }
  window(action: 'minimize' | 'maximize' | 'fullscreen' | 'close') { void ask('window', { action }) }
}

export const app = new App()
