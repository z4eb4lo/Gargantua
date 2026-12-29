in vec3 vTint;
in float vBehind;
out vec4 frag;
uniform sampler2D uHole;

void main() {
  vec2 q = gl_PointCoord * 2.0 - 1.0;
  float a = exp(-dot(q, q) * 3.2) - 0.04;
  if (a <= 0.0) discard;
  if (vBehind > 0.0) a *= texelFetch(uHole, ivec2(gl_FragCoord.xy), 0).a;
  frag = vec4(vTint * a, 0.0);
}
