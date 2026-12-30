// Стенд двойника железа: vite dev, затем /twinlab.html. Из консоли: await twin.show([{ names: ['gpu'], yaw: 30, pitch: 15 }])
import * as T from 'three'
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js'
import { buffer, Pass } from './scene/passes'
import downFrag from './scene/glsl/down.frag?raw'
import upFrag from './scene/glsl/up.frag?raw'
import finalFrag from './scene/glsl/final.frag?raw'
import file from './assets/twin.glb?url'

/** Один ракурс. fill — доля ширины или высоты кадра под деталь, zoom — [x, y, крат] в долях кадра, at — раскладка для группы. */
interface View {
  names: string[]; yaw?: number; pitch?: number; roll?: number; fill?: number; fov?: number
  zoom?: [number, number, number]; at?: Record<string, number[]>; spin?: number; light?: Partial<Light>
}
interface Light {
  env: number; key: number; fill: number; glow: number; wash: number; exposure: number; shadows: boolean
  disk: number; haze: number; ember: number; ice: number; lamp: number   // составные части неба
}

const light: Light = { env: 1.0, key: 4.0, fill: 0.25, glow: 1.6, wash: 2.6, exposure: 1.3, shadows: true, disk: 1, haze: 0.3, ember: 0.35, ice: 1.4, lamp: 0.8 }
const WARM = new T.Color('#FFB877'), COOL = new T.Color('#6E8FC8')
const KEY = new T.Vector3(-0.78, 0.72, -0.30).normalize(), FILL = new T.Vector3(0.62, 0.22, 0.76).normalize()
const GLOW = new T.Vector3(-0.80, 0.58, 0.42).normalize(), WASH = new T.Vector3(0.66, 0.16, 0.80).normalize()

const canvas = document.getElementById('c') as HTMLCanvasElement
const gl = new T.WebGLRenderer({ canvas, antialias: false, preserveDrawingBuffer: true, powerPreference: 'high-performance' })
gl.autoClear = false
gl.outputColorSpace = T.LinearSRGBColorSpace
gl.toneMapping = T.NoToneMapping
gl.shadowMap.enabled = true
gl.shadowMap.type = T.PCFShadowMap

const scene = new T.Scene(), camera = new T.PerspectiveCamera(28, 1, 0.1, 200)

/** Небо для отражений: наклонённый раскалённый диск слева сзади, холодный софтбокс справа спереди, почти чёрный остаток. */
const skies = new Map<string, T.Texture>()
function sky(l: Light) {
  const id = [l.disk, l.haze, l.ember, l.ice, l.lamp].join()
  const ready = skies.get(id)
  if (ready) return ready
  const world = new T.Scene()
  world.add(new T.Mesh(new T.SphereGeometry(10, 96, 64), new T.ShaderMaterial({
    side: T.BackSide, depthWrite: false,
    uniforms: { uWarm: { value: WARM }, uCool: { value: COOL }, uDisk: { value: l.disk }, uHaze: { value: l.haze }, uEmber: { value: l.ember }, uIce: { value: l.ice }, uLamp: { value: l.lamp } },
    vertexShader: 'varying vec3 v; void main() { v = position; gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0); }',
    fragmentShader: `
      varying vec3 v; uniform vec3 uWarm, uCool; uniform float uDisk, uHaze, uEmber, uIce, uLamp;
      float band(vec3 d, vec3 c, float roll, vec2 size, float inner) {
        vec3 r = normalize(cross(vec3(0.0, 1.0, 0.0), c)), u = cross(c, r);
        float z = dot(d, c);
        vec2 q = vec2(atan(dot(d, r), z), asin(clamp(dot(d, u), -1.0, 1.0)));
        q = mat2(cos(roll), -sin(roll), sin(roll), cos(roll)) * q / size;
        float k = length(q);
        return smoothstep(inner - 0.10, inner + 0.12, k) * (1.0 - smoothstep(0.55, 1.0, k)) * (0.82 + 0.18 * sin(k * 46.0)) * mix(1.0, 0.55, smoothstep(-1.0, 1.0, q.x));
      }
      float soft(vec3 d, vec3 c, vec2 half_, float edge) {
        vec3 r = normalize(cross(vec3(0.0, 1.0, 0.0), c)), u = cross(c, r);
        float z = dot(d, c); if (z <= 0.0) return 0.0;
        vec2 q = abs(vec2(dot(d, r), dot(d, u)) / z);
        vec2 e = 1.0 - smoothstep(half_ - edge, half_ + edge, q);
        return e.x * e.y;
      }
      void main() {
        vec3 d = normalize(v);
        vec3 disk = normalize(vec3(-0.80, 0.55, -0.62));
        float ring = band(d, disk, -0.42, vec2(1.15, 0.40), 0.20);
        vec3 c = (uWarm * ring * 16.0 + vec3(1.0, 0.86, 0.68) * pow(ring, 3.0) * 8.0) * uDisk;
        // зарево газа вокруг диска: широкое, заходит на лицевую сторону
        vec3 pale = mix(uWarm, vec3(1.0), 0.42), ice = mix(uCool, vec3(0.75, 0.80, 0.88), 0.45);
        c += pale * uHaze * pow(max(dot(d, normalize(vec3(-0.80, 0.62, 0.10))) * 0.5 + 0.5, 0.0), 5.0);
        c += pale * uEmber * soft(d, normalize(vec3(-0.62, 0.50, 0.86)), vec2(0.30, 0.55), 0.24);
        c += ice * uIce * soft(d, normalize(vec3(0.70, 0.26, 0.90)), vec2(0.40, 0.60), 0.16);
        // узкая полоса над камерой: проводит блик по верхним фаскам и делит лицевые плоскости градиентом
        c += mix(ice, vec3(1.0), 0.5) * uLamp * soft(d, normalize(vec3(-0.05, 0.80, 0.62)), vec2(1.30, 0.13), 0.10);
        c += ice * 0.055 * (0.65 + 0.35 * d.y) + vec3(0.006);
        gl_FragColor = vec4(c, 1.0);
      }`,
  })))
  const maker = new T.PMREMGenerator(gl)
  const map = maker.fromScene(world, 0, 0.1, 100, { size: 512 }).texture
  maker.dispose()
  skies.set(id, map)
  return map
}

const key = new T.DirectionalLight(WARM, 1), fill = new T.DirectionalLight(COOL, 1)
key.castShadow = true
key.shadow.mapSize.set(4096, 4096)
key.shadow.radius = 3
key.shadow.bias = -0.0004
key.shadow.normalBias = 0.006
scene.add(key, key.target, fill, fill.target)
// Близкие прожекторы: дают перепад света по плоскостям, которого нет у неба на бесконечности. RectAreaLight не годится, он светит сквозь стенки.
const glow = new T.SpotLight(WARM, 1, 0, 0.62, 1, 2), wash = new T.SpotLight(COOL, 1, 0, 0.62, 1, 2)
for (const l of [glow, wash]) { l.castShadow = true; l.shadow.mapSize.set(2048, 2048); l.shadow.radius = 5; l.shadow.bias = -0.0006; l.shadow.normalBias = 0.008; scene.add(l, l.target) }

const down = new Pass(downFrag, { uSource: { value: null }, uTexel: { value: new T.Vector2() }, uFirst: { value: 0 } })
const up = new Pass(upFrag, { uSource: { value: null }, uBase: { value: null }, uTexel: { value: new T.Vector2() }, uSpread: { value: 0.6 } })
const film = new Pass(finalFrag, { uHdr: { value: null }, uBloom: { value: null }, uSize: { value: new T.Vector2() }, uSeed: { value: 7 }, uExposure: { value: 1 }, uDim: { value: 1 }, uFlash: { value: 0 }, uFlashTint: { value: new T.Color(1, 1, 1) } })

const targets = new Map<string, { hdr: T.WebGLRenderTarget; mips: T.WebGLRenderTarget[]; ups: T.WebGLRenderTarget[] }>()
function room(w: number, h: number) {
  const id = `${w}x${h}`
  let t = targets.get(id)
  if (!t) {
    const mips: T.WebGLRenderTarget[] = [], ups: T.WebGLRenderTarget[] = []
    for (let i = 1; i <= 6; i++) {
      const [a, b] = [Math.max(2, w >> i), Math.max(2, h >> i)]
      mips.push(buffer(a, b))
      if (i < 6) ups.push(buffer(a, b))
    }
    t = { hdr: buffer(w, h, { depthBuffer: true, samples: 4 }), mips, ups }
    targets.set(id, t)
  }
  return t
}

const parts = new Map<string, T.Object3D>()
const stage = new T.Group()
scene.add(stage)

async function load() {
  const gltf = await new GLTFLoader().loadAsync(`${file}${file.includes('?') ? '&' : '?'}t=${Date.now()}`)
  parts.clear()
  for (const node of [...gltf.scene.children]) {
    node.traverse(o => {
      const m = o as T.Mesh
      if (!m.isMesh) return
      m.castShadow = m.receiveShadow = true
      const s = m.material as T.MeshPhysicalMaterial
      for (const k of ['map', 'normalMap', 'roughnessMap', 'metalnessMap', 'aoMap'] as const) if (s[k]) s[k]!.anisotropy = 16
    })
    parts.set(node.name, node)
  }
  return [...parts.keys()]
}

const boxCorners = (b: T.Box3) => [0, 1, 2, 3, 4, 5, 6, 7].map(i => new T.Vector3(i & 1 ? b.max.x : b.min.x, i & 2 ? b.max.y : b.min.y, i & 4 ? b.max.z : b.min.z))

/** Поставить деталь в кадр: стадия вращается, свет и камера неподвижны, как в приложении. */
function pose(v: View, w: number, h: number, now: Light) {
  stage.clear()
  stage.rotation.set(0, 0, 0)
  for (const name of v.names) {
    const o = parts.get(name)
    if (!o) throw new Error(`нет узла ${name}`)
    const [x = 0, y = 0, z = 0, yaw = 0, pitch = 0, roll = 0] = v.at?.[name] ?? []
    o.position.set(x, y, z)
    o.rotation.set(T.MathUtils.degToRad(pitch), T.MathUtils.degToRad(yaw), T.MathUtils.degToRad(roll), 'XYZ')
    o.traverse(c => { if (/^gpu-fan-\d$/.test(c.name)) c.rotation.z = T.MathUtils.degToRad((v.spin ?? 0) + (c.name.endsWith('2') ? 17 : 0)) })
    stage.add(o)
  }
  stage.rotation.set(T.MathUtils.degToRad(v.pitch ?? 0), T.MathUtils.degToRad(v.yaw ?? 0), T.MathUtils.degToRad(v.roll ?? 0), 'XYZ')
  stage.updateMatrixWorld(true)
  const box = new T.Box3().setFromObject(stage, true)
  const mid = box.getCenter(new T.Vector3()), r = box.getSize(new T.Vector3()).length() / 2
  camera.fov = v.fov ?? 28
  camera.aspect = w / h
  camera.clearViewOffset()
  const tan = Math.tan(T.MathUtils.degToRad(camera.fov) / 2)
  const dots = boxCorners(box).map(p => p.sub(mid))
  // отъезжаем, пока самый крупный габарит не займёт нужную долю кадра
  let d = r / tan
  for (let i = 0; i < 30; i++) {
    const s = Math.max(...dots.map(p => Math.max(Math.abs(p.x) / (camera.aspect), Math.abs(p.y)) / ((d - p.z) * tan)))
    d *= s / (v.fill ?? 0.8)
  }
  camera.position.set(mid.x, mid.y, mid.z + d)
  camera.near = Math.max(0.05, d - r * 1.5); camera.far = d + r * 1.5
  if (v.zoom) camera.setViewOffset(w * v.zoom[2], h * v.zoom[2], w * (v.zoom[0] * v.zoom[2] - 0.5), h * (v.zoom[1] * v.zoom[2] - 0.5), w, h)
  camera.updateProjectionMatrix()
  camera.updateMatrixWorld(true)
  for (const [l, dir] of [[key, KEY], [fill, FILL]] as const) { l.position.copy(mid).addScaledVector(dir, r * 3); l.target.position.copy(mid); l.updateMatrixWorld(); l.target.updateMatrixWorld() }
  for (const [l, dir, power] of [[glow, GLOW, now.glow], [wash, WASH, now.wash]] as const) {
    const far = r * 2.6
    l.position.copy(mid).addScaledVector(dir, far)
    l.target.position.copy(mid)
    l.intensity = power * far * far
    l.shadow.camera.near = far - r * 1.2; l.shadow.camera.far = far + r * 1.2
    l.shadow.normalBias = Math.max(0.008, r * 0.016)   // тексель тени растёт вместе с деталью
    l.shadow.camera.updateProjectionMatrix()
    l.updateMatrixWorld(); l.target.updateMatrixWorld()
  }
  key.shadow.normalBias = Math.max(0.006, r * 0.008)
  const s = key.shadow.camera
  s.left = s.bottom = -r; s.right = s.top = r; s.near = r; s.far = r * 5
  s.updateProjectionMatrix()
}

function paint(v: View, x: number, y: number, w: number, h: number) {
  const l = { ...light, ...v.light }
  pose(v, w, h, l)
  scene.environment = sky(l)
  scene.environmentIntensity = l.env
  key.intensity = l.key; fill.intensity = l.fill
  key.castShadow = l.shadows
  const t = room(w, h)
  gl.setRenderTarget(t.hdr)
  gl.setClearColor(0x000000, 1)
  gl.clear()
  gl.render(scene, camera)
  let source = t.hdr
  t.mips.forEach((m, i) => { const u = down.uniforms; u.uSource.value = source.texture; u.uTexel.value.set(1 / source.width, 1 / source.height); u.uFirst.value = i ? 0 : 1; down.draw(gl, m); source = m })
  for (let i = t.ups.length - 1; i >= 0; i--) { const u = up.uniforms; u.uSource.value = source.texture; u.uBase.value = t.mips[i].texture; u.uTexel.value.set(1 / source.width, 1 / source.height); up.draw(gl, t.ups[i]); source = t.ups[i] }
  film.uniforms.uHdr.value = t.hdr.texture; film.uniforms.uBloom.value = source.texture; film.uniforms.uSize.value.set(w, h); film.uniforms.uExposure.value = l.exposure
  gl.setRenderTarget(null)
  gl.setViewport(x, y, w, h)
  gl.setScissor(x, y, w, h)
  gl.setScissorTest(true)
  film.draw(gl, null)
  gl.setScissorTest(false)
}

let warm = false

/** Несколько ракурсов сеткой на одном холсте. */
async function show(views: View[], cols = Math.ceil(Math.sqrt(views.length))) {
  const W = innerWidth, H = innerHeight, rows = Math.ceil(views.length / cols), w = Math.floor(W / cols), h = Math.floor(H / rows)
  gl.setPixelRatio(1)
  gl.setSize(W, H, true)
  gl.setRenderTarget(null)
  gl.clear()
  // второй проход нужен первому кадру: шейдеры собираются в фоне, картинки ещё едут в видеопамять
  for (let pass = 0; pass < 2; pass++) {
    views.forEach((v, i) => paint(v, (i % cols) * w, H - (Math.floor(i / cols) + 1) * h, w, h))
    if (!warm) await gl.compileAsync(scene, camera)
    await new Promise(r => setTimeout(r, warm ? 30 : 700))
    warm = true
  }
  const e = gl.getContext().getError()
  return `кадр ${W}x${H}, вызовов ${gl.info.render.calls}, треугольников ${gl.info.render.triangles}${e ? `, ошибка GL ${e}` : ''}`
}

/** Что лежит в файле: узлы, материалы, треугольники, габариты. */
function census() {
  return [...parts].map(([name, o]) => {
    let tris = 0, calls = 0
    const looks = new Set<string>(), nodes: string[] = []
    o.traverse(c => { const m = c as T.Mesh; if (m.isMesh) { calls++; tris += (m.geometry.index?.count ?? 0) / 3; looks.add((m.material as T.Material).name) } else if (c !== o) nodes.push(c.name) })
    o.position.set(0, 0, 0); o.rotation.set(0, 0, 0); o.updateMatrixWorld(true)
    const b = new T.Box3().setFromObject(o, true), s = b.getSize(new T.Vector3()).multiplyScalar(100), c = b.getCenter(new T.Vector3()).multiplyScalar(100)
    return `${name}: ${tris} тр., ${calls} выз., ${s.toArray().map(x => x.toFixed(1)).join(' x ')} мм, центр ${c.toArray().map(x => x.toFixed(1)).join(', ')}; узлы ${nodes.join(', ')}; материалы ${[...looks].join(', ')}`
  }).join('\n')
}

Object.assign(window, { twin: { show, load, census, light, parts, scene, camera, gl, T, ready: load() } })
