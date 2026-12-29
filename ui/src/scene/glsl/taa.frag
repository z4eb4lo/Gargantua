// Накопление: каждый кадр считается в пониженном разрешении со сдвигом на долю пикселя,
// а здесь соседние кадры складываются в один резкий. История едет вместе с дырой, поэтому полёт камеры не мажет.
in vec2 vUv;
out vec4 frag;
uniform sampler2D uNow;
uniform sampler2D uPast;
uniform vec2 uLow;
uniform vec2 uFull;
uniform vec2 uJitter;
uniform float uBlend;
uniform vec4 uTrack;  // центр дыры сейчас и в прошлом кадре, в долях экрана
uniform vec2 uTurn;   // масштаб и поворот прошлого кадра относительно нынешнего

vec3 squash(vec3 c) { return c / (1.0 + luma(c)); }
vec3 expand(vec3 c) { return c / max(1.0 - luma(c), 1e-3); }

void main() {
  vec2 at = vUv * uLow;
  ivec2 base = ivec2(floor(at - uJitter)), top = ivec2(uLow) - 1;
  float ratio = uFull.y / uLow.y;
  vec3 sum = vec3(0.0), m1 = vec3(0.0), m2 = vec3(0.0);
  float weight = 0.0, best = 0.0;
  for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++) {
    ivec2 c = clamp(base + ivec2(x, y), ivec2(0), top);
    vec3 s = squash(texelFetch(uNow, c, 0).rgb);
    vec2 d = vec2(c) + 0.5 + uJitter - at;
    float w = exp(-dot(d, d) * 2.6);
    best = max(best, exp(-dot(d, d) * ratio * ratio * 1.3));
    sum += s * w; weight += w;
    m1 += s; m2 += s * s;
  }
  vec3 now = sum / weight;
  vec3 mean = m1 / 9.0, dev = sqrt(max(m2 / 9.0 - mean * mean, 0.0));

  vec2 aspect = vec2(uFull.x / uFull.y, 1.0);
  vec2 rel = (vUv - uTrack.xy) * aspect;
  float cs = cos(uTurn.y), sn = sin(uTurn.y);
  vec2 past = uTrack.zw + mat2(cs, sn, -sn, cs) * rel * uTurn.x / aspect;
  if (uBlend >= 1.0 || any(lessThan(past, vec2(0.0))) || any(greaterThan(past, vec2(1.0)))) { frag = vec4(expand(now), 1.0); return; }

  vec3 old = squash(texture(uPast, past).rgb);
  old = clamp(old, mean - dev * 1.6 - 0.002, mean + dev * 1.6 + 0.002);
  float k = clamp(uBlend * mix(0.35, 1.6, best), 0.0, 1.0);
  frag = vec4(expand(mix(old, now, k)), 1.0);
}
