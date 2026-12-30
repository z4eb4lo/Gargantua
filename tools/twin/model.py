"""Модель детали: материалы, узлы, окклюзия и упаковка вершин."""
import json
import pathlib
from dataclasses import dataclass, field

import numpy as np

import bake
from glb import Glb
from kit import NAMES, Piece, join
from paint import Sheet, bumps, linear, save, shrink

UNIT = .01  # 1 единица сцены = 100 мм
RAMP = 'ramp-ao.webp'


@dataclass
class Look:
    """Материал. ao: vertex — по вершинам, map — в отдельный атлас, sheet — в канал холста, none — нет.

    Окклюзия вершин попадает в настоящий канал occlusion: uv1.x хранит её значение, а картинка — линейная рампа.
    Одного цвета вершин мало: под скользящим углом даже чёрный металл отражает диск целиком, гасит его только aoMap."""
    name: str
    color: str = '#ffffff'
    rough: float = 1.
    metal: float = 0.
    sheet: Sheet | None = None
    tile: float = 0.            # мм на повтор плитки; развёртка коробкой
    base: pathlib.Path | None = None
    orm: pathlib.Path | None = None
    normal: pathlib.Path | None = None
    power: float = 1.           # сила карты нормалей
    ao: str = 'vertex'
    depth: float = .92          # сила окклюзии
    curve: float = 1.           # степень окклюзии: больше единицы — глубина темнеет круче
    tone: float = .4            # доля окклюзии вершин, уходящая ещё и в цвет, чтобы работала под прямым светом
    contact: float = .55        # доля окклюзии, уходящая прямо в цвет холста
    fine: bool = False          # 16-битные нормали для зеркального металла
    quality: int = 88
    both: bool = False
    more: dict = field(default_factory=dict)  # расширения glTF
    glow: str | None = None
    uv: bool = False            # выгрузить развёртку без картинок: их подставит приложение


class Model:
    def __init__(self, name, reach=16.):
        self.name, self.reach = name, reach  # reach — дальность окклюзии, мм
        self.looks: dict[str, Look] = {}
        self.meshes: dict[str, Piece] = {}
        self.near: dict[str, list] = {}
        self.roots: list[dict] = []

    def look(self, name, **kw):
        self.looks[name] = Look(name, **kw)
        return name

    def mesh(self, key, *pieces, near=()):
        """near — соседи, которые затеняют: [(кусок, сдвиг)]."""
        self.meshes[key] = join(*pieces)
        self.near[key] = list(near)

    def root(self, name, *children):
        """children: (имя узла, ключ сетки, сдвиг мм). Начало координат узла садится в центр габаритов."""
        lo = np.min([self.meshes[b].p.min(0) + at for _, b, at in children], 0)
        hi = np.max([self.meshes[b].p.max(0) + at for _, b, at in children], 0)
        self.roots.append({'name': name, 'children': [{'name': a, 'mesh': b, 'at': (np.asarray(at, float) - (lo + hi) / 2).tolist()} for a, b, at in children]})


def _box_uv(piece, k, tile):
    """Коробчатая развёртка по граням: u вдоль длинной оси, чтобы шлифовка шла вдоль детали."""
    p = piece.p[k].reshape(-1, 3, 3)
    n = np.abs(np.cross(p[:, 1] - p[:, 0], p[:, 2] - p[:, 0]))
    side = np.repeat(n.argmax(1), 3)
    q = p.reshape(-1, 3)
    a = np.where(side == 0, q[:, 1], q[:, 0])
    b = np.where(side == 2, q[:, 1], q[:, 2])
    return np.stack([a, b], -1) / tile


def _unique(rows):
    """Уникальные строки в порядке первого появления."""
    v = np.ascontiguousarray(rows).view(np.dtype((np.void, rows.dtype.itemsize * rows.shape[1]))).ravel()
    _, first, inv = np.unique(v, return_index=True, return_inverse=True)
    rank = np.empty(len(first), np.int64)
    order = np.argsort(first)
    rank[order] = np.arange(len(first))
    return first[order], rank[inv.ravel()]


def finish(model: Model, work: pathlib.Path, quick=False):
    """Посчитать окклюзию, выгрузить картинки и вершины в рабочую папку."""
    arrays, meshes, specs = {}, {}, {}
    uvrange = {}
    for key, piece in model.meshes.items():
        t = piece.p.reshape(-1, 3, 3)
        piece = piece.pick(np.linalg.norm(np.cross(t[:, 1] - t[:, 0], t[:, 2] - t[:, 0]), axis=1) > 1e-8)
        if (piece.m < 0).any(): raise ValueError(f'{key}: есть грани без материала')
        for m in np.unique(piece.m):
            look = model.looks[NAMES[m]]
            k = np.repeat(piece.m == m, 3)
            if look.tile: piece.uv[k] = _box_uv(piece, k, look.tile)
        around = [q.p + at for q, at in model.near[key]]
        everything = np.concatenate([piece.p, *around]) if around else piece.p
        names = [NAMES[m] for m in np.unique(piece.m)]
        kind = {n: model.looks[n].ao for n in names}
        of = lambda chosen: np.repeat(np.isin(piece.m, [NAMES.index(n) for n in names if kind[n] == chosen]), 3)

        shade = np.ones(len(piece.p))
        k = of('vertex')
        if k.any():
            row = np.round(np.concatenate([piece.p[k] * 1e3, piece.n[k] * 1e2], 1)).astype(np.int32)
            first, inv = _unique(row)
            shade[k] = bake.at_points(piece.p[k][first], piece.n[k][first], everything, model.reach)[inv]

        uv1 = None
        k = of('map')
        if k.any():
            uv1 = np.zeros((len(piece.p), 2))
            uv1[k] = bake.unwrap(piece.p[k])
            size = 512 if quick else 1024
            rest = np.concatenate([piece.p[~k], *around]) if around or (~k).any() else piece.p[:0]
            a = bake.on_sheet(piece.p[k], piece.n[k], uv1[k], rest, size, size, model.reach, 5)
            depth = max(model.looks[n].depth for n in names if kind[n] == 'map')
            save(work / f'{key}-ao.webp', 1 - depth * (1 - np.clip(a, 0, 1)), 84)

        for n in names:
            look = model.looks[n]
            if kind[n] != 'sheet': continue
            k = np.repeat(piece.m == NAMES.index(n), 3)
            s = look.sheet
            f = min(1., (512 if quick else 1536) / max(s.w, s.h))
            w, h = round(s.w * f), round(s.h * f)
            rest = np.concatenate([piece.p[~k], *around]) if around or (~k).any() else piece.p[:0]
            a = bake.on_sheet(piece.p[k], piece.n[k], piece.uv[k], rest, w, h, model.reach)
            s.ao = np.clip(1 - look.depth * (1 - np.clip(shrink(a, s.w, s.h), 0, 1)), 0, 1)

        prims = []
        for m in np.unique(piece.m):
            look = model.looks[NAMES[m]]
            k = np.repeat(piece.m == m, 3)
            p, n, uv = piece.p[k], piece.n[k], piece.uv[k]
            has = look.sheet is not None or look.tile > 0 or look.uv
            if has and np.isnan(uv).any(): raise ValueError(f'{key}/{look.name}: развёртка не задана')
            col = second = None
            if look.ao == 'vertex':
                dark = look.depth * (1 - np.clip(shade[k], 0, 1) ** look.curve)
                second = np.column_stack([np.round((1 - dark) * 512) / 512, np.full(len(dark), .5)])
                if look.tone: col = 1 - look.tone * dark
            elif look.ao == 'map': second = uv1[k]
            if has:
                lo, hi = uv.min(0), uv.max(0)
                old = uvrange.get(look.name)
                uvrange[look.name] = (lo, hi) if old is None else (np.minimum(lo, old[0]), np.maximum(hi, old[1]))
            cols = [np.round(p * 1e3), np.round(n * 1e4)] + ([np.round(uv * 1e6)] if has else []) + ([np.round(second * 1e6)] if second is not None else []) + ([np.round(col * 255)[:, None]] if col is not None else [])
            first, inv = _unique(np.concatenate(cols, 1).astype(np.int32))
            tag = f'{key}|{look.name}|'
            arrays[tag + 'pos'], arrays[tag + 'nrm'], arrays[tag + 'idx'] = (p[first] * UNIT).astype(np.float32), n[first].astype(np.float32), inv.astype(np.uint32)
            if has: arrays[tag + 'uv0'] = uv[first].astype(np.float64)
            if second is not None: arrays[tag + 'uv1'] = second[first].astype(np.float32)
            if col is not None: arrays[tag + 'col'] = col[first].astype(np.float32)
            prims.append({'look': look.name, 'ao': {'map': f'{key}-ao.webp', 'vertex': RAMP}.get(look.ao), 'fine': look.fine})
            print(f'  {key:<16} {look.name:<22} {len(inv) // 3:>7} тр. {len(first):>7} в.')
        meshes[key] = prims

    for name, look in model.looks.items():
        if name not in {p['look'] for q in meshes.values() for p in q}: continue
        specs[name] = _spec(look, work, uvrange.get(name))
        if uvrange.get(name) is not None: specs[name]['range'] = [v.tolist() for v in uvrange[name]]
    np.savez(work / f'{model.name}.npz', **arrays)
    (work / f'{model.name}.json').write_text(json.dumps({'meshes': meshes, 'looks': specs, 'roots': model.roots}, ensure_ascii=False, indent=1), 'utf-8')


def _spec(look: Look, work, span):
    """Запись материала glTF; картинки пока именами файлов."""
    fits = span is None or (span[0].min() >= -1e-6 and span[1].max() <= 1 + 1e-6)
    move = {} if fits else {'shift': span[0].tolist(), 'scale': np.maximum(span[1] - span[0], 1e-9).tolist()}
    pbr = {'baseColorFactor': [*linear(look.color).tolist(), 1.], 'roughnessFactor': look.rough, 'metallicFactor': look.metal}
    m = {'name': look.name, 'pbrMetallicRoughness': pbr}
    if look.sheet is not None:
        s = look.sheet
        pbr |= {'roughnessFactor': 1., 'metallicFactor': 1.}
        pbr['baseColorTexture'] = {'file': str(save(work / f'{look.name}-c.webp', s.dressed(look.contact), look.quality).name), **move}
        orm = str(save(work / f'{look.name}-orm.webp', s.orm(), look.quality).name)
        pbr['metallicRoughnessTexture'] = {'file': orm, **move}
        if look.ao == 'sheet': m['occlusionTexture'] = {'file': orm, **move}
        if np.ptp(s.lift) > 1e-6: m['normalTexture'] = {'file': str(save(work / f'{look.name}-n.webp', bumps(s.lift, s.ppm), look.quality).name), 'scale_': look.power, **move}
    if look.base: pbr['baseColorTexture'] = {'file': look.base.name, **move}
    if look.orm: pbr['metallicRoughnessTexture'] = {'file': look.orm.name, **move}
    if look.normal: m['normalTexture'] = {'file': look.normal.name, 'scale_': look.power, **move}
    if look.both: m['doubleSided'] = True
    if look.more: m['extensions'] = look.more
    if look.glow: m['emissiveFactor'] = linear(look.glow).tolist()
    return m


def pack(work: pathlib.Path, names, out: pathlib.Path):
    """Собрать все готовые детали в один GLB."""
    g = Glb()
    save(work / RAMP, np.tile(np.linspace(0, 1, 256), (4, 1)), None)
    report = []
    for part in names:
        if not (work / f'{part}.json').exists(): continue
        info, data = json.loads((work / f'{part}.json').read_text('utf-8')), np.load(work / f'{part}.npz')
        made: dict[str, tuple] = {}
        mats: dict[tuple, int] = {}

        def material(prim):
            key = prim['look'], prim['ao']
            if key not in mats:
                spec = json.loads(json.dumps(info['looks'][prim['look']]))
                spec.pop('range', None)
                if prim['ao']: spec['occlusionTexture'] = {'file': prim['ao'], 'channel': 1, 'clamp': prim['ao'] == RAMP}
                def fix(x):
                    if isinstance(x, dict):
                        x = {k: fix(v) for k, v in x.items()}
                        if 'file' in x: x['file'] = str(work / x['file'])
                    return x
                spec = fix(spec)
                power = spec.get('normalTexture', {}).pop('scale_', None)
                i = g.material(spec)
                if power is not None and power != 1: g.j['materials'][i]['normalTexture']['scale'] = power
                mats[key] = i
            return mats[key]

        total = 0
        for r in info['roots']:
            kids = []
            for c in r['children']:
                key = c['mesh']
                if key not in made:
                    prims = []
                    for q in info['meshes'][key]:
                        tag = f'{key}|{q["look"]}|'
                        a = {k: data[tag + k] for k in ('pos', 'nrm', 'idx', 'uv0', 'uv1', 'col') if tag + k in data}
                        span = info['looks'][q['look']].get('range')
                        if span and 'uv0' in a and (min(span[0]) < -1e-6 or max(span[1]) > 1 + 1e-6): a['uv0'] = (a['uv0'] - span[0]) / np.maximum(np.subtract(span[1], span[0]), 1e-9)
                        prims.append({**a, 'material': material(q), 'fine': q['fine']})
                    made[key] = g.mesh(key, prims)
                mesh, mid, half = made[key]
                count = sum(len(data[f'{key}|{q["look"]}|idx']) // 3 for q in info['meshes'][key])
                total += count
                at = [v * UNIT for v in c['at']]
                skin = g.node(c['name'] + '-mesh', mid, None, half, mesh)
                kids.append(g.node(c['name'], at, children=[skin]))
            g.node(r['name'], children=kids, top=True)
        calls = sum(len(info['meshes'][c['mesh']]) for r in info['roots'] for c in r['children'])
        report.append((part, total, calls))
    size = g.save(out)
    print(f'\n{"деталь":<10}{"треугольники":>14}{"вызовы":>8}')
    for a, b, c in report: print(f'{a:<10}{b:>14}{c:>8}')
    print(f'{"итого":<10}{sum(r[1] for r in report):>14}{sum(r[2] for r in report):>8}   {size / 2 ** 20:.2f} МБ, картинок {len(g.j["images"])}, материалов {len(g.j["materials"])}')
