import * as T from 'three'
import cometFrag from './glsl/comet.frag?raw'
import { Pass } from './passes'
import type { Frame, Layer, Stage } from './stage'

export type Rank = 0 | 1 | 2

/** Голубая, лиловая, золотая: редкость улова видна раньше, чем число. */
const TINTS = [new T.Color(0.20, 0.50, 1.0), new T.Color(0.60, 0.24, 1.0), new T.Color(1.0, 0.50, 0.10)]
export const IMPACT = 1.7
const LAST = 5.4

/** Итог чистки прилетает кометой и бьёт в центр дыры. */
export class Comet implements Layer {
  private readonly pass: Pass
  private time = -1
  private struck = false
  private onimpact: () => void = () => {}

  constructor(private readonly stage: Stage) {
    const v = <V>(value: V) => ({ value })
    this.pass = new Pass(cometFrag, { uScene: v(null), uAspect: v(new T.Vector2()), uTarget: v(new T.Vector2()), uTime: v(0), uImpact: v(IMPACT), uRank: v(0), uPixel: v(0.002), uTint: v(new T.Color()) })
  }

  get crispActive() { return this.time >= 0 }

  compile(gl: T.WebGLRenderer) { return this.pass.compile(gl) }

  launch(rank: Rank, onimpact: () => void) {
    this.time = 0
    this.struck = false
    this.onimpact = onimpact
    this.pass.uniforms.uRank.value = rank
    this.pass.uniforms.uTint.value.copy(TINTS[rank])
    this.stage.flashTint.copy(TINTS[rank]).lerp(new T.Color(1, 1, 1), 0.45)
    this.stage.wake(LAST)
  }

  /** Отчёт уже готов. При остановке сцены отпускаем его и гасим вспышку. */
  finish() {
    if (this.time < 0) return
    this.time = -1
    this.stage.flash.x = this.stage.flash.v = 0
    if (!this.struck) this.onimpact()
  }

  step(f: Frame) {
    if (this.time < 0) return
    this.time += f.dt
    if (!this.struck && this.time >= IMPACT) {
      this.struck = true
      this.stage.flash.x = 1.5
      this.stage.feed.v += 5
      this.onimpact()
    }
    if (this.time > LAST) this.time = -1
  }

  crisp(f: Frame, target: T.WebGLRenderTarget) {
    const u = this.pass.uniforms, aspect = f.width / f.height
    u.uScene.value = f.scene
    u.uAspect.value.set(aspect, 1)
    u.uTarget.value.set(f.rig.now.x * aspect, f.rig.now.y)
    u.uPixel.value = 2 / f.height
    u.uTime.value = this.time
    this.pass.draw(f.gl, target)
  }
}
