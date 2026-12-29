// Стенд для настройки сцены без интерфейса: vite dev, затем /lab.html
import { Stage } from './scene/stage'

const stage = new Stage(document.getElementById('c') as HTMLCanvasElement, { dist: 21, az: 0.6, el: 0.2, roll: -0.12, fov: 35, x: 0, y: 0 })
await stage.prepare()
stage.start()
Object.assign(window, { stage })
