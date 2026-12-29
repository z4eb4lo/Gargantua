// Рисунок газа в диске: по горизонтали угол (замкнут), по вертикали логарифм радиуса.
// Считается один раз при запуске. Закручивает его уже шейдер дыры.
in vec2 vUv;
out vec4 frag;

float lattice(ivec2 c, vec2 f, int seed, int period) {
  c.x = ((c.x % period) + period) % period;
  float a = hash3(ivec3(c, seed)).x * TAU;
  return dot(vec2(cos(a), sin(a)), f);
}

float noise(vec2 p, int period, int seed) {
  vec2 b = floor(p), f = p - b;
  ivec2 i = ivec2(b);
  vec2 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
  return 1.45 * mix(
    mix(lattice(i, f, seed, period), lattice(i + ivec2(1, 0), f - vec2(1, 0), seed, period), u.x),
    mix(lattice(i + ivec2(0, 1), f - vec2(0, 1), seed, period), lattice(i + ivec2(1, 1), f - vec2(1, 1), seed, period), u.x), u.y);
}

float layers(vec2 p, int fx, float fy, int octaves, float gain, float lacunarity, int seed) {
  float sum = 0.0, amp = 1.0, norm = 0.0;
  for (int o = 0; o < octaves; o++) {
    sum += amp * noise(vec2(p.x * float(fx), p.y * fy + 17.3 * float(o)), fx, seed + o);
    norm += amp;
    amp *= gain; fx *= 2; fy *= lacunarity;
  }
  return sum / norm;
}

void main() {
  vec2 p = vUv;
  // Потоки не идеальные кольца: их мнёт крупная волна и рвёт мелкая турбулентность.
  float swell = noise(vec2(p.x * 2.0, p.y * 3.0), 2, 101);
  float churn = layers(p, 9, 5.0, 3, 0.55, 2.0, 120);
  vec2 q = vec2(p.x + 0.010 * churn, p.y + 0.050 * swell + 0.020 * churn);

  float streaks = layers(q, 3, 15.0, 7, 0.82, 1.92, 200);
  float hair = layers(q + vec2(0.0, 0.006 * churn), 4, 90.0, 3, 0.9, 2.0, 300);
  float clouds = layers(vec2(p.x + 0.02 * swell, p.y), 11, 3.2, 5, 0.58, 2.0, 400);
  float height = layers(q, 4, 6.0, 3, 0.6, 2.0, 500);

  frag = vec4(0.5 + 1.15 * streaks, 0.5 + 1.0 * hair, 0.5 + 0.9 * clouds, 0.5 + 0.9 * height);
}
