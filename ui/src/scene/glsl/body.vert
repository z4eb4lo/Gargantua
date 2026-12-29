precision highp float;
in vec3 position;
in vec3 normal;
in mat4 instanceMatrix;
in vec4 aLook;  // выбран, под курсором, жар, видимость
in vec4 aKind;  // зерно, вид (0 камень, 1 лёд, 2 гигант), радиус, вытянутость
uniform mat4 viewMatrix;
uniform mat4 projectionMatrix;
out vec3 vWorld;
out vec3 vNormal;
out vec3 vLocal;
out vec4 vLook;
out vec4 vKind;
out float vBehind;

/// Свет от тел за дырой огибает её, поэтому они выглядывают из-за края, а не прячутся.
vec3 bend(vec3 v) {
  vec3 hole = viewMatrix[3].xyz;
  float near = length(hole);
  vec3 axis = hole / near;
  float z = dot(v, axis), behind = max(z - near, 0.0);
  vec3 side = v - axis * z;
  float b = max(length(side) / z, 1e-4);
  float ring = 2.0 * behind / (near * z);
  vBehind = z - near;
  return axis * z + side * (0.5 * (b + sqrt(b * b + 4.0 * ring)) / b);
}

void main() {
  // Раскаляясь, глыба оплывает в гладкую каплю.
  float melt = smoothstep(0.02, 0.5, aLook.z);
  vec3 drop = normalize(position);
  vec4 w = instanceMatrix * vec4(mix(position, drop * 0.84, melt), 1.0);
  // Вытянутое тело ложится вдоль орбиты дугой, а не торчит палкой.
  if (aKind.w > 0.01) {
    vec3 o = instanceMatrix[3].xyz, d = w.xyz - o;
    float far = length(o.xz);
    vec3 away = vec3(o.x, 0.0, o.z) / far, along = vec3(-away.z, 0.0, away.x);
    float turn = dot(d, along) / far;
    vec3 arc = (away * cos(turn) + along * sin(turn)) * (far + dot(d, away)) + vec3(0.0, w.y, 0.0);
    w.xyz = mix(w.xyz, arc, smoothstep(0.0, 0.3, aKind.w));
  }
  vWorld = w.xyz;
  // Масштаб неравномерный (тело тянет в нить), поэтому нормаль через обратные длины осей.
  mat3 m = mat3(instanceMatrix);
  vec3 s = vec3(dot(m[0], m[0]), dot(m[1], m[1]), dot(m[2], m[2]));
  vNormal = normalize(m * (mix(normal, drop, melt) / s));
  vLocal = position;
  vLook = aLook;
  vKind = aKind;
  gl_Position = projectionMatrix * vec4(bend((viewMatrix * w).xyz), 1.0);
}
