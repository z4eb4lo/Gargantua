in vec2 vUv;
out vec4 frag;
uniform sampler2D uHdr;
uniform sampler2D uBloom;
uniform vec2 uSize;
uniform float uSeed;
uniform float uExposure;
uniform float uDim;
uniform float uFlash;
uniform vec3 uFlashTint;

// Плёночная кривая: тёплые света уходят через золото в сливочно-белый.
vec3 film(vec3 x) {
  x = mat3(0.59719, 0.07600, 0.02840, 0.35458, 0.90834, 0.13383, 0.04823, 0.01566, 0.83777) * x;
  x = (x * (x + 0.0245786) - 0.000090537) / (x * (0.983729 * x + 0.4329510) + 0.238081);
  x = mat3(1.60475, -0.10208, -0.00327, -0.53108, 1.10813, -0.07276, -0.07367, -0.00605, 1.07602) * x;
  return pow(clamp(x, 0.0, 1.0), vec3(1.0 / 2.2));
}
void main() {
  vec3 c = mix(texture(uHdr, vUv).rgb, texture(uBloom, vUv).rgb, 0.115);
  vec2 p = vUv - 0.5;
  c *= 1.0 - 0.42 * smoothstep(0.32, 0.86, length(p * vec2(1.0, 0.86)));
  c = c * uDim + uFlash * uFlashTint;
  c = film(c * uExposure);
  // Зерно прячет ступеньки в почти чёрном и делает картинку плёночной.
  vec3 n = hash3(ivec3(gl_FragCoord.xy, int(uSeed))) - 0.5;
  c += n * (1.3 / 255.0 + 0.010 * (1.0 - smoothstep(0.0, 0.7, luma(c))));
  frag = vec4(c, 1.0);
}
