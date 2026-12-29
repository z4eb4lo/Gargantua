in vec2 vUv;
out vec4 frag;
uniform sampler2D uSource;
uniform vec2 uTexel;
uniform float uFirst;

vec3 tap(vec2 o) { return texture(uSource, vUv + o * uTexel).rgb; }
float calm(vec3 c) { return uFirst > 0.5 ? 1.0 / (1.0 + luma(c)) : 1.0; }

void main() {
  vec3 a = tap(vec2(-2, 2)), b = tap(vec2(0, 2)), c = tap(vec2(2, 2));
  vec3 d = tap(vec2(-2, 0)), e = tap(vec2(0)), f = tap(vec2(2, 0));
  vec3 g = tap(vec2(-2, -2)), h = tap(vec2(0, -2)), i = tap(vec2(2, -2));
  vec3 j = tap(vec2(-1, 1)), k = tap(vec2(1, 1)), l = tap(vec2(-1, -1)), m = tap(vec2(1, -1));
  vec3 q0 = (j + k + l + m) * 0.25, q1 = (a + b + d + e) * 0.25, q2 = (b + c + e + f) * 0.25, q3 = (d + e + g + h) * 0.25, q4 = (e + f + h + i) * 0.25;
  float w0 = 0.5 * calm(q0), w1 = 0.125 * calm(q1), w2 = 0.125 * calm(q2), w3 = 0.125 * calm(q3), w4 = 0.125 * calm(q4);
  frag = vec4((q0 * w0 + q1 * w1 + q2 * w2 + q3 * w3 + q4 * w4) / (w0 + w1 + w2 + w3 + w4), 1.0);
}
