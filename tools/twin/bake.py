"""Запекание окклюзии в Cycles: по вершинам, в развёртку холста и в отдельный атлас."""
import math

import bpy
import numpy as np


def ready(samples=48):
    """Пустая сцена, Cycles на видеокарте; если OPTIX нет, считает процессор.
    Звать один раз и до рисования: сброс настроек обнуляет загруженные шрифты blf."""
    bpy.ops.wm.read_factory_settings(use_empty=True)
    s = bpy.context.scene
    s.render.engine = 'CYCLES'
    s.cycles.samples = samples
    s.cycles.use_adaptive_sampling = False
    s.cycles.seed = 7
    p = bpy.context.preferences.addons['cycles'].preferences
    for kind in ('OPTIX', 'CUDA'):
        try: p.compute_device_type = kind
        except TypeError: continue
        p.get_devices()
        for d in p.devices: d.use = d.type == kind
        if any(d.use for d in p.devices):
            s.cycles.device = 'GPU'
            return


def _mesh(name, p, n=None, uv=None):
    k = len(p)
    me = bpy.data.meshes.new(name)
    me.vertices.add(k)
    me.vertices.foreach_set('co', np.asarray(p, np.float32).ravel())
    me.loops.add(k)
    me.loops.foreach_set('vertex_index', np.arange(k, dtype=np.int32))
    me.polygons.add(k // 3)
    me.polygons.foreach_set('loop_start', np.arange(0, k, 3, dtype=np.int32))
    if uv is not None:
        q = np.array(uv, np.float32)
        q[:, 1] = 1 - q[:, 1]
        me.uv_layers.new(name='bake').uv.foreach_set('vector', q.ravel())
    me.update(calc_edges=True)
    if n is not None:
        me.polygons.foreach_set('use_smooth', np.ones(k // 3, bool))
        me.normals_split_custom_set(np.asarray(n, np.float32).tolist())
    o = bpy.data.objects.new(name, me)
    bpy.context.scene.collection.objects.link(o)
    return o


def _shade(image, reach):
    m = bpy.data.materials.new('ao')
    m.use_nodes = True
    t = m.node_tree
    t.nodes.clear()
    new = t.nodes.new
    far, near, add, half, glow, out, pic = (new(k) for k in ('ShaderNodeAmbientOcclusion', 'ShaderNodeAmbientOcclusion', 'ShaderNodeMath', 'ShaderNodeMath', 'ShaderNodeEmission', 'ShaderNodeOutputMaterial', 'ShaderNodeTexImage'))
    for node, d in ((far, reach), (near, reach * .22)):
        node.samples = 8
        node.inputs['Distance'].default_value = d
    half.operation, half.inputs[1].default_value = 'MULTIPLY', .5
    t.links.new(far.outputs['AO'], add.inputs[0])
    t.links.new(near.outputs['AO'], add.inputs[1])
    t.links.new(add.outputs[0], half.inputs[0])
    t.links.new(half.outputs[0], glow.inputs['Color'])
    t.links.new(glow.outputs[0], out.inputs['Surface'])
    pic.image = image
    t.nodes.active = pic
    return m


def _bake(o, w, h, reach, margin):
    """Вернуть картинку окклюзии (h, w), верхняя строка первая."""
    image = bpy.data.images.new('ao', w, h, float_buffer=True, is_data=True)
    image.generated_color = (1, 1, 1, 1)
    m = _shade(image, reach)
    o.data.materials.clear()
    o.data.materials.append(m)
    _only(o)
    bpy.ops.object.bake(type='EMIT', margin=margin, use_clear=False, uv_layer='bake')
    a = np.empty(w * h * 4, np.float32)
    image.pixels.foreach_get(a)
    bpy.data.images.remove(image)
    bpy.data.materials.remove(m)
    return a.reshape(h, w, 4)[::-1, :, 0].copy()


def _only(o):
    layer = bpy.context.view_layer
    layer.update()
    for x in layer.objects:
        if x: x.select_set(False)
    o.select_set(True)
    layer.objects.active = o


def _drop(*objects):
    for o in objects:
        me = o.data
        bpy.data.objects.remove(o)
        bpy.data.meshes.remove(me)


def at_points(p, n, blockers, reach, size=.02, lift=.03):
    """Окклюзия в точках: на каждую садится крошечный треугольник-датчик размером в один пиксель."""
    side = max(2, math.ceil(math.sqrt(len(p))))
    a = np.where(np.abs(n[:, 2:3]) < .9, [[0, 0, 1.]], [[1., 0, 0]])
    u = np.cross(a, n)
    u /= np.linalg.norm(u, axis=1, keepdims=True)
    v = np.cross(n, u)
    c = p + n * lift
    tri = np.stack([c - (u + v) * size / 2, c + (u - v) * size / 2, c + v * size / 2], 1).reshape(-1, 3)
    i = np.arange(len(p))
    mid = np.stack([(i % side + .5) / side, (i // side + .5) / side], -1)
    e = .45 / side
    uv = np.stack([mid + (-e, -e), mid + (e, -e), mid + (0, e)], 1).reshape(-1, 2)
    uv[:, 1] = 1 - uv[:, 1]
    wall, probe = _mesh('blockers', blockers), _mesh('probe', tri, None, uv)
    out = _bake(probe, side, side, reach, 0)[::-1].ravel()[:len(p)]
    _drop(wall, probe)
    return out


def on_sheet(p, n, uv, rest, w, h, reach, margin=6):
    """Окклюзия в уже готовую развёртку."""
    parts = [_mesh('target', p, n, uv)] + ([_mesh('rest', rest)] if len(rest) else [])
    out = _bake(parts[0], w, h, reach, margin)
    _drop(*parts)
    return out


def unwrap(p, margin=.0025, angle=60):
    """Уникальная развёртка россыпи: сварить вершины, разрезать по изломам, уложить острова."""
    q, inv = np.unique(np.round(p * 5e2).astype(np.int64), axis=0, return_inverse=True)
    f = inv.reshape(-1, 3)
    good = (f[:, 0] != f[:, 1]) & (f[:, 1] != f[:, 2]) & (f[:, 0] != f[:, 2])
    me = bpy.data.meshes.new('unwrap')
    me.from_pydata((q / 5e2).tolist(), [], f[good].tolist())
    o = bpy.data.objects.new('unwrap', me)
    bpy.context.scene.collection.objects.link(o)
    _only(o)
    me.uv_layers.new(name='bake')
    bpy.ops.object.mode_set(mode='EDIT')
    bpy.ops.mesh.select_all(action='SELECT')
    bpy.ops.uv.smart_project(angle_limit=math.radians(angle), island_margin=margin, area_weight=0, correct_aspect=False, scale_to_bounds=False)
    bpy.ops.object.mode_set(mode='OBJECT')
    me = o.data
    if len(me.loops) != good.sum() * 3: raise RuntimeError(f'развёртка потеряла грани: {len(me.loops)} из {good.sum() * 3}')
    a = np.empty(len(me.loops) * 2, np.float32)
    me.uv_layers['bake'].uv.foreach_get('vector', a)
    a = a.reshape(-1, 2)
    a[:, 1] = 1 - a[:, 1]
    uv = np.zeros((len(p), 2))
    uv[np.repeat(good, 3)] = a
    _drop(o)
    return uv
