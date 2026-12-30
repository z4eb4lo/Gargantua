"""MSI GeForce RTX 5050 8G VENTUS 2X, 197 x 120 x 41 мм.

Лицо с вентиляторами смотрит в +z, разъём PCIe в -y, крепёжная планка в -x. Размеры сняты с фотографий производителя.
"""
import math

import numpy as np

import tiles
from bits import Bits
from kit import (BOTTOM, EDGE, TOP, WALL, Piece, arc, bar, block, cap, common, disc, grow, join, lathe, letters, loft, loop, minus, plate, rect, region, rounded,
                 screw, soften, tube, unite)
from model import Model
from paint import Sheet, noise

FANS = [(-45.1, 6.85), (50.4, 6.85)]
OPEN, RIM = 45.2, 46.7           # проём вентилятора и внешний край его кольца
FRONT = 19.7                     # плоскость лицевых панелей
HUB = 17.4                       # колпачок ротора
PCB = -15.2                      # лицевая сторона платы


# ---------- вентилятор ----------

def rotor():
    """Девять серповидных лопастей TORX, стянутых по три дугами. Ось вращения — z, верх колпачка в z = 0."""
    r = np.array([13.8, 16.5, 19.5, 23, 26.5, 30, 33.3, 36.3, 38.8, 40.8, 42.0])
    lead = np.radians(np.interp(r, [14, 20, 25.4, 30, 35, 39, 42], [64, 68, 72.5, 77.5, 84, 91.5, 99]))
    trail = np.radians(np.interp(r, [14, 20, 26, 33.3, 38, 42], [45.5, 48, 51, 57.5, 63.5, 70]))
    t = np.linspace(0, 1, 9)
    rings = []
    for i, q in enumerate(r):
        k = i / (len(r) - 1)
        a = trail[i] + (lead[i] - trail[i]) * t
        rise, belly = 8.6 - 1.3 * k, 1.0 + .5 * k
        z = -5.4 + rise * (t - .5) + belly * 4 * t * (1 - t) * .8
        s = a * q
        ds, dz = np.gradient(s), np.gradient(z)
        l = np.hypot(ds, dz)
        thick = (.42 + 1.25 * np.sin(np.pi * t ** .72) ** .8) * (1.12 - .42 * k)
        off = thick / 2 / l
        upper = (s - dz * off, z + ds * off)
        lower = (s + dz * off, z - ds * off)
        line = [np.stack([w[0] / q, w[1]], -1) for w in (lower, upper)]
        ring = np.concatenate([line[0], line[1][::-1]])
        rings.append(np.column_stack([q * np.cos(ring[:, 0]), q * np.sin(ring[:, 0]), ring[:, 1]]))
    blade = loft(rings, True, True, 42)
    blades = blade.many([(0, 0, 0, 40 * i) for i in range(9)])
    band = rounded([(41.7, -8.6), (42.8, -8.6), (42.8, -5.4), (41.7, -5.4)], .3, 2)
    band = lathe(np.concatenate([band, band[:1]]), 26, 40, 66, 184)
    ends = join(*[cap([rounded([(41.7, -8.6), (42.8, -8.6), (42.8, -5.4), (41.7, -5.4)], .3, 2)], 0, up).turn('x', 90).turn('z', a) for a, up in ((66, True), (184, False))])
    shell = lathe(rounded([(0, -11.5), (14.6, -11.5), (14.6, 0), (13.45, 0), (13.3, -.55), (0, -.55)], [0, .4, .9, .12, 0, 0], 4, False), 72)
    return join(blades, join(band, ends).many([(0, 0, 0, 120 * i) for i in range(3)]), shell)


def hub_art():
    s = Sheet(-13.4, -13.4, 13.4, 13.4, 19, '#a9abae', .36, 1.)
    dark = dict(color='#1b1c1e', rough=.5, metal=.2)
    s.text('MSI', .1, 1.4, 4.7, 'seguibli.ttf', 'c', True, wide=1.22, gap=.1, **dark)
    s.line(arc(0, 0, 11.2, -52, 232, 90), .16, **dark, lift=-.04)
    s.line([(-6.9, -8.8), (-4.3, -6.3), (4.3, -6.3), (6.9, -8.8)], .16, **dark, lift=-.04)
    for a in (-52, 232): s.dot(11.2 * math.cos(math.radians(a)), 11.2 * math.sin(math.radians(a)), .34, **dark)
    for y, w in ((-8.4, .3), (-9.3, .16)): s.line([(-.8, y), (0, y - .7), (.8, y)], w, **dark)
    # токарный след: концентрические риски разной глубины
    _, X, Y = s.window(*s.rect)
    q, at = np.hypot(X, Y), np.arange(0, 20, .06)
    rng = np.random.default_rng(5)
    s.lift += np.interp(q, at, rng.standard_normal(len(at)) * .0019 + np.convolve(rng.standard_normal(len(at)), np.ones(5) / 5, 'same') * .003)
    s.rough += np.interp(q, at, np.convolve(rng.standard_normal(len(at)), np.ones(9) / 9, 'same') * .06).astype(np.float32)
    return s.mottle(.006, 9, 6)


# ---------- кожух ----------

def shell():
    out = rect(-94.8, -46.6, 98.3, 59.1, 1.6, 3)
    top = loop((-76.2, 62.6), (-74.3, 59.1), (-66.5, 44.5), (15.55, 44.5), (26.7, 59.1), (29.4, 62.6))
    low = loop((-27.6, -50), (-24.2, -46.6), (-9.6, -31.7), (69.5, -31.7), (78, -38.2), (78.3, -50))
    pits = [(-86.7, -29.6), (-83.1, 46.1), (89.0, 42.5), (86.3, -32.8)]
    slots = [(1.9, 43.4), (1.9, -30.5)]
    holes = [disc(x, y, RIM, 120) for x, y in FANS] + [block(x, y, 4.6, 12.4, .7, 3) for x, y in slots]
    face = minus([out], *holes)
    dark = soften(unite(common(face, [top]), common(face, [low])), .5, 2)
    light = soften(minus(face, grow(top, .28), grow(low, .28), *[disc(x, y, 1.25, 20) for x, y in pits]), .5, 2)

    # правый край стекает вниз
    slope = lambda p: np.column_stack([p[:, :2], np.where(p[:, 2] > 12, p[:, 2] - np.maximum(p[:, 0] - 92.6, 0) * 1.1, p[:, 2])])
    silver = [plate(light, 9.2, FRONT, .55, seg=3, hole=.4, caps=(False, True)).cut('x', 92.6).warp(slope)]
    black = [plate(dark, 9.2, FRONT - .45, .5, seg=3, caps=(False, True))]
    for x, y in pits: black.append(lathe([(1.35, FRONT - .3), (1.3, FRONT - 3), (0, FRONT - 3)], 20).at(x, y))

    # накладки на углах: нижняя ступень шире, верхняя с крупной фаской
    corners = [
        rounded([(77.6, 59.5), (77.6, 51.9), (80.8, 50.1), (89.9, 49.2), (94.9, 45.5), (98.7, 45.0), (98.7, 59.5)], [.6, 1.6, 2.5, 6, 3, .6, 1.8]),
        rounded([(98.7, -22.6), (93.0, -22.6), (92.6, -27.2), (88.6, -33.4), (84.2, -37.6), (77.9, -38.8), (77.9, -47.0), (98.7, -47.0)], [.6, .9, 5, 6, 5, 1.0, .6, 1.8]),
        rounded([(-95.2, -33.4), (-81.6, -33.4), (-75.6, -36.2), (-74.6, -47.0), (-95.2, -47.0)], [.6, 3, 2.4, .6, 1.8]),
        rounded([(-95.2, 35.2), (-89.6, 35.4), (-88.0, 43.2), (-84.0, 50.4), (-77.4, 51.9), (-74.4, 52.6), (-74.4, 59.5), (-95.2, 59.5)], [.6, 1.2, 6, 6, 3, 1, .6, 1.8]),
    ]
    eyes = [disc(x, y, RIM + .9, 120) for x, y in FANS]
    accent = []
    for q in corners:
        step = minus([grow(q, 1.1)], *eyes)
        step = common(step, [grow(out, .12)])
        black.append(plate(soften(step, .35, 2), 9.0, FRONT + .35, .3, seg=2, caps=(False, True)).cut('x', 92.6).warp(slope))
        accent.append(plate(minus([q], *eyes), 8.8, FRONT + 1.05, .8, seg=3, caps=(False, True)).cut('x', 92.6).warp(slope))

    # кольца проёмов: светлые дуги в светлых панелях, тёмные в тёмных
    ring = [(RIM + .02, FRONT - .55), (RIM - .1, FRONT + .1), (RIM - .75, FRONT + .2), (OPEN + .1, FRONT - .8), (OPEN, FRONT - 2.4)]
    arcs = [((-45.1, 6.85), (55, 119.4), (119.4, 415)), ((50.4, 6.85), (-124.4, -62.6), (-62.6, 235.6))]
    bright = []
    for (x, y), a, b in arcs:
        black.append(lathe([(q, z - .4) for q, z in ring], round((a[1] - a[0]) / 3), 50, *a).at(x, y))
        bright.append(lathe(ring, round((b[1] - b[0]) / 3), 50, *b).at(x, y))
        black.append(lathe([(OPEN, FRONT - 2.3), (44.95, FRONT - 3), (44.95, 3)], 120).at(x, y))
        rib = bar(1.1, .62, 7.5, 16.0, r=.14, top=.3, seg=1, n=1).without(BOTTOM)
        black.append(rib.many([(x + 44.6 * math.cos(q), y + 44.6 * math.sin(q), 0, math.degrees(q)) for q in np.arange(96) * math.tau / 96]))
        # статор и четыре луча под ротором
        black.append(plate([disc(x, y, 15.4, 48)], 2.4, 5.4, .5, seg=2, caps=(False, True)))
        arm = plate([rounded([(13, -3.6), (46, -2.6), (46, 2.6), (13, 3.6)], .4, 1)], 2.5, 4.6, .4, seg=2)
        black.append(arm.many([(x, y, 0, q) for q in (78, 168, 258, 348)]))

    # пазы между вентиляторами
    for x, y in slots:
        black.append(plate(region(block(x, y, 4.9, 12.7, .8, 3), block(x, y, 2.7, 10.2, .4, 3)), 12, FRONT + .1, .28, seg=2, hole=.25, caps=(False, True)))
        black.append(plate([block(x, y, 3, 10.6)], 10, 12.4, caps=(False, True)))

    # юбка вдоль длинных сторон: ступенчатый нижний край открывает рёбра и трубки
    def skirt(sign):
        edge = [(-93.6, 9.6), (-93.6, -2.0), (-79, -2.0), (-75.5, 2.6), (-30, 2.6), (-26.5, 5.4), (22, 5.4), (25.5, 2.6), (66, 2.6), (70, -2.0), (86, -2.0), (86, 9.6)]
        cuts = [rounded([(a, 6.6), (a + 9.5, 6.6), (a + 8.1, 4.7), (a + 1.4, 4.7)], .3, 1) for a in (-70, -58, -46, 34, 46)]
        w = plate(region(rounded(edge, [0, .8, .8, 1.2, 1.2, 1.2, 1.2, 1.2, 1.2, .8, .8, 0], 2), *cuts), 0, 1.8, .3, seg=2, hole=.2)
        return (w.face('-y').at(0, -44.2) if sign < 0 else w.flip('x').face('+y').at(0, 56.7))
    black += [skirt(-1), skirt(1)]
    inner = minus([rect(-93.6, -45.9, 97.6, 58.4)], *[disc(x, y, 45.0, 96) for x, y in FANS])
    black.append(plate(inner, 7.4, 9.25, caps=(True, False)))

    # торцевой кожух справа с выпуклой надписью
    end = minus([rect(80, -46.2, 98.3, 58.7, (0, 2.2, 2.2, 0), 4)], [rect(70, -44.4, 96.6, 56.9)])
    black.append(plate(end, -18.0, 12.4, .5, .6, seg=3))
    black += [plate([block(6.2, z, 92, 1.0, .45, 2)], 98.0, 98.7, .25, seg=2, caps=(False, True)).face('+x') for z in (-13.6, -11.2, -8.8)]
    mark = letters('MSI', 'seguibli.ttf', 9.2, .75, .12, 1.05).face('+x').at(98.2, 6.2, 1.8)
    side = letters('GEFORCE RTX', 'seguibl.ttf', 5.2, .32, .06, 1.04).turn('z', 180).face('+y').at(-24, 59.0, 14.2)  # верх букв к задней пластине: так надпись читается в корпусе
    return silver, accent, bright, black, mark, side


# ---------- радиатор ----------

def fin(x0, x1, levels, half=.17, step=26.):
    """Ребро: бока разбиты по глубине, чтобы окклюзия по вершинам темнела сразу под кромкой."""
    xs = np.linspace(x0, x1, max(2, round((x1 - x0) / step) + 1))
    z = np.asarray(levels, float)
    a, b = np.meshgrid(xs, z)
    grid = np.stack([a, np.full_like(a, -half), b], -1)
    side = loft(grid, False, crease=10)
    ends = [plate([rect(x0, -half, x1, half)], z[0], z[-1]).without(TOP, BOTTOM)]
    ends = [q.pick(np.abs(q.n[::3, 0]) > .5) for q in ends]
    rim = loft(np.stack([np.stack([xs, np.full_like(xs, s * half), np.full_like(xs, z[-1])], -1) for s in (-1, 1)]), False, crease=10)
    base = loft(np.stack([np.stack([xs, np.full_like(xs, s * half), np.full_like(xs, z[0])], -1) for s in (1, -1)]), False, crease=10)
    return join(side, side.turn('z', 180).at(x0 + x1), ends, rim, base)


def cooler():
    pitch = 1.95
    rows = np.arange(-39.6, 49.4, pitch)
    fins = []
    for lo, hi, base in ((-88, 46.5, -13.0), (46.9, 91.5, -17.4)):
        fins.append(fin(lo, hi, (base, base + .7, base + 2.4, -3, .6, 1.7, 2.3)).many([(0, y) for y in rows]))
        x0 = [x for x in (-79, -58, -31, -9, 13, 36, 53.6, 87) if lo < x < hi]
        clip = join(bar(.95, pitch, 1.95, 2.42, seg=1).at(-.85), bar(.95, pitch, 1.95, 2.42, seg=1).at(.85))
        foot = clip.flip('z').at(0, 0, base + 2.3)
        spots = [(x, y + pitch / 2) for x in x0 for y in rows[:-1]]
        fins += [clip.many(spots), foot.many(spots)]
    fins.append(plate([block(-20, 4, 62, 62, 1, 2)], -14.6, -12.8, .3, seg=1))
    # трубки идут сквозь пакет и огибают его снаружи
    pipes = [
        tube([(64.6, -42.2, -5), (64.6, 53.2, -5), (-38, 53.2, -5), (-38, 40, -5)], 3, 22, 8.5, 8),
        tube([(77.6, 51.2, -7), (77.6, -43.2, -7), (-2, -43.2, -7), (-2, -30, -7)], 3, 22, 8.5, 8),
    ]
    tip = lathe(rounded([(3, 0), (3, .6), (1.5, 2.6), (1.0, 3.6), (0, 3.6)], [0, .8, .6, .4, 0], 3, False), 22)
    pipes += [tip.turn('x', 90).at(64.6, -42.2, -5), tip.turn('x', -90).at(77.6, 51.2, -7)]
    collar = lathe([(3.9, 0), (3.75, .9), (3.02, 1.0)], 18)
    for x, z in ((64.6, -5), (77.6, -7)): fins.append(collar.turn('x', -90).many([(x, y + .15, z) for y in rows]))
    return fins, pipes


# ---------- плата ----------

BOARD = [(-94.6, -54.6), (-79.7, -54.6), (-79.7, -45), (-62.1, -45), (-62.1, -54.6), (-54.4, -54.6), (-54.4, -49.6), (-50.9, -49.6), (-50.9, -58.8), (-40.1, -58.8), (-40.1, -51), (-37.9, -51),
         (-37.9, -58.8), (31.06, -58.8), (31.06, -50.2), (33.7, -50.2), (33.7, -56.3), (44.9, -56.3), (45.6, -51.2), (41.9, -51), (40.5, -49.1), (41.3, -46.9), (46.4, -46.4), (46.4, -43), (-94.6, -43)]
ROUND = [.8, .8, .5, .5, .6, .6, 1.7, 1.7, .6, .6, 1.05, 1.05, .6, .6, 1.25, 1.25, 1, 1.4, .8, .8, .9, .9, .5, 0, 0]


def traces():
    """Полосы платы у разъёма: снизу лицо, выше изнанка (сдвинута на 17 мм)."""
    s = Sheet(-96, -60, 48, -26, 14, '#0c0d0e', .47)
    copper = dict(color='#17191b', lift=.03, rough=.42)
    gold = dict(color='#e2ad52', metal=1., rough=.27)
    rng = np.random.default_rng(50)
    for back in (0, 17):
        pads = [-50.35 + i * .98 for i in range(11)] + [-37.35 + i * .977 for i in range(70)]
        for i, x in enumerate(pads):
            short = i in (0, 47, 80)
            s.box(x, back - 56.35 + (.5 if short else 0), .70, 4.9 - (1 if short else 0), .12, **gold, lift=.035)
            s.box(x, back - 59.2, .2, 1.6, **gold)
            if i % 3 == 2: continue
            up = -53.9 + back
            side = (x + 6) * .055 + rng.uniform(-.25, .25)
            top = up + rng.uniform(3.6, 7.5)
            s.line([(x, up), (x, up + 1.2 + (i % 5) * .22), (x + side, up + 1.2 + (i % 5) * .22 + abs(side)), (x + side, top)], .17, **copper)
            if i % 4 == 0: s.dot(x + side, top, .34, .13, color='#8d7a4c', metal=.8, rough=.4)
        for x, y in rng.uniform((-93, -53 + back), (46, -44 + back), (90, 2)): s.dot(x, y, .2, .09, color='#1c1e20', lift=.02)
        s.dot(-86.7, -50.4 + back, 3.4, color='#b9bdc1', metal=1., rough=.35)
        white = dict(color='#c9cccb', rough=.6)
        s.text('H2', -93.2, -51.0 + back, 1.1, 'arialn.ttf', **white)
        s.text('FM3', -82.8, -47.4 + back, .9, 'arialn.ttf', **white)
        s.text('J16', 34.6, -48.6 + back, .9, 'arialn.ttf', **white)
        s.text('MS-V550', -78, -47.3 + back, 1.0, 'arialbd.ttf', **white)
        for x in (-49, -36, 30): s.line([(x - .5, -53.2 + back), (x + .5, -53.2 + back)], .14, **white)
    s.lift += noise(s.h, s.w, 5, 51) * .0012
    return s.mottle(.05, 7, 52, .02)


def board(b, art):
    edge = rounded(BOARD, ROUND, 3)
    slab = plate([edge], PCB - 1.6, PCB, .16, .16, seg=1).of('gpu-pcb')
    front = art.wrap(slab)
    low = slab.but(p=slab.p + (0, 17, 0))
    back = art.wrap(low)
    k = np.repeat(slab.t == BOTTOM, 3)
    slab = slab.but(uv=np.where(k[:, None], back.uv, front.uv))
    rest = b.c(plate([rect(-94.6, -43.05, 46.4, 55.5)], PCB - 1.6, PCB), 'epoxy')

    bits = []
    rng = np.random.default_rng(5)
    for i in range(16): bits.append(b.c0402().turn('z', 90).at(-35 + i * 2.05 + (i % 2) * .3, -48.6, PCB))
    for x in (-60.3, -57.4): bits.append(b.c0603().turn('z', 90).at(x, -48.4, PCB))
    for i in range(9): bits.append((b.r0402() if i % 3 else b.c0402('mlcc2')).turn('z', 90 * (i % 2)).at(2 + i * 2.7, -47.6 + rng.uniform(-.5, .5), PCB))
    bits.append(b.chip(3, 3, .8, b.art(3, 3, [('A7K', 0, .3, .7), ('J2', 0, -.6, .55)])).at(-46, -47.6, PCB))
    # вдоль верхней кромки: питание
    for i in range(4): bits.append(b.can(5.2, 7.2, '#22252a', ('330', '16V')).at(-6 + i * 7.4, 47.5 + (i % 2) * .4, PCB))
    for i in range(3): bits.append(b.c1206().at(-60 + i * 5, 50.5, PCB))
    # изнанка
    under = [b.c0402().turn('z', 90).at(-34 + i * 2.05, 47.2) for i in range(15)] + [b.c0603('mlcc2').at(-70 + i * 3.2, 47.3) for i in range(3)] + [b.r0402().at(16 + i * 2, 47.4) for i in range(7)]
    bits.append(join(*under).turn('x', 180).at(0, 0, PCB - 1.6))
    # крепёж планки
    bits += [b.screw(5.6, 1.7).at(-86.7, -50.4, PCB + .02), b.screw(4.4, .8, 'hex').turn('x', 180).at(-86.7, -50.4, PCB - 1.62)]
    # гнездо питания: восемь ячеек, штыри, защёлка
    cells = []
    for i in range(4):
        for j in range(2): cells.append(rounded(block((i - 1.5) * 4.2, (j - .5) * 4.2, 3.45, 3.45), (.95, .95, .2, .2) if (i + j) % 2 else .25, 2))
    sock = [b.c(plate(region(block(0, 0, 18.7, 9.9, .8, 2), *cells), 0, 11.6, .35, seg=2, hole=.3, caps=(True, True)), 'nylon'), b.c(plate([block(0, 0, 18, 9)], .2, 3), 'deep'),
            b.c(bar(4.6, 2.0, 1, 10.4, r=.5, top=.5, seg=2).at(0, 5.7), 'nylon')]
    sock.append(b.c(bar(1.0, .7, 2, 9.4, top=.25, seg=1).many([((i - 1.5) * 4.2, (j - .5) * 4.2) for i in range(4) for j in range(2)]), 'gold'))
    bits.append(join(*sock).face('+y').at(38.3, 47.6, -9.9))
    return slab, rest, bits


# ---------- планка с выходами ----------

def bracket(b):
    yz = [(45.9, 20.5), (-65.9, 20.5), (-67.6, 17.9), (-74.2, 17.5), (-75.4, 16.4), (-75.4, 8.7), (-74.2, 7.7), (-69.5, 7.5), (-64, 2.15), (-69.5, -3.2), (-74.2, -3.4), (-75.4, -4.4), (-75.4, -12),
          (-74.2, -12.6), (-67.7, -13.6), (-64.2, -16.8), (45.9, -16.8)]
    out = rounded([(-y, z) for y, z in yz], [.6, 1, 1, .8, .8, .8, .8, 1, 1.6, 1, .8, .8, .8, .8, 1, 1, .6], 3)
    vents = [disc(-(34.65 - 4.97 * i), z, 1.62, 22) for z, a, n in ((14.6, 2, 11), (9.6, 1, 13), (4.5, 0, 15), (-.45, 0, 15)) for i in range(a, a + n)]
    dp = lambda y, g=0.: rounded([(-y - 8.9 - g, -8.1 + g), (-y - 8.9 - g, -12.4), (-y - 6.7 - g * .6, -14.2 - g), (-y + 8.9 + g, -14.2 - g), (-y + 8.9 + g, -8.1 + g)], .7 + g * .5, 3)
    hd = lambda y, g=0.: rounded([(-y - 7.7 - g, -8.3 + g), (-y - 7.7 - g, -11.6), (-y - 5.9 - g * .6, -13.9 - g), (-y + 5.9 + g * .6, -13.9 - g), (-y + 7.7 + g, -11.6), (-y + 7.7 + g, -8.3 + g)], .7 + g * .5, 3)
    ports = [(dp, 30.5), (dp, 9.3), (dp, -12.0), (hd, -34.0)]
    metal = [plate(region(out, *vents, *[f(y, .55) for f, y in ports]), 97.6, 98.5, .22, .1, seg=2, hole=.2).face('-x')]
    bits = []
    for f, y in ports:
        shell_ = plate(region(f(y, .45), f(y, 0)), 90, 98.95, .16, seg=2, hole=.12, caps=(False, True))
        bits.append(b.c(shell_.face('-x'), 'steel'))
        bits.append(b.c(plate([f(y, .1)], 90.5, 92.4, caps=(False, True)).face('-x'), 'deep'))
        wide, z = (13.4, -11.5) if f is dp else (11.6, -10.9)
        bits.append(b.c(plate([block(-y, z, wide, 1.5, .25, 2)], 91, 97.6, .2, seg=1).face('-x'), 'black'))
        bits.append(b.c(bar(.42, .1, 92, 97.2).many([(-y + (i - 9) * .66, z - .8) for i in range(19)]).face('-x'), 'gold'))
        # отбортовка вокруг выреза
        metal.append(plate(region(f(y, 1.35), f(y, .55)), 98.4, 98.85, .2, seg=2, hole=.15, caps=(False, True)).face('-x'))
        mark = 'DP' if f is dp else 'HDMI'
        bits.append(b.c(letters(mark, 'arialbd.ttf', 1.7, .14).at(-y, -5.4, 98.48).face('-x'), 'dark-steel'))
    for y in (34.65, -34.9):
        bits.append(b.c(lathe(rounded([(0, 0), (4.0, 0), (4.0, .7), (0, .7)], [0, 0, .25, 0], 2, False), 32).at(-y, 14.6, 98.48).face('-x'), 'steel'))
        bits.append(b.screw(5.4, 1.9).turn('z', 30).at(-y, 14.6, 99.15).face('-x'))
    # отогнутый верх с вырезами под винты корпуса
    lip = [rect(97.7, -16.8, 110.2, 20.5, (0, 1.2, 1.2, 0), 3)]
    lip = minus(lip, block(106.6, -7.4, 4.4, 4.4, 2.1, 5), block(109.2, -7.4, 5.2, 4.4), block(106.6, 12.0, 4.4, 4.4, 2.1, 5), block(109.2, 12.0, 5.2, 4.4), rect(101.5, 1.2, 112, 3.0, (.8, 0, 0, .8), 3))
    metal.append(plate(lip, 45.0, 45.9, .2, .2, seg=2).face('+y'))
    return metal, bits


# ---------- задняя пластина ----------

def back_art():
    s = Sheet(-96.4, -59.4, 98.4, 45.4, 10.4, '#36383c', .44, .5, mirror='y')
    grey = dict(color='#8b8e93', rough=.36, metal=.9)
    path = [(3.4, 44.2), (16.2, 33.3), (16.2, -26.5)] + [tuple(q) for q in arc(3.4, -26.5, 12.8, 0, -90, 12)[1:]] + [(-52, -39.3), (-54.4, -41.4), (-95, -41.4)]
    s.line(path, 2.1, **grey)
    s.line([(x - .0, y) for x, y in path], 2.7, lift=-.05, rough=.42, alpha=.8)
    s.line(path, 2.1, **grey, lift=.05)
    white = dict(color='#e4e5e4', rough=.5, metal=0)
    s.text('GEFORCE', 17.8, 28.4, 10.0, 'seguibl.ttf', fit=63.5, **white)
    s.text('RTX', 17.8, 15.0, 10.0, 'seguibl.ttf', wide=1.0, **white)
    s.text('VENTUS 2X', -83, 2.2, 6.6, 'seguibli.ttf', turn=0, wide=1.04, gap=.35, **white)
    s.text('MSI', -83, -7.2, 4.2, 'seguibli.ttf', wide=1.1, gap=.25, color='#8f9296', rough=.5, metal=.3)
    s.text('MODEL: G5050-8V2C', 58, 41.6, 1.25, 'arial.ttf', color='#8f9296', rough=.55)
    s.lift += np.tanh(noise(s.h, s.w, 4.2, 71) * .9) * .0085
    return s.mottle(.035, 24, 72, .02)


def back(b, art):
    v1 = rounded([(55.6, -24.4), (69.0, -24.4), (69.5, -21.0), (50.4, 2.7), (35.6, 2.7), (35.1, -.4)], [1.6, 1.6, 1.6, 2.2, 1.8, 1.8], 3)
    v2 = rounded([(80.4, -24.4), (90.4, -24.4), (90.4, 14.5), (86.0, 14.5), (74.9, 2.7), (61.4, 2.7), (61.0, -.6)], [2.4, 2.2, 2.4, 2.2, 1.8, 1.8, 1.8], 3)
    v3 = rounded([(48.3, 9.1), (73.6, 9.1), (86.6, 19.6), (86.6, 46.4), (64.4, 46.4), (48.3, 33.6)], [2.4, 2.6, 2.6, 2.2, 2.8, 2.8], 3)
    plug = rounded([(23.9, 64), (23.9, 46.2), (25.8, 44.1), (47.6, 44.1), (52.7, 47.0), (52.7, 64)], [0, .8, .8, 1.2, 1.2, 0], 2)
    big = [(-44.1, -26), (4, -26), (-44.1, 21.8), (4, 21.8)]
    small = [(-67.1, -41.2), (43.4, -41.2), (43.9, 26.4), (-67.1, 46.2), (-91.7, 46.2)]
    out = minus([rect(-96.2, -45.3, 98.2, 59.2, 1.2, 3)], v1, v2, v3, plug, *[disc(x, y, 5, 40) for x, y in big], *[disc(x, y, 1.75, 24) for x, y in small])
    flip = lambda loops: [np.column_stack([q[:, 0], -q[:, 1]])[::-1] for q in loops]
    skin = art.wrap(plate(flip(out), 19.1, 20.5, .45, seg=3, hole=.5).turn('x', 180)).of('gpu-back').of('gpu-shroud', BOTTOM)  # внутренняя сторона не делит лист с наружной
    fold = minus([rect(-95.6, -20.0, 97.6, -12.2, (0, 0, .8, .8), 2)], [rect(23.9, -30, 52.7, 0)], [rounded([(-70, -11), (-67, -15.2), (-8, -15.2), (-5, -11)], [0, 1, 1, 0], 2)])
    fold = plate([np.column_stack([-q[:, 0], q[:, 1]])[::-1] for q in fold], 57.9, 59.15, .3, .1, seg=2).face('+y')
    bits = []
    for x, y in big:
        bits.append(b.c(lathe([(5.0, 0), (4.6, -.9), (4.3, -1.7), (0, -1.7)], 40).turn('x', 180).at(x, y, -20.2), 'black'))
        bits.append(b.screw(6.2, 1.5, 'phillips', color='dark-steel').turn('z', x + y).turn('x', 180).at(x, y, -18.6))
    for x, y in small:
        bits.append(b.c(lathe([(1.75, 0), (1.7, -1.2), (0, -1.2)], 24).turn('x', 180).at(x, y, -20.3), 'black'))
        bits.append(b.screw(2.9, .8, 'phillips').turn('z', 40).turn('x', 180).at(x, y, -19.5))
    return skin, fold, bits


def build(work):
    m = Model('gpu', 20)
    b = Bits('gpu-parts', 56, 40, 12)
    hub, art, rear = hub_art(), traces(), back_art()
    grain, flake, brushed = tiles.grain(work), tiles.flake(work), tiles.brushed(work)
    m.look('gpu-gunmetal', color='#5b5e63', rough=.38, metal=.92, tile=10, normal=flake, power=.7, ao='map', fine=True)
    m.look('gpu-accent', color='#b4b7bb', rough=.38, metal=1., tile=24, normal=brushed[0], orm=brushed[1], power=1., ao='map', fine=True)
    m.look('gpu-rim', color='#c3c6ca', rough=.2, metal=1., ao='vertex', depth=.5, fine=True)
    m.look('gpu-shroud', color='#141517', rough=.52, tile=14, normal=grain, power=.8, ao='map', depth=1.)
    m.look('gpu-fins', color='#c4c7ca', rough=.36, metal=1., ao='vertex', depth=1., curve=1.2, tone=.92)
    m.look('gpu-pipes', color='#d5cfc4', rough=.17, metal=1., ao='vertex', depth=1., fine=True)
    m.look('gpu-bracket', color='#b4b6b8', rough=.36, metal=1., tile=40, normal=brushed[0], orm=brushed[1], power=.45, ao='map', fine=True)
    m.look('gpu-back', sheet=rear, ao='sheet', depth=1.)
    m.look('gpu-pcb', sheet=art, ao='sheet', depth=1.)
    m.look('gpu-parts', sheet=b.sheet)
    m.look('gpu-blades', color='#0e0f10', rough=.50, tile=14, normal=grain, power=.35, ao='map', depth=1.)
    m.look('gpu-hub', sheet=hub, ao='none')

    silver, accent, bright, black, mark, side = shell()
    fins, pipes = cooler()
    slab, rest, small = board(b, art)
    metal, outs = bracket(b)
    skin, fold, bolts = back(b, rear)
    body = [join(silver).of('gpu-gunmetal'), join(accent, mark).of('gpu-accent'), join(bright).of('gpu-rim'), join(black, fold).of('gpu-shroud'), join(fins).of('gpu-fins'), join(pipes).of('gpu-pipes'), join(metal).of('gpu-bracket'),
            skin, slab, rest, *small, *outs, *bolts, b.c(side, 'white')]

    fan = rotor().of('gpu-blades')
    badge = hub.wrap(plate([disc(0, 0, 13.25, 64)], -.6, -.18, .14, seg=2, caps=(False, True))).of('gpu-hub')
    shade = [(lathe([(0, -11), (14.6, -11), (14.6, 0), (0, 0)], 32), (x, y, HUB)) for x, y in FANS]
    m.mesh('gpu', *body, near=shade)
    m.mesh('gpu-fan', fan, badge, near=[(join(black), (-FANS[0][0], -FANS[0][1], -HUB))])
    m.root('gpu', ('gpu-body', 'gpu', (0, 0, 0)), ('gpu-fan-1', 'gpu-fan', (*FANS[0], HUB)), ('gpu-fan-2', 'gpu-fan', (*FANS[1], HUB)))
    return m
