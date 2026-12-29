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
  vec4 w = instanceMatrix * vec4(position, 1.0);
  vWorld = w.xyz;
  // Масштаб неравномерный (тело тянет в нить), поэтому нормаль через обратные длины осей.
  mat3 m = mat3(instanceMatrix);
  vec3 s = vec3(dot(m[0], m[0]), dot(m[1], m[1]), dot(m[2], m[2]));
  vNormal = normalize(m * (normal / s));
  vLocal = position;
  vLook = aLook;
  vKind = aKind;
  gl_Position = projectionMatrix * vec4(bend((viewMatrix * w).xyz), 1.0);
}
