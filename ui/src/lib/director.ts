import { Bodies, type BodySpec, type Look, type Spot } from '../scene/bodies'
import { Comet, type Rank } from '../scene/comet'
import type { Pose } from '../scene/rig'
import { Stage, type Shadow } from '../scene/stage'
import { Twin, type PartId } from '../scene/twin'
import { sound } from './sound'
import type { Finding, Section } from './types'

/** Что сцена должна показывать. Интерфейс описывает состояние, режиссёр сам решает, как до него долететь. */
export interface Scene {
  section: Section
  scanning: boolean
  devouring: boolean
  flying: boolean
  scanned: boolean
  burning: boolean
}

interface View { pose: Pose; reach: number; bodies: 0 | 1; dust: number; stars: number; glow: number; dim: number; escape: 0 | 1 }

const lookOf = (f: Finding): Look => f.family === 'giants' ? 'giant' : f.family === 'squeeze' ? 'ice' : 'rock'
export const bodyOf = (f: Finding, selected: boolean): BodySpec => ({ id: f.id, bytes: f.gain, confidence: f.confidence, look: lookOf(f), pair: f.family === 'twins', selected })

/** Ширина правой колонки. Та же формула в app.css, --panel. */
export const panelWidth = () => Math.min(720, Math.max(500, innerWidth * 0.37))

class Director {
  stage: Stage | null = null
  bodies: Bodies | null = null
  twin: Twin | null = null
  private cometLayer: Comet | null = null
  private scene: Scene | null = null
  private readonly frames = new Set<(shadow: Shadow, spots: Spot[]) => void>()
  private held = 0
  private later = 0

  async open(canvas: HTMLCanvasElement, first: Scene, fallback: () => void) {
    this.scene = first
    const stage = this.stage = new Stage(canvas, this.view(first).pose)
    stage.onfailure = fallback
    const bodies = this.bodies = new Bodies(stage), twin = this.twin = new Twin(stage), comet = this.cometLayer = new Comet(stage)
    stage.layers.push(bodies, twin, comet)
    bodies.onsplash = b => sound.gulp(Math.min(1, Math.cbrt(b.bytes / 1024 ** 3) / 3))
    stage.onframe = (_, shadow) => { for (const f of this.frames) f(shadow, bodies.spots) }
    // Первый кадр из темноты: дыра проявляется, а не выскакивает.
    stage.dim.x = 0
    await stage.prepare()
    if (this.stage !== stage) return
    this.show(first, true)
    stage.wake(4)
    // Текстуры компьютера загрузятся только по запросу раздела «Железо».
    this.later = window.setTimeout(() => {
      if (stage.animating) void comet.compile(stage.renderer).catch(() => { this.cometLayer = null })
    }, 3500)
  }

  playback(visible: boolean, calm: boolean) {
    if (!this.stage) return
    this.stage.calm = calm
    if (!visible || calm) this.cometLayer?.finish()
    if (visible) this.stage.start(); else this.stage.stop()
  }

  close() {
    clearTimeout(this.later)
    this.playback(false, false)
    const stage = this.stage
    this.stage = this.bodies = this.twin = this.cometLayer = null
    stage?.renderer.dispose()
  }

  onframe(fn: (shadow: Shadow, spots: Spot[]) => void) { this.frames.add(fn); return () => { this.frames.delete(fn) } }

  private view(s: Scene): View {
    const w = innerWidth, h = innerHeight, panel = panelWidth(), free = (w - panel) / h, x = -panel / w
    const base: View = { pose: { dist: 21, az: 0.6, el: 0.2, roll: -0.12, fov: 35, x: 0, y: 0.05 }, reach: 11.5, bodies: 0, dust: 1, stars: 1, glow: 1, dim: 1, escape: 0 }
    // Орбиты должны помещаться в свободную часть кадра.
    const orbits = (room: number) => Math.max(46, 60 / Math.min(room, 1.3))
    switch (s.section) {
      case 'horizon': return { ...base, pose: { ...base.pose, dist: Math.max(20, 24 / Math.min(1.2, Math.max(0.8, w / h / 1.45))) } }
      case 'accretion': {
        const wide = s.scanning || s.flying || !s.scanned
        return { ...base, reach: 8.6, bodies: 1, pose: wide ? { dist: s.flying ? 40 : 50, az: 0.3, el: s.flying ? 0.42 : 0.5, roll: -0.05, fov: 36, x: 0, y: 0 } : { dist: orbits(free), az: 0.3, el: 0.56, roll: -0.05, fov: 36, x, y: 0 } }
      }
      case 'quasar': return { ...base, pose: { dist: 27, az: 0.9, el: 0.09, roll: 0.16, fov: 38, x, y: 0.02 } }
      case 'iron': return { ...base, pose: { dist: 76, az: 2.0, el: 0.16, roll: -0.2, fov: 34, x: x - 0.34, y: 0.62 }, dust: 0.6, glow: 0.9 }
      case 'blackbox': return { ...base, pose: { dist: 47, az: 1.4, el: 0.045, roll: 0, fov: 34, x: 0, y: 0.55 }, dust: 0.5 }
      case 'hawking': return { ...base, pose: { dist: 62, az: 2.6, el: 0.3, roll: 0.1, fov: 34, x, y: 0.02 }, reach: 5.2, escape: 1, glow: 0.55, stars: 0.8 }
    }
  }

  show(s: Scene, instantly = false) {
    this.scene = s
    const { stage, bodies } = this
    if (!stage || !bodies) return
    const v = this.view(s)
    if (s.section !== 'accretion') this.cometLayer?.finish()
    stage.rig.fly(v.pose, instantly || stage.calm)
    stage.reach.goal = v.reach
    stage.stars.goal = v.stars
    stage.glow.goal = v.glow
    stage.dim.goal = v.dim
    bodies.presence = v.bodies
    bodies.escape = v.escape
    bodies.dustGoal = v.dust
    this.twin?.show(s.section === 'iron')
    if (this.twin) this.twin.room = this.exhibit()
    stage.heat.goal = s.burning ? 1 : 0
    stage.jets.goal = s.burning ? 1 : 0
    stage.feed.goal = s.devouring ? 0.35 : s.scanning ? 0.18 : 0
    stage.wake(3)
  }
  /** Место под железо: левая часть окна между шапкой и нижней строкой, высоту которой сообщает раздел. */
  private exhibit() {
    const w = innerWidth, h = innerHeight, panel = panelWidth(), top = 76, bottom = this.dock + 48
    return { x: -panel / w, y: (bottom - top) / h, w: (w - panel - 40) / w, h: (h - top - bottom) / h }
  }
  private dock = 60
  clear(dock: number) { this.dock = dock; if (this.twin) this.twin.room = this.exhibit() }
  aim(part: PartId | null) { if (this.twin) this.twin.focus = part; this.stage?.wake(2.5) }
  point(part: PartId | null) { if (this.twin) this.twin.hovered = part; this.stage?.wake(0.8) }

  reframe() { this.stage?.resize(); if (this.scene) this.show(this.scene) }

  sync(list: Finding[], picked: { has(id: string): boolean }, quietly = false) { this.bodies?.sync(list.map(f => bodyOf(f, picked.has(f.id))), quietly) }
  hover(id: string | null) { if (this.bodies) this.bodies.hovered = id; this.stage?.wake(0.6) }
  pull(id: string, share: number) { this.bodies?.devour(id, share); this.stage?.wake(3) }
  spare(id: string) { this.bodies?.spare(id) }

  /** Курсор над дырой: кольцо чуть ярче. */
  warm(on: boolean) { if (this.stage && this.held === 0) { this.stage.glow.goal = on ? 1.35 : 1; this.stage.wake(1) } }

  /** Пока держат кнопку, выбранное подтягивается к краю. */
  tempt(ids: string[], share: number) {
    if (!this.stage || !this.bodies) return
    if (this.stage.calm) return
    if (share <= 0) for (const id of ids) this.bodies.spare(id)
    else for (const id of ids) this.bodies.devour(id, share * 0.42)
    this.stage.feed.goal = share > 0 ? 0.6 * share : this.scene?.devouring ? 0.35 : 0
    this.stage.wake(1)
  }
  /** Разгорается или гаснет вслед за удержанием. */
  charge(share: number) {
    if (!this.stage) return
    this.held = share
    const burning = this.scene?.burning ? 1 : 0
    this.stage.heat.goal = burning ? 1 - share * 0.9 : share * 0.75
    this.stage.feed.goal = share * 0.7
    this.stage.glow.goal = 1 + share * 0.5
    if (burning) this.stage.jets.goal = 1 - share
    this.stage.wake(1)
  }

  /** Ждём, пока всё, что падает, действительно упадёт. */
  settled() {
    return new Promise<void>(done => {
      const start = performance.now()
      const look = () => { if (!this.stage?.animating || this.scene?.section !== 'accretion' || !this.bodies?.falling || performance.now() - start > 6000) done(); else setTimeout(look, 120) }
      look()
    })
  }

  comet(rank: Rank, land: () => void) {
    const comet = this.cometLayer
    if (!comet || !this.stage?.animating) { land(); return }
    const timeout = setTimeout(() => comet.finish(), 5000)
    comet.launch(rank, () => { clearTimeout(timeout); land() })
  }
}

export const director = new Director()
