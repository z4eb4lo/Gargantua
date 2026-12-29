// Железо поверх готовой сцены. Края смешиваются в сжатом свете, поэтому гладкие даже там, где кромка горит.
in vec2 vUv;
out vec4 frag;
uniform sampler2D uSource, uScene;

float top(vec3 c) { return max(c.r, max(c.g, c.b)); }

void main() {
  vec4 near = textureLod(uSource, vUv, 0.0);
  vec3 back = textureLod(uScene, vUv, 0.0).rgb;
  vec3 c = near.rgb + back / (1.0 + top(back)) * (1.0 - near.a);
  frag = vec4(c / max(1.0 - top(c), 0.02), 1.0);
}