// Окружение, которое отражается в железе. Раскалённый диск слева сзади, как в самой сцене, и холодный софтбокс справа спереди.
varying vec3 v;
uniform vec3 uWarm, uCool;

float band(vec3 d, vec3 c, float roll, vec2 size, float inner) {
  vec3 r = normalize(cross(vec3(0.0, 1.0, 0.0), c)), u = cross(c, r);
  float z = dot(d, c);
  vec2 q = vec2(atan(dot(d, r), z), asin(clamp(dot(d, u), -1.0, 1.0)));
  q = mat2(cos(roll), -sin(roll), sin(roll), cos(roll)) * q / size;
  float k = length(q);
  return smoothstep(inner - 0.10, inner + 0.12, k) * (1.0 - smoothstep(0.55, 1.0, k)) * (0.82 + 0.18 * sin(k * 46.0)) * mix(1.0, 0.55, smoothstep(-1.0, 1.0, q.x));
}

float soft(vec3 d, vec3 c, vec2 size, float edge) {
  vec3 r = normalize(cross(vec3(0.0, 1.0, 0.0), c)), u = cross(c, r);
  float z = dot(d, c);
  if (z <= 0.0) return 0.0;
  vec2 q = abs(vec2(dot(d, r), dot(d, u)) / z), e = 1.0 - smoothstep(size - edge, size + edge, q);
  return e.x * e.y;
}

void main() {
  vec3 d = normalize(v);
  float ring = band(d, normalize(vec3(-0.80, 0.55, -0.62)), -0.42, vec2(1.60, 0.40), 0.20);
  vec3 c = uWarm * ring * 16.0 + vec3(1.0, 0.86, 0.68) * pow(ring, 3.0) * 8.0;
  c += uWarm * 1.10 * pow(max(dot(d, normalize(vec3(-0.80, 0.62, 0.10))) * 0.5 + 0.5, 0.0), 4.5);
  c += uWarm * soft(d, normalize(vec3(-0.80, 0.42, 0.70)), vec2(0.34, 0.62), 0.22) * 1.30;
  c += uCool * soft(d, normalize(vec3(0.74, 0.30, 0.78)), vec2(0.42, 0.52), 0.12) * 2.10;
  c += uCool * 0.045 * (0.6 + 0.4 * d.y) + vec3(0.006);
  gl_FragColor = vec4(c, 1.0);
}
