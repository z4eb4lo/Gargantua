"""Разъёмы материнской платы: слоты памяти и PCIe, питание, колодки, SATA, задняя панель. Всё стоит на плоскости z = 0."""
import numpy as np

from bits import Bits
from kit import BOTTOM, TOP, Piece, arc, bar, block, cap, disc, join, lathe, plate, rect, region, rounded, tube


def rails(b: Bits, length, width, slot, h, pins, pitch, key=None, tone='nylon', metal='gold') -> Piece:
    """Щелевой слот вдоль x: две стенки, дно, ряды контактов у щели и перемычка ключа. pins — координаты контактов."""
    side = (width - slot) / 2
    wall = bar(length, side, 0, h, top=.4, seg=1).without(BOTTOM)
    parts = [b.c(wall.many([(0, e * (slot + side) / 2) for e in (-1, 1)]), tone), b.c(cap([block(0, 0, length, slot + .1)], h * .28), 'deep')]
    # полка с гнёздами контактов: узкие тёмные окна, а в щели под ними кончики пружин
    up, tip = cap([block(0, 0, pitch * .56, side * .34)], 0), cap([block(0, 0, pitch * .46, .4)], h * .74)
    parts.append(b.c(up.many([(x, e * (slot / 2 + side * .24), h + .03) for x in pins for e in (-1, 1)]), 'deep'))
    parts.append(b.c(tip.many([(x, e * (slot / 2 - .2)) for x in pins for e in (-1, 1)]), metal))
    if key is not None: parts.append(b.c(bar(1.5, slot + .1, 0, h - .25, x=key), tone))
    return join(parts)


def dimm(b: Bits) -> Piece:
    """Слот DDR4 вдоль x; защёлка только в +x, другой конец глухой, как на этой плате."""
    L, w, h = 142.4, 7.3, 8.4
    pins = np.concatenate([-63.325 + .85 * np.arange(77), 7.225 + .85 * np.arange(67)])
    parts = [rails(b, L - 17, w, 2.2, h, pins[np.abs(pins) < L / 2 - 9], .85, 4.25)]
    tower = join(*[bar(9, 2.45, 0, 11.6, r=.3, top=.45, seg=2, n=1, y=e * 2.43).without(BOTTOM) for e in (-1, 1)], bar(2.6, 2.6, 0, 6.5, top=.3, seg=1, x=3.1).without(BOTTOM))
    lever = plate([rounded([(-1.6, 1.0), (3.3, 1.0), (3.9, 8.5), (6.3, 15.4), (5.8, 17.2), (2.4, 17.6), (.6, 15.8), (1.2, 12.4), (-1.6, 9.6)], [.4, .6, 2, 1, .8, .9, 1, 1.4, .8], 3)], -1.9, 1.9, .3, .3, seg=2).face('-y')
    grip = bar(.5, 3.2, 0, .5, top=.15, seg=1).without(BOTTOM)
    end = b.c(join(tower, lever), 'nylon') + b.c(grip.many([(3.1 + i * .95, 0, 17.35 - i * .06) for i in range(3)]), 'black')
    parts += [end.at(L / 2 - 8.2), b.c(bar(9, w, 0, 10.2, r=.5, top=.5, seg=2, n=2, x=-L / 2 + 4.6).without(BOTTOM), 'nylon')]
    return join(parts)


def m2(b: Bits) -> Piece:
    """Гнездо M.2 вдоль y, щель смотрит в -x."""
    body = join(bar(7.3, 21.9, 0, 1.3, r=.3, top=.15, seg=1, n=1), bar(5.4, 21.9, 2.4, 4.2, r=.3, top=.25, seg=1, n=1, x=.95), bar(2.6, 21.9, 0, 4.2, r=.2, seg=1, n=1, x=2.35)).without(BOTTOM)
    rows = [(i - 33) * .3 for i in range(67) if not 57 <= i <= 62]
    return join(b.c(body, 'nylon'), b.c(cap([block(0, 0, 1.6, .17)], 1.34).many([(-2.2, y) for y in rows]), 'gold'), b.c(bar(.9, .3, 0, .35).without(BOTTOM).many([(3.9, (i - 16) * .6) for i in range(33)]), 'tin'))


def pcie(b: Bits, lanes=16, armour=False, latch=True) -> Piece:
    """Слот PCIe вдоль x, ключ слева. Середина корпуса в нуле."""
    n, L = {16: (82, 89.), 4: (32, 39.), 1: (18, 25.)}[lanes]
    w, h = 7.4, 11.
    x0 = -L / 2 + 2.6
    pins = np.concatenate([x0 + np.arange(11), x0 + 13 + np.arange(n - 13)])
    parts = [rails(b, L, w, 1.9, h, pins, 1., x0 + 11.6)]
    parts.append(b.c(bar(1.3, 2.1, 0, h, top=.3, seg=1).without(BOTTOM).many([(-L / 2 + .65, 0), (L / 2 - .65, 0)]), 'nylon'))
    if armour:
        # стальная рубашка поверх пластика: видны две светлые полки и лапки пайки
        parts.append(b.c(plate(region(block(0, 0, L + 1.4, w + 1.4, .7, 3), block(0, 0, L - 2.2, 3.7, .5, 2)), .9, h + .45, .4, seg=3, hole=.3, caps=(False, True)), 'steel'))
        parts.append(b.c(bar(2.2, .5, 0, 1.2).without(BOTTOM).many([(x, e * (w / 2 + .5)) for x in np.linspace(-L / 2 + 5, L / 2 - 5, 7) for e in (-1, 1)]), 'steel'))
        parts.append(b.c(cap([block(0, 0, .3, 1.1)], h + .456).many([(x, e * 2.95) for x in np.linspace(-L / 2 + 6, L / 2 - 6, 9) for e in (-1, 1)]), 'deep'))
    if latch:
        x = L / 2 + 1
        parts.append(b.c(join(bar(9, 4.6, 0, 7.4, r=.4, top=.4, seg=2, n=2, x=x + 4.5).without(BOTTOM), bar(5.4, 14.6, 0, 3.4, r=.8, top=.5, seg=2, n=3, x=x + 12).without(BOTTOM)), 'nylon'))
        parts.append(b.c(plate([rounded([(0, 2), (7.6, 2), (11.6, 9.6), (10.8, 12.2), (7.2, 12.6), (5, 8.2), (0, 7.2)], .8, 2)], -2.1, 2.1, .3, .3, seg=2).face('-y').at(x + 3.6), 'black'))
    return join(parts)


def power(b: Bits, nx, ny=2, h=12.8, clip=1) -> Piece:
    """Гнездо питания Mini-Fit вдоль x. clip — с какой стороны по y зацеп."""
    p = 4.2
    at = [((i - (nx - 1) / 2) * p, (j - (ny - 1) / 2) * p) for i in range(nx) for j in range(ny)]
    cells = [rounded(block(x, y, 3.4, 3.4), (.95, .95, .15, .15) if (round(x / p + nx) + (y > 0)) % 2 else .2, 1) for x, y in at]
    W, D = nx * p + 1.6, ny * p + 1.4
    parts = [b.c(plate(region(block(0, 0, W, D, .7, 2), *cells), 0, h, .35, seg=2, hole=.25, caps=(False, True)), 'nylon'), b.c(cap([block(0, 0, W - 1, D - 1)], 2.2), 'deep')]
    parts.append(b.c(bar(1., .7, 2, h - 2.6, top=.2, seg=1).without(BOTTOM).many(at), 'gold'))
    parts.append(b.c(bar(4.6 if nx < 8 else 7., 1.6, 1.4, h - .6, r=.4, top=.45, seg=2, n=2, y=clip * (D / 2 + .6)), 'nylon'))
    return join(parts)


def fan(b: Bits, pins=4) -> Piece:
    w = pins * 2.54
    row = [((i - (pins - 1) / 2) * 2.54, .3) for i in range(pins)]
    return join(b.c(bar(w, 5.9, 0, 3.2, r=.3, top=.3, seg=1, n=1).without(BOTTOM), 'nylon'), b.c(bar(6.2, 1., 3, 11.2, r=.3, top=.4, seg=2, n=2, y=2.4, x=-w / 2 + 3.4).without(BOTTOM), 'nylon'),
                b.c(bar(.64, .64, 3, 11.4, top=.18, seg=1).without(BOTTOM).many(row), 'gold'))


def usb3(b: Bits) -> Piece:
    """Колодка USB 3.0 на 19 контактов в бортике."""
    shell = plate(region(block(0, 0, 23, 6.6, .5, 2), rounded([(-10.4, -2.3), (10.4, -2.3), (10.4, 2.3), (2, 2.3), (2, 2.9), (-2, 2.9), (-2, 2.3), (-10.4, 2.3)], .2, 1)), 0, 9.2, .3, seg=1, hole=.15, caps=(False, True))
    pin = bar(.5, .5, 1, 8, top=.14, seg=1).without(BOTTOM)
    return join(b.c(shell, 'nylon'), b.c(cap([block(0, 0, 22, 6)], 1.2), 'deep'), b.c(pin.many([(-9 + i * 2, y) for i in range(10) for y in (-1, 1) if (i, y) != (0, 1)]), 'gold'))


def front_c(b: Bits) -> Piece:
    """Внутренний разъём USB-C (Key-A): стальной кожух торчком."""
    shell = plate(region(block(0, 0, 12.8, 6.8, .9, 3), block(0, 0, 11.6, 5.6, .6, 3)), 0, 9.4, .2, seg=2, hole=.15, caps=(False, True))
    return join(b.c(shell, 'steel'), b.c(bar(9.4, 1.7, 0, 8.6, r=.2, top=.3, seg=1, n=1), 'black'), b.c(cap([block(0, 0, 12, 6)], .8), 'deep'), b.c(bar(15.6, 7.6, 0, 1.6, r=.4, top=.3, seg=1, n=1).without(BOTTOM), 'nylon'),
                b.c(bar(.3, .1, 4, 8.2).many([((i - 9.5) * .43, e * .9) for i in range(20) for e in (-1, 1)]), 'gold'))


def sata_pair(b: Bits) -> Piece:
    """Два угловых SATA друг над другом, смотрят в +x; лицевая плоскость в x = 0."""
    hole = lambda z: rounded([(-5.6, z - 1.5), (5.6, z - 1.5), (5.6, z + 1.9), (4.0, z + 1.9), (4.0, z + .9), (-5.6, z + .9)], .15, 1)
    face = plate(region(rect(-8.3, 0, 8.3, 14.6, .5, 2), hole(3.9), hole(10.7)), -4, 0, .3, seg=2, hole=.2, caps=(False, True)).face('+x')
    parts = [b.c(face, 'nylon'), b.c(bar(10.8, 16.4, 0, 14.4, r=.4, top=.4, seg=2, n=2, x=-9.2).without(BOTTOM), 'nylon'), b.c(plate([rect(-8, .4, 8, 14)], -6, -3.6, caps=(False, True)).face('+x'), 'deep')]
    parts.append(b.c(cap([block(0, 0, 7.4, .8)], 14.44).many([(-9.4, e * 4.6) for e in (-1, 1)]), 'deep'))   # облегчающие пазы сверху
    for z in (3.9, 10.7):
        parts.append(b.c(plate([rect(-5.2, z - .3, 4.6, z + .75)], -4, -.7, .1, seg=1).face('+x'), 'black'))
        parts.append(b.c(bar(.75, 2.9, 0, .08).without(BOTTOM).turn('z', 90).many([(-2.2, (i - 3) * 1.27 - .3, z + .76) for i in range(7)]), 'gold'))
    return join(parts)


# ---------- задняя панель ----------
# Размеры сняты с чертежа руководства: y вдоль края платы, z от поверхности платы.

SHIELD = (-33.4, 123.6, -1.4, 43.2)
USB_A = [(106.2, z) for z in (3.9, 12.6, 21., 29.8)] + [(57.4, 11.8), (33.4, 3.9), (33.4, 12.6)]
JACKS = [(-7.7, 31.3), (-21.1, 31.3), (-7.7, 19.2), (-21.1, 19.2), (-21.1, 6.4)]
SMA = [(13.8, 28.), (13.8, 9.4)]


def cutouts():
    """Вырезы щитка: контуры в плоскости (u = -y, v = z)."""
    a = [block(-y, z, 13.6, 6., .5, 2) for y, z in USB_A]
    dp = rounded([(-82.6 - 8.6, 12.4), (-82.6 - 8.6, 15.4), (-82.6 - 6.4, 17.4), (-82.6 + 8.6, 17.4), (-82.6 + 8.6, 12.4)], .5, 2)
    hd = rounded([(-82.6 - 7.9, 7.), (-82.6 - 7.9, 4.2), (-82.6 - 5.8, 1.8), (-82.6 + 5.8, 1.8), (-82.6 + 7.9, 4.2), (-82.6 + 7.9, 7.)], .5, 2)
    c = block(-57.4, 3.6, 9.6, 3.9, 1.9, 5)
    lan = block(-33.4, 25.4, 15.8, 13.4, .5, 2)
    ring = [disc(-y, z, 4.6, 26) for y, z in JACKS]
    return [*a, dp, hd, c, lan, *ring, *[disc(-y, z, 4.1, 24) for y, z in SMA], block(7.7, 6.4, 9.6, 9.2, .5, 2)]


def back_panel(b: Bits) -> Piece:
    """Внутренности задней панели: кожухи, язычки, гнёзда. Лицевая плоскость щитка в x = -123."""
    parts = []
    face = lambda q, name: parts.append(b.c(q.face('-x'), name))
    deep = lambda loops: face(plate(loops, 114., 115.5, caps=(False, True)), 'deep')
    for y, z in USB_A:
        blue = (y, z) not in USB_A[:4]
        face(plate(region(block(-y, z, 13.5, 5.9, .5, 2), block(-y, z, 12.5, 5., .3, 2)), 115, 123.7, .15, seg=1, hole=.1, caps=(False, True)), 'steel')
        face(plate([block(-y, z + .95, 11.2, 1.9, .2, 1)], 115, 122.9, .2, seg=1, caps=(False, True)), 'blue' if blue else 'black')
        face(bar(1., .1, 117, 122.4).without(BOTTOM).many([(-y + (i - 1.5) * 2.4, z - .06) for i in range(4)]), 'gold')
        deep([block(-y, z, 12.6, 5.1)])
    y = 82.6
    for q, wide, z in ((cutouts()[7], 13.6, 15.1), (cutouts()[8], 11.8, 4.6)):
        g = lambda k: np.column_stack([(q[:, 0] + y) * k - y, (q[:, 1] - q[:, 1].mean()) * k + q[:, 1].mean()])
        face(plate(region(g(.97), g(.89)), 115, 123.6, .12, seg=1, hole=.1, caps=(False, True)), 'steel')
        face(plate([block(-y, z, wide, 1.1, .2, 1)], 115, 122.6, .15, seg=1, caps=(False, True)), 'black')
        deep([g(.9)])
    face(plate(region(block(-57.4, 3.6, 9.3, 3.6, 1.8, 6), block(-57.4, 3.6, 8.5, 2.8, 1.4, 6)), 115, 123.8, .12, seg=1, hole=.1, caps=(False, True)), 'steel')
    face(plate([block(-57.4, 3.6, 6.8, .8, .2, 1)], 115, 122.8, .12, seg=1, caps=(False, True)), 'black')
    deep([block(-57.4, 3.6, 8.6, 2.9, 1.4, 4)])
    # сеть: кожух с проёмом под вилку и двумя светодиодами
    u = -33.4
    plug = rounded([(u - 5.9, 19.4), (u + 5.9, 19.4), (u + 5.9, 26.6), (u + 3.3, 26.6), (u + 3.3, 28.6), (u + 1.7, 28.6), (u + 1.7, 30.4), (u - 1.7, 30.4), (u - 1.7, 28.6), (u - 3.3, 28.6), (u - 3.3, 26.6), (u - 5.9, 26.6)], .2, 1)
    leds = [block(u + e * 5.9, 29.4, 2.8, 1.7) for e in (-1, 1)]
    face(plate(region(block(u, 25.4, 15.5, 13.1, .4, 2), plug, *leds), 114, 123.4, .15, seg=1, hole=.12, caps=(False, True)), 'steel')
    deep([block(u, 25.4, 14.8, 12.4)])
    for q, name in zip(leds, ('lime', 'amber')): face(plate([q], 118, 122.9, caps=(False, True)), name)
    face(bar(.4, .12, 116, 122).without(BOTTOM).many([(u + (i - 3.5) * 1.02, 20.2) for i in range(8)]), 'gold')
    # антенны: гайка и резьба
    for y, z in SMA:
        nut = lathe(rounded([(4.6, 0), (4.6, 1.8), (3.3, 2.2)], [0, .3, 0], 2, False), 6, 20)
        thread = [(3.1, 1.6)] + [(3.1 - .22 * (i % 2), 2.2 + i * .28) for i in range(17)] + [(2.6, 7.0), (2.35, 7.0), (2.35, 3.0), (0, 3.0)]
        parts.append(b.c(join(nut, lathe(thread, 24)).turn('y', -90).at(-122.9, y, z), 'gold'))
        parts.append(b.c(lathe([(1.5, 3), (1.5, 6.2), (.5, 6.2), (.5, 4.4), (0, 4.4)], 14).turn('y', -90).at(-122.9, y, z), 'white'))
    for y, z in JACKS:
        ring = lathe(rounded([(4.5, -2), (4.5, 1.9), (3.7, 2.5), (3.0, 2.3), (2.6, 1.2), (2.6, -6)], [0, .4, .3, .3, .3, 0], 2, False), 28)
        parts.append(b.c(ring.turn('y', -90).at(-122.9, y, z), 'red' if (y, z) == JACKS[3] else 'nylon'))
        parts.append(b.c(lathe([(2.6, -.6), (2.0, -.8), (1.75, -1.2), (1.75, -6)], 20).turn('y', -90).at(-122.9, y, z), 'steel'))
    face(plate([block(7.7, 6.4, 9.4, 9., .4, 2)], 116, 123.2, .2, seg=1, caps=(False, True)), 'nylon')
    face(plate([rounded([(4.5, 3.4), (5.4, 2.6), (10., 2.6), (10.9, 3.4), (10.9, 9.6), (4.5, 9.6)], .3, 1)], 123, 123.6, .15, seg=1, caps=(False, True)), 'black')
    return join(parts)


def shield(b: Bits) -> Piece:
    """Чёрный щиток панели с подписями; рисунок лежит на общем листе в половину натуры."""
    s = b.sheet
    y0, y1, z0, z1 = SHIELD
    x, y, uv = s.place((y1 - y0) / 2, (z1 - z0) / 2)
    s.box(x + (y1 - y0) / 4, y + (z1 - z0) / 4, (y1 - y0) / 2 + .2, (z1 - z0) / 2 + .2, color='#141518', rough=.5, metal=.3)
    at = lambda py, pz: (x + (y1 - py) / 2, y + (pz - z0) / 2)
    ink = dict(color='#c9ccce', rough=.55, metal=0.)
    for k in range(9):  # косые полосы серии
        a, c = at(74 - k * 5.4, 36.)
        s.area(np.array([(a, c), (a + 1.3, c), (a + 2.5, c + 2.6), (a + 1.2, c + 2.6)]), color='#33363a')
    # подписи стоят прямо, когда плата в корпусе: верх к +y, строка идёт вдоль z
    for t, py, pz, h in (('USB 2.0', 96.9, 8.2, 1.7), ('BIOS', 96.9, 27.6, 2.), ('DP', 71.8, 15.1, 1.8), ('HDMI', 71.8, 4.9, 1.8), ('10Gbps', 48.4, 10.6, 1.8), ('2.5G LAN', 43.4, 25.4, 1.8), ('5Gbps', 43.4, 8.2, 1.8), ('WiFi 6E', 20.6, 19., 2.),
                         ('AUDIO', -28.4, 25.2, 1.7)): s.text(t, *at(py, pz), h / 2, 'arialbd.ttf', 'c', True, turn=90, **ink)
    q = plate(region(rect(-y1, z0, -y0, z1, 1., 2), *cutouts()), 122.5, 123.1, .15, seg=1, hole=.12, caps=(False, True)).face('-x')
    return b.c(q, 'soot').lay((y1, z0, y0, z1), uv, TOP, (1, 2))


# ---------- сокет ----------

def socket(b: Bits) -> Piece:
    """LGA1200 без процессора: рамка, рычаг, корпус и поле контактов. Координаты платы."""
    bite = lambda cx, cy, r, a0, a1, n: [(x, y, 0) for x, y in arc(cx, cy, r, a0, a1, n)]
    path = np.array([(-18.2, 12.6, .8), *bite(-14.8, 12.6, 1.9, 180, 0, 8), (-11.2, 12.6, 2), (-6.4, 8.9, 4), (-3.1, 5.1, .8), (1.1, 5.1, .5), (1.1, 12.4, .5), (7., 12.4, .5), (7., 5.1, .5), (11.5, 5.1, .8), (14.8, 8.9, 4), (19.4, 12.6, 1),
                     *bite(22.9, 12.6, 1.9, 180, 0, 8), (26.85, 12.6, .8), (26.85, 66.4, .8), *bite(20.6, 66.4, 4.6, 0, -180, 12), *bite(-12., 66.4, 4.6, 0, -180, 12), (-18.2, 66.4, .8)], float)
    outer = rounded(path[:, :2], path[:, 2], 3)
    window = rounded([(-13.6, 19.8), (21.6, 19.8), (21.6, 37.6), (19., 39.6), (19., 44.2), (20.8, 45.3), (23.7, 49.1), (23.7, 53.4), (18.8, 56.7), (-10.8, 56.7), (-15.7, 53.4), (-15.7, 49.1), (-12.8, 45.3), (-11., 44.2), (-11., 39.6), (-13.6, 37.6)],
                     [2.4, 2.4, .8, .8, .8, .8, .8, .8, .8, .8, .8, .8, .8, .8, .8, .8], 3)
    frame = plate(region(outer, window), 6.2, 7.5, .35, .2, seg=3, hole=.3)
    lips = [b.c(bar(3.0, 4.6, 6.2, 8.5, r=.7, top=.6, seg=3, n=3, x=x, y=41.9), 'nickel') for x in (-11.6, 19.6)]   # лапки, что держат крышку
    parts = [b.c(frame, 'nickel'), *lips]
    # корпус сокета под рамкой
    parts.append(b.c(plate(region(block(4.1, 38.4, 42.6, 42.6, 1.2, 3), block(4.1, 38.4, 38.2, 38.2, .8, 2)), 0, 5.4, .4, seg=2, hole=.3, caps=(False, True)), 'black'))
    well = [rounded(block(4.2, 40.5, 13.8, 20.6), .5, 2), block(4.2, 40.5, 11.4, 18.2, .4, 2)]
    parts.append(b.c(plate(region(*well), 2.4, 4.9, .3, seg=2, hole=.2, caps=(False, True)), 'black'))
    parts.append(b.c(cap([well[1]], 1.2), 'deep'))
    tiny = b.two(1.5, .85, .8, 'mlcc2', cap_=.2)
    parts.append(tiny.many([(4.2 + (i - 2) * 2.1, 40.5 + (j - 5.5) * 1.42, 1.2) for i in range(5) for j in range(12)]))
    # петля: полка, ушки, рычаг из проволоки 1.7 мм
    parts.append(b.c(join(bar(47.4, 1.4, 0, 9.6, r=.4, top=.4, seg=2, n=2, x=3.7, y=75.6), bar(1.4, 9.6, 0, 8.4, r=.3, top=.3, seg=1, n=1, x=-20.2, y=71), bar(1.4, 11, 0, 8.4, r=.3, top=.3, seg=1, n=1, x=27.8, y=70.4)), 'nickel'))
    parts.append(b.c(join(*[bar(w, 5.6, 6.4, 7.8, r=.6, top=.4, seg=2, n=2, x=x, y=70.6) for x, w in ((-14.6, 7.6), (22.6, 7.6))]), 'nickel'))
    parts.append(b.c(bar(1.3, 6., 5, 11.4, r=.4, top=.5, seg=2, n=2).many([(-8.5, 70.2), (14.7, 70.2)]), 'nickel'))
    parts.append(b.c(bar(7.4, 3., 6.4, 8.4, r=.8, top=.6, seg=3, n=3, x=4.7, y=67.8), 'nickel'))
    wire = [(-19.4, 70.4, 8.6), (-7.2, 70.4, 8.6), (-1.6, 67.6, 8.9), (9.6, 67.6, 8.9), (13.2, 70.4, 8.6), (31.1, 70.4, 8.6), (31.1, 26.4, 7.4), (37.6, 20.6, 7.2), (29.4, 8.4, 7.0), (25.6, 8.4, 7.0)]
    parts.append(b.c(tube(wire, .85, 12, 2.6, 5), 'nickel'))
    parts.append(b.c(bar(1.3, 7.2, 0, 8.6, r=.3, top=.4, seg=2, n=1, x=26., y=9), 'nickel'))
    for x, y in ((-12.9, 65.6), (21.3, 65.6), (4.1, 6.6)):
        parts.append(b.c(lathe([(3.1, 0), (3.1, 5.6)], 20).at(x, y), 'dark-steel'))
        parts.append(b.screw(5.7, 2., 'torx').at(x, y, 5.6))
    return join(*parts, _contacts(b, well[0]))


def _contacts(b: Bits, well) -> Piece:
    """Поле пружинных контактов: рисунок 40 x 40 с рельефом."""
    s, a = b.sheet, 38.3
    x, y, uv = s.place(a, a)
    cx, cy = x + a / 2, y + a / 2
    s.box(cx, cy, a + .2, a + .2, color='#0b0b0c', rough=.6, metal=0)
    for i in range(40):
        for j in range(40):
            px, py = cx + (i - 19.5) * .9144, cy + (j - 19.5) * .9144
            s.box(px, py, .74, .74, .1, color='#030303', lift=-.05)
            s.line([(px - .17, py - .2), (px + .17, py + .2)], .3, color='#a8915f', metal=.95, rough=.32, lift=.09)
    return b.c(cap(region(block(4.1, 38.4, a, a), well), 4.3), 'black').lay((4.1 - a / 2, 38.4 - a / 2, 4.1 + a / 2, 38.4 + a / 2), uv)


def coin(b: Bits) -> Piece:
    """Батарейка CR2032 в держателе."""
    uv = b.art(15, 15, [('CR2032', 0, 1.6, 2.1), ('3V', 0, -1.6, 2.1), ('+', 0, 5.2, 2.4)], False, '#b9bbbd', '#77797c', strong=.8)
    s = b.sheet
    # поле под маркировкой должно остаться металлом
    x0, y0, x1, y1 = uv[0] * s.rect[2], (1 - uv[3]) * s.rect[3], uv[2] * s.rect[2], (1 - uv[1]) * s.rect[3]
    at, *_ = s.window(x0, y0, x1, y1)
    s.metal[at], s.rough[at] = 1., .3
    cell = lathe(rounded([(10, 2.2), (10, 5.4), (8.9, 5.6), (0, 5.6)], [0, .5, .2, 0], 3, False), 44)
    face_ = plate([disc(0, 0, 7.4, 40)], 5.55, 5.63, caps=(False, True))
    hold = plate(region(rounded([(-11.6, -6), (-8, -11.4), (8, -11.4), (11.6, -6), (11.6, 6), (8, 11.4), (3.6, 11.4), (3.6, 14), (-3.6, 14), (-3.6, 11.4), (-8, 11.4), (-11.6, 6)], 1.4, 3), disc(0, 0, 10.2, 44)), 0, 4.4, .4, seg=2, hole=.3, caps=(False, True))
    clip = b.c(join(bar(5, 3.4, 4.4, 6.4, r=.4, top=.4, seg=2, n=2, y=11), bar(3.6, 2.2, 4.6, 6.3, r=.3, top=.4, seg=2, n=1, y=-10.4)), 'steel')
    return join(b.c(cell, 'steel'), b.c(face_, 'steel').lay((-7.5, -7.5, 7.5, 7.5), uv), b.c(hold, 'nylon'), clip)
