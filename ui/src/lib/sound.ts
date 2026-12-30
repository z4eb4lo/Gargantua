import { clamp } from './format'

/** Все звуки синтезируются на лету: ни одного записанного файла. Тихо, низко и только в ответ на действие. */
class Sound {
  on = true
  private ctx: AudioContext | null = null
  private out!: GainNode
  private hall!: ConvolverNode
  private noise!: AudioBuffer
  private charge: { gain: GainNode; low: OscillatorNode; high: OscillatorNode; filter: BiquadFilterNode; air: BiquadFilterNode; stop(): void } | null = null
  private lastTick = 0
  private sleep = 0

  private ready() {
    if (!this.on || document.hidden) return null
    // Удалённый сеанс может потерять аудиоустройство даже после открытия окна.
    try { return this.prepare() }
    catch {
      this.on = false
      void this.ctx?.close().catch(() => {})
      this.ctx = this.charge = null
      return null
    }
  }

  private prepare() {
    if (!this.ctx) {
      const c = this.ctx = new AudioContext({ latencyHint: 'interactive' })
      const press = new DynamicsCompressorNode(c, { threshold: -14, ratio: 5, attack: 0.004, release: 0.22 })
      this.out = new GainNode(c, { gain: 0.55 })
      this.out.connect(press).connect(c.destination)
      this.noise = c.createBuffer(1, c.sampleRate * 2, c.sampleRate)
      const n = this.noise.getChannelData(0)
      for (let i = 0; i < n.length; i++) n[i] = Math.random() * 2 - 1
      // Зал: затухающий шум, который темнеет к хвосту.
      const ir = c.createBuffer(2, c.sampleRate * 3.4, c.sampleRate)
      for (let ch = 0; ch < 2; ch++) {
        const d = ir.getChannelData(ch)
        let soft = 0
        for (let i = 0; i < d.length; i++) {
          const t = i / d.length
          soft += (Math.random() * 2 - 1 - soft) * (0.55 * (1 - t) + 0.04)
          d[i] = soft * (1 - t) ** 3.2
        }
      }
      this.hall = new ConvolverNode(c, { buffer: ir })
      this.hall.connect(new GainNode(c, { gain: 0.8 })).connect(this.out)
    }
    if (this.ctx.state === 'suspended') void this.ctx.resume().catch(() => { this.on = false })
    clearTimeout(this.sleep)
    this.sleep = window.setTimeout(() => { if (!this.charge) void this.ctx?.suspend().catch(() => {}) }, 7000)
    return this.ctx
  }

  private voice(type: OscillatorType, from: number, to: number, at: number, attack: number, decay: number, level: number, wet = 0.3) {
    const c = this.ctx!, o = new OscillatorNode(c, { type, frequency: from }), g = new GainNode(c, { gain: 0 })
    o.frequency.setValueAtTime(from, at)
    if (to !== from) o.frequency.exponentialRampToValueAtTime(to, at + attack + decay)
    g.gain.setValueAtTime(0.0001, at)
    g.gain.exponentialRampToValueAtTime(level, at + attack)
    g.gain.exponentialRampToValueAtTime(0.0001, at + attack + decay)
    o.connect(g)
    g.connect(new GainNode(c, { gain: 1 - wet * 0.5 })).connect(this.out)
    if (wet) g.connect(new GainNode(c, { gain: wet })).connect(this.hall)
    o.start(at); o.stop(at + attack + decay + 0.05)
  }

  private wind(at: number, seconds: number, freqs: number[], q: number, level: number, wet = 0.4, type: BiquadFilterType = 'bandpass') {
    const c = this.ctx!, s = new AudioBufferSourceNode(c, { buffer: this.noise, loop: true }), f = new BiquadFilterNode(c, { type, Q: q, frequency: freqs[0] }), g = new GainNode(c, { gain: 0 })
    freqs.forEach((v, i) => i ? f.frequency.exponentialRampToValueAtTime(v, at + seconds * i / (freqs.length - 1)) : f.frequency.setValueAtTime(v, at))
    g.gain.setValueAtTime(0.0001, at)
    g.gain.exponentialRampToValueAtTime(level, at + seconds * 0.42)
    g.gain.exponentialRampToValueAtTime(0.0001, at + seconds)
    s.connect(f).connect(g)
    g.connect(this.out)
    g.connect(new GainNode(c, { gain: wet })).connect(this.hall)
    s.start(at, Math.random()); s.stop(at + seconds + 0.05)
  }

  /** Курсор коснулся чего-то важного. */
  tick() {
    const now = performance.now()
    if (now - this.lastTick < 45) return
    this.lastTick = now
    const c = this.ready()
    if (c) this.voice('sine', 2100, 1500, c.currentTime, 0.002, 0.035, 0.018, 0.15)
  }

  tap(up = true) {
    const c = this.ready()
    if (!c) return
    this.voice('triangle', up ? 330 : 262, up ? 440 : 220, c.currentTime, 0.003, 0.09, 0.07, 0.25)
    this.voice('sine', up ? 660 : 524, up ? 880 : 440, c.currentTime, 0.002, 0.05, 0.025, 0.3)
  }

  /** Камера летит в другой раздел. */
  fly() {
    const c = this.ready()
    if (!c) return
    this.wind(c.currentTime, 1.5, [130, 620, 180], 0.9, 0.085, 0.5)
    this.voice('sine', 55, 41, c.currentTime, 0.25, 1.1, 0.10, 0.2)
  }

  /** Удержание: гул нарастает вместе с долей от 0 до 1. */
  hold(share: number) {
    const c = this.ready()
    if (!c) return
    if (!this.charge) {
      const gain = new GainNode(c, { gain: 0.0001 }), filter = new BiquadFilterNode(c, { type: 'lowpass', frequency: 120, Q: 5 })
      const low = new OscillatorNode(c, { type: 'sawtooth', frequency: 41.2 }), high = new OscillatorNode(c, { type: 'sawtooth', frequency: 41.7 })
      const air = new BiquadFilterNode(c, { type: 'bandpass', frequency: 400, Q: 1.4 }), hiss = new AudioBufferSourceNode(c, { buffer: this.noise, loop: true })
      low.connect(filter); high.connect(filter)
      hiss.connect(air).connect(new GainNode(c, { gain: 0.35 })).connect(gain)
      filter.connect(gain)
      gain.connect(this.out)
      gain.connect(new GainNode(c, { gain: 0.35 })).connect(this.hall)
      low.start(); high.start(); hiss.start()
      this.charge = { gain, low, high, filter, air, stop() { for (const s of [low, high, hiss]) s.stop(c.currentTime + 0.5) } }
    }
    const x = this.charge, t = c.currentTime, s = clamp(share)
    x.gain.gain.setTargetAtTime(0.02 + 0.13 * s, t, 0.05)
    x.filter.frequency.setTargetAtTime(110 + 1500 * s * s, t, 0.05)
    x.air.frequency.setTargetAtTime(300 + 2600 * s * s, t, 0.05)
    x.low.frequency.setTargetAtTime(41.2 * (1 + 0.5 * s), t, 0.08)
    x.high.frequency.setTargetAtTime(41.7 * (1 + 0.51 * s), t, 0.08)
  }
  letgo() {
    if (!this.charge || !this.ctx) return
    this.charge.gain.gain.setTargetAtTime(0.0001, this.ctx.currentTime, 0.07)
    this.charge.stop()
    this.charge = null
  }

  /** Тело упало за горизонт. mass от 0 до 1. */
  gulp(mass: number) {
    const c = this.ready()
    if (!c) return
    const t = c.currentTime, m = clamp(mass)
    this.voice('sine', 170 - 60 * m, 30, t, 0.006, 0.42 + 0.5 * m, 0.16 + 0.22 * m, 0.35)
    this.wind(t, 0.35 + 0.3 * m, [900, 160], 0.7, 0.05 + 0.05 * m, 0.5)
  }

  ignite() {
    const c = this.ready()
    if (!c) return
    const t = c.currentTime
    this.voice('sine', 82, 27, t, 0.01, 2.2, 0.5, 0.4)
    this.wind(t, 2.6, [180, 3200, 500], 0.6, 0.16, 0.8)
    ;[110, 164.8, 220, 329.6, 493.9].forEach((f, i) => this.voice('sawtooth', f, f * 1.002, t + 0.05 * i, 0.5, 2.6, 0.018, 0.9))
  }
  quench() {
    const c = this.ready()
    if (!c) return
    this.voice('sine', 120, 32, c.currentTime, 0.02, 1.5, 0.24, 0.4)
    this.wind(c.currentTime, 1.6, [1800, 120], 0.6, 0.09, 0.6)
  }

  /** Полёт кометы: свист нарастает к удару. */
  streak(seconds: number) {
    const c = this.ready()
    if (!c) return
    this.wind(c.currentTime, seconds * 1.35, [300, 1400, 5200], 1.1, 0.12, 0.7)
    this.voice('sine', 220, 880, c.currentTime, seconds * 0.8, seconds * 0.25, 0.03, 0.8)
  }
  /** Удар: чем реже комета, тем богаче аккорд. */
  impact(rank: number) {
    const c = this.ready()
    if (!c) return
    const t = c.currentTime
    this.voice('sine', 98, 26, t, 0.004, 1.9, 0.55, 0.3)
    this.wind(t, 0.9, [3000, 200], 0.5, 0.16, 0.8)
    const chords = [[146.8, 220, 329.6], [146.8, 220, 293.7, 370, 554.4], [146.8, 220, 293.7, 370, 440, 659.3, 880]]
    chords[rank].forEach((f, i) => {
      this.voice('triangle', f, f, t + i * 0.035, 0.02, 3.4, 0.075, 0.9)
      this.voice('sine', f * 2.003, f * 2.003, t + i * 0.035, 0.01, 2.2, 0.022, 0.9)
    })
    if (rank === 2) for (let i = 0; i < 14; i++) { const f = [1174.7, 1318.5, 1480, 1760, 2217.5, 2637][i % 6]; this.voice('sine', f, f, t + 0.18 + i * 0.085, 0.003, 0.7, 0.02 * (1 - i / 18), 0.9) }
  }

  fail() {
    const c = this.ready()
    if (!c) return
    this.voice('triangle', 196, 185, c.currentTime, 0.005, 0.18, 0.09, 0.2)
    this.voice('triangle', 147, 139, c.currentTime + 0.12, 0.005, 0.28, 0.09, 0.3)
  }

  back() {
    const c = this.ready()
    if (!c) return
    ;[220, 277.2, 329.6].forEach((f, i) => this.voice('triangle', f, f, c.currentTime + i * 0.07, 0.01, 0.8, 0.05, 0.7))
  }
}

export const sound = new Sound()
