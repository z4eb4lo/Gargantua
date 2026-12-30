import { plainKey } from './keys'
import { sound } from './sound'

interface Options { seconds: number; able?: () => boolean; target?: () => unknown; move?: (share: number) => void; done: () => void }

/** Удержание вместо «Вы уверены?»: действие совершается, только если довести его до конца. Отпустил раньше, всё вернулось. */
export class Hold {
  share = $state(0)
  held = $state(false)
  private frame = 0
  private last = 0
  private spent = false
  private target: unknown

  constructor(private readonly o: Options) {}

  private down(el: HTMLElement) {
    if (this.held || this.spent || document.hidden || el.closest('[inert]') || this.o.able?.() === false) return
    this.share = 0
    this.target = this.o.target?.()
    this.held = true
    this.last = performance.now()
    cancelAnimationFrame(this.frame)
    this.frame = requestAnimationFrame(t => this.step(t, el))
  }
  private up() {
    this.held = false
    this.spent = false
  }

  private step(now: number, el: HTMLElement) {
    // Уходящая панель ещё видна, но её вычисления уже остановлены. Не читаем даже disabled.
    if (this.held && (document.hidden || el.closest('[inert]') || this.o.able?.() === false || this.o.target?.() !== this.target)) this.up()
    const dt = Math.min(0.05, Math.max(0, (now - this.last) / 1000))
    this.last = now
    this.share = Math.min(1, Math.max(0, this.share + (this.held ? dt / this.o.seconds : -dt * 2.6)))
    this.o.move?.(this.share)
    if (this.share >= 1) {
      this.held = false
      this.spent = true
      this.share = 0
      sound.letgo()
      this.o.done()
      return
    }
    if (this.held) sound.hold(this.share); else sound.letgo()
    if (this.share > 0 || this.held) this.frame = requestAnimationFrame(t => this.step(t, el))
  }

  /** Вешается на кнопку: мышь, палец, пробел и Enter работают одинаково. */
  readonly on = (el: HTMLElement) => {
    const down = (e: PointerEvent) => { if (e.button === 0) { el.setPointerCapture(e.pointerId); this.down(el) } }
    const up = () => this.up()
    // Кнопка может исчезнуть прямо под пальцем: браузер сообщит об этом посреди перерисовки, когда менять состояние нельзя.
    const lost = () => queueMicrotask(up)
    const key = (e: KeyboardEvent) => {
      if (!plainKey(e) || e.key !== ' ' && e.key !== 'Enter') return
      e.preventDefault()
      if (!e.repeat) this.down(el)
    }
    const unkey = (e: KeyboardEvent) => { if (e.key === ' ' || e.key === 'Enter') this.up() }
    const pairs = [['pointerdown', down], ['pointerup', up], ['pointercancel', up], ['lostpointercapture', lost], ['keydown', key], ['keyup', unkey], ['blur', lost]] as [string, EventListener][]
    for (const [name, fn] of pairs) el.addEventListener(name, fn)
    window.addEventListener('blur', up)
    document.addEventListener('visibilitychange', up)
    return () => {
      for (const [name, fn] of pairs) el.removeEventListener(name, fn)
      window.removeEventListener('blur', up)
      document.removeEventListener('visibilitychange', up)
      cancelAnimationFrame(this.frame)
      sound.letgo()
      this.up()
      if (this.share > 0) { this.share = 0; this.o.move?.(0) }
    }
  }
}
