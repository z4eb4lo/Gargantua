precision highp float;
precision highp int;
precision highp sampler2D;
precision highp samplerCube;

#define PI 3.14159265359
#define TAU 6.28318530718

uvec3 pcg3(uvec3 v) {
  v = v * 1664525u + 1013904223u;
  v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
  v ^= v >> 16u;
  v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
  return v;
}

vec3 hash3(ivec3 p) { return vec3(pcg3(uvec3(p))) * (1.0 / 4294967295.0); }

float luma(vec3 c) { return dot(c, vec3(0.2126, 0.7152, 0.0722)); }
