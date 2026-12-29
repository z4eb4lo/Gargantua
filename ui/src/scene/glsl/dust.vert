precision highp float;
in vec3 position;  // радиус, угол, высота
in vec3 aGrain;    // размер, яркость, зерно
uniform mat4 viewMatrix;
uniform mat4 projectionMatrix;
uniform float uTime;
uniform float uPixels;
uniform float uHeat;
uniform float uEscape;
out vec3 vTint;
out float vBehind;
float vAside;

vec3 bend(vec3 v) {
  vec3 hole = viewMatrix[3].xyz;
  float near = length(hole);
  vec3 axis = hole / near;
  float z = dot(v, axis), behind = max(z - near, 0.0);
  vec3 side = v - axis * z;
  float b = max(length(side) / max(z, 0.01), 1e-4);
  vBehind = z - near;
  vAside = length(side) * near / max(z, 0.01);
  return axis * z + side * (0.5 * (b + sqrt(b * b + 4.0 * (2.0 * behind / (near * max(z, 0.01))))) / b);
}

void main() {
  float r = position.x, bright = aGrain.y;
  float a = position.y + uTime * 2.2 * pow(r, -1.5);
  vec3 w = vec3(cos(a) * r, position.z, sin(a) * r);
  if (uEscape > 0.0) {
    // Излучение Хокинга: искры рождаются у горизонта и медленно улетают во все стороны.
    float age = fract(uTime * (0.020 + 0.035 * aGrain.z) + aGrain.z * 7.0);
    float lat = asin(clamp(position.z / 2.2, -1.0, 1.0)) * 1.2;
    vec3 dir = vec3(cos(a) * cos(lat), sin(lat), sin(a) * cos(lat));
    vec3 e = dir * (1.1 + 26.0 * age * age);
    w = mix(w, e, uEscape);
    bright = mix(bright, 2.6 * smoothstep(0.0, 0.06, age) * pow(1.0 - age, 2.2), uEscape);
    r = mix(r, length(e) + 6.0, uEscape);
  }
  vec3 v = bend((viewMatrix * vec4(w, 1.0)).xyz);
  gl_Position = projectionMatrix * vec4(v, 1.0);
  float size = aGrain.x * uPixels / max(-v.z, 0.5);
  gl_PointSize = clamp(size, 1.6, 26.0);
  // Крошка мельче пикселя не мерцает, а тускнеет.
  float faint = min(1.0, size / 1.6);
  vec3 warm = mix(vec3(1.0, 0.60, 0.30), vec3(0.58, 0.78, 1.0), uHeat);
  // Внутри чёрного круга написан текст: искры, летящие к нам, гаснут перед ним и загораются за краем тени.
  if (vBehind < 0.0) bright *= mix(1.0, smoothstep(2.5, 3.6, vAside), uEscape);
  vTint = warm * bright * faint * faint * (60.0 / (r * r + 60.0)) * (1.0 + uHeat);
}
