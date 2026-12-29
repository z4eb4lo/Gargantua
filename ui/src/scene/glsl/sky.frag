// Туманность и Млечный Путь на кубе низкого разрешения. Звёзды рисует шейдер дыры: им нужна точность.
in vec2 vUv;
out vec4 frag;
uniform int uFace;

float value(vec3 p, int seed) {
  vec3 b = floor(p), f = p - b;
  ivec3 i = ivec3(b) + seed * 131;
  vec3 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
  float r[8];
  for (int k = 0; k < 8; k++) r[k] = hash3(i + ivec3(k & 1, (k >> 1) & 1, k >> 2)).x;
  return mix(mix(mix(r[0], r[1], u.x), mix(r[2], r[3], u.x), u.y), mix(mix(r[4], r[5], u.x), mix(r[6], r[7], u.x), u.y), u.z);
}

float fbm(vec3 p, int seed) {
  float s = 0.0, a = 0.5;
  for (int o = 0; o < 6; o++) { s += a * value(p, seed + o); p = p * 2.03 + 3.1; a *= 0.5; }
  return s;
}

vec3 direction(vec2 s) {
  if (uFace == 0) return vec3(1.0, -s.y, -s.x);
  if (uFace == 1) return vec3(-1.0, -s.y, s.x);
  if (uFace == 2) return vec3(s.x, 1.0, s.y);
  if (uFace == 3) return vec3(s.x, -1.0, -s.y);
  if (uFace == 4) return vec3(s.x, -s.y, 1.0);
  return vec3(-s.x, -s.y, -1.0);
}

void main() {
  vec3 d = normalize(direction(vUv * 2.0 - 1.0));
  vec3 pole = normalize(vec3(0.42, 0.78, -0.46));
  float lat = dot(d, pole);
  vec3 w = d * 2.2 + 0.9 * vec3(fbm(d * 1.7, 1), fbm(d * 1.7 + 5.0, 2), fbm(d * 1.7 + 9.0, 3));

  float band = exp(-lat * lat * 11.0);
  float cloud = smoothstep(0.38, 0.86, fbm(w * 1.5, 10));
  float lane = smoothstep(0.44, 0.66, fbm(w * 2.6 + 3.0, 20)) * exp(-lat * lat * 34.0);
  float haze = smoothstep(0.50, 0.95, fbm(w * 0.9 + 11.0, 30));

  vec3 cold = vec3(0.17, 0.24, 0.42), warm = vec3(0.52, 0.34, 0.22), rose = vec3(0.34, 0.15, 0.20);
  vec3 c = band * (0.35 + cloud) * mix(cold, warm, smoothstep(0.35, 0.75, fbm(w * 1.1 + 21.0, 40)));
  c *= 1.0 - 0.86 * lane;
  c += haze * haze * mix(cold, rose, 0.5) * 0.45;
  frag = vec4(c, 1.0);
}
