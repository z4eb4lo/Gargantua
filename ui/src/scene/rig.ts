import * as T from 'three'

/** Положение камеры: облёт вокруг дыры, а не координаты. shift сдвигает дыру по экрану, не искажая её. */
export interface Pose { dist: number; az: number; el: number; roll: number; fov: number; x: number; y: number }

const keys = ['dist', 'az', 'el', 'roll', 'fov', 'x', 'y'] as const

/** Пружина с критическим затуханием: шаг точный, поэтому на 30 и на 260 кадрах движение одинаковое. */
export class Spring {
  v = 0
  constructor(public x: number, public goal: number, public speed: number) {}
  step(dt: number) {
    const w = this.speed, d = this.x - this.goal, e = Math.exp(-w * dt), t = (this.v + w * d) * dt
    this.v = (this.v - w * t) * e
    this.x = this.goal + (d + t) * e
    return this.x
  }
  get busy() { return Math.abs(this.v) > 1e-4 || Math.abs(this.x - this.goal) > 1e-4 }
}

export class Rig {
  readonly now: Pose
  private readonly springs: Record<(typeof keys)[number], Spring>
  private readonly tilt = [new Spring(0, 0, 2.6), new Spring(0, 0, 2.6)]
  private spin = { az: 0, el: 0, vaz: 0, vel: 0, zoom: new Spring(1, 1, 5) }
  private held = false
  /** Насколько быстро меняется кадр: 0 стоит, 1 летит. От этого зависит накопление и частота кадров. */
  motion = 0

  readonly eye = new T.Vector3()
  readonly basis = new T.Matrix3()
  readonly right = new T.Vector3()
  readonly up = new T.Vector3()
  readonly forward = new T.Vector3()

  constructor(start: Pose) {
    this.now = { ...start }
    const speeds: Pose = { dist: 2.5, az: 1.9, el: 2.2, roll: 1.8, fov: 2.6, x: 2.9, y: 2.9 }
    this.springs = Object.fromEntries(keys.map(k => [k, new Spring(start[k], start[k], speeds[k])])) as typeof this.springs
  }

  fly(to: Pose, instantly = false) {
    // Крутим по короткой дуге, а накопленный рукой поворот отпускаем.
    const az = this.springs.az
    const turn = Math.round((az.x - to.az) / (Math.PI * 2)) * Math.PI * 2
    for (const k of keys) {
      const s = this.springs[k]
      s.goal = k === 'az' ? to.az + turn : to[k]
      if (instantly) { s.x = s.goal; s.v = 0 }
    }
    if (!this.held) {
      if (!instantly) { az.x += this.spin.az; this.springs.el.x += this.spin.el }
      this.spin.az = this.spin.el = this.spin.vaz = this.spin.vel = 0
    }
    this.spin.zoom.goal = 1
  }

  /** Мышь в долях от центра окна, -1..1. */
  look(x: number, y: number) { this.tilt[0].goal = x; this.tilt[1].goal = y }

  grab() { this.held = true; this.spin.vaz = this.spin.vel = 0 }
  drag(dx: number, dy: number, dt: number) {
    const k = 0.0042
    this.spin.az -= dx * k; this.spin.el += dy * k
    const w = 1 / Math.max(dt, 0.004)
    this.spin.vaz = this.spin.vaz * 0.6 - dx * k * w * 0.4
    this.spin.vel = this.spin.vel * 0.6 + dy * k * w * 0.4
  }
  release() { this.held = false }
  zoom(by: number) { this.spin.zoom.goal = T.MathUtils.clamp(this.spin.zoom.goal * by, 0.55, 1.6) }

  step(dt: number, calm: boolean) {
    const before = [...keys.map(k => this.now[k]), this.eye.x, this.eye.y, this.eye.z]
    for (const k of keys) this.now[k] = this.springs[k].step(dt)
    const s = this.spin
    if (calm) { s.vaz = s.vel = s.zoom.v = 0; s.zoom.x = s.zoom.goal }
    if (!this.held) {
      s.az += s.vaz * dt; s.el += s.vel * dt
      const drag = Math.exp(-2.4 * dt)
      s.vaz *= drag; s.vel *= drag
    }
    const [tx, ty] = calm ? [0, 0] : this.tilt.map(t => t.step(dt))
    const lean = T.MathUtils.clamp(this.now.el + s.el, -1.45, 1.45)
    s.el = lean - this.now.el
    const az = this.now.az + s.az + tx * 0.07, el = T.MathUtils.clamp(lean - ty * 0.035, -1.5, 1.5), dist = this.now.dist * s.zoom.step(dt)

    this.eye.set(Math.cos(el) * Math.sin(az), Math.sin(el), Math.cos(el) * Math.cos(az)).multiplyScalar(dist)
    this.forward.copy(this.eye).multiplyScalar(-1 / dist)
    this.right.set(-Math.cos(az), 0, Math.sin(az)).multiplyScalar(-1)
    this.up.crossVectors(this.right, this.forward)
    const c = Math.cos(this.now.roll), r = Math.sin(this.now.roll)
    const rx = this.right.clone(), ux = this.up.clone()
    this.right.copy(rx).multiplyScalar(c).addScaledVector(ux, r)
    this.up.copy(ux).multiplyScalar(c).addScaledVector(rx, -r)
    this.basis.set(this.right.x, this.up.x, this.forward.x, this.right.y, this.up.y, this.forward.y, this.right.z, this.up.z, this.forward.z)

    const after = [...keys.map(k => this.now[k]), this.eye.x, this.eye.y, this.eye.z]
    const change = after.reduce((sum, v, i) => sum + Math.abs(v - before[i]) * (i < 7 ? 1 : 1 / dist), 0) / Math.max(dt, 1e-3)
    this.motion = Math.min(1, change * 0.9)
  }
}
