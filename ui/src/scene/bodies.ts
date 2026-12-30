import * as T from 'three'
import common from './glsl/common.glsl?raw'
import bodyVert from './glsl/body.vert?raw'
import bodyFrag from './glsl/body.frag?raw'
import dustVert from './glsl/dust.vert?raw'
import dustFrag from './glsl/dust.frag?raw'
import type { Frame, Layer, Stage } from './stage'

export type Look = 'rock' | 'ice' | 'giant'

/** Что летает вокруг дыры: одна находка, одно тело. */
export interface BodySpec { id: string; bytes: number; confidence: number; look: Look; pair: boolean; selected: boolean }

/** Где тело видно на экране, в пикселях страницы. */
export interface Spot { id: string; x: number; y: number; r: number; behind: boolean; alpha: number }

type Phase = 'arriving' | 'orbit' | 'falling'

interface Body extends BodySpec {
  r: number; angle: number; tilt: number; node: number; size: number; seed: number; shape: number
  spin: T.Vector3; turn: number; phase: Phase; age: number; sink: number; goal: number
  glow: number; hover: number; alpha: number; splashed: boolean
  at: T.Vector3
}

const SHAPES = 5, ROOM = 200, NEAR = 9.6, FAR = 18.6
const GIB = 1024 ** 3

/** Предсказуемая случайность: одна и та же находка всегда выглядит и летает одинаково. */
export function dice(seed: number) {
  let s = seed >>> 0
  return () => { s = (s + 0x6d2b79f5) >>> 0; let t = Math.imul(s ^ (s >>> 15), 1 | s); t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t; return ((t ^ (t >>> 14)) >>> 0) / 4294967296 }
}

export const seedOf = (text: string) => { let h = 2166136261; for (let i = 0; i < text.length; i++) h = Math.imul(h ^ text.charCodeAt(i), 16777619); return h >>> 0 }

export class Bodies implements Layer {
  readonly spots: Spot[] = []
  hovered: string | null = null
  /** 0 прячет тела (другие разделы), 1 показывает. */
  presence = 0
  private shown = 0
  escape = 0
  private escaping = 0
  dustGoal = 1
  private dustNow = 1

  private readonly bodies = new Map<string, Body>()
  private readonly scene = new T.Scene()
  private readonly dustScene = new T.Scene()
  private readonly meshes: T.InstancedMesh[] = []
  private readonly looks: T.InstancedBufferAttribute[] = []
  private readonly kinds: T.InstancedBufferAttribute[] = []
  private readonly material: T.RawShaderMaterial
  private readonly dust: T.RawShaderMaterial
  private readonly m = new T.Matrix4()
  private readonly q = new T.Quaternion()
  private readonly s = new T.Vector3()
  private readonly v = new T.Vector3()
  private spotTurn = 0

  constructor(private readonly stage: Stage) {
    const blend: T.ShaderMaterialParameters = { transparent: true, blending: T.CustomBlending, blendEquation: T.AddEquation, blendSrc: T.OneFactor, blendDst: T.OneMinusSrcAlphaFactor, blendSrcAlpha: T.ZeroFactor, blendDstAlpha: T.OneFactor }
    this.material = new T.RawShaderMaterial({ glslVersion: T.GLSL3, vertexShader: bodyVert, fragmentShader: common + bodyFrag, uniforms: { uHole: { value: null }, uEye: { value: new T.Vector3() }, uHeat: { value: 0 }, uTime: { value: 0 } }, ...blend })
    for (let i = 0; i <= SHAPES; i++) {
      const mesh = new T.InstancedMesh(i === SHAPES ? new T.IcosahedronGeometry(1, 20) : rock(i), this.material, ROOM)
      mesh.frustumCulled = false
      mesh.count = 0
      const look = new T.InstancedBufferAttribute(new Float32Array(ROOM * 4), 4), kind = new T.InstancedBufferAttribute(new Float32Array(ROOM * 4), 4)
      look.setUsage(T.DynamicDrawUsage); kind.setUsage(T.DynamicDrawUsage)
      mesh.geometry.setAttribute('aLook', look)
      mesh.geometry.setAttribute('aKind', kind)
      this.meshes.push(mesh); this.looks.push(look); this.kinds.push(kind)
      this.scene.add(mesh)
    }

    const n = 9000, place = new Float32Array(n * 3), grain = new Float32Array(n * 3), rnd = dice(77)
    for (let i = 0; i < n; i++) {
      const r = 9 + 34 * rnd() ** 1.35
      place.set([r, rnd() * Math.PI * 2, (rnd() + rnd() + rnd() - 1.5) * (0.35 + r * 0.055)], i * 3)
      grain.set([0.018 + 0.075 * rnd() ** 5, 0.25 + 1.3 * rnd() ** 3, rnd()], i * 3)
    }
    const g = new T.BufferGeometry()
    g.setAttribute('position', new T.BufferAttribute(place, 3))
    g.setAttribute('aGrain', new T.BufferAttribute(grain, 3))
    this.dust = new T.RawShaderMaterial({
      glslVersion: T.GLSL3, vertexShader: dustVert, fragmentShader: common + dustFrag, depthWrite: false, ...blend, blendDst: T.OneFactor,
      uniforms: { uHole: { value: null }, uTime: { value: 0 }, uPixels: { value: 1 }, uHeat: { value: 0 }, uEscape: { value: 0 } },
    })
    const points = new T.Points(g, this.dust)
    points.frustumCulled = false
    this.dustScene.add(points)
  }

  /** Привести небо в соответствие со списком: новые прилетают, исчезнувшие гаснут, остальные летят дальше. */
  sync(list: BodySpec[], quietly = false) {
    const keep = new Set(list.map(b => b.id))
    for (const [id, b] of this.bodies) if (!keep.has(id) && b.phase !== 'falling') this.bodies.delete(id)
    list.forEach((spec, i) => {
      const old = this.bodies.get(spec.id)
      if (old) { old.selected = spec.selected; return }
      const rnd = dice(seedOf(spec.id))
      const gb = spec.bytes / GIB
      const size = spec.look === 'giant' ? 0.60 + 0.20 * Math.cbrt(gb) : 0.20 + 0.34 * Math.cbrt(gb)
      // Радиус орбиты это уверенность: чем вернее мусор, тем ближе к краю.
      const r = NEAR + (FAR - NEAR) * Math.min(1, Math.max(0, (1 - spec.confidence) * 1.25)) ** 0.8 + (rnd() - 0.5) * 2.2
      this.bodies.set(spec.id, {
        ...spec, r: Math.max(NEAR, r), angle: (i * 2.39996 + rnd() * 0.5) % (Math.PI * 2), tilt: (rnd() - 0.5) * 0.20, node: rnd() * Math.PI * 2, size, seed: rnd(),
        shape: spec.look === 'giant' ? SHAPES : Math.floor(rnd() * SHAPES), spin: new T.Vector3(rnd() - 0.5, rnd() - 0.5, rnd() - 0.5).normalize(), turn: rnd() * 6,
        phase: quietly ? 'orbit' : 'arriving', age: 0, sink: 0, goal: 0, glow: spec.selected ? 1 : 0, hover: 0, alpha: quietly ? 1 : 0, splashed: false, at: new T.Vector3(),
      })
    })
  }

  /** Находку едят: доля от 0 до 1 тянет тело к краю, 1 роняет его за горизонт. */
  devour(id: string, share: number) {
    const b = this.bodies.get(id)
    if (!b) return
    if (this.stage.calm) { if (share >= 1) this.bodies.delete(id); return }
    b.goal = Math.max(b.goal, share)
    if (b.phase === 'arriving') b.phase = 'orbit'
    if (share >= 1) b.phase = 'falling'
  }

  /** Сверка не прошла или файл занят: тело возвращается на орбиту. */
  spare(id: string) { const b = this.bodies.get(id); if (b) { b.goal = 0; b.phase = 'orbit' } }

  get falling() { let n = 0; for (const b of this.bodies.values()) if (b.phase === 'falling') n++; return n }

  pick(x: number, y: number) {
    let best: Spot | null = null, near = Infinity
    for (const s of this.spots) {
      const d = Math.hypot(s.x - x, s.y - y)
      if (s.alpha > 0.3 && d < Math.max(s.r * 1.25, 14) && d < near) { best = s; near = d }
    }
    return best
  }

  step(f: Frame) {
    const { dt } = f, calm = f.calm ? 0 : 1
    this.shown += (this.presence - this.shown) * (1 - Math.exp(-dt * 3.4))
    this.escaping += (this.escape - this.escaping) * (1 - Math.exp(-dt * 1.8))
    this.dustNow += (this.dustGoal - this.dustNow) * (1 - Math.exp(-dt * 2))
    for (const s of this.stage.spots) {
      if (s.z <= 0) continue
      // Вспышка догорает, сползая внутрь и растягиваясь вдоль орбиты.
      s.y += 1.9 * s.x ** -1.5 * dt
      s.x = Math.max(2.62, s.x - dt * 0.55)
      s.w += dt * 1.5
      s.z *= Math.exp(-dt * 0.95)
      if (s.z < 0.01) s.z = 0
    }

    this.spots.length = 0
    const counts = this.meshes.map(() => 0)
    for (const b of this.bodies.values()) {
      if (f.calm) {
        if (b.phase === 'falling') { this.bodies.delete(b.id); continue }
        b.phase = 'orbit'
        b.goal = b.sink = 0
      }
      b.age += dt
      if (b.phase === 'arriving') { b.alpha = Math.min(1, b.age / 0.9); if (b.age > 2.6) b.phase = 'orbit' }
      else b.alpha += (1 - b.alpha) * (1 - Math.exp(-dt * 5))
      b.glow += ((b.selected || b.goal > 0 ? 1 : 0) - b.glow) * (1 - Math.exp(-dt * 6))
      b.hover += ((this.hovered === b.id ? 1 : 0) - b.hover) * (1 - Math.exp(-dt * 12))

      const pace = b.phase === 'falling' ? 0.62 : 1.5
      b.sink += ((b.phase === 'falling' ? 1.04 : b.goal * 0.42) - b.sink) * (1 - Math.exp(-dt * pace * (1 + b.sink * 2.6)))
      const enter = b.phase === 'arriving' ? 1 - Math.min(1, b.age / 2.6) : 0
      const r = b.r * (1 + 2.2 * enter * enter * enter) * (1 - b.sink) + 2.7 * b.sink
      b.angle += 2.2 * calm * r ** -1.5 * dt * (1 + b.sink * 1.5)
      b.turn += dt * (0.12 + 0.2 * b.seed) * calm

      const flat = 1 - Math.min(1, b.sink * 1.3)
      const lift = Math.sin(b.angle - b.node) * b.tilt * r * flat
      b.at.set(Math.cos(b.angle) * r, lift, Math.sin(b.angle) * r)
      if (b.phase === 'falling' && !b.splashed && r < 5.4) {
        b.splashed = true
        this.stage.spots[this.spotTurn++ % this.stage.spots.length].set(r, b.angle, 0.55 + 0.35 * Math.min(2, Math.cbrt(b.bytes / GIB)), 0.7 + b.size * 0.6)
        this.stage.feed.v += 0.6 + 0.5 * b.size
        this.onsplash(b)
      }
      if (b.phase === 'falling' && r < 3.3) { this.bodies.delete(b.id); continue }

      const heat = T.MathUtils.smoothstep(b.sink, 0.34, 0.86), fade = 1 - T.MathUtils.smoothstep(b.sink, 0.80, 0.93)
      const alpha = b.alpha * this.shown * fade
      if (alpha < 0.004) continue

      const copies = b.pair ? 2 : 1
      for (let c = 0; c < copies; c++) {
        const k = b.shape, i = counts[k]
        if (i >= ROOM) continue
        counts[k]++
        const pull = T.MathUtils.smoothstep(b.sink, 0.30, 0.9), size = b.size * (1 + 0.16 * b.hover) * (copies === 2 ? 0.80 : 1)
        const at = this.v.copy(b.at)
        if (copies === 2) { const o = b.turn * 2.4 + c * Math.PI; at.x += Math.cos(o) * size * 1.12; at.z += Math.sin(o) * size * 1.12; at.y += Math.sin(o * 0.7) * size * 0.3 }
        if (pull > 0.01) this.q.setFromAxisAngle(AXIS_Y, -b.angle - Math.PI / 2)
        else this.q.setFromAxisAngle(b.spin, b.turn + c * 2)
        this.s.set(size * (1 + 6.5 * pull), size * (1 - 0.62 * pull), size * (1 - 0.62 * pull))
        this.meshes[k].setMatrixAt(i, this.m.compose(at, this.q, this.s))
        this.looks[k].setXYZW(i, b.glow, b.hover, heat, alpha)
        this.kinds[k].setXYZW(i, b.seed + c * 0.37, b.look === 'giant' ? 2 : b.look === 'ice' ? 1 : 0, size, pull)
      }
      this.spots.push(this.project(b, f, alpha))
    }
    this.meshes.forEach((mesh, k) => {
      mesh.count = counts[k]
      mesh.visible = counts[k] > 0
      if (!counts[k]) return
      mesh.instanceMatrix.needsUpdate = true
      this.looks[k].needsUpdate = true
      this.kinds[k].needsUpdate = true
    })
  }

  onsplash: (b: BodySpec) => void = () => {}

  /** Та же линза, что в шейдере: подпись должна стоять там, где тело видно, а не где оно есть. */
  private project(b: Body, f: Frame, alpha: number): Spot {
    const { rig } = f, near = rig.eye.length()
    const v = this.v.copy(b.at).sub(rig.eye)
    const z = v.dot(rig.forward), x = v.dot(rig.right), y = v.dot(rig.up)
    const behind = Math.max(z - near, 0), t = Math.max(Math.hypot(x, y) / z, 1e-4), k = (0.5 * (t + Math.sqrt(t * t + (8 * behind) / (near * z)))) / t
    const css = 1 / Math.min(devicePixelRatio, 2), tan = Math.tan(T.MathUtils.degToRad(rig.now.fov) / 2), half = (f.height / 2) * css
    return {
      id: b.id, behind: z > near, alpha,
      x: ((rig.now.x + (x * k) / z / (tan * (f.width / f.height))) * 0.5 + 0.5) * f.width * css,
      y: (0.5 - (rig.now.y + (y * k) / z / tan) * 0.5) * f.height * css,
      r: (b.size / z / tan) * half * (b.pair ? 1.7 : 1),
    }
  }

  deep(f: Frame, target: T.WebGLRenderTarget) {
    f.gl.setRenderTarget(target)
    const u = this.material.uniforms
    u.uHole.value = f.hole; u.uEye.value.copy(f.rig.eye); u.uHeat.value = f.heat; u.uTime.value = f.time
    if (this.shown > 0.01) f.gl.render(this.scene, f.camera)
    if (this.dustNow > 0.01) {
      const d = this.dust.uniforms
      d.uHole.value = f.hole; d.uTime.value = f.time; d.uHeat.value = f.heat; d.uEscape.value = this.escaping
      d.uPixels.value = target.height / Math.tan(T.MathUtils.degToRad(f.rig.now.fov) / 2)
      f.gl.render(this.dustScene, f.camera)
    }
  }
}

const AXIS_Y = new T.Vector3(0, 1, 0)

/** Глыба: шар, помятый шумом и побитый кратерами. Пять форм на всех, дальше их разнообразит поворот и рисунок. */
function rock(seed: number) {
  const g = new T.IcosahedronGeometry(1, 22), pos = g.attributes.position as T.BufferAttribute, rnd = dice(seed * 977 + 5), v = new T.Vector3()
  const squash = new T.Vector3(1, 0.72 + rnd() * 0.24, 0.78 + rnd() * 0.26)
  const pits = Array.from({ length: 11 }, () => ({ at: new T.Vector3(rnd() * 2 - 1, rnd() * 2 - 1, rnd() * 2 - 1).normalize(), size: 0.16 + rnd() ** 2 * 0.42, depth: 0.05 + rnd() * 0.09 }))
  const waves = Array.from({ length: 22 }, (_, i) => ({ k: new T.Vector3(rnd() * 2 - 1, rnd() * 2 - 1, rnd() * 2 - 1).normalize().multiplyScalar(1.1 + i * 0.50), a: 0.17 / (1 + i * 0.95), p: rnd() * 6.28 }))
  for (let i = 0; i < pos.count; i++) {
    v.fromBufferAttribute(pos, i).normalize()
    let h = 1
    for (const w of waves) h += w.a * (1 - 2 * Math.abs(Math.sin(v.dot(w.k) + w.p)))
    for (const p of pits) {
      const d = v.distanceTo(p.at) / p.size
      if (d < 1.35) h += d < 1 ? -p.depth * (1 - d * d) : p.depth * 0.35 * (1 - (d - 1) / 0.35)
    }
    v.multiplyScalar(Math.max(0.45, h)).multiply(squash)
    pos.setXYZ(i, v.x, v.y, v.z)
  }
  // У икосаэдра Three.js вершины граней не общие: сглаживаем нормали, складывая их по одинаковым точкам.
  g.computeVertexNormals()
  const normal = g.attributes.normal as T.BufferAttribute, sums = new Map<string, T.Vector3>()
  const key = (i: number) => `${pos.getX(i).toFixed(4)},${pos.getY(i).toFixed(4)},${pos.getZ(i).toFixed(4)}`
  for (let i = 0; i < pos.count; i++) { const k = key(i), s = sums.get(k) ?? new T.Vector3(); s.add(v.fromBufferAttribute(normal, i)); sums.set(k, s) }
  for (let i = 0; i < pos.count; i++) { const s = v.copy(sums.get(key(i))!).normalize(); normal.setXYZ(i, s.x, s.y, s.z) }
  g.deleteAttribute('uv')
  return g
}
