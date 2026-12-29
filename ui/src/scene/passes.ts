import * as T from 'three'
import common from './glsl/common.glsl?raw'
import screenVert from './glsl/screen.vert?raw'
import streaksFrag from './glsl/streaks.frag?raw'
import skyFrag from './glsl/sky.frag?raw'

export type Uniforms = Record<string, T.IUniform>

const triangle = new T.BufferGeometry()
triangle.setAttribute('position', new T.BufferAttribute(new Float32Array([-1, -1, 0, 3, -1, 0, -1, 3, 0]), 3))
const flat = new T.OrthographicCamera()

/** Один полноэкранный шейдер. */
export class Pass {
  readonly uniforms: Uniforms
  readonly material: T.RawShaderMaterial
  private readonly scene = new T.Scene()

  constructor(fragment: string, uniforms: Uniforms, options: T.ShaderMaterialParameters = {}) {
    this.uniforms = uniforms
    this.material = new T.RawShaderMaterial({ glslVersion: T.GLSL3, vertexShader: screenVert, fragmentShader: common + fragment, uniforms, depthTest: false, depthWrite: false, ...options })
    const mesh = new T.Mesh(triangle, this.material)
    mesh.frustumCulled = false
    this.scene.add(mesh)
  }

  draw(gl: T.WebGLRenderer, target: T.WebGLRenderTarget | null, face?: number) {
    gl.setRenderTarget(target, face)
    gl.render(this.scene, flat)
  }

  /** Собрать шейдер заранее, не останавливая страницу. */
  compile(gl: T.WebGLRenderer) { return gl.compileAsync(this.scene, flat) }

  dispose() { this.material.dispose() }
}

export function buffer(w: number, h: number, options: T.RenderTargetOptions = {}) {
  return new T.WebGLRenderTarget(w, h, { type: T.HalfFloatType, format: T.RGBAFormat, minFilter: T.LinearFilter, magFilter: T.LinearFilter, depthBuffer: false, generateMipmaps: false, colorSpace: T.NoColorSpace, ...options })
}

/** Рисунок газа считается видеокартой один раз при запуске. */
export function paintStreaks(gl: T.WebGLRenderer) {
  const target = buffer(2048, 1024, { minFilter: T.LinearMipmapLinearFilter, generateMipmaps: true, wrapS: T.RepeatWrapping, wrapT: T.ClampToEdgeWrapping, anisotropy: gl.capabilities.getMaxAnisotropy() })
  const pass = new Pass(streaksFrag, {})
  pass.draw(gl, target)
  pass.dispose()
  return target.texture
}

export function paintSky(gl: T.WebGLRenderer) {
  const target = new T.WebGLCubeRenderTarget(512, { type: T.HalfFloatType, format: T.RGBAFormat, minFilter: T.LinearFilter, magFilter: T.LinearFilter, generateMipmaps: false, depthBuffer: false })
  const pass = new Pass(skyFrag, { uFace: { value: 0 } })
  for (let face = 0; face < 6; face++) {
    pass.uniforms.uFace.value = face
    pass.draw(gl, target as unknown as T.WebGLRenderTarget, face)
  }
  pass.dispose()
  return target.texture
}

/** Цвет раскалённого тела от 1000 до 40000 K: закон Планка, свёрнутый с чувствительностью глаза. */
export function heatmap() {
  const n = 512
  const data = new Float32Array(n * 4)
  const lobe = (l: number, mu: number, a: number, b: number) => Math.exp(-0.5 * ((l - mu) / (l < mu ? a : b)) ** 2)
  for (let i = 0; i < n; i++) {
    const kelvin = 1000 * 40 ** (i / (n - 1))
    let [x, y, z] = [0, 0, 0]
    for (let l = 380; l <= 780; l += 5) {
      const p = 1 / (l ** 5 * (Math.exp(1.4387769e7 / (l * kelvin)) - 1))
      x += p * (1.056 * lobe(l, 599.8, 37.9, 31) + 0.362 * lobe(l, 442, 16, 26.7) - 0.065 * lobe(l, 501.1, 20.4, 26.2))
      y += p * (0.821 * lobe(l, 568.8, 46.9, 40.5) + 0.286 * lobe(l, 530.9, 16.3, 31.1))
      z += p * (1.217 * lobe(l, 437, 11.8, 36) + 0.681 * lobe(l, 459, 26, 13.8))
    }
    const rgb = [3.2406 * x - 1.5372 * y - 0.4986 * z, -0.9689 * x + 1.8758 * y + 0.0415 * z, 0.0557 * x - 0.204 * y + 1.057 * z].map(c => Math.max(c, 0))
    const top = Math.max(...rgb)
    rgb.forEach((c, k) => { data[i * 4 + k] = c / top })
    data[i * 4 + 3] = 1
  }
  const t = new T.DataTexture(T.DataUtils ? toHalf(data) : data, n, 1, T.RGBAFormat, T.HalfFloatType)
  t.minFilter = t.magFilter = T.LinearFilter
  t.needsUpdate = true
  return t
}

function toHalf(data: Float32Array) {
  const half = new Uint16Array(data.length)
  for (let i = 0; i < data.length; i++) half[i] = T.DataUtils.toHalfFloat(data[i])
  return half
}
