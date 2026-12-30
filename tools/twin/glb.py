"""Запись GLB: сжатые целочисленные вершины (KHR_mesh_quantization), WebP внутри, без wasm-распаковщиков."""
import hashlib
import json
import pathlib
import struct

import numpy as np

KIND = {np.dtype('int8'): 5120, np.dtype('uint8'): 5121, np.dtype('int16'): 5122, np.dtype('uint16'): 5123, np.dtype('uint32'): 5125, np.dtype('float32'): 5126}


class Glb:
    def __init__(self):
        self.j = {
            'asset': {'version': '2.0', 'generator': 'Gargantua tools/twin'}, 'scene': 0, 'scenes': [{'name': 'twin', 'nodes': []}], 'nodes': [], 'meshes': [], 'materials': [],
            'textures': [], 'images': [], 'samplers': [{'magFilter': 9729, 'minFilter': 9987, 'wrapS': 10497, 'wrapT': 10497}, {'magFilter': 9729, 'minFilter': 9729, 'wrapS': 33071, 'wrapT': 33071}], 'accessors': [], 'bufferViews': [], 'buffers': [{}],
        }
        self.b = bytearray()
        self.need, self.use = {'KHR_mesh_quantization'}, set()
        self.pictures: dict[str, int] = {}
        self.triangles = 0

    def view(self, raw: bytes, target=None, stride=None):
        while len(self.b) % 4: self.b.append(0)
        v = {'buffer': 0, 'byteOffset': len(self.b), 'byteLength': len(raw)}
        if target: v['target'] = target
        if stride: v['byteStride'] = stride
        self.b += raw
        self.j['bufferViews'].append(v)
        return len(self.j['bufferViews']) - 1

    def array(self, a, kind, normal=False, bounds=False, index=False):
        a = np.ascontiguousarray(a)
        size = a.itemsize * (a.shape[1] if a.ndim > 1 else 1)
        stride = (size + 3) // 4 * 4
        raw = a
        if not index and stride != size:
            raw = np.zeros((len(a), stride // a.itemsize), a.dtype)
            raw[:, :a.shape[1]] = a
        x = {'bufferView': self.view(raw.tobytes(), 34963 if index else 34962, None if index else stride), 'componentType': KIND[a.dtype], 'count': len(a), 'type': kind}
        if normal: x['normalized'] = True
        if bounds: x['min'], x['max'] = a.min(0).tolist(), a.max(0).tolist()
        self.j['accessors'].append(x)
        return len(self.j['accessors']) - 1

    def texture(self, path, clamp=False):
        """clamp — без повтора и без мип-уровней: так читается рампа окклюзии."""
        raw = pathlib.Path(path).read_bytes()
        key = hashlib.sha1(raw).hexdigest()
        if key not in self.pictures:
            self.need.add('EXT_texture_webp')
            self.j['images'].append({'name': pathlib.Path(path).stem, 'mimeType': 'image/webp', 'bufferView': self.view(raw)})
            self.j['textures'].append({'sampler': int(clamp), 'extensions': {'EXT_texture_webp': {'source': len(self.j['images']) - 1}}})
            self.pictures[key] = len(self.j['textures']) - 1
        return self.pictures[key]

    def slot(self, path, scale=None, shift=None, channel=0, clamp=False, **more):
        x = {'index': self.texture(path, clamp), **more}
        if channel: x['texCoord'] = channel
        t = {}
        if shift is not None and any(abs(v) > 1e-9 for v in shift): t['offset'] = [float(v) for v in shift]
        if scale is not None and any(abs(v - 1) > 1e-9 for v in scale): t['scale'] = [float(v) for v in scale]
        if t:
            self.use.add('KHR_texture_transform')
            x['extensions'] = {'KHR_texture_transform': t}
        return x

    def material(self, spec):
        """spec — готовая запись glTF; ссылки на картинки заданы словарями {'file': путь, 'scale':, 'shift':, 'channel':}."""
        def walk(x):
            if isinstance(x, dict):
                if 'file' in x: return self.slot(x['file'], **{k: v for k, v in x.items() if k != 'file'} | {})
                return {k: walk(v) for k, v in x.items()}
            return [walk(v) for v in x] if isinstance(x, list) else x
        m = walk(spec)
        self.use |= set(m.get('extensions', {}))
        self.j['materials'].append(m)
        return len(self.j['materials']) - 1

    def mesh(self, name, prims):
        """prims: словари pos, nrm, idx, material и по желанию uv0, uv1, col. Возвращает (номер, центр, полуразмер)."""
        lo, hi = np.min([p['pos'].min(0) for p in prims], 0), np.max([p['pos'].max(0) for p in prims], 0)
        mid, half = (lo + hi) / 2, float((hi - lo).max() / 2)
        out = []
        for p in prims:
            a = {'POSITION': self.array(np.round((p['pos'] - mid) / half * 32767).astype(np.int16), 'VEC3', True, True)}
            fine = p.get('fine')
            a['NORMAL'] = self.array(np.round(p['nrm'] * (32767 if fine else 127)).astype(np.int16 if fine else np.int8), 'VEC3', True)
            for key, slot in (('uv0', 'TEXCOORD_0'), ('uv1', 'TEXCOORD_1')):
                if p.get(key) is not None: a[slot] = self.array(np.round(np.clip(p[key], 0, 1) * 65535).astype(np.uint16), 'VEC2', True)
            if p.get('col') is not None: a['COLOR_0'] = self.array(np.repeat(np.round(np.clip(p['col'], 0, 1) * 255).astype(np.uint8)[:, None], 3, 1), 'VEC3', True)
            idx = p['idx'].astype(np.uint16 if len(p['pos']) < 65535 else np.uint32)
            out.append({'attributes': a, 'indices': self.array(idx, 'SCALAR', index=True), 'material': p['material']})
        self.j['meshes'].append({'name': name, 'primitives': out})
        return len(self.j['meshes']) - 1, mid, half

    def node(self, name, at=None, turn=None, scale=None, mesh=None, children=None, top=False):
        n = {'name': name}
        if at is not None and any(abs(v) > 1e-9 for v in at): n['translation'] = [float(v) for v in at]
        if turn is not None: n['rotation'] = [float(v) for v in turn]
        if scale is not None: n['scale'] = [float(scale)] * 3
        if mesh is not None: n['mesh'] = mesh
        if children: n['children'] = children
        self.j['nodes'].append(n)
        i = len(self.j['nodes']) - 1
        if top: self.j['scenes'][0]['nodes'].append(i)
        return i

    def save(self, path):
        while len(self.b) % 4: self.b.append(0)
        self.j['buffers'] = [{'byteLength': len(self.b)}]
        self.j['extensionsRequired'] = sorted(self.need)
        self.j['extensionsUsed'] = sorted(self.need | self.use)
        head = json.dumps({k: v for k, v in self.j.items() if v != []}, ensure_ascii=False, separators=(',', ':')).encode()
        head += b' ' * (-len(head) % 4)
        size = 12 + 8 + len(head) + 8 + len(self.b)
        path = pathlib.Path(path)
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(struct.pack('<4sII', b'glTF', 2, size) + struct.pack('<I4s', len(head), b'JSON') + head + struct.pack('<I4s', len(self.b), b'BIN\0') + bytes(self.b))
        return size
