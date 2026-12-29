// Чёрная дыра Шварцшильда. Радиус горизонта = 1. Каждый пиксель выпускает луч и ведёт его по искривлённому пространству.
out vec4 frag;

uniform vec2 uSize;
uniform vec2 uJitter;
uniform vec3 uCam;
uniform mat3 uBasis;
uniform vec2 uLens;
uniform vec2 uShift;
uniform float uTime;
uniform float uDither;
uniform sampler2D uStreaks;
uniform sampler2D uHeatmap;
uniform samplerCube uSky;
uniform float uHeat;
uniform float uGlow;
uniform float uFeed;
uniform float uJets;
uniform float uStars;
uniform float uReach;
uniform vec4 uSpots[6];

const float INNER = 2.55;
const float DOPPLER = 2.35;
const int STEPS = 150;

float OUTER;
float FAR;

vec3 blackbody(float kelvin) { return texture(uHeatmap, vec2(clamp(log2(kelvin / 1000.0) / 5.3219, 0.002, 0.998), 0.5)).rgb; }

float spin(float r) { return (1.15 + 0.9 * uHeat + 0.5 * uFeed) * pow(r, -1.5); }

/// Рисунок газа в точке диска. Дифференциальное вращение наматывало бы его бесконечно,
/// поэтому живут две копии со сдвигом по фазе и плавно подменяют друг друга.
vec4 gas(float r, float phi, vec2 along, vec2 across) {
  const float life = 26.0;
  float w = spin(r), shear = 1.5 * w / r;
  float span = log(OUTER / INNER);
  float v = log(r / INNER) / span;
  vec4 sum = vec4(0.0);
  float power = 0.0;
  for (int k = 0; k < 2; k++) {
    float phase = fract(uTime / life + 0.5 * float(k));
    float age = (phase - 0.5) * life;
    float weight = 1.0 - abs(2.0 * phase - 1.0);
    float u = (phi - w * age) / TAU + 0.37 * float(k) + floor(uTime / life + 0.5 * float(k)) * 0.618;
    // along и across: (dr, dphi) следа пикселя вдоль и поперёк луча.
    vec2 gx = vec2((along.y + shear * age * along.x) / TAU, along.x / (r * span));
    vec2 gy = vec2((across.y + shear * age * across.x) / TAU, across.x / (r * span));
    sum += weight * (textureGrad(uStreaks, vec2(u, v), gx, gy) - 0.5);
    power += weight * weight;
  }
  return 0.5 + sum / sqrt(power);
}

float erfc_(float x) { // дополнение функции ошибок, точности хватает глазу
  float t = 1.0 / (1.0 + 0.47047 * abs(x));
  float e = (0.3480242 * t - 0.0958798 * t * t + 0.7478556 * t * t * t) * exp(-x * x);
  return x >= 0.0 ? e : 2.0 - e;
}

struct Slab { vec3 glow; float tau; };

/// Диск это тонкое мятое полотно. Луч проходит от p до q и пересекает его целиком, частично или никак.
Slab sheet(vec3 p, vec3 q, vec3 dir, float foot) {
  Slab s = Slab(vec3(0.0), 0.0);
  float t0 = clamp(p.y / (abs(p.y - q.y) < 1e-6 ? 1e-6 : p.y - q.y), 0.0, 1.0);
  vec3 x = mix(p, q, t0);
  float r = length(x.xz);
  if (r < INNER * 0.97 || r > OUTER) return s;

  vec2 fd = normalize(dir.xz + 1e-6), fs = vec2(-fd.y, fd.x);
  float slope = max(abs(dir.y), 0.045);
  vec4 n; float rise, thick, phi, t;
  vec2 er, ep;
  // Первый заход узнаёт высоту полотна, второй попадает точно в него: так нити остаются резкими.
  for (int pass = 0; pass < 2; pass++) {
    r = length(x.xz);
    er = x.xz / r; ep = vec2(-er.y, er.x);
    phi = atan(x.z, x.x);
    vec2 along = vec2(dot(fd, er), dot(fd, ep) / r) * min(foot / slope, 0.12 * r);
    vec2 across = vec2(dot(fs, er), dot(fs, ep) / r) * foot;
    n = gas(r, phi, along, across);
    t = (r - INNER) / (OUTER - INNER);
    rise = (n.w - 0.5) * r * (0.010 + 0.030 * t);
    thick = r * (0.0035 + 0.009 * t * n.z);
    if (pass == 0) {
      float f0 = p.y - rise, f1 = q.y - rise;
      x = mix(p, q, clamp(f0 / (abs(f0 - f1) < 1e-6 ? 1e-6 : f0 - f1), 0.0, 1.0));
    }
  }
  float cover = 0.5 * abs(erfc_((p.y - rise) / thick) - erfc_((q.y - rise) / thick));
  if (cover < 0.003 || r < INNER || r > OUTER) return s;

  float rim = smoothstep(0.0, 0.035, t);
  float fade = 1.0 - smoothstep(0.22, 1.0, t + 0.42 * (n.z - 0.5) + 0.20 * (n.x - 0.5));
  float body = smoothstep(0.24 + 0.20 * t, 0.86, n.x + 0.34 * (n.y - 0.5));
  float hair = smoothstep(0.20, 0.80, n.y);
  float torn = mix(1.0, smoothstep(0.30, 0.66, n.z), smoothstep(0.12, 0.75, t));
  float density = rim * fade * torn * (0.95 * pow(1.0 - t, 1.7) + 0.03 + 0.7 * body) * mix(0.62, 1.0, hair);

  // Доплер и гравитационное красное смещение: газ, летящий на нас, ярче и горячее.
  float beta = min(sqrt(0.5 / (r - 1.0)), 0.6);
  float g = 1.22 * sqrt(max(1.0 - 1.5 / r, 0.02)) / (1.0 + dot(vec3(ep.x, 0.0, ep.y) * beta, dir));

  float kelvin = mix(5600.0, 21000.0, uHeat) * pow(INNER / r, 0.70) * (0.84 + 0.32 * n.y) * mix(1.0, g, 0.62);
  float power = pow(INNER / r, 2.45) * (0.24 + 1.25 * body * body) * (0.45 + 1.1 * hair) * pow(g, DOPPLER);

  // Проглоченное вспыхивает и размазывается по орбите.
  for (int i = 0; i < 6; i++) {
    if (uSpots[i].z <= 0.0) continue;
    float da = abs(mod(phi - uSpots[i].y + PI, TAU) - PI) * r, dr = r - uSpots[i].x;
    float blaze = uSpots[i].z * exp(-dr * dr / (0.05 + 0.02 * uSpots[i].x) - da * da / (uSpots[i].w * uSpots[i].w));
    power += blaze * 3.0;
    density += blaze * 0.6;
    kelvin += blaze * 5200.0;
  }

  s.glow = blackbody(kelvin) * mix(vec3(1.0), vec3(0.50, 0.78, 1.22), uHeat) * power * (5.4 + 9.0 * uHeat + 5.0 * uFeed) * uGlow;
  s.tau = density * 1.35 * cover / slope;
  return s;
}

/// Рыхлая дымка над полотном: мягкая, без нитей, даёт диску объём.
Slab haze(vec3 x, vec3 dir, float ds) {
  float r = length(x.xz);
  float t = (r - INNER) / (OUTER - INNER);
  if (t < 0.0 || t > 1.0) return Slab(vec3(0.0), 0.0);
  float h = r * (0.020 + 0.050 * t);
  vec4 n = gas(r, atan(x.z, x.x), vec2(0.10 * r, 0.02), vec2(0.02, 0.06));
  float y = x.y / h;
  float density = exp(-y * y) * smoothstep(0.0, 0.15, t) * (1.0 - smoothstep(0.35, 0.95, t)) * smoothstep(0.34, 0.80, n.z);
  float kelvin = mix(4300.0, 15000.0, uHeat) * pow(INNER / r, 0.70);
  return Slab(blackbody(kelvin) * mix(vec3(1.0), vec3(0.42, 0.70, 1.15), uHeat) * pow(INNER / r, 2.3) * (2.2 + 4.0 * uHeat) * uGlow, density * 0.42 / h * ds);
}
/// Точный интеграл гауссова столба шириной w вокруг оси вращения вдоль отрезка луча.
float column(float rho2, float s0, float len, float sk, float w) {
  return exp(-rho2 / (w * w)) * w / sk * 0.886 * (erfc_((s0 - len) * sk / w) - erfc_(s0 * sk / w));
}

/// Струи квазара: узкое слепящее ядро, вокруг него закрученная вуаль.
vec3 jet(vec3 a, vec3 d, float len) {
  float k = max(d.x * d.x + d.z * d.z, 1e-4), sk = sqrt(k);
  float s0 = -(a.x * d.x + a.z * d.z) / k;
  float y = a.y + d.y * clamp(s0, 0.0, len), h = abs(y);
  if (h < 0.9 || h > 80.0) return vec3(0.0);
  vec2 c = a.xz + d.xz * s0;
  float rho2 = dot(c, c), rise = smoothstep(0.9, 2.4, h);
  float turn = atan(c.y, c.x) * sign(y);
  float braid = 0.66 + 0.34 * sin(turn + h * 0.95 - uTime * 6.0) * exp(-h * 0.02);
  float pulse = 0.80 + 0.20 * sin(h * 0.55 - uTime * 4.2) * sin(h * 0.23 - uTime * 1.9);
  float wc = 0.050 + 0.008 * h, wm = 0.12 + 0.024 * h, wv = 0.24 + 0.062 * h;
  float strand = 0.45 + 0.55 * pow(0.5 + 0.5 * sin(turn * 2.0 - h * 1.35 + uTime * 7.0), 2.0);
  float core = column(rho2, s0, len, sk, wc) / wc * exp(-h * 0.110) * pulse;
  float mid = column(rho2, s0, len, sk, wm) / wm * exp(-h * 0.080) * strand;
  float veil = column(rho2, s0, len, sk, wv) / wv * exp(-h * 0.075) * braid;
  return (vec3(0.80, 0.92, 1.0) * core * 1.7 + vec3(0.30, 0.60, 1.0) * mid * 0.62 + vec3(0.12, 0.32, 1.0) * veil * 0.26) * rise * uJets;
}
/// Звёзды остаются точками, как бы пространство их ни растянуло: размер считаем в пикселях, а не в градусах.
vec3 starfield(vec3 d, vec3 dx, vec3 dy) {
  float gxx = dot(dx, dx), gyy = dot(dy, dy), gxy = dot(dx, dy);
  float det = gxx * gyy - gxy * gxy;
  if (!(det > 1e-20)) return vec3(0.0);
  float foot = sqrt(max(gxx, gyy));
  float plain = 2.0 * uLens.y / uSize.y;
  float zoom = clamp(plain * plain / sqrt(det), 0.15, 9.0);

  vec3 m = abs(d);
  int face; vec2 q; float major;
  if (m.x > m.y && m.x > m.z) { face = d.x > 0.0 ? 0 : 1; q = d.yz; major = m.x; }
  else if (m.y > m.z) { face = d.y > 0.0 ? 2 : 3; q = d.zx; major = m.y; }
  else { face = d.z > 0.0 ? 4 : 5; q = d.xy; major = m.z; }
  q /= major;

  vec3 sum = vec3(0.0);
  for (int layer = 0; layer < 3; layer++) {
    float cells = layer == 0 ? 26.0 : layer == 1 ? 74.0 : 168.0;
    float fade = 1.0 - smoothstep(0.10, 0.34, foot * cells * 0.5);
    if (fade <= 0.0) continue;
    vec2 g = (q * 0.5 + 0.5) * cells;
    ivec2 cell = ivec2(floor(g));
    vec3 h = hash3(ivec3(cell, face * 7 + layer * 53));
    vec3 h2 = hash3(ivec3(cell.yx, face * 13 + layer * 91 + 7));
    if (h.z > (layer == 0 ? 0.42 : 0.55)) continue;
    vec2 at = ((vec2(cell) + 0.14 + 0.72 * h.xy) / cells) * 2.0 - 1.0;
    vec3 s = m.x > m.y && m.x > m.z ? vec3(sign(d.x), at) : m.y > m.z ? vec3(at.y, sign(d.y), at.x) : vec3(at, sign(d.z));
    vec3 delta = normalize(s) - d;
    vec2 b = vec2(dot(delta, dx), dot(delta, dy));
    vec2 px = vec2(gyy * b.x - gxy * b.y, gxx * b.y - gxy * b.x) / det;
    float base = layer == 0 ? 2.4 : layer == 1 ? 0.52 : 0.15;
    float bright = base * (0.10 + 1.9 * pow(h2.x, 7.0) + 0.35 * h2.x * h2.x);
    float d2 = dot(px, px);
    float shine = exp(-d2 * 1.15) + 0.035 * bright * exp(-d2 * 0.10);
    sum += blackbody(mix(2900.0, 13500.0, h2.y * h2.y)) * bright * shine * fade;
  }
  return sum * zoom;
}

void main() {
  OUTER = uReach;
  FAR = max(OUTER * 1.6, 24.0);
  vec2 ndc = (gl_FragCoord.xy + uJitter) / uSize * 2.0 - 1.0;
  vec3 v = normalize(uBasis * vec3((ndc - uShift) * uLens, 1.0));
  vec3 p = uCam;
  float pixel = 2.0 * uLens.y / uSize.y;
  float grain = fract(52.9829189 * fract(dot(gl_FragCoord.xy + uDither * 5.588238, vec2(0.06711056, 0.00583715))));

  vec3 m = cross(p, v);
  float h2 = dot(m, m);
  float r2 = dot(p, p), r = sqrt(r2);
  vec3 a = -1.5 * h2 * p / (r2 * r2 * r);

  float clear = 1.0, path = 0.0;
  vec3 light = vec3(0.0);
  bool caught = false;
  int turns = 0;

  for (int i = 0; i < STEPS; i++) {
    float dt = r * mix(0.055, 0.115, smoothstep(1.3, 4.5, r));
    // Подходя к плоскости диска издалека, не перепрыгиваем её одним махом.
    vec3 q = p + v * dt + 0.5 * a * dt * dt;
    float q2 = dot(q, q), qr = sqrt(q2);
    vec3 b = -1.5 * h2 * q / (q2 * q2 * qr);
    vec3 w = v + 0.5 * (a + b) * dt;

    vec3 chord = q - p;
    float len = length(chord);
    vec3 dir = chord / len;

    // Образы высших порядков тоньше пикселя и дают только рябь по краю тени.
    if (p.y * q.y < 0.0 && ++turns > 2) { caught = true; break; }
    float lid = min(max(r, qr), OUTER) * 0.11;
    if (min(p.y, q.y) < lid && max(p.y, q.y) > -lid && min(r, qr) < OUTER * 1.02) {
      Slab s = sheet(p, q, dir, (path + 0.5 * len) * pixel);
      Slab f = haze(mix(p, q, grain), dir, len);
      float whole = s.tau + f.tau;
      if (whole > 1e-4) {
        float pass = exp(-whole);
        light += clear * (1.0 - pass) * (s.glow * s.tau + f.glow * f.tau) / whole;
        clear *= pass;
      }
    }    if (uJets > 0.001) light += clear * jet(p, dir, len);

    path += len;
    p = q; v = w; a = b; r = qr;
    if (r < 1.0) { caught = true; break; }
    if (clear < 0.006) break;
    if (r > FAR && dot(p, v) > 0.0) break;
  }

  vec3 d = normalize(v);
  vec3 dx = dFdx(d), dy = dFdy(d);
  if (r < 1.9) caught = true;
  if (!caught) {
    vec3 sky = texture(uSky, d).rgb * 0.020 + starfield(d, dx, dy);
    light += clear * sky * uStars;
  }
  if (any(isnan(light)) || any(isinf(light))) light = vec3(0.0);
  frag = vec4(min(light, vec3(60.0)), caught ? 0.0 : clear);
}
