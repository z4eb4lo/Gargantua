import { director } from './director'
import { Hold } from './hold.svelte'
import { app } from './state.svelte'

/** Поглотить выбранное. Одно и то же удержание работает и на дыре, и на кнопке под списком. */
export const eat = new Hold({
  seconds: 1.5,
  able: () => app.section === 'accretion' && app.visible && app.gain > 0 && !app.job && !app.preview && !app.quarantineIncomplete,
  target: () => app.selection,
  move: share => director.tempt(app.selection.map(f => f.id), share),
  done: () => app.devour(),
})

/** Зажечь или погасить квазар: диск белеет вслед за пальцем. */
export const light = new Hold({
  seconds: 1.6,
  able: () => app.section === 'quasar' && app.visible && !app.preview && ((!app.job && app.quasar.mood === 'off') || app.quasar.mood === 'on'),
  target: () => app.quasar.mood,
  move: share => director.charge(share),
  done: () => { void (app.quasar.mood === 'on' ? app.extinguish() : app.ignite()) },
})
