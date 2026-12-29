// Стенд для настройки сцены без интерфейса: vite dev, затем /lab.html
import { Bodies, type BodySpec } from './scene/bodies'
import { Stage } from './scene/stage'

const stage = new Stage(document.getElementById('c') as HTMLCanvasElement, { dist: 21, az: 0.6, el: 0.2, roll: -0.12, fov: 35, x: 0, y: 0 })
const bodies = new Bodies(stage)
stage.layers.push(bodies)
await stage.prepare()
stage.start()
const scan = await (await fetch('/mock/scan.json')).json()
const list: BodySpec[] = scan.findings.map((f: any) => ({ id: f.id, bytes: f.gain, confidence: f.confidence, look: f.family === 'giants' ? 'giant' : f.family === 'squeeze' ? 'ice' : 'rock', pair: f.family === 'twins', selected: f.selected }))
Object.assign(window, { stage, bodies, list })