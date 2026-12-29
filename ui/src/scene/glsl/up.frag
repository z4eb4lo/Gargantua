in vec2 vUv;
out vec4 frag;
uniform sampler2D uSource;
uniform sampler2D uBase;
uniform vec2 uTexel;
uniform float uSpread;

vec3 tap(vec2 o) { return texture(uSource, vUv + o * uTexel).rgb; }

void main() {
  vec3 s = tap(vec2(0)) * 4.0
    + (tap(vec2(1, 0)) + tap(vec2(-1, 0)) + tap(vec2(0, 1)) + tap(vec2(0, -1))) * 2.0
    + tap(vec2(1, 1)) + tap(vec2(-1, 1)) + tap(vec2(1, -1)) + tap(vec2(-1, -1));
  frag = vec4(mix(texture(uBase, vUv).rgb, s / 16.0, uSpread), 1.0);
}
