in vec2 vUv;
out vec4 frag;
uniform sampler2D uScene;
uniform vec2 uAspect;   // ширина и высота кадра в долях половины высоты
uniform vec2 uTarget;   // куда летит, в тех же долях от центра кадра
uniform float uTime;    // секунды от старта
uniform float uImpact;  // секунда удара
uniform float uRank;    // 0 голубая, 1 лиловая, 2 золотая
uniform float uPixel;   // размер точки экрана в долях половины высоты
uniform vec3 uTint;

float value(vec2 p) {
  vec2 i = floor(p), f = p - i;
  f = f * f * (3.0 - 2.0 * f);
  ivec2 k = ivec2(i);
  float a = hash3(ivec3(k, 3)).x, b = hash3(ivec3(k + ivec2(1, 0), 3)).x, c = hash3(ivec3(k + ivec2(0, 1), 3)).x, d = hash3(ivec3(k + ivec2(1), 3)).x;
  return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
}

float dot2(vec2 v) { return dot(v, v); }

// Одна комета. Летит по дуге большого круга, которая кончается в цели: хвост изогнут, а координаты вдоль и поперёк остаются простыми.
vec3 comet(vec2 p, float t, float impact, float heading, float turn, float size, float seed) {
  if (t < 0.0) return vec3(0.0);
  vec2 dir = vec2(cos(heading), sin(heading)), side = vec2(-dir.y, dir.x) * turn;
  const float radius = 3.4;
  vec2 q = p - side * radius;
  float flight = min(t / impact, 1.0), gone = max(t - impact, 0.0);
  float togo = 2.4 * (1.0 - flight * (0.62 + 0.38 * flight));          // разгон к цели
  float arc = atan(-dot(q, dir), -dot(q, side)) * radius;              // путь до цели вдоль дуги
  float along = arc - togo, across = (length(q) - radius) * turn;      // от головы назад
  float shown = smoothstep(0.0, 0.18, t);

  vec3 hot = vec3(0.70, 0.85, 1.0);
  // Цвет вспыхивает у головы на середине пути и бежит по хвосту назад.
  float reveal = smoothstep(0.0, 0.6, (t - impact * 0.42) * 5.0 - max(along, 0.0));
  vec3 tint = mix(hot, uTint, reveal);

  float back = max(along, 0.0);
  float tail = exp(-back * 1.15) * exp(-gone * 8.5) * smoothstep(-0.004, 0.012, along);
  float width = size * (0.010 + 0.050 * pow(back, 0.62)) * (1.0 - 0.6 * min(gone * 3.0, 1.0));
  float x = across / width;
  float strands = 0.62 * value(vec2(x * 1.9 + seed * 9.0, arc * 1.1 + t * 1.3)) + 0.38 * value(vec2(x * 5.0 - seed * 5.0, arc * 2.3 + t * 2.1));
  strands = strands * strands * strands * 4.2;
  vec3 c = tint * tail * exp(-x * x * 0.55) * (0.10 + strands) * 1.5;                     // светящийся газ прядями
  c += mix(tint, vec3(1.0), 0.75) * tail * exp(-x * x * 26.0) * exp(-back * 1.9) * 5.0;   // раскалённая жила
  c += tint * tail * exp(-abs(x) * 1.15) * 0.10;                                           // мягкий ореол

  // Искры срываются и остаются висеть там, где их обронили.
  for (int i = 0; i < 3; i++) {
    float k = float(i), cells = 9.0 + 7.0 * k, rows = 7.0 + 4.0 * k;
    float spread = size * (0.03 + 0.30 * back + 0.05 * k);
    vec2 g = vec2(arc * cells, across / spread * rows * 0.5 + 40.0 * k + seed * 17.0);
    vec3 h = hash3(ivec3(floor(g), i + 11));
    vec2 o = (fract(g) - 0.2 - 0.6 * h.xy) * vec2(1.0 / cells, 2.0 * spread / rows);
    float dot_ = min((0.8 + 1.3 * h.y) * max(uPixel, 0.0016) * 1.2, 0.36 * spread / rows);
    float keep = step(1.0 - 0.20 - 0.14 * uRank, h.z) * smoothstep(1.0, 0.25, abs(across) / spread);
    float twinkle = 0.5 + 0.5 * sin(t * (16.0 + 22.0 * h.x) + h.y * 50.0);
    c += mix(tint, vec3(1.0), 0.35) * keep * exp(-dot2(o) / (dot_ * dot_)) * smoothstep(0.0, 0.05, along) * exp(-back * 1.1) * exp(-gone * 2.6) * twinkle * (5.0 + 4.0 * uRank);
  }

  // Голова с лучами, как звезда в телескопе.
  float a = togo / radius;
  vec2 r = abs(p - side * radius * (1.0 - cos(a)) + dir * radius * sin(a));
  float glow = 0.00030 / (dot2(r) / (size * size) + 0.00010);
  float rays = exp(-r.x * 420.0 / size) * exp(-r.y * 9.0 / size) + exp(-r.y * 420.0 / size) * exp(-r.x * 5.0 / size);
  c += mix(vec3(1.0), tint, 0.30) * (glow * 1.4 + rays * 3.4 * (0.55 + 0.75 * reveal)) * exp(-gone * 16.0);
  return c * shown;
}

void main() {
  vec2 p = (vUv * 2.0 - 1.0) * uAspect - uTarget;
  float t = uTime, tau = t - uImpact, d = length(p);
  vec2 out_ = p / max(d, 1e-4);

  // Удар расходится гравитационной волной: она сдвигает сам свет, звёзды и газ колышутся.
  vec3 c;
  float reach = 0.0, near = 0.0;
  if (tau > 0.0) {
    float r = 0.10 + 2.9 * (1.0 - exp(-1.15 * tau)), w = 0.050 + 0.085 * tau, power = exp(-1.35 * tau);
    reach = (d - r) / w;
    float second = (d - r * 0.62) / (w * 0.8);
    float push = (reach * exp(-reach * reach) + 0.35 * second * exp(-second * second)) * 0.085 * power;
    near = exp(-reach * reach * 60.0) * power;
    vec2 shift = out_ * push / uAspect * 0.5;
    c = vec3(texture(uScene, vUv - shift * 0.80).r, texture(uScene, vUv - shift).g, texture(uScene, vUv - shift * 1.22).b);
    c *= max(0.0, 1.0 + push * 11.0);
  } else c = texture(uScene, vUv).rgb;

  if (tau < 1.2) {
    c += comet(p, t, uImpact, -2.62, 1.0, 1.0, 0.1);
    if (uRank > 0.5) c += comet(p, t - 0.22, uImpact, -2.05, 1.0, 0.42, 0.5) * 0.8;
    // У золотой есть свита: сходятся в ту же точку с разных сторон.
    if (uRank > 1.5) {
      c += comet(p, t - 0.13, uImpact, -2.98, -1.0, 0.46, 0.8) * 0.85;
      c += comet(p, t - 0.34, uImpact, -0.95, -1.0, 0.34, 0.3) * 0.7;
      c += comet(p, t - 0.42, uImpact, 2.72, 1.0, 0.30, 0.9) * 0.7;
    }
  }
  if (tau > 0.0) {
    c += mix(uTint, vec3(1.0), 0.45) * near * 0.30 * (0.45 + 0.9 * value(vec2(atan(p.y, abs(p.x)) * 5.0 + 9.0, tau)));
    c += uTint * 0.05 * exp(-3.2 * tau) / (d * d + 0.05);
    // Блик вдоль горизонта кадра, как в плёночной оптике.
    c += mix(uTint, vec3(1.0), 0.4) * exp(-abs(p.y) * (90.0 + 160.0 * tau)) * exp(-abs(p.x) * 1.1) * exp(-3.6 * tau) * 2.2;
    // Искры разлетаются, вытянутые скоростью, и оседают точками.
    float a = atan(p.y, p.x) / TAU + 0.5;
    for (int i = 0; i < 4; i++) {
      float k = float(i), lanes = 58.0 + 37.0 * k, lane = floor(a * lanes);
      vec3 h = hash3(ivec3(int(lane), i + 31, int(uRank))), e = hash3(ivec3(int(lane), i + 71, 5));
      float speed = 0.9 + 2.1 * h.y, far = (0.30 + 2.0 * h.x * h.x) * (1.0 - exp(-speed * tau)) + 0.05;
      float ang = ((lane + 0.25 + 0.5 * h.z) / lanes - 0.5) * TAU;
      vec2 ray = vec2(cos(ang), sin(ang)), o = p - ray * far + vec2(0.0, 0.07 * tau * tau);
      float size = (0.7 + 1.2 * e.x * e.x) * max(uPixel, 0.0016) * 1.25, streak = 1.0 + 26.0 * exp(-speed * tau * 1.6);
      vec2 l = vec2(dot(o, ray) / streak, dot(o, vec2(-ray.y, ray.x))) / size;
      float twinkle = 0.55 + 0.45 * sin(t * (12.0 + 22.0 * e.y) + e.z * 40.0);
      c += mix(uTint, vec3(1.0), 0.35) * step(e.z, 0.26 + 0.17 * uRank) * (0.3 + 0.9 * h.x) * exp(-dot2(l)) * exp(-(0.55 + 0.9 * h.y) * tau) * twinkle * (4.0 + 3.5 * uRank);
    }
  }
  frag = vec4(c, 1.0);
}
