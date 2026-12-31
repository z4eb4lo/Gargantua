import * as T from 'three'
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js'
import { RectAreaLightUniformsLib } from 'three/addons/lights/RectAreaLightUniformsLib.js'
import file from '../assets/twin.glb?url'
import studioFrag from './glsl/studio.frag?raw'
import overFrag from './glsl/over.frag?raw'
import { buffer, Pass } from './passes'
import { Spring } from './rig'
import type { Frame, Layer, Stage } from './stage'

export type PartId = 'gpu' | 'cpu' | 'ram' | 'board' | 'disk-C' | 'disk-D' | 'disk-E' | 'screen'
/** Деталь на экране в css-точках: сюда интерфейс цепляет подпись. */
export interface Place { id: PartId; left: number; top: number; right: number; bottom: number; alpha: number }
/** Свободная от текста часть окна: середина в координатах -1..1 и доли ширины и высоты. */
export interface Room { x: number; y: number; w: number; h: number }

type Triple = [number, number, number]
interface Stand { at: Triple; turn: Triple; size: number }

/** Облако: где висит каждая деталь, пока ни одна не выбрана. Единица длины 100 мм, повороты в градусах (наклон, поворот, крен). */
const FRAME = { w: 6.9, h: 6.5 }
const CLOUD: Record<string, Stand> = {
  board: { at: [0.55, 0.63, -1.2], turn: [-10, -21, 5], size: 1.23 },
  cpu: { at: [-0.45, 1.88, 0.55], turn: [-14, 20, -12], size: 1.98 },
  'ram-1': { at: [1.9, 1.88, -0.1], turn: [12, -26, 9], size: 1.12 },
  'ram-2': { at: [1.95, 1.46, 0.08], turn: [12, -26, 9], size: 1.12 },
  'ram-3': { at: [2, 1.04, 0.26], turn: [12, -26, 9], size: 1.12 },
  'ram-4': { at: [2.05, 0.62, 0.44], turn: [12, -26, 9], size: 1.12 },
  gpu: { at: [-0.98, -0.44, 1.0], turn: [14, 28, -5], size: 1.28 },
  'disk-E': { at: [-2.38, 0.94, 0.6], turn: [-12, -23, 18], size: 1.78 },
  'disk-C': { at: [1.99, -0.93, 0.7], turn: [8, -26, 10], size: 1.1 },
  'disk-D': { at: [0.7, -2.04, 0.3], turn: [14, 24, -8], size: 1.11 },
  screen: { at: [-1.77, -2.27, -0.8], turn: [6, 26, 3], size: 0.335 },
}
/** Лучший ракурс для крупного плана. */
const HERO: Record<PartId, Triple> = {
  gpu: [14, 30, 0], cpu: [24, 26, 0], ram: [10, 24, 0], board: [-20, 26, 0], 'disk-C': [14, 26, 0], 'disk-D': [16, 26, 0], 'disk-E': [-12, -23, 0], screen: [4, 22, 0],
}

/** Видеокарта усредняет края в линейном свете, и у ярких кромок получается лесенка. Поэтому храним свет сжатым, а разжимаем уже после сглаживания, в over.frag. */
const PRESS = 'outgoingLight /= 1.0 + max(outgoingLight.r, max(outgoingLight.g, outgoingLight.b));\n#include <opaque_fragment>'

const rad = T.MathUtils.degToRad, TAU = Math.PI * 2
const WARM = new T.Color('#FFB877'), COOL = new T.Color('#6E8FC8')
const KEY = new T.Vector3(-0.78, 0.72, -0.30).normalize(), FILL = new T.Vector3(0.62, 0.22, 0.76).normalize()
const partOf = (node: string) => (node.startsWith('ram') ? 'ram' : node) as PartId

class Piece {
  readonly part: PartId
  readonly box: T.Box3
  readonly arrive = new Spring(0, 0, 3.4)
  readonly lit = new Spring(1, 1, 4)
  readonly near = new Spring(0, 0, 9)
  readonly springs: Spring[]
  delay = 0

  constructor(readonly node: T.Object3D, readonly order: number, readonly place: Stand) {
    this.part = partOf(node.name)
    node.position.set(0, 0, 0); node.rotation.set(0, 0, 0); node.scale.setScalar(1)
    node.updateMatrixWorld(true)
    this.box = new T.Box3().setFromObject(node, true)
    this.springs = [...place.at, ...place.turn.map(rad), place.size].map((x, i) => new Spring(x, x, i < 3 ? 3.6 : i < 6 ? 3.2 : 4))
  }
  aim(s: Stand) { [...s.at, ...s.turn.map(rad), s.size].forEach((x, i) => { this.springs[i].goal = x }) }
}

/** Железо этого ПК. Детали вылетают из дыры и собираются перед камерой, выбранная подплывает ближе, её можно вертеть. */
export class Twin implements Layer {
  readonly places: Place[] = []
  /** Насколько горячей показать кромку детали: 0 спокойно, 1 беда. */
  alarm: Partial<Record<PartId, number>> = {}
  /** Детали, которые действительно нашлись на этом ПК; остальные в облаке не висят. */
  present: ReadonlySet<string> | null = null
  hovered: PartId | null = null
  /** Обороты вентиляторов карты, 0..1. */
  fan = 0.3
  room: Room = { x: 0, y: 0, w: 1, h: 1 }
  private readonly space = { x: new Spring(0, 0, 4), y: new Spring(0, 0, 4), w: new Spring(1, 1, 4), h: new Spring(1, 1, 4) }

  private pieces: Piece[] = []
  private readonly scene = new T.Scene()
  private readonly group = new T.Group()
  private readonly camera = new T.PerspectiveCamera(28, 1, 1, 80)
  private readonly key = new T.DirectionalLight(WARM, 3.2)
  private readonly wash = new T.RectAreaLight(COOL, 3.4, 1, 1)
  private readonly glow = new T.RectAreaLight(WARM, 9, 1, 1)
  private readonly over: Pass
  private readonly looks = new Map<PartId, { lit: { value: number }; rim: { value: T.Color } }>()
  private readonly fans: T.Object3D[] = []
  private panel: T.MeshBasicMaterial | null = null
  private framePanel?: (aspect: number) => void
  private target: T.WebGLRenderTarget | null = null
  private loading: Promise<void> | null = null
  private wanted = false
  private chosen: PartId | null = null
  private readonly spin = { yaw: 0, pitch: 0, vy: 0, vp: 0, held: false, zoom: new Spring(1, 1, 6) }
  private readonly lean = [new Spring(0, 0, 3), new Spring(0, 0, 3)]
  private turn = 0

  constructor(private readonly stage: Stage) {
    this.over = new Pass(overFrag, { uSource: { value: null }, uScene: { value: null } })
    this.scene.add(this.group)
  }

  /** Загрузить один раз при первом открытии раздела. */
  load() { return this.loading ??= this.assemble() }

  private async assemble() {
    const gl = this.stage.renderer
    const { scene, key, glow, wash } = this
    gl.shadowMap.enabled = true
    gl.shadowMap.type = T.PCFShadowMap
    RectAreaLightUniformsLib.init()
    scene.environment = this.studio(gl)
    const fill = new T.DirectionalLight(COOL, 0.85)
    const r = 3.3
    fill.position.copy(FILL).multiplyScalar(r * 3)
    key.position.copy(KEY).multiplyScalar(r * 3)
    key.castShadow = true
    key.shadow.mapSize.set(2048, 2048)
    key.shadow.radius = 1.8
    key.shadow.bias = -0.0004
    key.shadow.normalBias = 0.012
    Object.assign(key.shadow.camera, { left: -r * 1.2, right: r * 1.2, top: r * 1.2, bottom: -r * 1.2, near: r, far: r * 5 })
    glow.position.set(-1.75, 1.35, 0.15).multiplyScalar(r); glow.lookAt(0, 0, 0); glow.width = r * 1.5; glow.height = r * 2.2
    wash.position.set(1.5, 0.35, 2.3).multiplyScalar(r); wash.lookAt(0, 0, 0); wash.width = r * 1.3; wash.height = r * 1.6
    scene.add(key, key.target, fill, glow, wash)

    const model = await new GLTFLoader().loadAsync(file)
    const textures = new Set<T.Texture>()
    ;[...model.scene.children].forEach((node, i) => {
      const place = CLOUD[node.name]
      if (!place) return
      const part = partOf(node.name)
      node.traverse(o => {
        if (/^gpu-fan-\d$/.test(o.name)) this.fans.push(o)
        const mesh = o as T.Mesh
        if (!mesh.isMesh) return
        mesh.castShadow = mesh.receiveShadow = true
        const look = mesh.material as T.MeshPhysicalMaterial
        if (look.name === 'screen-panel') { mesh.material = this.panel = this.monitor(mesh.geometry); return }
        this.tame(look, part)
        for (const x of Object.values(look)) if (x instanceof T.Texture) { x.anisotropy = 16; textures.add(x) }
      })
      this.pieces.push(new Piece(node, i, place))
      this.group.add(node)
    })
    for (const t of textures) { gl.initTexture(t); await new Promise(requestAnimationFrame) }
    // Всё уже на видеокарте: распакованные картинки в памяти страницы больше не нужны.
    for (const t of textures) (t.image as Partial<ImageBitmap>).close?.()
    await gl.compileAsync(scene, this.camera)
    this.arrange()
    this.show(this.wanted)
  }

  /** Небо для отражений: раскалённый диск слева сзади, холодный софтбокс справа, остальное почти черно. */
  private studio(gl: T.WebGLRenderer) {
    const world = new T.Scene(), ball = new T.SphereGeometry(10, 96, 64)
    const look = new T.ShaderMaterial({
      side: T.BackSide, depthWrite: false, uniforms: { uWarm: { value: WARM }, uCool: { value: COOL } }, fragmentShader: studioFrag,
      vertexShader: 'varying vec3 v; void main() { v = position; gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0); }',
    })
    world.add(new T.Mesh(ball, look))
    const maker = new T.PMREMGenerator(gl), map = maker.fromScene(world, 0, 0.1, 100, { size: 512 }).texture
    maker.dispose(); ball.dispose(); look.dispose()
    return map
  }

  private monitor(geometry: T.BufferGeometry) {
    // В «Железе» дыра в левом верхнем углу. Берём эту часть кадра в пропорциях физической матрицы.
    const uv = geometry.getAttribute('uv'), original = uv.clone()
    this.framePanel = aspect => {
      const h = Math.min(0.39, aspect * 9 / 16), w = h * 16 / 9 / aspect
      for (let i = 0; i < uv.count; i++) uv.setXY(i, original.getX(i) * w, 1 - h + original.getY(i) * h)
      uv.needsUpdate = true
    }
    const look = new T.MeshBasicMaterial({ toneMapped: false })
    look.onBeforeCompile = s => { s.fragmentShader = s.fragmentShader.replace('#include <opaque_fragment>', PRESS) }
    return look
  }

  /** Каждой детали свой свет и своя кромка: без этого невыбранное не погасить, а тревожное не подсветить. */
  private tame(look: T.MeshPhysicalMaterial, part: PartId) {
    let own = this.looks.get(part)
    if (!own) this.looks.set(part, own = { lit: { value: 1 }, rim: { value: new T.Color(0, 0, 0) } })
    const { lit, rim } = own
    look.onBeforeCompile = s => {
      s.uniforms.uLit = lit; s.uniforms.uRim = rim
      s.fragmentShader = s.fragmentShader.replace('#include <common>', '#include <common>\nuniform float uLit; uniform vec3 uRim;')
        .replace('#include <opaque_fragment>', 'outgoingLight = min(outgoingLight, vec3(14.0)) * uLit + uRim * pow(1.0 - saturate(dot(normal, normalize(vViewPosition))), 2.6);\n' + PRESS)
    }
    look.customProgramCacheKey = () => 'twin'
  }

  show(on: boolean) {
    this.wanted = on
    if (!on) this.hovered = null
    for (const p of this.pieces) if (p.arrive.goal !== +on) { p.arrive.goal = +on; p.delay = on ? 0.25 + p.order * 0.055 : 0; p.arrive.speed = on ? 3.4 : 6.5 }
  }

  get focus() { return this.chosen }
  set focus(part: PartId | null) {
    if (part === this.chosen) return
    this.chosen = part
    this.arrange()
    // Накрученное рукой отпускаем по короткой дуге.
    const s = this.spin
    s.yaw -= Math.round(s.yaw / TAU) * TAU
    s.vy = s.vp = 0
    s.zoom.goal = 1
    this.homing = 1
  }
  private homing = 0

  private arrange() {
    const { chosen } = this
    const mine = this.pieces.filter(p => p.part === chosen)
    for (const p of this.pieces) {
      const { at, turn, size } = p.place
      if (!chosen) { p.aim(p.place); p.lit.goal = 1; continue }
      if (p.part !== chosen) {
        // Остальные расступаются и уходят в темноту.
        const k = 2.1 / Math.max(0.6, Math.hypot(at[0], at[1]))
        p.aim({ at: [at[0] * (1 + k), at[1] * (1 + k), at[2] - 9], turn, size })
        p.lit.goal = 0
        continue
      }
      const hero = HERO[chosen], i = mine.indexOf(p) - (mine.length - 1) / 2
      const m = new T.Matrix4().makeRotationFromEuler(new T.Euler(rad(hero[0]), rad(hero[1]), rad(hero[2]), 'XYZ')), s = p.box.clone().applyMatrix4(m).getSize(new T.Vector3())
      const step = mine.length > 1 ? 1.12 : 0
      const fit = Math.min(FRAME.w * 0.94 / s.x, FRAME.h * 0.80 / (s.y + step * p.box.getSize(new T.Vector3()).y * (mine.length - 1)))
      p.aim({ at: [0, -i * step * fit * p.box.getSize(new T.Vector3()).y, -i * 0.25], turn: hero, size: fit })
      p.lit.goal = 1
    }
  }

  // Рука: те же движения, что у облёта дыры.
  look(x: number, y: number) { this.lean[0].goal = x; this.lean[1].goal = y }
  grab() { this.spin.held = true; this.spin.vy = this.spin.vp = 0; this.homing = 0 }
  drag(dx: number, dy: number, dt: number) {
    const s = this.spin, k = 0.0072, w = 0.4 / Math.max(dt, 0.004)
    s.yaw += dx * k; s.pitch = T.MathUtils.clamp(s.pitch + dy * k, -1.5, 1.5)
    s.vy = s.vy * 0.6 + dx * k * w; s.vp = s.vp * 0.6 + dy * k * w
  }
  release() { this.spin.held = false }
  zoom(by: number) { this.spin.zoom.goal = T.MathUtils.clamp(this.spin.zoom.goal / by, 0.7, 3.2) }

  get crispActive() { return this.pieces.some(p => p.arrive.goal > 0 || p.arrive.x > 0.004) }

  step(f: Frame) {
    if (!this.crispActive) { this.places.length = 0; return }
    const { spin: s, camera: cam, chosen, space } = this, { dt } = f
    const settled = f.calm || this.pieces.every(p => p.arrive.x < 0.01)
    for (const k of ['x', 'y', 'w', 'h'] as const) { space[k].goal = this.room[k]; if (settled) { space[k].x = this.room[k]; space[k].v = 0 } else space[k].step(dt) }
    const room = { x: space.x.x, y: space.y.x, w: space.w.x, h: space.h.x }
    if (f.calm) {
      s.vy = s.vp = s.zoom.v = 0
      s.zoom.x = s.zoom.goal
      if (this.homing && !s.held) s.yaw = s.pitch = 0
    }
    const zoom = s.zoom.step(dt)
    if (!s.held) {
      s.yaw += s.vy * dt; s.pitch = T.MathUtils.clamp(s.pitch + s.vp * dt, -1.5, 1.5)
      const drag = Math.exp(-2.6 * dt)
      s.vy *= drag; s.vp *= drag
      if (this.homing) { const back = Math.exp(-4 * dt); s.yaw *= back; s.pitch *= back }
    }
    const sway = f.calm ? 0 : 1, [lx, ly] = this.lean.map(l => l.step(dt) * sway), deep = chosen ? 1 : 0.35
    this.group.rotation.set(s.pitch + ly * 0.07 + Math.sin(f.time * 0.21) * 0.035 * sway * deep, s.yaw + lx * 0.11 + Math.sin(f.time * 0.27) * 0.14 * sway * deep, 0, 'XYZ')

    // Камера стоит, свободное место окна задаёт только расстояние и сдвиг кадра.
    const tan = Math.tan(rad(cam.fov) / 2), aspect = f.width / f.height
    const dist = Math.max(FRAME.h / (2 * tan * room.h), FRAME.w / (2 * tan * aspect * room.w))
    cam.aspect = aspect; cam.position.set(0, 0, dist); cam.near = Math.max(0.5, dist - 7); cam.far = dist + 60
    cam.updateProjectionMatrix()
    cam.projectionMatrix.elements[8] -= room.x; cam.projectionMatrix.elements[9] -= room.y
    cam.projectionMatrixInverse.copy(cam.projectionMatrix).invert()
    cam.updateMatrixWorld()

    // Гнездо, откуда всё вылетает: дыра на том же луче, но далеко позади.
    const deepZ = -26, reach = (dist - deepZ) * tan
    const nest = new T.Vector3((f.rig.now.x - room.x) * reach * aspect, (f.rig.now.y - room.y) * reach, deepZ)
    const q = this.group.quaternion.clone().invert()
    nest.applyQuaternion(q)

    this.turn += dt * TAU * (0.12 + this.fan * 1.5) * sway
    this.fans.forEach((fan, i) => { fan.rotation.z = -this.turn - i * 0.3 })

    const mine = new Map<PartId, Place>()
    const { width, height } = this.stage.canvas.getBoundingClientRect(), v = new T.Vector3()
    const shown = (p: Piece) => !this.present || this.present.has(p.part)
    for (const p of this.pieces) {
      const on = shown(p)
      if (f.calm) {
        p.delay = 0
        for (const q of [p.arrive, ...p.springs, p.lit]) { q.x = q.goal; q.v = 0 }
      } else if (p.delay > 0) p.delay -= dt
      else p.arrive.step(dt)
      const k = p.arrive.x, [x, y, z, a, b, c, size] = p.springs.map(q => q.step(dt)), w = p.order * 1.7
      p.near.goal = !chosen && this.hovered === p.part ? 1 : 0
      const n = p.near.step(dt)
      const bob = sway * (chosen === p.part ? 0.25 : 1), t = f.time
      p.node.position.set(x, y + Math.sin(t * 0.43 + w) * 0.035 * bob, z + n * 0.55 + Math.sin(t * 0.31 + w * 2) * 0.05 * bob).lerp(nest, 1 - k)
      const tumble = (1 - k) * (2.2 + (p.order % 3))
      p.node.rotation.set(a + Math.sin(t * 0.29 + w) * 0.022 * bob + tumble, b + Math.sin(t * 0.23 + w * 1.3) * 0.045 * bob + tumble * 0.8, c + Math.sin(t * 0.19 + w) * 0.012 * bob, 'XYZ')
      p.node.scale.setScalar(size * zoom * (0.04 + 0.96 * k) * (1 + n * 0.03))
      const lit = p.lit.step(dt) * T.MathUtils.smoothstep(k, 0.05, 0.8)
      p.node.visible = on && lit > 0.004
      const own = this.looks.get(p.part)
      if (own) {
        own.lit.value = lit
        const alarm = (this.alarm[p.part] ?? 0) * (0.55 + 0.45 * Math.sin(t * 2.1)) * lit
        own.rim.value.setRGB(1.0, 0.24, 0.13).multiplyScalar(alarm * 0.55).add(new T.Color(1.0, 0.62, 0.3).multiplyScalar(n * 1.3))
      }
      if (this.panel && p.part === 'screen') this.panel.color.setScalar(lit * 1.15)

      p.node.updateMatrixWorld()
    }
    this.group.updateMatrixWorld(true)
    for (const p of this.pieces) {
      if (!shown(p)) continue
      const lit = this.looks.get(p.part)?.lit.value ?? p.lit.x
      let m = mine.get(p.part)
      if (!m) mine.set(p.part, m = { id: p.part, left: 1e9, top: 1e9, right: -1e9, bottom: -1e9, alpha: lit * T.MathUtils.smoothstep(p.arrive.x, 0.9, 0.995) })
      for (let i = 0; i < 8; i++) {
        v.set(i & 1 ? p.box.max.x : p.box.min.x, i & 2 ? p.box.max.y : p.box.min.y, i & 4 ? p.box.max.z : p.box.min.z).applyMatrix4(p.node.matrixWorld).project(cam)
        const x = (v.x * 0.5 + 0.5) * width, y = (0.5 - v.y * 0.5) * height
        m.left = Math.min(m.left, x); m.right = Math.max(m.right, x); m.top = Math.min(m.top, y); m.bottom = Math.max(m.bottom, y)
      }
    }
    this.places.splice(0, this.places.length, ...mine.values())
  }

  crisp(f: Frame, target: T.WebGLRenderTarget) {
    const { gl } = f
    if (this.target?.width !== f.width || this.target.height !== f.height) {
      this.target?.dispose()
      this.target = buffer(f.width, f.height, { depthBuffer: true, samples: 4 })
      this.framePanel?.(f.width / f.height)
    }
    // Монитор показывает то же небо, что и настоящий.
    if (this.panel && this.panel.map !== f.scene) { const first = !this.panel.map; this.panel.map = f.scene; if (first) this.panel.needsUpdate = true }
    gl.setRenderTarget(this.target)
    gl.setClearColor(0x000000, 0)
    gl.clear()
    gl.render(this.scene, this.camera)
    this.over.uniforms.uSource.value = this.target.texture
    this.over.uniforms.uScene.value = f.scene
    this.over.draw(gl, target)
  }

  /** Деталь под курсором. Попадание считаем по повёрнутой коробке: точнее, чем по прямоугольнику на экране. */
  pick(x: number, y: number): PartId | null {
    const { width, height } = this.stage.canvas.getBoundingClientRect()
    const ray = new T.Raycaster()
    ray.setFromCamera(new T.Vector2(x / width * 2 - 1, 1 - y / height * 2), this.camera)
    let best: PartId | null = null, close = Infinity
    for (const p of this.pieces) {
      if (!p.node.visible || p.arrive.x < 0.9) continue
      const local = ray.ray.clone().applyMatrix4(p.node.matrixWorld.clone().invert()), hit = local.intersectBox(p.box, new T.Vector3())
      if (!hit) continue
      const d = hit.applyMatrix4(p.node.matrixWorld).distanceTo(this.camera.position)
      if (d < close) { close = d; best = p.part }
    }
    return best
  }
}
