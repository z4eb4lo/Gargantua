in vec3 vWorld;
in vec3 vNormal;
in vec3 vLocal;
in vec4 vLook;
in vec4 vKind;
in float vBehind;
out vec4 frag;
uniform sampler2D uHole;
uniform vec3 uEye;
uniform float uHeat;
uniform float uTime;

float lump(vec3 p) {
  vec3 b = floor(p), f = p - b;
  ivec3 i = ivec3(b) + 1000;
  vec3 u = f * f * (3.0 - 2.0 * f);
  float r[8];
  for (int k = 0; k < 8; k++) r[k] = hash3(i + ivec3(k & 1, (k >> 1) & 1, k >> 2)).x;
  return mix(mix(mix(r[0], r[1], u.x), mix(r[2], r[3], u.x), u.y), mix(mix(r[4], r[5], u.x), mix(r[6], r[7], u.x), u.y), u.z);
}

float rough(vec3 p) { return lump(p) * 0.55 + lump(p * 2.3 + 7.1) * 0.29 + lump(p * 5.1 + 3.7) * 0.16; }

void main() {
  float selected = vLook.x, hover = vLook.y, heat = vLook.z, seen = vLook.w;
  vec3 seed = vec3(vKind.x * 17.0, vKind.x * 5.0, vKind.x * 11.0);
  vec3 n = normalize(vNormal), eye = normalize(uEye - vWorld);
  float r = length(vWorld);
  vec3 sun = -vWorld / r;
  vec3 p = vLocal * 3.4 + seed;
  bool giant = vKind.y > 1.5, ice = vKind.y > 0.5 && !giant;

  float grit = rough(p);
  if (!giant) {
    const float e = 0.06;
    vec3 slope = vec3(rough(p + vec3(e, 0, 0)), rough(p + vec3(0, e, 0)), rough(p + vec3(0, 0, e))) - grit;
    n = normalize(n - slope / e * 0.34);
  }

  vec3 albedo;
  if (giant) {
    // Холодный гигант: полосы облаков, как у Юпитера, только тусклые и ржавые.
    float swirl = lump(vLocal * vec3(2.0, 6.0, 2.0) + seed) - 0.5;
    float band = sin((vLocal.y + swirl * 0.16) * 13.0 + vKind.x * 6.0) * 0.5 + 0.5;
    albedo = mix(vec3(0.11, 0.09, 0.085), vec3(0.32, 0.25, 0.20), band * 0.75 + 0.25 * lump(vLocal * vec3(4.0, 22.0, 4.0) + seed));
  } else if (ice) albedo = mix(vec3(0.16, 0.22, 0.30), vec3(0.42, 0.52, 0.62), grit * grit * 1.4);
  else albedo = mix(vec3(0.050, 0.046, 0.044), vec3(0.21, 0.185, 0.165), grit * grit * 1.5);

  // Диск светит широкой полосой, а не точкой, поэтому граница тени мягкая.
  float lit = smoothstep(-0.30, 0.95, dot(n, sun));
  vec3 glow = mix(vec3(1.0, 0.62, 0.32), vec3(0.62, 0.80, 1.0), uHeat) * (170.0 / (r * r + 20.0)) * (1.0 + 0.8 * uHeat);
  vec3 c = albedo * glow * lit * lit * 2.3;
  c += albedo * vec3(0.055, 0.075, 0.12) * (0.6 + 0.4 * n.y);
  float edge = pow(1.0 - max(dot(n, eye), 0.0), 3.0);
  c += edge * (vec3(0.020, 0.026, 0.040) + glow * 0.045 * smoothstep(-0.7, 0.4, dot(n, sun)));

  // Выбранное уже тлеет изнутри: трещины с жаром.
  float wide = 1.0 - abs(lump(p * 0.62 + 31.0 + grit * 0.5) * 2.0 - 1.0), thin = 1.0 - abs(lump(p * 1.5 + 57.0 + grit * 0.4) * 2.0 - 1.0);
  float crack = 1.5 * pow(wide, 26.0) + 0.16 * pow(wide, 6.0) + 0.7 * pow(thin, 34.0) * smoothstep(0.35, 0.65, grit);
  float breath = 0.82 + 0.18 * sin(uTime * 1.3 + vKind.x * 40.0);
  vec3 ember = mix(vec3(1.0, 0.36, 0.09), vec3(0.45, 0.72, 1.0), uHeat);
  if (giant) c += ember * selected * edge * 1.6;
  else c += (ember * crack * 2.6 + ember * ember * 0.05) * selected * breath;
  c += edge * hover * vec3(1.0, 0.86, 0.68) * 1.5 + albedo * hover * 0.5;

  // Падающее раскаляется добела и теряет края: у горизонта это уже не камень, а сгусток света.
  // У круглого тела косинус спадает только у самой кромки, поэтому мягкий профиль даёт его высокая степень.
  float face = max(dot(normalize(vNormal), eye), 1e-4), melt = smoothstep(0.02, 0.5, heat), core = pow(face, 4.0);
  vec3 plasma = mix(vec3(1.5, 0.40, 0.07), mix(vec3(6.5, 4.4, 2.7), vec3(3.4, 5.0, 7.4), uHeat), heat * core);
  c = mix(c, plasma * mix(0.4 + 1.2 * grit, 1.0, melt), melt);
  float soft = pow(face, 5.0 * melt);

  float through = vBehind > 0.0 ? texelFetch(uHole, ivec2(gl_FragCoord.xy), 0).a : 1.0;
  float a = seen * through * soft;
  if (a < 0.004) discard;
  frag = vec4(c * a, a * (1.0 - 0.92 * melt));
}
