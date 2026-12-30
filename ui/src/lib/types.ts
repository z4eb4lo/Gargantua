// Форма ответов движка. Имена те же, что в Bridge.cs.

export type Section = 'horizon' | 'accretion' | 'quasar' | 'iron' | 'blackbox' | 'hawking'
export type Tier = 'falling' | 'orbit' | 'distant'
export type Method = 'delete' | 'quarantine' | 'squeeze' | 'advice'
export type Family = 'ghosts' | 'drafts' | 'builds' | 'twins' | 'wrappers' | 'caches' | 'traces' | 'squeeze' | 'giants'
export type Grade = 'good' | 'note' | 'warn' | 'bad'

export interface Drive { letter: string; total: number; free: number; files?: number }
export interface Target { path: string; isDir: boolean; bytes: number; twin: string | null }
export interface Finding {
  id: string; kind: string; family: Family; title: string; why: string; after: string; facts: string[]; tier: Tier; confidence: number
  bytes: number; gain: number; files: number; touched: string; method: Method; selected: boolean; bytesAfter: number | null; anchor: string
  recipe: string | null; targetCount: number; targets: Target[]
}
export interface Scan { at: string; seconds: number; files: number; folders: number; selected: number; everything: number; drives: Drive[]; findings: Finding[] }
export interface ScanStep { fraction: number; stage: string; files: number; drives: Record<string, number>; found: Finding | null }

export interface DevourStep { findingId: string; stage: string; path: string | null; bytes: number; files: number; done: boolean }
export interface Skip { path: string; reason: string }
export interface Outcome { findingId: string; title: string; method: Method; bytes: number; files: number; skippedCount: number; skipped: Skip[]; quarantineId: string | null }
export interface Meal { at: string; seconds: number; freed: number; held: number; eaten: number; outcomes: Outcome[]; drives: { letter: string; before: number; after: number; total: number }[] }
export interface Batch { id: string; revision: string; kind: string; title: string; at: string; pending: boolean; partial: boolean; bytes: number; files: number; items: string[]; count: number }
export interface Vault { quarantine: Batch[]; quarantineIncomplete: boolean }

export interface StageInfo { id: string; title: string; about: string }
export interface StageReport { id: string; title: string; status: 'applied' | 'skipped' | 'failed' | 'reverted'; detail: string }
export interface Quasar { mood: 'off' | 'igniting' | 'on' | 'extinguishing'; byHand: boolean; since: string | null; game: { id: string; name: string } | null; report: StageReport[]; stages: StageInfo[] }
export interface QuasarSettings { off: string[]; auto: string[]; gpuWatts: number; coreOffset: number; memoryOffset: number; record: boolean }
export interface Settings { quasar: QuasarSettings; ignored: string[]; sound: boolean; reducedMotion: boolean }
export interface Game { id: string; name: string; source: string; seconds: number }
export interface Program { name: string; count: number; bytes: number; cpu: number }

/** Загрузка везде в процентах, частоты в мегагерцах. */
export interface Pulse {
  screen: Machine['screen']
  cpu: { load: number | null; peak: number | null; mhz: number; threads: number[] }
  gpu: { temperature: number; watts: number; coreMhz: number; memoryMhz: number; load: number | null; memoryLoad: number | null; vramUsed: number; vramTotal: number; pState: number | null; fan: number | null; brakes: string | number } | null
  memory: { total: number; available: number; standby: number | null }
  live: { fps: number; worst: number; seconds: number } | null
}

export interface Check { id: string; part: string; title: string; grade: Grade; value: string; why: string; fix: string | null; warning: string | null; restart: boolean; canUndo: boolean; goto: string | null }
export interface Disk { number: number; model: string; kind: 'hdd' | 'sata' | 'nvme'; size: number; letters: string; health: { temperature: number | null; powerOnHours: number | null; lifeLeft: number | null; writtenBytes: number | null; bad: number | null } | null }
export interface MemoryModule { slot: string; maker: string; part: string; bytes: number; ratedMts: number; actualMts: number }
export interface Machine {
  cpuName: string; cores: number; threads: number
  firmware: { biosVersion: string; biosDate: string; boardMaker: string; board: string; memory: MemoryModule[] }
  gpu: { name: string; driver: string; bios: string; pcieGen: number; pcieWidth: number; pcieMaxGen: number; pcieMaxWidth: number; bar1: number; vram: number; maxCoreMhz: number; maxMemoryMhz: number } | null
  gpuPower: { minWatts: number; maxWatts: number; defaultWatts: number; currentWatts: number } | null
  screen: { width: number; height: number; hz: number; remote: boolean }; bestHz: number; disks: Disk[]; gameDrive: string | null; checks: Check[]
}

export interface Measurement {
  at: string; quasar: boolean
  memory: { l1: number; l2: number; l3: number; ram: number; bandwidth: number }
  cpu: { single: number; multi: number; mhz: number; dip: number }
  disks: { letter: string; sequential: number; random: number }[]
}
export interface Latency { seconds: number; calls: number; worst: number; drivers: { name: string; calls: number; micros: number; worst: number }[] }
export interface TuneStep {
  phase: 'baseline' | 'core' | 'memory' | 'proof' | 'done'; core: number; memory: number; ok: boolean | null; note: string; fraction: number
  trial: { errors: number; compute: number; bandwidth: number; temperature: number; watts: number; mhz: number } | null
}
export interface TuneResult { core: number; memory: number; computeGain: number; bandwidthGain: number; resets: number; steps: TuneStep[]; seconds: number }

export interface FrameSummary { frames: number; fps: number; low1: number; low01: number; worst: number; stutters: number }
/** Видеопамять и ОЗУ в записях полётов хранятся в мегабайтах. */
export interface Sample {
  t: number; fps: number; worst: number; gpuLoad: number | null; gpuWatts: number; gpuTemp: number; gpuMhz: number; vram: number | null; brakes: string | number
  cpuLoad: number | null; cpuPeak: number | null; cpuMhz: number; freeRam: number | null; front: boolean; quasar: boolean | null
}
export interface Session {
  id: string; gameId: string; gameName: string; started: string; seconds: number; quasar: boolean; gpuLimit: number; vramTotal: number; refreshHz: number; fpsCap: number
  activeSeconds: number; mixed: boolean; summary: FrameSummary; samples: Sample[]
}
export interface Verdict { bottleneck: 'unknown' | 'gpu' | 'cpu' | 'cap' | 'mixed'; headline: string; detail: string; notes: { kind: string; text: string }[] }

export interface Hello extends Vault {
  version: string; preview: boolean; canExtinguish: boolean; settings: Settings; settingsError: string | null; autostart: boolean; quasar: Quasar; scan: Scan | null; lastMeal: Meal | null; sessions: Session[]; games: Game[]; bench: Measurement[]; drives: Drive[]
}
