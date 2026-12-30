"""Рисование текстур: холст в миллиметрах детали, шрифты Windows, бесшовные шумы, карты нормалей."""
import math
import os
import pathlib

import blf
import imbuf
import numpy as np
import OpenImageIO as oiio

FONTS = pathlib.Path(os.environ.get('WINDIR', r'C:\Windows')) / 'Fonts'
_faces: dict[str, int] = {}


def rgb(c):
    if isinstance(c, str):
        c = c.lstrip('#')
        return np.array([int(c[i:i + 2], 16) / 255 for i in (0, 2, 4)], np.float32)
    return np.broadcast_to(np.asarray(c, np.float32), (3,))


def linear(c):
    c = np.asarray(rgb(c), float)
    return np.where(c <= .04045, c / 12.92, ((c + .055) / 1.055) ** 2.4)


# ---------- шрифты ----------

def face(name):
    if name not in _faces:
        i = blf.load(str(FONTS / name))
        if i < 0: raise FileNotFoundError(name)
        _faces[name] = i
    return _faces[name]


def glyphs(text, font, cap, gap=0., wide=1., fx=0., fy=0.):
    """Строка как маска покрытия. cap — высота прописной в пикселях, gap — разрядка, wide — растяжение по ширине.
    fx, fy — дробный сдвиг вправо и вверх. Возвращает (маска, пикселей под базовой линией, поле слева, ширина строки)."""
    f = face(font)
    ss = min(10, max(2, math.ceil(44 / max(cap, 1))))
    blf.size(f, 256.)
    em = 256. / blf.dimensions(f, 'H')[1] * cap * ss
    blf.size(f, em)
    span = lambda s: blf.dimensions(f, s + '|')[0] - blf.dimensions(f, '|')[0]
    places = [span(text[:i]) + gap * ss / wide * i for i in range(len(text))] if gap else [0.]
    width = (places[-1] + span(text[-1]) if gap else span(text)) if text else 0
    pad = math.ceil(cap * .5) + 2
    out = math.ceil(width / ss * wide) + 2 * pad + 2  # ширина маски после растяжения
    W, H = math.ceil(out * ss / wide), math.ceil(cap) + 2 * pad
    buf = imbuf.new((W, H * ss))
    blf.color(f, 1, 1, 1, 1)
    with blf.bind_imbuf(f, buf):
        for x, s in zip(places, text if gap else [text]):
            blf.position(f, (pad + fx) * ss / wide + x, (pad + fy) * ss, 0)
            blf.draw_buffer(f, s)
    with buf.with_buffer() as v: a = np.array(v, np.uint8).reshape(H * ss, W, -1)[::-1, :, 0].astype(np.float32) / 255
    buf.free()
    a = a.reshape(H, ss, W).mean(1)
    c = np.concatenate([np.zeros((H, 1), np.float32), np.cumsum(a, 1, dtype=np.float64).astype(np.float32)], 1)
    at = np.minimum(np.arange(out + 1) * ss / wide, W)
    lo = np.floor(at).astype(int)
    s = c[:, lo] + (c[:, np.minimum(lo + 1, W)] - c[:, lo]) * (at - lo)
    return np.clip(np.diff(s, axis=1) * wide / ss, 0, 1), pad, pad, width / ss * wide


# ---------- шумы ----------

def noise(h, w, size, seed, stretch=1., band=True):
    """Бесшовный шум со средним 0 и разбросом 1; size — размер пятна в пикселях, stretch > 1 вытягивает его вдоль строк."""
    f = np.fft.rfft2(np.random.default_rng(seed).standard_normal((h, w)))
    k = np.hypot(np.fft.rfftfreq(w)[None] * size * stretch, np.fft.fftfreq(h)[:, None] * size)
    f *= k * np.exp(-2 * k * k) if band else np.exp(-2 * k * k)
    f[0, 0] = 0
    a = np.fft.irfft2(f, (h, w))
    return (a / a.std()).astype(np.float32)


def clouds(h, w, size, seed, octaves=4, fall=.55, stretch=1.):
    return sum(noise(h, w, max(size / 2 ** i, 1.2), seed + i, stretch, False) * fall ** i for i in range(octaves)) / math.sqrt(sum(fall ** (2 * i) for i in range(octaves)))


def blur(a, px):
    """Размытие по Гауссу; края заворачиваются."""
    h, w = a.shape
    k = np.fft.rfftfreq(w)[None] ** 2 + np.fft.fftfreq(h)[:, None] ** 2
    return np.fft.irfft2(np.fft.rfft2(a) * np.exp(-2 * (math.pi * px) ** 2 * k), (h, w)).astype(np.float32)


def bumps(height, ppm, wrap=False, power=1.):
    """Карта нормалей из рельефа в миллиметрах; зелёный канал смотрит вверх, как велит glTF."""
    h = height * power * ppm / 2
    if wrap: dx, dy = np.roll(h, -1, 1) - np.roll(h, 1, 1), np.roll(h, -1, 0) - np.roll(h, 1, 0)
    else:
        q = np.pad(h, 1, 'edge')
        dx, dy = q[1:-1, 2:] - q[1:-1, :-2], q[2:, 1:-1] - q[:-2, 1:-1]
    n = np.stack([-dx, dy, np.ones_like(h)], -1)
    return n / np.linalg.norm(n, axis=-1, keepdims=True) * .5 + .5


def save(path, a, quality=90):
    """quality 0..100 — WebP с потерями, None — без потерь."""
    a = np.asarray(a)
    if a.ndim == 2: a = np.repeat(a[..., None], 3, -1)
    a = (np.clip(a, 0, 1) * 255 + .5).astype(np.uint8)
    spec = oiio.ImageSpec(a.shape[1], a.shape[0], 3, 'uint8')
    spec.attribute('Compression', 'lossless' if quality is None else f'webp:{quality}')
    b = oiio.ImageBuf(spec)
    b.set_pixels(oiio.ROI(), a.copy())
    if not b.write(str(path)): raise OSError(b.geterror())
    return path


def shrink(a, w, h):
    """Плавно изменить размер массива."""
    a = np.atleast_3d(np.asarray(a, np.float32))
    b = oiio.ImageBuf(oiio.ImageSpec(a.shape[1], a.shape[0], a.shape[2], 'float'))
    b.set_pixels(oiio.ROI(), a.copy())
    r = oiio.ImageBufAlgo.resize(b, roi=oiio.ROI(0, w, 0, h, 0, 1, 0, a.shape[2])).get_pixels('float').reshape(h, w, -1)
    return r[..., 0] if a.shape[2] == 1 else r


# ---------- холст ----------

class Sheet:
    """Цвет (sRGB), шероховатость, металличность и рельеф. Координаты те же, что у детали: x вправо, y вверх, мм."""

    def __init__(self, x0, y0, x1, y1, ppm, color='#101010', rough=.5, metal=0., mirror=False):
        self.rect, self.ppm, self.mirror = (x0, y0, x1, y1), ppm, mirror
        self.w, self.h = round((x1 - x0) * ppm), round((y1 - y0) * ppm)
        s = (self.h, self.w)
        self.color = np.empty((*s, 3), np.float32)
        self.color[:] = rgb(color)
        self.rough, self.metal, self.lift = np.full(s, rough, np.float32), np.full(s, metal, np.float32), np.zeros(s, np.float32)
        self.ao = None
        self.frame = None  # место на общем листе, если холст уложен через gather

    def uv(self, p):
        """Точки детали (мм) в координаты текстуры. Зеркальный холст рисуется так, как его видят с изнанки:
        'x' — деталь перевернули вокруг вертикали, 'y' — вокруг горизонтали."""
        x0, y0, x1, y1 = self.rect
        x = -p[:, 0] if self.mirror in (True, 'x') else p[:, 0]
        y = -p[:, 1] if self.mirror == 'y' else p[:, 1]
        w = np.stack([(x - x0) / (x1 - x0), (y1 - y) / (y1 - y0)], -1)
        return w if self.frame is None else w * self.frame[2:] + self.frame[:2]

    def wrap(self, piece, tag=None, at=(0, 0), flip=None):
        """Наложить холст на кусок сверху (или снизу, если холст зеркальный).
        Когда на листе несколько видов рядом: at — сдвиг нужного вида, flip='x'/'y' — вид с изнанки."""
        w = self.uv(piece.p if at == (0, 0) and flip is None else piece.p[:, :2] * {None: (1, 1), 'x': (-1, 1), 'y': (1, -1)}[flip] + at)
        if tag is None: return piece.but(uv=w)
        q, k = piece.uv.copy(), np.repeat(np.isin(piece.t, tag), 3)
        q[k] = w[k]
        return piece.but(uv=q)

    def window(self, a, b, c, d):
        x0, y0, x1, y1 = self.rect
        s = self.ppm
        i0, i1 = max(0, math.floor((a - x0) * s) - 1), min(self.w, math.ceil((c - x0) * s) + 1)
        j0, j1 = max(0, math.floor((y1 - d) * s) - 1), min(self.h, math.ceil((y1 - b) * s) + 1)
        if i0 >= i1 or j0 >= j1: return None, None, None
        return (slice(j0, j1), slice(i0, i1)), (x0 + (np.arange(i0, i1, dtype=np.float32) + .5) / s)[None], (y1 - (np.arange(j0, j1, dtype=np.float32) + .5) / s)[:, None]

    def ink(self, at, a, color=None, rough=None, metal=None, lift=None, level=None, alpha=1.):
        """Положить краску по маске a в окно at. lift прибавляет высоту, level задаёт её."""
        a = a * alpha
        if color is not None: self.color[at] += (rgb(color) - self.color[at]) * a[..., None]
        if rough is not None: self.rough[at] += (rough - self.rough[at]) * a
        if metal is not None: self.metal[at] += (metal - self.metal[at]) * a
        if lift is not None: self.lift[at] += lift * a
        if level is not None: self.lift[at] += (level - self.lift[at]) * a
        return self

    def _soft(self, d): return np.clip(.5 - d * self.ppm, 0, 1)

    def box(self, x, y, w, h, r=0., line=None, **ink):
        """Прямоугольник с центром в (x, y); line — рисовать только рамку такой толщины."""
        at, X, Y = self.window(x - w / 2, y - h / 2, x + w / 2, y + h / 2)
        if at is None: return self
        qx, qy = np.abs(X - x) - w / 2 + r, np.abs(Y - y) - h / 2 + r
        d = np.hypot(np.maximum(qx, 0), np.maximum(qy, 0)) + np.minimum(np.maximum(qx, qy), 0) - r
        return self.ink(at, self._soft(d) if line is None else self._soft(np.abs(d + line / 2) - line / 2), **ink)

    def dot(self, x, y, r, line=None, **ink):
        at, X, Y = self.window(x - r, y - r, x + r, y + r)
        if at is None: return self
        d = np.hypot(X - x, Y - y) - r
        return self.ink(at, self._soft(d) if line is None else self._soft(np.abs(d + line / 2) - line / 2), **ink)

    def line(self, pts, width, closed=False, **ink):
        q = np.asarray(pts, np.float32)
        if closed: q = np.concatenate([q, q[:1]])
        lo, hi = q.min(0) - width / 2, q.max(0) + width / 2
        at, X, Y = self.window(lo[0], lo[1], hi[0], hi[1])
        if at is None: return self
        a = np.zeros((Y.shape[0], X.shape[1]), np.float32)
        ox, oy = at[1].start, at[0].start
        for p, e in zip(q[:-1], q[1:]):
            l, h = np.minimum(p, e) - width / 2, np.maximum(p, e) + width / 2
            w, x, y = self.window(l[0], l[1], h[0], h[1])
            if w is None: continue
            v = e - p
            t = np.clip(((x - p[0]) * v[0] + (y - p[1]) * v[1]) / max(float(v @ v), 1e-9), 0, 1)
            c = self._soft(np.hypot(x - p[0] - t * v[0], y - p[1] - t * v[1]) - width / 2)
            k = (slice(w[0].start - oy, w[0].stop - oy), slice(w[1].start - ox, w[1].stop - ox))
            a[k] = np.maximum(a[k], c)
        return self.ink(at, a, **ink)

    def area(self, loops, **ink):
        """Залить область из контуров (чётность), края сглажены по расстоянию."""
        if isinstance(loops, np.ndarray): loops = [loops]
        lo, hi = np.min([q.min(0) for q in loops], 0), np.max([q.max(0) for q in loops], 0)
        at, X, Y = self.window(lo[0], lo[1], hi[0], hi[1])
        if at is None: return self
        odd = np.zeros((Y.shape[0], X.shape[1]), bool)
        d = np.full(odd.shape, 1e9, np.float32)
        for q in loops:
            for (ax, ay), (bx, by) in zip(q, np.roll(q, -1, 0)):
                vx, vy = bx - ax, by - ay
                t = np.clip(((X - ax) * vx + (Y - ay) * vy) / max(vx * vx + vy * vy, 1e-9), 0, 1)
                np.minimum(d, np.hypot(X - ax - t * vx, Y - ay - t * vy), out=d)
                if ay != by: odd ^= ((ay > Y) != (by > Y)) & (X < ax + (Y - ay) * vx / vy)
        return self.ink(at, self._soft(np.where(odd, -d, d)), **ink)

    def text(self, s, x, y, cap, font='arialbd.ttf', align='l', mid=False, gap=0., wide=1., turn=0, fit=None, **ink):
        """Строка: cap — высота прописной в мм, turn — поворот 0/90/180/270, fit — ужать до такой ширины. Возвращает ширину в мм."""
        k = self.ppm
        if not s: return 0.
        width = glyphs(s, font, cap * k, gap * k, wide)[3]
        if fit is not None and width > fit * k: width, wide = fit * k, wide * fit * k / width
        x0, _, _, y1 = self.rect
        px, py = (x - x0) * k, (y1 - y) * k  # точка привязки в пикселях, y вниз
        ax, ay = {'l': 0., 'c': width / 2, 'r': width}[align], cap * k / 2 if mid else 0.
        up, down, q = math.ceil, math.floor, turn % 360
        # начало базовой линии на листе и дробные доли, которые должен учесть растр
        bx, by = {0: (px - ax, py + ay), 90: (px + ay, py + ax), 180: (px + ax, py - ay), 270: (px - ay, py - ax)}[q]
        fx, fy = {0: (bx - down(bx), up(by) - by), 90: (up(by) - by, up(bx) - bx), 180: (up(bx) - bx, by - down(by)), 270: (by - down(by), bx - down(bx))}[q]
        a, low, left, _ = glyphs(s, font, cap * k, gap * k, wide, fx, fy)
        h, w = a.shape
        i, j = {0: (down(bx) - left, up(by) - h + low), 90: (up(bx) - h + low, up(by) - w + left), 180: (up(bx) - w + left, down(by) - low), 270: (down(bx) - low, down(by) - left)}[q]
        a = np.rot90(a, q // 90)
        h, w = a.shape
        i0, j0, i1, j1 = max(i, 0), max(j, 0), min(i + w, self.w), min(j + h, self.h)
        if i0 < i1 and j0 < j1: self.ink((slice(j0, j1), slice(i0, i1)), a[j0 - j:j1 - j, i0 - i:i1 - i], **ink)
        return width / k

    def bars(self, x, y, w, h, seed, **ink):
        """Штрихкод: левый нижний угол и размер."""
        rng = np.random.default_rng(seed)
        steps = []
        while sum(steps) < 95: steps.append(int(rng.choice([1, 1, 1, 2, 2, 3, 4])))
        unit, at = w / sum(steps), x
        for i, s in enumerate(steps):
            if i % 2 == 0: self.box(at + s * unit / 2, y + h / 2, s * unit, h, **ink)
            at += s * unit
        return self

    def matrix(self, x, y, size, seed, n=18, qr=False, **ink):
        """Двумерный код из модулей: левый нижний угол и сторона."""
        rng = np.random.default_rng(seed)
        m = rng.random((n, n)) < .5
        if qr:
            for a, b in ((0, 0), (0, n - 7), (n - 7, 0)):
                m[max(a - 1, 0):a + 8, max(b - 1, 0):b + 8] = False
                m[a:a + 7, b:b + 7] = True
                m[a + 1:a + 6, b + 1:b + 6] = False
                m[a + 2:a + 5, b + 2:b + 5] = True
        else:
            m[-1], m[:, 0] = True, True
            m[0], m[:, -1] = np.arange(n) % 2 == 0, np.arange(n) % 2 == 1
        u = size / n
        for j, i in zip(*np.nonzero(m)): self.box(x + (i + .5) * u, y + size - (j + .5) * u, u * 1.04, u * 1.04, **ink)
        return self

    def bin(self, x, y, k=1., **ink):
        """Перечёркнутый бак: центр и масштаб, при k = 1 высота 4.4 мм."""
        q = lambda *p: [(x + a * k, y + b * k) for a, b in p]
        self.line(q((-1.1, 1.0), (-.8, -1.5), (.8, -1.5), (1.1, 1.0)), .2 * k, True, **ink)
        self.line(q((-1.4, 1.05), (1.4, 1.05)), .22 * k, **ink)
        self.line(q((-1.6, 1.7), (1.6, -1.9)), .2 * k, **ink)
        self.line(q((1.6, 1.7), (-1.6, -1.9)), .2 * k, **ink)
        return self.box(x, y - 2.65 * k, 2.9 * k, .42 * k, **ink)

    def mottle(self, amount, size, seed, rough=0.):
        """Едва заметная неровность тона и блеска, без которой поверхность выглядит нарисованной."""
        n = clouds(self.h, self.w, size * self.ppm, seed)
        self.color = np.clip(self.color * (1 + n[..., None] * amount), 0, 1)
        if rough: self.rough = np.clip(self.rough + clouds(self.h, self.w, size * self.ppm * .6, seed + 9) * rough, .03, 1)
        return self

    # ---------- выгрузка ----------

    def dressed(self, contact=.55):
        """Цвет с мягкой контактной тенью."""
        if self.ao is None: return self.color
        lin = np.where(self.color <= .04045, self.color / 12.92, ((self.color + .055) / 1.055) ** 2.4)
        lin = lin * (1 - contact * (1 - self.ao[..., None]))
        return np.where(lin <= .0031308, lin * 12.92, 1.055 * np.maximum(lin, 1e-9) ** (1 / 2.4) - .055)

    def orm(self): return np.stack([np.ones_like(self.rough) if self.ao is None else self.ao, self.rough, self.metal], -1)


def gather(*sheets, gap=8):
    """Уложить холсты полками на один лист: у каждого свой масштаб, а вызов отрисовки общий. Звать до wrap."""
    W = max(s.w for s in sheets)
    spots, x, y, row = [], 0, 0, 0
    for s in sheets:
        if x and x + s.w > W: x, y, row = 0, y + row + gap, 0
        spots.append((x, y))
        x, row = x + s.w + gap, max(row, s.h)
    H, k = y + row, sheets[0].ppm
    big = Sheet(0, 0, W / k, H / k, k)
    for s, (x, y) in zip(sheets, spots):
        # край холста тянется в зазор, чтобы мип-уровни не подмешивали соседей
        w, h = min(s.w + gap, W - x), min(s.h + gap, H - y)
        spread = lambda a: np.pad(a, ((0, h - s.h), (0, w - s.w), (0, 0))[:a.ndim], 'edge')
        at = slice(y, y + h), slice(x, x + w)
        big.color[at], big.rough[at], big.metal[at], big.lift[at] = spread(s.color), spread(s.rough), spread(s.metal), spread(s.lift) * s.ppm / k
        s.frame = np.array([x / W, y / H, s.w / W, s.h / H])
    return big


class Atlas(Sheet):
    """Общий лист мелочей: внизу палитра однотонных образцов, выше — рисунки граней, уложенные полками."""

    def __init__(self, w, h, ppm):
        super().__init__(0, 0, w, h, ppm, '#0c0c0d', .6)
        self.swatches: dict[str, tuple] = {}
        self.cell = max(8 / ppm, w / 40)
        self.x, self.y, self.row = 0., self.cell * 2 + 4 / ppm, 0.

    def swatch(self, name, color=None, rough=.5, metal=0.):
        if name not in self.swatches:
            i = len(self.swatches)
            c = self.cell
            n = int((self.rect[2] + 1e-6) // c)
            x, y = (i % n + .5) * c, (i // n + .5) * c
            if i >= n * 2: raise ValueError('палитра кончилась')
            self.box(x, y, c, c, color=color, rough=rough, metal=metal)
            self.swatches[name] = (x / self.rect[2], 1 - y / self.rect[3])
        return self.swatches[name]

    def place(self, w, h):
        """Занять место под грань w x h мм; вернуть её левый нижний угол и прямоугольник развёртки (u0, v0, u1, v1)."""
        gap = 3 / self.ppm
        if self.x + w > self.rect[2]: self.x, self.y, self.row = 0., self.y + self.row + gap, 0.
        x, y = self.x, self.y
        if y + h > self.rect[3]: raise ValueError(f'лист мелочей полон: {y + h:.1f} из {self.rect[3]:.1f} мм')
        self.x, self.row = self.x + w + gap, max(self.row, h)
        W, H = self.rect[2], self.rect[3]
        return x, y, (x / W, 1 - (y + h) / H, (x + w) / W, 1 - y / H)
