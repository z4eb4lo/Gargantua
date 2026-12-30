import * as T from 'three'
import holeFrag from './glsl/hole.frag?raw'
import taaFrag from './glsl/taa.frag?raw'
import downFrag from './glsl/down.frag?raw'
import upFrag from './glsl/up.frag?raw'
import finalFrag from './glsl/final.frag?raw'
import { buffer, heatmap, paintSky, paintStreaks, Pass } from './passes'
import { Rig, Spring, type Pose } from './rig'

/** Слой поверх дыры: обломки, железо, комета. Стадия сама зовёт его в нужный момент. */
export interface Layer {
  /** До накопления, в пониженном разрешении, вместе с дырой. */
  deep?(frame: Frame, target: T.WebGLRenderTarget): void
  /** После накопления, в полном разрешении. Возвращает false, если рисовать нечего. */
  crisp?(frame: Frame, target: T.WebGLRenderTarget): void
  readonly crispActive?: boolean
  step?(frame: Frame): void
}

export interface Frame {
  readonly gl: T.WebGLRenderer
  readonly camera: T.PerspectiveCamera
  readonly rig: Rig
  readonly time: number
  readonly dt: number
  readonly width: number
  readonly height: number
  /** Кадр одной лишь дыры: в альфе видно, сколько света проходит сзади. */
  readonly hole: T.Texture
  /** Готовая сцена этого кадра до слоёв в полном разрешении: её можно преломлять. */
  scene: T.Texture
  readonly heat: number
  readonly calm: boolean
}

/** Чёрный круг на экране. free: середина той его части, которую не закрывает газ спереди, в долях радиуса вверх от центра. */
export interface Shadow { x: number; y: number; r: number; free: number }

const LEVELS = 6
const JITTER = Array.from({ length: 16 }, (_, i) => [halton(i + 1, 2) - 0.5, halton(i + 1, 3) - 0.5])

function halton(i: number, base: number) {
  let f = 1, r = 0
  for (; i > 0; i = Math.floor(i / base)) { f /= base; r += f * (i % base) }
  return r
}

export class Stage {
  readonly rig: Rig
  readonly layers: Layer[] = []
  readonly heat = new Spring(0, 0, 1.6)
  readonly feed = new Spring(0, 0, 2.4)
  readonly jets = new Spring(0, 0, 1.7)
  readonly dim = new Spring(1, 1, 4)
  readonly glow = new Spring(1, 1, 2.2)
  readonly stars = new Spring(1, 1, 2.2)
  readonly reach = new Spring(11.5, 11.5, 1.8)
  readonly flash = new Spring(0, 0, 4.6)
  readonly flashTint = new T.Color(1, 0.8, 0.6)
  readonly spots = Array.from({ length: 6 }, () => new T.Vector4(0, 0, 0, 1))
  calm = false
  focused = true
  /** Вызывается после каждого кадра: интерфейс двигает подписи вслед за сценой. */
  onframe: (frame: Frame, shadow: Shadow) => void = () => {}
  onfailure?: () => void

  private readonly gl: T.WebGLRenderer
  /** Слоям с собственной геометрией: загрузить текстуры и собрать шейдеры заранее. */
  get renderer() { return this.gl }
  private readonly camera = new T.PerspectiveCamera(35, 1, 0.1, 400)
  private readonly hole: Pass
  private readonly taa: Pass
  private readonly down: Pass
  private readonly up: Pass
  private readonly final: Pass
  private readonly copy: Pass
  private raw!: T.WebGLRenderTarget
  private deep!: T.WebGLRenderTarget
  private history!: [T.WebGLRenderTarget, T.WebGLRenderTarget]
  private crisp!: T.WebGLRenderTarget
  private mips: T.WebGLRenderTarget[] = []
  private ups: T.WebGLRenderTarget[] = []
  private width = 0
  private height = 0
  private scale = 0.7
  private frame = 0
  private time = 40
  private last = 0
  private skip = 0
  private beat = 1000 / 60
  private fresh = true
  private track = new T.Vector4(0.5, 0.5, 0.5, 0.5)
  private sizeWas = 1
  private rollWas = 0
  private stir = 0
  private running = false
  private readonly meter: GpuMeter
  readonly shadow: Shadow = { x: 0, y: 0, r: 0, free: 0 }

  constructor(readonly canvas: HTMLCanvasElement, start: Pose) {
    const context = canvas.getContext('webgl2', { antialias: false, alpha: false, depth: false, stencil: false, powerPreference: 'high-performance' })
    if (!context) throw Error('WebGL 2 недоступен')
    this.gl = new T.WebGLRenderer({ canvas, context, depth: false })
    this.gl.autoClear = false
    this.gl.outputColorSpace = T.LinearSRGBColorSpace
    this.gl.toneMapping = T.NoToneMapping
    this.rig = new Rig(start)
    this.meter = new GpuMeter(this.gl.getContext() as WebGL2RenderingContext)

    const v = <V>(value: V) => ({ value })
    this.hole = new Pass(holeFrag, {
      uSize: v(new T.Vector2()), uJitter: v(new T.Vector2()), uCam: v(this.rig.eye), uBasis: v(this.rig.basis), uLens: v(new T.Vector2()), uShift: v(new T.Vector2()),
      uTime: v(0), uDither: v(0), uStreaks: v(paintStreaks(this.gl)), uHeatmap: v(heatmap()), uSky: v(paintSky(this.gl)), uHeat: v(0), uGlow: v(1), uFeed: v(0), uJets: v(0), uStars: v(1), uReach: v(11.5), uSpots: v(this.spots),
    })
    this.taa = new Pass(taaFrag, { uNow: v(null), uPast: v(null), uLow: v(new T.Vector2()), uFull: v(new T.Vector2()), uJitter: v(new T.Vector2()), uBlend: v(1), uTrack: v(this.track), uTurn: v(new T.Vector2(1, 0)) })
    this.down = new Pass(downFrag, { uSource: v(null), uTexel: v(new T.Vector2()), uFirst: v(0) })
    this.up = new Pass(upFrag, { uSource: v(null), uBase: v(null), uTexel: v(new T.Vector2()), uSpread: v(0.6) })
    this.final = new Pass(finalFrag, { uHdr: v(null), uBloom: v(null), uSize: v(new T.Vector2()), uSeed: v(0), uExposure: v(1), uDim: v(1), uFlash: v(0), uFlashTint: v(this.flashTint) })
    this.copy = new Pass('in vec2 vUv; out vec4 frag; uniform sampler2D uSource; void main() { frag = vec4(textureLod(uSource, vUv, 0.0).rgb, 1.0); }', { uSource: v(null) })
    this.resize()
  }

  /** Шейдеры собираются в фоне, страница при этом живая. */
  async prepare() { await Promise.all([this.hole, this.taa, this.down, this.up, this.final, this.copy].map(p => p.compile(this.gl))) }

  resize() {
    const ratio = Math.min(devicePixelRatio, 2)
    const w = Math.max(2, Math.round(this.canvas.clientWidth * ratio)), h = Math.max(2, Math.round(this.canvas.clientHeight * ratio))
    if (w === this.width && h === this.height) return
    ;[this.width, this.height] = [w, h]
    this.gl.setPixelRatio(1)
    this.gl.setSize(w, h, false)
    for (const t of [...(this.history ?? []), this.crisp, ...this.mips, ...this.ups]) t?.dispose()
    this.history = [buffer(w, h), buffer(w, h)]
    this.crisp = buffer(w, h, { depthBuffer: true })
    this.mips = []; this.ups = []
    for (let i = 1; i <= LEVELS; i++) {
      const [a, b] = [Math.max(2, w >> i), Math.max(2, h >> i)]
      this.mips.push(buffer(a, b))
      if (i < LEVELS) this.ups.push(buffer(a, b))
    }
    this.rescale()
    this.fresh = true
  }

  private rescale() {
    const w = Math.max(2, Math.round(this.width * this.scale)), h = Math.max(2, Math.round(this.height * this.scale))
    if (this.raw?.width === w && this.raw.height === h) return
    this.raw?.dispose(); this.deep?.dispose()
    this.raw = buffer(w, h, { minFilter: T.NearestFilter, magFilter: T.NearestFilter })
    this.deep = buffer(w, h, { minFilter: T.NearestFilter, magFilter: T.NearestFilter, depthBuffer: true })
  }

  start() {
    if (this.running) return
    this.running = true
    this.last = 0
    this.gl.setAnimationLoop(t => {
      try { this.tick(t) }
      catch (error) {
        this.stop()
        if (!this.onfailure) throw error
        this.onfailure()
      }
    })
  }
  stop() { this.running = false; this.gl.setAnimationLoop(null) }
  get animating() { return this.running && !this.calm && !document.hidden }
  /** Что-то происходит: какое-то время рисуем на полной частоте. */
  wake(seconds = 2.5) { this.stir = Math.max(this.stir, seconds) }

  /** Экран 260 Гц незачем кормить 260 кадрами, когда ничего не движется: считаем каждый второй, четвёртый, восьмой. */
  private stride() {
    const target = !this.focused ? 24 : this.calm ? 30 : this.stir > 0 || this.rig.motion > 0.02 ? 130 : 65
    return Math.max(1, Math.round(1000 / this.beat / target))
  }

  private tick(now: number) {
    const gap = now - this.last
    if (this.last && gap > 0.5 && gap < 40 && this.skip === 0) this.beat += (Math.min(gap, 34) - this.beat) * 0.02
    if (this.last && ++this.skip < this.stride()) { this.beatOnly(now); return }
    const dt = this.lastDraw ? Math.min((now - this.lastDraw) / 1000, 0.05) : 0.016
    this.skip = 0
    this.lastDraw = now
    this.beatOnly(now)
    this.stir = Math.max(0, this.stir - dt)
    this.meter.begin()
    try { this.draw(dt) } finally { this.meter.end() }
    this.govern()
  }

  private lastDraw = 0
  private beatOnly(now: number) {
    const gap = now - this.last
    if (this.last && gap > 0.5 && gap < 40) this.beat += (gap - this.beat) * 0.02
    this.last = now
  }

  /** Держим кадр в бюджете: чуть меньше точек на луч лучше, чем рывок. */
  private govern() {
    const ms = this.meter.ms
    if (ms <= 0 || this.frame % 45 !== 0) return
    const budget = Math.min(6.5, this.beat * this.stride() * 0.62)
    const want = T.MathUtils.clamp(this.scale * Math.sqrt(budget / ms), 0.5, 1)
    const next = Math.round((want > this.scale ? Math.min(want, this.scale + 0.1) : want) * 20) / 20
    if (next < this.scale || next > this.scale + 0.09) { this.scale = next; this.rescale() }
  }

  get stats() { return { ms: this.meter.ms, scale: this.scale, beat: this.beat, stride: this.stride(), size: [this.width, this.height] } }

  private draw(dt: number) {
    const { gl, rig } = this
    this.frame++
    if (!this.calm) this.time += dt
    for (const s of [this.heat, this.feed, this.jets, this.dim, this.glow, this.stars, this.reach, this.flash]) s.step(dt)
    rig.step(dt, this.calm)

    const now = rig.now, tan = Math.tan(T.MathUtils.degToRad(now.fov) / 2), aspect = this.width / this.height
    const jitter = JITTER[this.frame % JITTER.length]
    const cam = this.camera
    cam.fov = now.fov; cam.aspect = aspect
    cam.updateProjectionMatrix()
    cam.projectionMatrix.elements[8] -= now.x
    cam.projectionMatrix.elements[9] -= now.y
    cam.projectionMatrixInverse.copy(cam.projectionMatrix).invert()
    cam.position.copy(rig.eye)
    cam.matrixWorld.makeBasis(rig.right, rig.up, rig.forward.clone().negate()).setPosition(rig.eye)
    cam.matrixWorldInverse.copy(cam.matrixWorld).invert()
    cam.matrixAutoUpdate = cam.matrixWorldAutoUpdate = false

    // Тень дыры на экране: туда интерфейс кладёт текст.
    const d = rig.eye.length(), sin = Math.min(0.98, 2.598 * Math.sqrt(1 - 1 / d) / d)
    const pxPerTan = this.height / 2 / tan, css = 1 / Math.min(devicePixelRatio, 2)
    this.shadow.x = (now.x * 0.5 + 0.5) * this.width * css
    this.shadow.y = (0.5 - now.y * 0.5) * this.height * css
    this.shadow.r = (sin / Math.sqrt(1 - sin * sin)) * pxPerTan * css
    this.shadow.free = 0.5 * (1 - Math.min(1, (2.95 * Math.abs(rig.eye.y / d)) / 2.6))

    const frame: Frame = { gl, camera: cam, rig, time: this.time, dt, width: this.width, height: this.height, hole: this.raw.texture, scene: this.raw.texture, heat: this.heat.x, calm: this.calm }
    for (const l of this.layers) l.step?.(frame)

    const u = this.hole.uniforms
    u.uSize.value.set(this.raw.width, this.raw.height)
    u.uJitter.value.set(jitter[0], jitter[1])
    u.uLens.value.set(tan * aspect, tan)
    u.uShift.value.set(now.x, now.y)
    u.uTime.value = this.time
    u.uDither.value = this.frame % 64
    u.uHeat.value = this.heat.x
    u.uFeed.value = this.feed.x
    u.uJets.value = this.jets.x
    u.uGlow.value = this.glow.x
    u.uStars.value = this.stars.x
    u.uReach.value = this.reach.x
    this.hole.draw(gl, this.raw)

    // Обломки рисуются тем же сдвинутым кадром, чтобы накопление сгладило и их.
    this.copy.uniforms.uSource.value = this.raw.texture
    this.copy.draw(gl, this.deep)
    gl.clearDepth()
    const m = cam.projectionMatrix.elements, [jx, jy] = [2 * jitter[0] / this.raw.width, 2 * jitter[1] / this.raw.height]
    m[8] += jx; m[9] += jy
    for (const l of this.layers) l.deep?.(frame, this.deep)
    m[8] -= jx; m[9] -= jy

    const [past, next] = this.history
    const size = this.shadow.r, cx = now.x * 0.5 + 0.5, cy = now.y * 0.5 + 0.5
    const t = this.taa.uniforms
    this.track.set(cx, cy, this.track.x, this.track.y)
    t.uNow.value = this.deep.texture; t.uPast.value = past.texture
    t.uLow.value.set(this.raw.width, this.raw.height); t.uFull.value.set(this.width, this.height); t.uJitter.value.set(jitter[0], jitter[1])
    t.uTurn.value.set(this.sizeWas / size, now.roll - this.rollWas)
    t.uBlend.value = this.fresh ? 1 : Math.min(0.5, (0.085 + 0.20 * rig.motion) * Math.max(1, dt * 130))
    this.taa.draw(gl, next)
    this.history = [next, past]
    this.sizeWas = size; this.rollWas = now.roll; this.fresh = false

    let hdr = next
    frame.scene = next.texture
    if (this.layers.some(l => l.crispActive)) {
      this.copy.uniforms.uSource.value = next.texture
      this.copy.draw(gl, this.crisp)
      gl.clearDepth()
      for (const l of this.layers) if (l.crispActive) l.crisp?.(frame, this.crisp)
      hdr = this.crisp
    }

    let source: T.WebGLRenderTarget = hdr
    this.mips.forEach((mip, i) => {
      const x = this.down.uniforms
      x.uSource.value = source.texture; x.uTexel.value.set(1 / source.width, 1 / source.height); x.uFirst.value = i === 0 ? 1 : 0
      this.down.draw(gl, mip)
      source = mip
    })
    for (let i = this.ups.length - 1; i >= 0; i--) {
      const x = this.up.uniforms
      x.uSource.value = source.texture; x.uBase.value = this.mips[i].texture; x.uTexel.value.set(1 / source.width, 1 / source.height)
      this.up.draw(gl, this.ups[i])
      source = this.ups[i]
    }

    const f = this.final.uniforms
    f.uHdr.value = hdr.texture; f.uBloom.value = source.texture; f.uSize.value.set(this.width, this.height); f.uSeed.value = this.frame % 1024
    f.uDim.value = this.dim.x; f.uFlash.value = Math.max(0, this.flash.x)
    this.final.draw(gl, null)
    this.onframe(frame, this.shadow)
  }
}

/** Настоящее время видеокарты на кадр, а не время процессора. */
class GpuMeter {
  ms = 0
  private readonly ext: { TIME_ELAPSED_EXT: number; GPU_DISJOINT_EXT: number } | null
  private readonly pending: WebGLQuery[] = []
  private active: WebGLQuery | null = null
  constructor(private readonly gl: WebGL2RenderingContext) { this.ext = gl.getExtension('EXT_disjoint_timer_query_webgl2') }

  begin() {
    if (!this.ext || this.pending.length > 4) return
    this.active = this.gl.createQuery()
    if (this.active) this.gl.beginQuery(this.ext.TIME_ELAPSED_EXT, this.active)
  }

  end() {
    const { gl, ext } = this
    if (!ext) return
    if (this.active) { gl.endQuery(ext.TIME_ELAPSED_EXT); this.pending.push(this.active); this.active = null }
    while (this.pending.length && gl.getQueryParameter(this.pending[0], gl.QUERY_RESULT_AVAILABLE)) {
      const q = this.pending.shift()!
      if (!gl.getParameter(ext.GPU_DISJOINT_EXT)) {
        const ms = gl.getQueryParameter(q, gl.QUERY_RESULT) / 1e6
        this.ms = this.ms ? this.ms + (ms - this.ms) * 0.08 : ms
      }
      gl.deleteQuery(q)
    }
  }
}
