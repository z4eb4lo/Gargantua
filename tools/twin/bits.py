"""Мелочь на платах: микросхемы, резисторы, конденсаторы, разъёмы. Всё красится образцами из общего листа."""
import numpy as np

from kit import BOTTOM, EDGE, TOP, WALL, Piece, arc, bar, block, cap, cross_shape, disc, join, lathe, loop, minus, plate, rect, region, rounded, screw, solid, tube
from paint import Atlas, clouds

SWATCHES = {
    'epoxy': ('#131315', .46, 0), 'black': ('#0b0b0c', .5, 0), 'deep': ('#030303', .95, 0), 'nylon': ('#17171a', .62, 0),
    'tin': ('#c6c9cc', .34, 1), 'solder': ('#a9adb2', .42, 1), 'steel': ('#b4b6b8', .28, 1), 'dark-steel': ('#4a4b4e', .36, 1), 'nickel': ('#cfc9bd', .2, 1),
    'gold': ('#e9b955', .26, 1), 'copper': ('#d98a5c', .3, 1), 'alu': ('#c9cbce', .36, 1),
    'mlcc': ('#8d7458', .5, 0), 'mlcc2': ('#a48a68', .5, 0), 'white': ('#d9d9d4', .55, 0), 'ferrite': ('#262628', .7, 0), 'grey': ('#5d6064', .55, 0),
    'beige': ('#c9b48e', .55, 0), 'red': ('#8e1414', .45, 0), 'blue': ('#1c4f9c', .5, 0), 'green': ('#0d3a22', .5, 0), 'led': ('#e8e2c8', .3, 0),
    'core': ('#1d1911', .7, 0), 'laminate': ('#3f4a2c', .72, 0),
}


class Bits:
    def __init__(self, look, w=64, h=64, ppm=16):
        self.look, self.sheet = look, Atlas(w, h, ppm)
        for k, v in SWATCHES.items(): self.sheet.swatch(k, *v)

    def c(self, piece: Piece, name, tag=None):
        """Покрасить образцом палитры."""
        return piece.of(self.look).tint(self.sheet.swatches[name], tag) if tag is None else piece.tint(self.sheet.swatches[name], tag)

    # ---------- микросхемы ----------

    def art(self, w, h, lines=(), dot=True, color='#151517', ink='#8d8f90', font='arialbd.ttf', seed=1, strong=.8):
        """Грань корпуса с лазерной маркировкой. lines: (текст, x, y, высота[, шрифт[, поворот]]) от центра, мм. Возвращает развёртку."""
        s = self.sheet
        x, y, uv = s.place(w, h)
        cx, cy = x + w / 2, y + h / 2
        s.box(cx, cy, w + 2 / s.ppm, h + 2 / s.ppm, color=color, rough=.46, metal=0)
        at, X, Y = s.window(x, y, x + w, y + h)
        n = clouds(Y.shape[0], X.shape[1], .5 * s.ppm, seed)
        s.color[at] = np.clip(s.color[at] * (1 + .10 * n[..., None]), 0, 1)
        s.rough[at] = np.clip(s.rough[at] + .035 * n, .1, 1)
        if dot: s.dot(x + w * .1 + .15, y + h - h * .1 - .15, min(w, h) * .045 + .06, color='#0a0a0b', rough=.22)
        for t, dx, dy, size, *f in lines: s.text(t, cx + dx, cy + dy, size, f[0] if f else font, 'c', True, turn=f[1] if len(f) > 1 else 0, color=ink, rough=.62, alpha=strong)
        return uv

    def chip(self, w, h, t, art=None, lift=.0, bevel=.09, color='epoxy'):
        """Корпус без ножек: BGA, QFN, силовой ключ."""
        q = self.c(bar(w, h, lift, t, r=.12, top=bevel, seg=1, n=1), color)
        if art: q = q.lay((-w / 2, -h / 2, w / 2, h / 2), art, TOP)
        return q.without(BOTTOM) if lift <= 0 else q

    def bga(self, w, h, t, art=None, pitch=.8, gap=.22):
        """Память и контроллеры: подложка, видимый по краю ряд шариков, литой верх."""
        ball = self.c(lathe([(.15, 0), (.21, gap / 2), (.15, gap)], 5), 'solder')
        nx, ny = int((w - .9) / pitch), int((h - .9) / pitch)
        spots = [((j - (nx - 1) / 2) * pitch, e * (h / 2 - .45)) for j in range(nx) for e in (-1, 1)] + [(e * (w / 2 - .45), (j - (ny - 1) / 2) * pitch) for j in range(ny) for e in (-1, 1)]
        top = self.c(bar(w - .06, h - .06, gap + .2, t, r=.1, top=.05, seg=1, n=1), 'epoxy').without(BOTTOM)
        if art: top = top.lay((-w / 2, -h / 2, w / 2, h / 2), art, TOP)
        return join(self.c(bar(w, h, gap, gap + .2), 'laminate'), top, ball.many(spots))

    def soic(self, w, h, t, legs, pitch=1.27, art=None, reach=1., leg=.42, sides=2):
        """Корпус с ножками-крыльями; ножки по сторонам ±x (и ±y для QFP)."""
        body = self.chip(w, h, t, art, .12, .14)
        path = [(0, 0, t * .55), (reach * .35, 0, t * .55), (reach * .55, 0, .07), (reach, 0, .07)]
        foot = self.c(tube(path, 0, bend=.12, seg=2, shape=rect(-leg / 2, -.07, leg / 2, .07)), 'tin')
        row = [(-(legs - 1) / 2 + i) * pitch for i in range(legs)]
        spots = [(w / 2 - .02, y, 0, 0) for y in row] + [(-w / 2 + .02, y, 0, 180) for y in row]
        if sides == 4: spots += [(x, h / 2 - .02, 0, 90) for x in row] + [(x, -h / 2 + .02, 0, 270) for x in row]
        return join(body, foot.many(spots))

    def pads(self, w, h, n, pitch, side=.22, long=.5):
        """Выводы QFN по периметру, чуть видны из-под корпуса."""
        row = [(-(n - 1) / 2 + i) * pitch for i in range(n)]
        one = self.c(bar(long, side, 0, .05, top=.02, seg=1), 'tin').without(BOTTOM)
        return one.many([(w / 2, y, 0, 0) for y in row] + [(-w / 2, y, 0, 180) for y in row] + [(x, h / 2, 0, 90) for x in row] + [(x, -h / 2, 0, 270) for x in row])

    # ---------- рассыпуха ----------

    def two(self, l, w, t, body, end='tin', cap_=.24):
        """Чип-компонент с лужёными торцами, вытянут вдоль x."""
        e = l * cap_
        big = l > 1.1  # мелочь до 0402 обходится одной фаской
        mid = self.c(bar(l - 2 * e + .02, w * .94, 0, t * .96, top=t * .05 if big else 0, seg=1), body).without(BOTTOM)
        tip = self.c(bar(e, w, 0, t, r=min(e, w) * .12 if big else 0, top=min(t, w) * .16, seg=2 if big else 1, n=1), end).without(BOTTOM)
        return join(mid, tip.many([(-l / 2 + e / 2, 0), (l / 2 - e / 2, 0)]))

    def r0402(self): return self.two(1.0, .5, .34, 'black', cap_=.22)
    def r0603(self): return self.two(1.6, .8, .45, 'black', cap_=.2)
    def c0402(self, kind='mlcc'): return self.two(1.0, .5, .5, kind)
    def c0603(self, kind='mlcc'): return self.two(1.6, .8, .8, kind)
    def c0805(self, kind='mlcc'): return self.two(2.0, 1.25, 1.1, kind)
    def c1206(self, kind='mlcc'): return self.two(3.2, 1.6, 1.5, kind)

    def array(self):
        """Резисторная сборка 4 x 0402."""
        body = self.c(bar(2.0, .9, .02, .4, top=.03, seg=1), 'black').without(BOTTOM)
        pad = self.c(bar(.3, .26, 0, .42, top=.04, seg=1), 'tin').without(BOTTOM)
        return join(body, pad.many([(-.75 + .5 * i, s * .42) for i in range(4) for s in (-1, 1)]))

    def can(self, d=6.3, h=8., mark='#1d1f24', text=('560', '6.3V'), seed=3, n=28, body='alu'):
        """Твердотельный конденсатор: алюминиевый стакан с пояском, на торце тёмный сектор."""
        r = d / 2
        base = self.c(bar(d + .5, d + .5, 0, .7, r=.9, top=.12, seg=1, n=2), 'black').without(BOTTOM)
        prof = rounded([(r * .93, .7), (r, 1.1), (r, 1.9), (r * .9, 2.2), (r, 2.5), (r, h), (r * .82, h), (0, h)], [0, .15, .25, .3, .25, .55, 0, 0] if n > 20 else [0, 0, 0, 0, 0, .55, 0, 0], 3 if n > 20 else 1, False)
        body = self.c(lathe(prof, n), body)
        s = self.sheet
        x, y, uv = s.place(d, d)
        cx, cy = x + r, y + r
        s.box(cx, cy, d + .2, d + .2, color='#c2c4c7', rough=.38, metal=1)
        s.area(np.concatenate([arc(cx, cy, r * .86, 115, 245, 20)]), color=mark, rough=.5, metal=0)
        for i, t in enumerate(text): s.text(t, cx + r * .22, cy + r * (.2 - .52 * i), r * .3, 'arialbd.ttf', 'c', True, color='#24262a', rough=.55, metal=0)
        top = body.p[:, 2].reshape(-1, 3).min(1) > h - 1e-6
        t = body.t.copy(); t[top] = TOP
        return join(base, body.but(t=t).lay((-r, -r, r, r), uv, TOP))

    def choke(self, w=7., h=7., t=4., text='R22', color='#3a3c40'):
        """Дроссель питания: прессованный феррит с выводами."""
        uv = self.art(w - .5, h - .5, [(text, 0, 0, w * .2)], False, color, '#a6a8aa')
        body = self.c(bar(w, h, .15, t, r=.5, top=.28, bot=.1, seg=2, n=2), 'grey').lay((-w / 2, -h / 2, w / 2, h / 2), uv, TOP)
        lead = self.c(bar(.9, w * .5, 0, t * .5, top=.08, seg=1), 'tin').without(BOTTOM)
        return join(body, lead.many([(-w / 2 - .02, 0), (w / 2 + .02, 0)]))

    def crystal(self, l=3.2, w=2.5, t=.8):
        base = self.c(bar(l, w, 0, t * .45, r=.2, seg=1, n=1), 'beige').without(BOTTOM)
        return join(base, self.c(bar(l - .25, w - .25, t * .45, t, r=.35, top=.12, seg=2, n=2), 'steel').without(BOTTOM))

    def header(self, nx, ny, pitch=2.54, h=8.5, base=2.5, drop=()):
        """Штыревая колодка; drop — пропущенные места (ключ)."""
        at = [((i - (nx - 1) / 2) * pitch, (j - (ny - 1) / 2) * pitch) for i in range(nx) for j in range(ny) if (i, j) not in drop]
        pin = self.c(bar(.62, .62, 0, h, top=.18, seg=1), 'gold').without(BOTTOM)
        foot = self.c(bar(pitch * .96, pitch * .96, 0, base, r=.35, top=.12, seg=1, n=1), 'nylon').without(BOTTOM)
        return join(foot.many(at), pin.many(at))

    def screw(self, d=5., h=1.7, slot='phillips', color='steel', **kw): return self.c(screw(d, h, slot, **kw), color)


def sata(c, deep=5.2, gold_up=False, posts=True):
    """Вилка SATA накопителя: два язычка с контактами в корпусе. Смотрит в -y, середина языка в z = 0, ширина корпуса 42.6 мм.
    c(кусок, образец) красит части; слева питание, справа данные."""
    parts = []
    for x0, w, n in ((-20.2, 20.6, 15), (2.8, 10.4, 7)):
        tongue = plate([rect(x0, -deep, x0 + w, 1.5, (.35, .35, 0, 0), 2)], -.62, .62, .18, .18, 2)
        foot = plate([rect(x0 + w - 1.15, -deep, x0 + w, 1.5, (.35, .35, 0, 0), 2)], -1.9, -.6, 0, .18, 2)
        parts += [c(tongue, 'black'), c(foot, 'black')]
        z = .64 if gold_up else -.64
        strip = bar(.84, deep + .7, 0, .05, r=.12, top=.02, seg=1, n=1).without(BOTTOM)
        strip = strip if gold_up else strip.turn('y', 180)
        mid = x0 + (w - 1.4) / 2 if w > 15 else x0 + (w - 1.2) / 2
        parts.append(c(strip.many([(mid + (i - (n - 1) / 2) * 1.27, -deep / 2 + .75, z) for i in range(n)]), 'gold'))
    back = plate([block(-3.5 + .1, 2.6, 41.5, 2.4, .3, 2)], -2.4, 2.1, .2, .2, 1)
    parts.append(c(back, 'black'))
    if posts:
        for x in (-22.6, 15.8): parts.append(c(plate([block(x, -.8, 2.2, 5.4, .35, 2)], -2.4, 1.6, .25, .25, 1), 'black'))
    return join(parts)
