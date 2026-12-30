"""Геометрия в миллиметрах: чертёж на плоскости, выдавливание с фаской, вращение, протяжка, лофт."""
import math

import bmesh
import bpy
import numpy as np
from mathutils import Vector
from mathutils.geometry import delaunay_2d_cdt

from paint import FONTS

NAMES: list[str] = []  # материалы по порядку появления; треугольник хранит номер
WALL, EDGE, TOP, BOTTOM = 0, 1, 2, 3


def mat(name: str) -> int:
    if name not in NAMES: NAMES.append(name)
    return NAMES.index(name)


def spin(axis: str, deg: float):
    c, s = math.cos(math.radians(deg)), math.sin(math.radians(deg))
    return np.array({'x': [[1, 0, 0], [0, c, -s], [0, s, c]], 'y': [[c, 0, s], [0, 1, 0], [-s, 0, c]], 'z': [[c, -s, 0], [s, c, 0], [0, 0, 1]]}[axis], float)


class Piece:
    """Россыпь треугольников: у каждого угла своя нормаль и развёртка, у треугольника материал и метка стороны."""
    __slots__ = ('p', 'n', 'uv', 'm', 't')

    def __init__(self, p, n, uv=None, m=-1, t=WALL):
        self.p, self.n = np.asarray(p, float).reshape(-1, 3), np.asarray(n, float).reshape(-1, 3)
        k = len(self.p)
        self.uv = np.full((k, 2), np.nan) if uv is None else np.asarray(uv, float).reshape(-1, 2)
        self.m = np.broadcast_to(np.asarray(m, np.int16), (k // 3,)).copy()
        self.t = np.broadcast_to(np.asarray(t, np.int8), (k // 3,)).copy()

    def but(self, **new):
        q = Piece.__new__(Piece)
        for k in self.__slots__: setattr(q, k, new.get(k, getattr(self, k)))
        return q

    def __len__(self): return len(self.m)
    def __add__(self, other): return join(self, other)

    def at(self, x=0., y=0., z=0.): return self.but(p=self.p + (x, y, z))

    def turn(self, axis, deg):
        r = spin(axis, deg).T
        return self.but(p=self.p @ r, n=self.n @ r)

    def face(self, side):
        """Поставить чертёж (u, v, высота) лицом к стороне детали: '-x' (u = -y), '+x' (u = y), '+y' (u = -x), '-y' (u = x), v всегда z."""
        r = {'-x': [[0, 0, -1], [-1, 0, 0], [0, 1, 0]], '+x': [[0, 0, 1], [1, 0, 0], [0, 1, 0]], '+y': [[-1, 0, 0], [0, 0, 1], [0, 1, 0]], '-y': [[1, 0, 0], [0, 0, -1], [0, 1, 0]]}[side]
        r = np.array(r, float).T
        return self.but(p=self.p @ r, n=self.n @ r)

    def flip(self, axis):
        s = np.ones(3)
        s['xyz'.index(axis)] = -1
        swap = lambda a: a.reshape(-1, 3, a.shape[1])[:, ::-1].reshape(a.shape)
        return self.but(p=swap(self.p * s), n=swap(self.n * s), uv=swap(self.uv))

    def inside_out(self):
        swap = lambda a: a.reshape(-1, 3, a.shape[1])[:, ::-1].reshape(a.shape)
        return self.but(p=swap(self.p), n=swap(-self.n), uv=swap(self.uv))

    def of(self, name, tag=None):
        """Покрасить весь кусок или только стороны с нужной меткой."""
        m = self.m.copy()
        m[slice(None) if tag is None else np.isin(self.t, tag)] = mat(name)
        return self.but(m=m)

    def pick(self, keep):
        k = np.repeat(keep, 3)
        return Piece(self.p[k], self.n[k], self.uv[k], self.m[keep], self.t[keep])

    def only(self, *tags): return self.pick(np.isin(self.t, tags))
    def without(self, *tags): return self.pick(~np.isin(self.t, tags))

    def many(self, spots):
        """Копии в точках (x, y[, z[, поворот вокруг z]])."""
        s = np.asarray(spots, float)
        s = np.pad(s, ((0, 0), (0, 4 - s.shape[1])))
        k = len(s)
        c, d = np.cos(np.radians(s[:, 3])), np.sin(np.radians(s[:, 3]))
        def go(a):
            x, y = a[:, 0][None], a[:, 1][None]
            return np.stack([x * c[:, None] - y * d[:, None], x * d[:, None] + y * c[:, None], np.repeat(a[:, 2][None], k, 0)], -1)
        return Piece((go(self.p) + s[:, None, :3]).reshape(-1, 3), go(self.n).reshape(-1, 3), np.tile(self.uv, (k, 1)), np.tile(self.m, k), np.tile(self.t, k))

    def tint(self, uv, tag=None):
        """Вся сторона смотрит в одну точку палитры."""
        q = self.uv.copy()
        q[slice(None) if tag is None else np.repeat(np.isin(self.t, tag), 3)] = uv
        return self.but(uv=q)

    def lay(self, box, uvbox, tag=None, axes=(0, 1)):
        """Плоская развёртка: прямоугольник box (x0, y0, x1, y1) в мм ложится на прямоугольник текстуры (u0, v0, u1, v1), v вниз."""
        x0, y0, x1, y1 = box
        u0, v0, u1, v1 = uvbox
        a, b = self.p[:, axes[0]], self.p[:, axes[1]]
        w = np.stack([u0 + (a - x0) / (x1 - x0) * (u1 - u0), v1 + (b - y0) / (y1 - y0) * (v0 - v1)], -1)
        if tag is None: return self.but(uv=w)
        q, k = self.uv.copy(), np.repeat(np.isin(self.t, tag), 3)
        q[k] = w[k]
        return self.but(uv=q)

    def cut(self, axis, at):
        """Разрезать грани плоскостью, ничего не выбрасывая: нужно перед изгибом."""
        i = 'xyz'.index(axis)
        d = self.p[:, i].reshape(-1, 3) - at
        crossed = (d.min(1) < -1e-6) & (d.max(1) > 1e-6)
        keep, rows = self.pick(~crossed), []
        full = np.concatenate([self.p, self.n, self.uv], 1).reshape(-1, 3, 8)
        for k in np.nonzero(crossed)[0]:
            poly = {1: [], -1: []}
            for a in range(3):
                b = (a + 1) % 3
                da, db = d[k, a], d[k, b]
                for s in (1, -1):
                    if da * s >= -1e-9: poly[s].append(full[k, a])
                if da * db < -1e-15:
                    mid = full[k, a] + (full[k, b] - full[k, a]) * da / (da - db)
                    poly[1].append(mid); poly[-1].append(mid)
            for q in poly.values(): rows += [(k, q[0], q[j], q[j + 1]) for j in range(1, len(q) - 1)]
        if not rows: return self
        v = np.array([r[1:] for r in rows]).reshape(-1, 8)
        k = np.array([r[0] for r in rows])
        return join(keep, Piece(v[:, :3], v[:, 3:6], v[:, 6:], self.m[k], self.t[k]))

    def warp(self, move, crease=35):
        """Сдвинуть вершины функцией move(p) и пересчитать нормали."""
        p = move(self.p.copy())
        return self.but(p=p, n=creased(p, crease))

    @property
    def box(self): return self.p.min(0), self.p.max(0)


def join(*parts) -> Piece:
    flat = []
    def walk(x):
        if isinstance(x, Piece): flat.append(x)
        elif x is not None: [walk(y) for y in x]
    walk(parts)
    return Piece(*(np.concatenate([getattr(q, k) for q in flat]) for k in Piece.__slots__))


# ---------- чертёж: контуры на плоскости ----------

def loop(*pts): return np.array(pts, float)


def rect(x0, y0, x1, y1, r=0., n=4):
    q = loop((x0, y0), (x1, y0), (x1, y1), (x0, y1))
    return rounded(q, r, n) if np.any(np.asarray(r) > 0) else q


def block(cx, cy, w, h, r=0., n=4): return rect(cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2, r, n)


def arc(cx, cy, r, a0, a1, n=24):
    a = np.radians(np.linspace(a0, a1, n + 1))
    return np.stack([cx + r * np.cos(a), cy + r * np.sin(a)], -1)


def disc(cx, cy, r, n=48, turn=0.): return arc(cx, cy, r, turn, turn + 360, n)[:-1]


def rounded(pts, r, n=4, closed=True):
    """Скруглить углы ломаной. r — одно число или по числу на вершину; n — отрезков на четверть круга."""
    pts = np.asarray(pts, float)
    k = len(pts)
    rr = np.broadcast_to(np.asarray(r, float), (k,))
    out = []
    for i, p in enumerate(pts):
        if rr[i] <= 0 or (not closed and i in (0, k - 1)):
            out.append(p); continue
        u, v = pts[i - 1] - p, pts[(i + 1) % k] - p
        lu, lv = np.linalg.norm(u), np.linalg.norm(v)
        u, v = u / lu, v / lv
        angle = math.acos(max(-1., min(1., float(u @ v))))
        if angle > math.pi - .03:
            out.append(p); continue
        share = lambda j: .5 if rr[j % k] > 0 and (closed or j % k not in (0, k - 1)) else .999
        t = min(rr[i] / math.tan(angle / 2), lu * share(i - 1), lv * share(i + 1))
        rad = t * math.tan(angle / 2)
        mid = u + v
        c = p + mid / np.linalg.norm(mid) * rad / math.sin(angle / 2)
        a, b = p + u * t - c, p + v * t - c
        a0 = math.atan2(a[1], a[0])
        sweep = (math.atan2(b[1], b[0]) - a0 + math.pi) % math.tau - math.pi
        m = max(1, math.ceil(n * (math.pi - angle) / (math.pi / 2)))
        out += [c + rad * np.array([math.cos(a0 + sweep * j / m), math.sin(a0 + sweep * j / m)]) for j in range(m + 1)]
    out = np.array(out)
    if closed:
        gap = np.linalg.norm(out - np.roll(out, 1, 0), axis=1)
        out = out[gap > 1e-6]
    return out


def grow(q, d):
    """Отодвинуть контур наружу на d (внутрь при d < 0)."""
    q = np.asarray(q, float)
    e = np.roll(q, -1, 0) - q
    n = np.stack([e[:, 1], -e[:, 0]], -1) / np.linalg.norm(e, axis=1, keepdims=True) * (1 if signed(q) > 0 else -1)
    p = np.roll(n, 1, 0)
    return q + (n + p) / np.maximum(1 + (n * p).sum(1), .25)[:, None] * d


def signed(q):
    x, y = q[:, 0], q[:, 1]
    return .5 * float(np.sum(x * np.roll(y, -1) - np.roll(x, -1) * y))


def region(*loops):
    """Первый контур наружный, остальные отверстия; порядок обхода исправляется сам."""
    return [q if (signed(q) > 0) == (i == 0) else q[::-1] for i, q in enumerate(map(np.asarray, loops))]


def inside(loops, q):
    q = np.asarray(q, float)
    hit = np.zeros(len(q), bool)
    x, y = q[:, 0][:, None], q[:, 1][:, None]
    for a in loops:
        b = np.roll(a, -1, 0)
        cross = (a[:, 1] > y) != (b[:, 1] > y)
        with np.errstate(divide='ignore', invalid='ignore'):
            at = a[:, 0] + (y - a[:, 1]) * (b[:, 0] - a[:, 0]) / (b[:, 1] - a[:, 1])
        hit ^= (np.count_nonzero(cross & (x < at), 1) & 1).astype(bool)
    return hit


def mesh2d(loops):
    v, e, k = [], [], 0
    for q in loops:
        n = len(q)
        v += [Vector((float(a), float(b))) for a, b in q]
        e += [(k + i, k + (i + 1) % n) for i in range(n)]
        k += n
    V, _, F, *_ = delaunay_2d_cdt(v, e, [], 0, 1e-6)
    V, F = np.array([tuple(a) for a in V]), np.array(F, int).reshape(-1, 3)
    a, b, c = V[F[:, 0]], V[F[:, 1]], V[F[:, 2]]
    s = (b[:, 0] - a[:, 0]) * (c[:, 1] - a[:, 1]) - (b[:, 1] - a[:, 1]) * (c[:, 0] - a[:, 0])
    F[s < 0] = F[s < 0][:, ::-1]
    return V, F[np.abs(s) > 1e-10]


def outline(v, f):
    """Граница набора треугольников: наружные контуры против часовой, отверстия по часовой."""
    have = {(int(t[i]), int(t[(i + 1) % 3])) for t in f for i in range(3)}
    go: dict[int, list[int]] = {}
    for a, b in sorted(have):
        if (b, a) not in have: go.setdefault(a, []).append(b)
    loops = []
    while go:
        start = at = next(iter(go))
        path, back = [], None
        while True:
            path.append(at)
            ways = go[at]
            if len(ways) > 1 and back is not None:
                d = v[at] - v[back]
                turn = lambda w: math.atan2(d[0] * (v[w] - v[at])[1] - d[1] * (v[w] - v[at])[0], d @ (v[w] - v[at]))
                to = max(ways, key=turn)
            else: to = ways[0]
            ways.remove(to)
            if not ways: del go[at]
            back, at = at, to
            if at == start: break
        q = v[path]
        a, b = q - np.roll(q, 1, 0), np.roll(q, -1, 0) - q
        la, lb = np.linalg.norm(a, axis=1), np.linalg.norm(b, axis=1)
        bend = np.abs(a[:, 0] * b[:, 1] - a[:, 1] * b[:, 0]) / np.maximum(la * lb, 1e-12)
        q = q[(bend > 1e-4) | ((a * b).sum(1) < 0)]
        if len(q) > 2 and abs(signed(q)) > 1e-4: loops.append(q)
    return loops


def _combine(a, b, keep):
    v, f = mesh2d(list(a) + list(b))
    c = v[f].mean(1)
    return outline(v, f[keep(inside(a, c), inside(b, c))])


def minus(a, *cuts):
    for b in cuts: a = _combine(a, b if isinstance(b, list) else [b], lambda p, q: p & ~q)
    return a


def common(a, b): return _combine(a, b, lambda p, q: p & q)
def unite(a, b): return _combine(a, b, lambda p, q: p | q)


def soften(loops, r, n=3, over=25):
    """Скруглить только заметные изломы готовых контуров; дуги не трогаем."""
    out = []
    for q in loops:
        a, b = q - np.roll(q, 1, 0), np.roll(q, -1, 0) - q
        turn = np.degrees(np.abs(np.arctan2(a[:, 0] * b[:, 1] - a[:, 1] * b[:, 0], (a * b).sum(1))))
        out.append(rounded(q, np.where(turn > over, r, 0.), n))
    return out


# ---------- объём ----------

def _corner_normals(n, w, crease, closed=True):
    """Нормали в начале и конце каждого отрезка: плавно на дугах, жёстко на изломах, длинная грань не заваливается."""
    prev, wp = np.roll(n, 1, 0), np.roll(w, 1)
    soft = (n * prev).sum(1) > math.cos(math.radians(crease))
    if not closed: soft[0] = False
    mix = prev * (wp ** 2)[:, None] + n * (w ** 2)[:, None]
    mix /= np.maximum(np.linalg.norm(mix, axis=1, keepdims=True), 1e-12)
    start = np.where(soft[:, None], mix, n)
    end = np.where(np.roll(soft, -1)[:, None], np.roll(mix, -1, 0), n)
    return start, end


def _strip(A, B, C, D, na, nb, nc, nd, tag):
    p = np.stack([A, B, C, A, C, D], 1).reshape(-1, 3)
    n = np.stack([na, nb, nc, na, nc, nd], 1).reshape(-1, 3)
    return Piece(p, n, t=tag)


def cap(loops, z, up=True, tag=None) -> Piece:
    v, f = mesh2d(loops)
    f = f[inside(loops, v[f].mean(1))]
    if not up: f = f[:, ::-1]
    p = np.column_stack([v, np.full(len(v), z)])[f].reshape(-1, 3)
    return Piece(p, np.tile([0, 0, 1. if up else -1.], (len(p), 1)), t=(TOP if up else BOTTOM) if tag is None else tag)


def plate(loops, z0, z1, top=0., bot=0., seg=2, hole=None, crease=40, caps=(True, True), flat=False) -> Piece:
    """Выдавить область. top и bot — радиус кромок, hole — радиус кромок отверстий сверху, flat — прямая фаска вместо скругления."""
    if isinstance(loops, np.ndarray): loops = region(loops)
    parts, upper, lower = [], [], []
    for q in loops:
        rt = hole if hole is not None and signed(q) < 0 else top
        rb = bot
        e = np.roll(q, -1, 0) - q
        w = np.linalg.norm(e, axis=1)
        n = np.stack([e[:, 1], -e[:, 0]], -1) / w[:, None]
        prev = np.roll(n, 1, 0)
        miter = (n + prev) / np.maximum(1 + (n * prev).sum(1), .25)[:, None]
        ns, ne = _corner_normals(n, w, crease)
        prof = []  # (отступ внутрь, высота, косинус и синус наклона нормали)
        if rb > 0:
            for j in range(seg + 1):
                a = -math.pi / 2 * (1 - j / seg)
                prof.append((rb * (1 - math.cos(a)), z0 + rb * (1 + math.sin(a)), a))
        else: prof.append((0, z0, 0.))
        if rt > 0:
            for j in range(seg + 1):
                a = math.pi / 2 * j / seg
                prof.append((rt * (1 - math.cos(a)), z1 - rt * (1 - math.sin(a)), a))
        else: prof.append((0, z1, 0.))
        ring = [np.column_stack([q - miter * i, np.full(len(q), z)]) for i, z, _ in prof]
        lean = lambda nn, a: np.column_stack([nn * math.cos(a), np.full(len(nn), math.sin(a))])
        for k in range(len(prof) - 1):
            a0, a1 = prof[k][2], prof[k + 1][2]
            wall = a0 == a1 == 0
            if flat and not wall: a0 = a1 = (a0 + a1) / 2
            r0, r1 = ring[k], ring[k + 1]
            if abs(prof[k][1] - prof[k + 1][1]) < 1e-9 and abs(prof[k][0] - prof[k + 1][0]) < 1e-9: continue
            parts.append(_strip(r0, np.roll(r0, -1, 0), np.roll(r1, -1, 0), r1, lean(ns, a0), lean(ne, a0), lean(ne, a1), lean(ns, a1), WALL if wall else EDGE))
        upper.append(ring[-1][:, :2]); lower.append(ring[0][:, :2])
    if caps[1]: parts.append(cap(upper, z1, True))
    if caps[0]: parts.append(cap(lower, z0, False))
    return join(parts)


def bar(w, h, z0, z1, r=0., top=0., bot=0., seg=2, n=3, x=0., y=0.) -> Piece:
    """Брусок с центром в (x, y)."""
    return plate([block(x, y, w, h, r, n)], z0, z1, top, bot, seg)


def lathe(profile, n=48, crease=40, a0=0., a1=360.) -> Piece:
    """Тело вращения вокруг z. Профиль (r, z) обходится так, что тело слева."""
    q = np.asarray(profile, float)
    d = np.diff(q, axis=0)
    w = np.linalg.norm(d, axis=1)
    keep = w > 1e-9
    d, w, lo, hi = d[keep], w[keep], q[:-1][keep], q[1:][keep]
    nn = np.stack([d[:, 1], -d[:, 0]], -1) / w[:, None]
    ns, ne = _corner_normals(nn, w, crease, closed=False)
    ne[-1] = nn[-1]
    a = np.radians(np.linspace(a0, a1, n + 1))
    c, s = np.cos(a), np.sin(a)
    around = lambda rz: np.stack([rz[:, 0][:, None] * c, rz[:, 0][:, None] * s, np.repeat(rz[:, 1][:, None], n + 1, 1)], -1)
    P0, P1, N0, N1 = around(lo), around(hi), around(ns), around(ne)
    pick = lambda m, j: m[:, j:n + j].reshape(-1, 3)
    out = _strip(pick(P0, 0), pick(P0, 1), pick(P1, 1), pick(P1, 0), pick(N0, 0), pick(N0, 1), pick(N1, 1), pick(N1, 0), WALL)
    t = out.p.reshape(-1, 3, 3)
    return out.pick(np.linalg.norm(np.cross(t[:, 1] - t[:, 0], t[:, 2] - t[:, 0]), axis=1) > 1e-9)


def creased(p, angle=40, by_area=True):
    """Нормали для произвольной россыпи: сглаживаем внутри излома, вес — площадь, чтобы плоскости оставались плоскими."""
    t = p.reshape(-1, 3, 3)
    fn = np.cross(t[:, 1] - t[:, 0], t[:, 2] - t[:, 0])
    size = np.linalg.norm(fn, axis=1)
    u = fn / np.maximum(size, 1e-15)[:, None]
    _, inv = np.unique(np.round(p * 2e3).astype(np.int64), axis=0, return_inverse=True)
    inv = inv.ravel()
    order = np.argsort(inv, kind='stable')
    count = np.bincount(inv)
    start = np.concatenate([[0], np.cumsum(count)[:-1]])
    k = count[inv[order]]
    i = np.repeat(order, k)
    first = np.repeat(np.concatenate([[0], np.cumsum(k)[:-1]]), k)
    j = order[np.repeat(start[inv[order]], k) + np.arange(len(i)) - first]
    fi, fj = i // 3, j // 3
    weight = np.where((u[fi] * u[fj]).sum(1) > math.cos(math.radians(angle)), size[fj] if by_area else 1., 0.)
    n = np.stack([np.bincount(i, weight * u[fj, a], len(p)) for a in range(3)], -1)
    return n / np.maximum(np.linalg.norm(n, axis=1, keepdims=True), 1e-15)


def solid(verts, faces, bevel=0., seg=2, limit=20, crease=60) -> Piece:
    """Произвольный многогранник с фасками на всех заметных рёбрах."""
    bm = bmesh.new()
    vs = [bm.verts.new(tuple(map(float, v))) for v in verts]
    for f in faces: bm.faces.new([vs[i] for i in f])
    return _harvest(bm, bevel, seg, limit, crease)


def hull(points, bevel=0., seg=2, limit=20, crease=60) -> Piece:
    """Выпуклая оболочка точек с фасками: клинья, скошенные кожухи."""
    bm = bmesh.new()
    vs = [bm.verts.new(tuple(map(float, v))) for v in points]
    bmesh.ops.convex_hull(bm, input=vs)
    bmesh.ops.delete(bm, geom=[v for v in bm.verts if not v.link_faces], context='VERTS')
    bmesh.ops.dissolve_limit(bm, angle_limit=math.radians(1), verts=bm.verts[:], edges=bm.edges[:])
    return _harvest(bm, bevel, seg, limit, crease)


def _harvest(bm, bevel, seg, limit, crease):
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    if bevel > 0:
        sharp = [e for e in bm.edges if len(e.link_faces) == 2 and e.calc_face_angle(0) > math.radians(limit)]
        bmesh.ops.bevel(bm, geom=sharp, offset=bevel, offset_type='OFFSET', segments=seg, profile=.5, affect='EDGES', clamp_overlap=True)
    bmesh.ops.triangulate(bm, faces=bm.faces[:])
    p = np.array([v.co[:] for f in bm.faces for v in f.verts], float).reshape(-1, 3)
    bm.free()
    t = p.reshape(-1, 3, 3)
    ok = np.linalg.norm(np.cross(t[:, 1] - t[:, 0], t[:, 2] - t[:, 0]), axis=1) > 1e-9
    p = p[np.repeat(ok, 3)]
    return Piece(p, creased(p, crease))


def loft(rings, closed=True, ends=False, crease=50) -> Piece:
    """Натянуть поверхность на ряд сечений; каждое обходится против часовой, если смотреть навстречу ходу."""
    r = np.asarray(rings, float)
    n = r.shape[1] if closed else r.shape[1] - 1
    nxt = np.roll(r, -1, 1)
    A, B, C, D = r[:-1, :n], nxt[:-1, :n], nxt[1:, :n], r[1:, :n]
    p = np.stack([A, B, C, A, C, D], 2).reshape(-1, 3)
    if ends:
        fan = lambda ring, way: np.stack([np.broadcast_to(ring.mean(0), ring.shape), ring, np.roll(ring, -1, 0)][::way], 1).reshape(-1, 3)
        p = np.concatenate([p, fan(r[0], -1), fan(r[-1], 1)])
    t = p.reshape(-1, 3, 3)
    ok = np.linalg.norm(np.cross(t[:, 1] - t[:, 0], t[:, 2] - t[:, 0]), axis=1) > 1e-10
    p = p[np.repeat(ok, 3)]
    return Piece(p, creased(p, crease))


def slope(q, d0, d1, z0, z1, n=7) -> Piece:
    """Штампованный уступ: S-образный переход от контура, сдвинутого на d0 на высоте z0, к сдвинутому на d1 на высоте z1."""
    t = np.linspace(0, 1, n + 1)
    p = loft([np.column_stack([grow(q, d0 + (d1 - d0) * a), np.full(len(q), z0 + (z1 - z0) * a * a * (3 - 2 * a))]) for a in t], True, crease=70)
    return p if p.n[:, 2].mean() > 0 else p.inside_out()


def bent(path, r, n=6):
    """Скруглить углы пространственной ломаной."""
    pts = np.asarray(path, float)
    out = [pts[0]]
    for i in range(1, len(pts) - 1):
        p = pts[i]
        u, v = pts[i - 1] - p, pts[i + 1] - p
        lu, lv = np.linalg.norm(u), np.linalg.norm(v)
        u, v = u / lu, v / lv
        angle = math.acos(max(-1., min(1., float(u @ v))))
        if angle > math.pi - .02 or r <= 0:
            out.append(p); continue
        t = min(r / math.tan(angle / 2), lu * .49 if i > 1 else lu * .98, lv * .49 if i < len(pts) - 2 else lv * .98)
        rad = t * math.tan(angle / 2)
        mid = (u + v) / np.linalg.norm(u + v)
        c = p + mid * rad / math.sin(angle / 2)
        a, b = p + u * t - c, p + v * t - c
        full = math.pi - angle
        side = b - a * (a @ b) / (a @ a)
        side = side / np.linalg.norm(side) * rad
        m = max(2, math.ceil(n * full / (math.pi / 2)))
        out += [c + a * math.cos(full * j / m) + side * math.sin(full * j / m) for j in range(m + 1)]
    out.append(pts[-1])
    return np.array(out)


def tube(path, r, n=12, bend=0., seg=6, ends=True, shape=None, crease=50) -> Piece:
    """Проволока или труба вдоль пути; shape — своё сечение вместо круга."""
    q = bent(path, bend, seg) if bend > 0 else np.asarray(path, float)
    d = np.diff(q, axis=0)
    d /= np.linalg.norm(d, axis=1, keepdims=True)
    tang = np.concatenate([d[:1], d[:-1] + d[1:], d[-1:]])
    tang /= np.linalg.norm(tang, axis=1, keepdims=True)
    side = np.cross(tang[0], [0, 0, 1.] if abs(tang[0][2]) < .9 else [1., 0, 0])
    side /= np.linalg.norm(side)
    s = disc(0, 0, r, n) if shape is None else np.asarray(shape, float)
    rings = []
    for c, t in zip(q, tang):
        side = side - t * (side @ t)
        side /= np.linalg.norm(side)
        rings.append(c + s[:, :1] * side + s[:, 1:] * np.cross(t, side))
    return loft(rings, True, ends, crease)


_caps: dict[str, float] = {}


def letters(text, font, cap_height, depth, bevel=0., gap=1., smooth=3) -> Piece:
    """Объёмный текст шрифтом Windows: основание в z = 0, центр строки в начале координат."""
    path = str(FONTS / font)
    def mesh(s, size, extrude, edge):
        c = bpy.data.curves.new('letters', 'FONT')
        c.font, c.body, c.size, c.space_character, c.resolution_u = bpy.data.fonts.load(path, check_existing=True), s, size, gap, smooth
        c.extrude, c.bevel_depth, c.bevel_resolution, c.offset = extrude, edge, 1, -edge
        o = bpy.data.objects.new('letters', c)
        me = bpy.data.meshes.new_from_object(o)
        me.calc_loop_triangles()
        v = np.array([q.co[:] for q in me.vertices], float).reshape(-1, 3)
        f = np.array([t.vertices[:] for t in me.loop_triangles], int).reshape(-1, 3)
        bpy.data.meshes.remove(me); bpy.data.objects.remove(o); bpy.data.curves.remove(c)
        return v[f].reshape(-1, 3)
    if font not in _caps: _caps[font] = float(np.ptp(mesh('H', 1., 0., 0.)[:, 1]))
    p = mesh(text, cap_height / _caps[font], max(depth / 2 - bevel, 0), bevel)
    p[:, 0] -= (p[:, 0].min() + p[:, 0].max()) / 2
    p[:, 1] -= cap_height / 2
    p[:, 2] -= p[:, 2].min()
    t = p.reshape(-1, 3, 3)
    p = p[np.repeat(np.linalg.norm(np.cross(t[:, 1] - t[:, 0], t[:, 2] - t[:, 0]), axis=1) > 1e-9, 3)]
    n = creased(p, 40)
    side = np.where(n.reshape(-1, 3, 3)[:, :, 2].min(1) > .9, TOP, WALL)
    return Piece(p, n, t=side)


# ---------- мелочи, которые есть везде ----------

def cross_shape(size, width, r=.0):
    a, b = size / 2, width / 2
    q = loop((-b, -a), (b, -a), (b, -b), (a, -b), (a, b), (b, b), (b, a), (-b, a), (-b, b), (-a, b), (-a, -b), (-b, -b))
    return rounded(q, r, 2) if r else q


def star(r0, r1, k=6, n=3):
    """Шлиц Torx."""
    a = np.arange(k * 2 * n) * math.tau / (k * 2 * n)
    r = (r0 + r1) / 2 + (r1 - r0) / 2 * np.cos(a * k)
    return np.stack([r * np.cos(a), r * np.sin(a)], -1)


def screw(d=5., h=1.6, slot='phillips', dome=.55, deep=.6, n=28) -> Piece:
    """Головка винта на плоскости z = 0 со шлицем."""
    r = d / 2
    if slot == 'phillips': cut = cross_shape(d * .58, d * .15, d * .02)
    elif slot == 'torx': cut = star(r * .40, r * .54)
    elif slot == 'hex': cut = disc(0, 0, r * .55, 6)
    else: cut = None
    b = h * dome
    if cut is None: return plate([disc(0, 0, r, n)], 0, h, top=b, seg=3, caps=(False, True))
    head = plate(region(disc(0, 0, r, n), cut), h * (1 - deep), h, top=b * .98, hole=d * .015, seg=3, caps=(False, True))
    skirt = lathe([(r, 0), (r, h * (1 - deep))], n) if deep < 1 else None
    floor = cap([cut], h * (1 - deep))
    return join(head, skirt, floor)


def pins(xs, ys, w, z0, z1, top=.12) -> Piece:
    """Ряды квадратных штырей."""
    return bar(w, w, z0, z1, top=top, seg=1).without(BOTTOM).many([(x, y) for x in xs for y in ys])


def dish(d, deep, lip=.3, n=32) -> Piece:
    """Углубление под винт: воронка ниже плоскости z = 0."""
    r = d / 2
    return lathe([(r, 0), (r - lip * .35, -lip * .35), (r - lip, -deep), (0, -deep)], n, 30)
