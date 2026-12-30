"""MSI MAG B560M MORTAR WIFI, micro-ATX 244 x 244 мм: задняя панель в -x, память в +x, сокет вверху, детали в +z.

Места разъёмов сняты с чертежа руководства, радиаторы — с фотографии, привязанной к крепёжным отверстиям."""
import math

import numpy as np

import ports
import tiles
from bits import Bits
from kit import BOTTOM, TOP, bar, block, cap, disc, join, lathe, letters, plate, rect, region, rounded
from model import Model
from paint import Sheet, noise
from pcb import TIN, Pcb, mask_edge, route

HOLES = [(-92.7, 109.8), (42.1, 109.8), (111.5, 109.8), (-114., -42.6), (42.1, -42.6), (114.2, -42.6), (-114., -90.8), (42.1, -104.9)]
COOLER = [(4.1 + a * 37.5, 38.4 + b * 37.5) for a in (-1, 1) for b in (-1, 1)]
SLOTS = [(61., 'DIMMA1'), (70.1, 'DIMMA2'), (79.4, 'DIMMB1'), (88.4, 'DIMMB2')]
STANDOFFS = [(-46.7, -22.5), (-27.3, -22.5), (-10., -22.5), (-50.2, -81.2), (-30.8, -81.2), (-13.5, -81.2)]
# колодки: имя, центр, штырей вдоль и поперёк, шаг, пропуски, поворот
HEADERS = [('JAUD1', -96.4, -116.4, 5, 2, 2.54, [(3, 1)], 0), ('JRGB1', -76.6, -116.4, 4, 1, 2.54, [], 0), ('JTBT1', -55.6, -116.4, 7, 2, 2.54, [(6, 0)], 0), ('JRAINBOW1', -19.5, -115.9, 4, 1, 2.54, [(2, 0)], 0),
           ('JUSB1', -3., -116.4, 5, 2, 2.54, [(4, 0)], 0), ('JUSB2', 23.4, -116.4, 5, 2, 2.54, [(4, 0)], 0), ('JTPM1', 84.2, -116.4, 6, 2, 2., [(1, 1)], 0), ('JBAT1', 94.6, -115.9, 2, 1, 2.54, [], 0),
           ('JFP1', 106., -116.4, 5, 2, 2.54, [(4, 0)], 0), ('JFP2', 69.6, -109.5, 4, 1, 2.54, [], 0), ('JDASH1', -61.2, -90.4, 3, 2, 2.54, [], 0), ('JCI1', 115.2, -107.2, 2, 1, 2.54, [], 90),
           ('JRAINBOW2', 50.8, 115.6, 4, 1, 2.54, [(1, 0)], 90), ('JSMB1', 51.5, 104.2, 2, 2, 2., [(1, 1)], 0)]
CANS = [(x, 83.) for x in (-19., -11., -3., 5., 12.8)] + [(-38., y) for y in (14., 23., 32., 41.5, 51., 60.)] + [(-30., 23.), (44.4, 39.), (44.4, 48.4), (106.5, -46.), (106.2, 9.2), (104.6, 43.), (98.4, 52.4), (98.4, 60.6), (105.8, 59.8),
        (5., 117.6), (-37., 117.6), (-71., -52.4), (-63., -54.6), (34.4, -104.6), (49.6, -106.6), (-95.5, 105.)]
AUDIO = [(-111., -72.), (-111., -79.4), (-103.4, -80.4), (-96., -81.6), (-88.6, -81.6), (-111., -101.6)]
# корпуса: что, центр, размер
CHIPS = [('NCT6687D', -13., -66.6, 14., 14.), ('ALC897', -101.4, -93.2, 7., 7.), ('RTL8125B', -90.4, -41.2, 6., 6.), ('W25Q256', 14.6, -90.6, 6., 5.), ('RT3607', 100.4, -14.4, 5., 5.), ('RT9088', 98.6, 24., 4.4, 4.4), ('RT8130', 98.4, 41.4, 5., 5.),
         ('PK632', 99.4, -34., 5., 6.), ('PK632', 97.4, -43.6, 5., 6.), ('PK616', 14.4, -53.6, 6., 5.), ('PK616', 22.6, -53.6, 6., 5.), ('PK632', 112.6, -26., 5., 6.), ('RT9088', 98.6, 3.4, 4.4, 4.4), ('RT9088', -34., -71.6, 4.4, 4.4), ('RT8130', -66., -66., 5., 5.),
         ('RT9088', 101.6, 88., 4.4, 4.4), ('RT8130', 46., 92.6, 5., 5.), ('RT9088', -112., -62.6, 4.4, 4.4)]
# подписи шелкографией: текст, центр, высота прописной, поворот
NOTES = [('CPU_PWR1', -66.6, 104.6, 1.35, 0), ('CPU_FAN1', 102.9, 111.6, 1.35, 0), ('PUMP_FAN1', 110.2, 99., 1.35, 90), ('ATX_PWR1', 107.4, 32., 1.35, 90), ('JUSB4', 120.2, -4., 1.35, 90), ('SYS_FAN2', -32.9, -110.9, 1.35, 0), ('JUSB3', 53.4, -110.8, 1.35, 0),
         ('M2_1', 45.4, -22.5, 1.35, 90), ('M2_2', 29., -94.6, 1.35, 0), ('PCI_E1', -76., -34.2, 1.35, 0), ('PCI_E2', -67.3, -75.4, 1.35, 0), ('PCI_E3', -71.4, -94.4, 1.35, 0), ('BAT1', -90., -75.4, 1.35, 0), ('SATA1', 103.4, -46.6, 1.35, 0),
         ('LGA1200', 36.4, 9., 1.2, 0), ('MS-7D17  VER:1.0', -31., -57.2, 1.4, 0)] + [(n, x, -33.6, 1.35, 0) for x, n in SLOTS]
NAME = (-52, -55.6, 3, -48.6)   # место имени модели
CHOKES = [(-50.6, -4.4 + 9.55 * i, 8., 8.5, 6.6) for i in range(9)] + [(-27.4 + 9.6 * i, 92.6, 8.5, 8., 6.6) for i in range(5)]
COILS = [(10., -4.6), (-7., -4.6), (96.6, 14.), (93.8, 69.6), (24., -67.), (-44.6, -60.)]


def taken():
    """Прямоугольники, где рассыпухе и подписям не место."""
    k = [(-23, -1, 41, 80), (56, -32, 93.5, 113), (108.6, 23.6, 122, 79), (-122, -34, -77, 122), (-83, 103, -52, 122), (-55, -36, 42, -12), (-84, -49.4, 27, -33), (-84, -87.4, -53, -75.6), (-84, -109.4, 27, -92.6),
         (23.6, -93.4, 34, -69), (35.4, -101, 104.4, -48.6), (103, -104, 122, -48.6), (-104, -75.6, -76, -45.4), (47, -120.6, 74.6, -111.6), (106.6, -13.4, 122, 5.6), (95.6, 112.4, 110.4, 121), (111, 91.6, 121, 106), (-40.4, -121, -25.4, -111.8), (-102, -22, -91, -8), NAME, (-112, -109.4, -90, -105.4), (-32, 7.6, -24, 11.2)]
    for t, x, y, c, turn in NOTES:
        w, h = (len(t) * c * .34 + .4, c * .8)[::-1 if turn else 1]
        k.append((x - w, y - h, x + w, y + h))
    k += [(x - r, y - r, x + r, y + r) for q, r in ((HOLES, 5.6), (COOLER, 4.4), (STANDOFFS, 3.6), (CANS, 4.), (AUDIO, 3.4)) for x, y in q]
    for _, x, y, nx, ny, p, _, turn in HEADERS:
        w, h = (nx * p / 2 + 1.2, ny * p / 2 + 1.2)[::-1 if turn else 1]
        k.append((x - w - 2.6, y - h, x + w, y + h) if turn else (x - max(w, 4.4), y - h, x + max(w, 4.4), y + h + 2.4))
    k += [(x - w / 2 - 1.5, y - h / 2 - 1.5, x + w / 2 + 1.5, y + h / 2 + 1.5) for _, x, y, w, h in CHIPS] + [(x - w / 2 - 1, y - h / 2 - .4, x + w / 2 + 1, y + h / 2 + .4) for x, y, w, h, _ in CHOKES] + [(x - 4.4, y - 4., x + 4.4, y + 4.) for x, y in COILS]
    return k


ZONES = [(93.6, -47, 121, 23, 34), (93.6, 23, 108.6, 104, 34), (93.6, 80, 111, 95, 8), (-33, -12, 56, 0, 24), (-76, -76, 24, -49.6, 58), (-121, -112, -76, -60, 26), (-53, -92.6, 24, -69, 26), (27, -112, 47, -101, 8), (74, -112, 114, -104, 10),
         (-33, 2, -23, 80, 9), (41, 52, 56, 112, 13), (41, -33, 56, 30, 7), (-50, 100, 56, 121, 12), (-76, -34, -56, -13, 10), (-76, -114, 47, -109.4, 7)]
SIZE = {'r': (1., .5, .45), 'c': (1., .5, .45), 'C': (1.6, .8, .5), 'B': (2., 1.25, .6), 'sot': (2.4, 2.9, .9)}


def scatter(seed=5):
    """Рассыпуха рядами на свободных местах: [(вид, x, y, поворот)] и рамки рядов."""
    rng, spots, frames = np.random.default_rng(seed), [], []
    k = np.array(taken(), float)
    for x0, y0, x1, y1, n in ZONES:
        made = 0
        for _ in range(n * 40):
            if made >= n: break
            kind = str(rng.choice(['r', 'c', 'C', 'B', 'sot'], p=[.36, .34, .17, .06, .07]))
            l, w, gap = SIZE[kind]
            m = {'r': int(rng.integers(2, 7)), 'c': int(rng.integers(2, 7)), 'C': int(rng.integers(1, 5)), 'B': int(rng.integers(1, 3)), 'sot': 1}[kind]
            turn = int(rng.integers(0, 2)) * 90
            a, c = l + .3, m * (w + gap) - gap + .3
            bw, bh = (a, c) if not turn else (c, a)
            x, y = round(rng.uniform(x0, x1) * 2) / 2, round(rng.uniform(y0, y1) * 2) / 2
            r = np.array([x - bw / 2, y - bh / 2, x + bw / 2, y + bh / 2]) + np.array([-.4, -.4, .4, .4])
            if r[0] < x0 or r[1] < y0 or r[2] > x1 or r[3] > y1 or np.any((k[:, 0] < r[2]) & (k[:, 2] > r[0]) & (k[:, 1] < r[3]) & (k[:, 3] > r[1])): continue
            k = np.vstack([k, r])
            for i in range(m):
                d = (i - (m - 1) / 2) * (w + gap)
                spots.append((kind, x + (d if turn else 0), y + (0 if turn else d), turn))
            frames.append((x, y, bw, bh, kind, m))
            made += 1
    return spots, frames


def art(spots, frames):
    """Лицо платы: заливки, дорожки пучками, площадки, шелкография."""
    s = Sheet(-122.2, -122.2, 122.2, 122.2, 2048 / 244.4, '#0c0d0f', .46)
    p = Pcb(s, '#1a1c20', hole='#040405', white='#c3c7c8', high=.03, seed=560)
    rng = p.rng
    # медные заливки чуть светлее маски
    for q in ([(-63, -11), (-31, -11), (-27, -6), (-27, 70), (-34, 78), (-63, 78)], [(-40, 84), (40, 84), (46, 90), (46, 104), (-40, 104)], [(93.6, 24), (108, 24), (108, 104), (98, 104), (93.6, 98)], [(-78, -52), (-52, -52), (-44, -60), (-44, -74), (-78, -74)],
              [(-120, -70), (-104, -78), (-78, -78), (-78, -111), (-120, -111)], [(94, -45), (121, -45), (121, -16), (110, -14), (94, -14)]):
        s.area(rounded(q, 1.5, 3), color='#111215', lift=.012)
    # косые полосы серии под лаком
    for x, w in ((-72, 5), (-60, 11), (-41, 4), (52, 9), (69, 4)): s.area(np.array([(x, -121.5), (x + w, -121.5), (x + w - 62, -59.5), (x - 62, -59.5)]), color='#15171a', rough=.4, alpha=.75)

    # ---------- дорожки ----------
    def bundle(a, b, n, da, db, way, w=.17, lead=.5, pair=False):
        for i in range(n):
            j = i + (.32 * (i % 2) if pair else 0)
            p.track(route((a[0] + da[0] * j, a[1] + da[1] * j), (b[0] + db[0] * j, b[1] + db[1] * j), lead, way), w)
    for g in range(9):  # шина памяти: прямые пучки вперемежку с выравнивающими змейками
        y = 6.5 + g * 8.
        if g % 2:
            bundle((29, y), (57, y + 2.4), 9, (0, .52), (0, .52), 'x', .15, .3 + .05 * g)
        else:
            for i in range(4):
                v = y + i * 1.5
                p.track([(29, v), (33.5, v)], .15); p.track(p.snake(33.5, 54, v, 1.0, 1.25, .15, i % 2 == 0), .15); p.track([(54, v), (57, v)], .15)
    bundle((-14, 4), (-74, -37), 30, (.82, 0), (2.4, 0), 'y', .15, .42, True)           # линии PCIe
    bundle((25, 2), (47, -51), 14, (.8, 0), (.9, 0), 'y', .15, .35, True)              # шина к чипсету
    bundle((-19, 12), (-33, 10), 22, (0, 2.6), (0, 2.7), 'x', .16, .5)                 # датчики питания
    bundle((36, -60), (26, -58), 16, (0, -2.1), (0, -2.), 'x', .15, .5, True)          # чипсет к M.2 и нижнему слоту
    bundle((26, -58), (-4, -60), 9, (0, -1.1), (0, -1.6), 'x', .15, .3)
    bundle((48, -100), (24, -112), 12, (1.2, 0), (1.5, 0), 'y', .15, .4)
    bundle((66, -100), (78, -112), 12, (1.2, 0), (1.1, 0), 'y', .15, .5)
    bundle((-80, -96), (-92, -112), 8, (-1.3, 0), (-1.2, 0), 'y', .15, .5)
    bundle((96, 22), (96, 80), 5, (.6, 0), (.6, 0), 'y', .2)
    keep = np.array(taken(), float)
    free = lambda x, y: not np.any((keep[:, 0] < x) & (keep[:, 2] > x) & (keep[:, 1] < y) & (keep[:, 3] > y))
    for x, y in rng.uniform(-120, 120, (520, 2)):
        if not free(x, y): continue
        d, k = rng.uniform(2, 10), rng.choice([-1, 1])
        turn = rng.random() < .5
        q = [(0, 0), (d * .5, 0), (d * .5 + 1.2, 1.2 * k), (d + 1.2, 1.2 * k)]
        q = [(x + (b if turn else a), y + (a if turn else b)) for a, b in q]
        for g in range(int(rng.integers(1, 5))): p.track([(a + (g * .5 if turn else 0), b + (0 if turn else g * .5)) for a, b in q], .15)
        p.via(*q[0], .27); p.via(*q[-1], .27)
    for x, y in rng.uniform(-120, 120, (700, 2)): p.via(x, y, .24)

    # ---------- отверстия и площадки ----------
    for x, y in HOLES:
        s.dot(x, y, 5.1, color='#08090a')
        for i in range(8): s.dot(x + 3.9 * math.cos(i * math.pi / 4), y + 3.9 * math.sin(i * math.pi / 4), .62, **TIN, lift=.05)
        s.dot(x, y, 2.75, **TIN, lift=.03)
    for x, y in COOLER: s.dot(x, y, 3.5, .16, color=p.white); s.dot(x, y, 2.4, color='#050506')
    for kind, x, y, turn in spots:
        l, w, _ = SIZE[kind]
        if kind == 'sot':
            for a, b in ((-1.15, -.95), (1.15, -.95), (0, 1.15)): p.pad(x + (b if turn else a), y + (a if turn else b), .8, .8)
            continue
        for e in (-1, 1): p.pad(x + (0 if turn else e * l * .46), y + (e * l * .46 if turn else 0), *((w * 1.12, l * .42) if turn else (l * .42, w * 1.12)))
        if kind == 'r': s.box(x, y, *((.52, .6) if turn else (.6, .52)), color='#070708', rough=.5, metal=0, lift=.05)   # корпус рисунком: на экране он меньше четырёх точек
    for name, x, y, w, h in CHIPS:
        n, pitch, long = (32, .4, 1.1) if name == 'NCT6687D' else (12, .5, 1.) if name == 'ALC897' else (int((min(w, h) - 1) / .5), .5, .5)
        for i in range(n):
            d = (i - (n - 1) / 2) * pitch
            for e in (-1, 1): p.pad(x + e * (w / 2 + long / 2 - .1), y + d, long, .24, .04); p.pad(x + d, y + e * (h / 2 + long / 2 - .1), .24, long, .04)

    # ---------- шелкография ----------
    ink = dict(color=p.white, rough=.58, lift=.012)
    frame = lambda x, y, w, h, line=.2: s.box(x, y, w, h, 0, line, **ink)
    note = lambda t, x, y, cap_=1.35, turn=0, font='arialn.ttf', align='c': s.text(t, x, y, cap_, font, align, True, turn=turn, **ink)
    for name, x, y, nx, ny, pitch, _, turn in HEADERS:
        w, h = (nx * pitch + 1.3, ny * pitch + 1.3)[::-1 if turn else 1]
        frame(x, y, w, h)
        if turn: note(name, x - w / 2 - 1.2, y, 1.2, 90)
        else: note(name, x, y + h / 2 + 1.25, 1.3)
    s.line([(56, 113.4), (56, -31.6), (93.4, -31.6), (93.4, 113.4)], .2, True, **ink)
    for t, x, y, c, turn in NOTES: note(t, x, y, c, turn)
    frame(115.1, 51.4, 12.6, 53.6); frame(-73.9, 112.2, 20., 11.4); frame(-58.2, 112.2, 11.4, 11.4); frame(112.7, -3.9, 9.6, 18.4); frame(-32.9, -116.3, 13, 7.6); frame(60.6, -116.3, 25., 8.4); frame(102.9, 116.9, 12.4, 7.4); frame(115.8, 98.9, 7.4, 12.4)
    for name, x, y, w, h in CHIPS: p.corners(x, y, w + 3., h + 3., 1.2, .2); s.dot(x - w / 2 - 1.2, y + h / 2 + 1.2, .3, **ink)
    for x, y in CANS + AUDIO: s.dot(x, y, 4. if (x, y) in CANS else 3.4, .18, **ink)
    for i, (x, y, w, h, kind, m) in enumerate(frames):
        if m > 2 and i % 3 == 0: frame(x, y, w + .5, h + .5, .13)
        t = {'r': 'R', 'c': 'C', 'C': 'PC', 'B': 'EC', 'sot': 'Q'}[kind] + str(int(rng.integers(10, 990)))
        if i % 2 == 0: note(t, x, y + h / 2 + .85, .85)
    bold = 'arialbd.ttf'
    s.text('MAG B560M MORTAR WIFI', -40.6, -52.4, 2.1, 'arialbi.ttf', 'l', True, wide=1.08, **ink)
    for i in range(6): s.area(np.array([(-46.4 + i * 1.7, -50.9), (-45.5 + i * 1.7, -50.9), (-48.5 + i * 1.7, -53.9), (-49.4 + i * 1.7, -53.9)]) + (-4.4, 0), **ink)
    note('AUDIO BOOST', -101., -107.4, 1.7, 0, bold); s.line([(-120, -110.6), (-120, -66.6), (-105.6, -66.6)], .24, **ink); s.line([(-77.6, -89.4), (-77.6, -110.6), (-120, -110.6)], .24, **ink)
    note('HDMI', -28., 9.4, 1.5, 0, bold)
    s.matrix(113.4, 83.6, 5.4, 9, 18, color='#c9ccce', rough=.55); frame(116.1, 86.3, 6.4, 6.4)
    s.lift += noise(s.h, s.w, 3.2, 561) * .0008
    return s.mottle(.03, 26, 562, .02)


def cooling(b):
    """Радиаторы: (куски под общий материал, краска и крепёж из палитры)."""
    metal, rest = [], []
    dark = lambda q, z, name='print': rest.append(b.c(cap([np.asarray(q, float)], z + .05), name))

    def word(t, x, y, z, high, wide, font='arialbi.ttf', turn=0):
        q = letters(t, font, high, .1).only(TOP)
        lo, hi = q.box
        rest.append(b.c(q.but(p=q.p * (wide / (hi[0] - lo[0]), 1, 0)).turn('z', turn).at(x, y, z + .06), 'print'))

    # питание слева: рёбра вдоль платы, полка с волной, сверху плита, продолженная до задней панели
    wave = [v for i in range(10) for v in ((-64.8 - 2.7 * i, 28.3), (-65.3 - 2.7 * i, 30.2), (-66.4 - 2.7 * i, 30.2), (-66.9 - 2.7 * i, 28.3))]
    side = [(-81, 3.4), (-61.8, 3.4), (-58.2, 7.4)] + [v for z in (12.9, 19.2) for v in ((-58.2, z), (-61.8, z), (-61.8, z + 1.1), (-58.2, z + 1.1))] + [(-58.2, 25.), (-59., 26.2), (-64.2, 28.3)] + wave + [(-92, 28.3), (-81, 21)]
    def ends(p):
        far = p[:, 1] > 40
        p[far, 1] += 2 - np.clip(p[far, 0] + 92, 0, 40) * .69
        return p
    metal.append(plate([np.array(side)], -100, 13, .25, .25, seg=1).face('-y').warp(ends))
    metal.append(bar(2.7, 8.4, 25.2, 26.8, top=.25, seg=1).without(BOTTOM).many([(-59.5, 1. + 16.4 * i) for i in range(5)]))
    roof = plate([rounded([(-70.5, -13), (-70.5, 75.5), (-78, 86), (-110.4, 122.9), (-124, 122.9), (-124, -33.4), (-100.8, -33.4), (-100.8, -16), (-97.8, -13)], [1, 1, 1, 1, 1.4, 1.4, 1, 1, 1], 2)], 33.4, 37.6, .35, .2, seg=2)
    for x in np.linspace(-78, -71.4, 7): roof = roof.cut('x', x)
    def ramp(p):
        t = np.clip((p[:, 0] + 78) / 7.5, 0, 1)
        p[:, 2] -= 5.2 * (.6 * t + .4 * t * t)
        return p
    metal.append(roof.warp(ramp, 30))
    metal.append(plate([rounded([(-79.4, -13.4), (-124.3, 31.5), (-124.3, -33.7), (-100.5, -33.7), (-100.5, -16.2), (-97.7, -13.4)], [1.2, 1, 1.4, 1, 1, 1], 2)], 37, 39.5, .4, seg=2, caps=(False, True)))
    for i in range(12): dark([(-78.6, -6. + 7.9 * i), (-78.6, -1.8 + 7.9 * i), (-86, 4.6 + 7.9 * i), (-86, .4 + 7.9 * i)], 37.6)
    for q in ([(-96.4, -14.2), (-93.2, -14.2), (-123.5, 16.1), (-123.5, 12.9)], [(-101.6, -18.6), (-101.6, -9.4), (-123.5, 12.5), (-123.5, 3.3)], [(-101.6, -24.4), (-101.6, -21.8), (-123.5, .1), (-123.5, -2.5)]): dark(np.array(q) + (0, 0), 39.5)
    for x, y, a, c in ((-92., 9., 1, 1), (-117., 34., -1, 1), (-95.5, 95., -1, -1), (-119., 117., 1, -1)):
        dark([(x, y), (x + a * 3.8, y), (x + a * 3.8, y + c * .6), (x + a * .6, y + c * .6), (x + a * .6, y + c * 3.8), (x, y + c * 3.8)], 37.6)
    word('msi', -103.6, 8.4, 39.5, 5.6, 19., 'arialbi.ttf', -45)
    rest.append(b.c(plate([rect(-122.4, -32.6, -100.4, 121.8, .8, 2)], 1.2, 33.6, caps=(False, False)), 'nylon'))   # чёрный кожух разъёмов

    rest.append(b.c(bar(19.4, 99.5, 1.2, 28., x=-90.8, y=36.85).without(BOTTOM), 'nylon'))   # перемычка до радиатора, иначе в щель видна его блестящая стенка

    # питание сверху
    side = [(100.5, 3.4), (111, 3.4), (112.5, 3.4), (113.6, 9.4), (119.8, 12), (120.4, 13), (120.4, 16.2), (117.6, 16.2), (117.6, 17.3), (120.8, 17.3), (120.8, 20.6), (118, 20.6), (118, 21.7), (121.2, 21.7), (121.2, 25), (118.4, 25), (118.4, 26.1), (121.5, 26.1),
            (121.5, 29.2), (111, 29.2), (102.3, 29.2), (101.9, 28.5), (101.3, 28.5), (100.9, 29.), (99., 28.2), (98.5, 27.4), (98.5, 23), (100.5, 21)]
    def tips(p):
        r, y = p[:, 0] > 0, p[:, 1]
        p[r, 0] -= np.clip(y[r] - 100.5, 0, 30) * .65
        l = ~r
        p[l, 0] += np.where(y[l] > 111, (y[l] - 111) * 1.15, (111 - y[l]) * .8)
        return p
    metal.append(plate([np.array(side)], -49.5, 41.5, .25, .25, seg=1).face('+x').cut('y', 111).warp(tips))
    for i in range(3): dark(np.array([(33.6, 102.8), (37.2, 102.8), (30.2, 109.2), (26.6, 109.2)]) - (8.4 * i, 0), 29.2)
    dark([(9.4, 103.4), (9.4, 103.95), (-28, 103.95), (-28, 103.4)], 29.2)
    word('MAG', 14.6, 115.2, 29.2, 5.4, 19.)

    # M.2 под сокетом
    slab = rounded([(-44.4, -34.), (33.4, -34.), (40.6, -27.), (28.4, -13.4), (-44.6, -13.4), (-53.2, -21.6), (-51.6, -29.)], .8, 2)
    metal.append(plate([slab], 7.4, 14., .45, .3, seg=2))
    dark([(33.2, -33.), (39.2, -27.), (28., -14.4), (17.2, -14.4)], 14.)
    dark([(-27.6, -33.3), (-24.8, -33.3), (-43.6, -14.1), (-46.4, -14.1)], 14.)
    word('LIGHTNING GEN4 M.2', -6.8, -17.4, 14., 2.9, 47.); word('01.', -20.6, -28.4, 14., 4.8, 10.)
    rest.append(b.screw(5.4, 1.2, 'phillips', 'steel', n=20).many([(30.4, -23.4, 14.), (-50., -24.4, 14.)]))
    rest.append(b.c(lathe([(2.6, 0), (2.6, 7.6)], 12).many([(30.4, -23.4), (-50., -24.4)]), 'steel'))

    # чипсет: плита со ступенями по диагонали к правому верхнему углу
    base = rounded([(46, -98.6), (94, -98.6), (102.6, -90), (102.6, -58.6), (94.6, -50.6), (46, -50.6), (37.5, -59), (37.5, -90)], .8, 2)
    steps = [(0, 11.2), (2., 9.), (2.05, 6.4), (4.2, 6.4), (4.25, 8.8), (6., 8.8), (6.05, 5.8), (8., 5.8), (8.05, 8.), (9.8, 8.), (9.85, 5.2), (11.6, 5.2), (11.65, 7.1), (13.4, 7.1), (13.45, 4.8), (40, 4.8)]
    q = plate([base], 2.2, 11.2, .4, .2, seg=2).turn('z', -45)
    at, high = np.array([a + 8.13 for a, _ in steps]), np.array([h for _, h in steps])
    for x in at[:-1]: q = q.cut('x', float(x))
    def fall(p):
        top = p[:, 2] > 10
        p[top, 2] += np.interp(p[top, 0], at, high) - 11.2
        return p
    metal.append(q.warp(fall, 25).turn('z', 45))
    dark([(63, -81.3), (79, -81.3), (49.4, -51.7), (46.5, -51.7), (40, -58.3)], 11.2); dark([(82.2, -81.3), (86, -81.3), (68.7, -64), (64.9, -64)], 11.2)
    for q in ([(46, -81.3), (49.4, -81.3), (43.6, -75.5), (42.4, -77.7)], [(53, -81.3), (56.4, -81.3), (41.6, -66.5), (40.6, -68.9)], [(62.2, -97), (65.2, -97), (58.4, -90.2), (55.4, -90.2)], [(70.2, -97), (72.6, -97), (65.8, -90.2), (63.4, -90.2)]): dark(q, 11.2, 'print2')
    word('MORTAR', 66.4, -85.8, 11.2, 4.1, 34.)
    knob = lathe([(2.7, 10.8), (3.1, 11.2), (3.1, 13.), (2.6, 13.6), (0, 13.6)], 20)
    coil = lathe([(1.7, 0)] + [(1.7 + .55 * (i % 2), .8 + i * .62) for i in range(9)] + [(1.7, 6.6)], 14)
    for x, y, z in ((42.6, -92.6, 1.6), (99., -61., -2.6)): rest += [b.c(knob, 'nylon').at(x, y, z + 1), b.c(coil, 'steel').at(x, y, z + 4.8)]
    return metal, rest


def calm(b, q):
    """Растянуть развёртку крупного блестящего куска внутри его образца палитры.

    Когда вся деталь смотрит в одну точку листа, производные развёртки нулевые, касательные превращаются в шум и карта нормалей рябит на зеркальной плоскости."""
    t, n = q.uv.reshape(-1, 3, 2), np.abs(q.n.reshape(-1, 3, 3).sum(1))
    solid = np.repeat(np.ptp(t, axis=1).max(1) < 1e-9, 3)
    side, p = np.repeat(n.argmax(1), 3), q.p - (q.p.min(0) + q.p.max(0)) / 2
    flat = np.stack([np.where(side == 0, p[:, 1], p[:, 0]), -np.where(side == 2, p[:, 1], p[:, 2])], -1)
    uv = q.uv.copy()
    uv[solid] += flat[solid] / np.abs(flat).max() * (b.sheet.cell * .35) / b.sheet.rect[2:]
    return q.but(uv=uv)


def labels(b):
    """Бумажные наклейки на разъёмах."""
    s, out = b.sheet, []
    def tag(w, h, seed, text):
        x, y, uv = s.place(w, h)
        s.box(x + w / 2, y + h / 2, w + .2, h + .2, color='#dcdedd', rough=.55, metal=0)
        ink = dict(color='#17181a', rough=.55)
        s.bars(x + 1, y + h * .42, w - 2, h * .46, seed, **ink)
        s.text(text, x + w / 2, y + h * .13, h * .19, 'arial.ttf', 'c', **ink)
        return b.c(plate([block(0, 0, w, h)], 0, .08, caps=(False, True)), 'white').lay((-w / 2, -h / 2, w / 2, h / 2), uv, TOP)
    long, short = tag(23, 5.2, 71, '7D17-010R  L4A2107'), tag(12.5, 5., 72, 'B560M-07')
    out.append(long.many([(-14.4, 7.2, 0), (14.4, 7.2, 0)]).face('+x').at(120.02, 51.4, 0))
    out.append(short.turn('z', 90).at(111.6, -58.7, 14.42))
    return out


def build(work):
    m = Model('board', 16)
    b = Bits('board-parts', 110, 86, 14)
    for n, v in {'soot': ('#0c0d0e', .5, 0), 'print': ('#26272a', .5, .1), 'print2': ('#77797d', .45, .5), 'lime': ('#3d7a2c', .4, 0), 'amber': ('#a8691a', .4, 0), 'cream': ('#b9b6a8', .42, .3)}.items(): b.sheet.swatch(n, *v)
    spots, frames = scatter()
    face = art(spots, frames)
    m.look('board-pcb', sheet=face, ao='sheet', depth=1.)
    m.look('board-parts', sheet=b.sheet)
    m.look('board-heatsink', color='#b9bbbf', rough=.43, metal=1., tile=9, normal=tiles.flake(work), power=.8, ao='map', depth=1.)

    outline = region(rect(-122, -122, 122, 122, 5, 5), *[disc(x, y, 2., 20) for x, y in HOLES], *[disc(x, y, 2.1, 20) for x, y in COOLER])
    faces, wall = mask_edge(plate(outline, -1.6, 0, .08, .08, seg=1), 'board-pcb')
    up = faces.n.reshape(-1, 3, 3)[:, :, 2].mean(1) > 0
    parts = [b.c(faces.pick(~up), 'soot'), b.c(wall, 'laminate')]

    # ---------- крупное ----------
    parts += [ports.shield(b), ports.back_panel(b), calm(b, ports.socket(b)), calm(b, ports.coin(b)).at(-90.1, -61.2)]
    slot = ports.dimm(b).turn('z', -90)
    parts.append(slot.many([(x, 41.) for x, _ in SLOTS]))
    parts += [calm(b, ports.pcie(b, 16, True)).at(-36.7, -40.8), ports.pcie(b, 16).at(-36.7, -100.9), ports.pcie(b, 1, latch=False).at(-67.3, -81.4)]
    parts += [ports.power(b, 12, clip=-1).turn('z', 90).at(115.1, 51.4), ports.power(b, 4).at(-73.9, 112.2), ports.power(b, 2).at(-58.2, 112.2)]
    fan = ports.fan(b)
    parts += [fan.turn('z', 180).many([(102.9, 116.9), (-32.9, -116.3)]), fan.turn('z', -90).many([(115.8, 98.9), (-96.4, -14.9)])]
    parts += [ports.usb3(b).at(60.6, -116.3), ports.front_c(b).turn('z', 90).at(112.7, -3.9), ports.sata_pair(b).many([(121.4, y) for y in (-58.7, -76.3, -93.9)]), ports.m2(b).many([(32.2, -22.5), (28.7, -81.2)])]
    for _, x, y, nx, ny, pitch, drop, turn in HEADERS: parts.append(b.header(nx, ny, pitch, 8.4, 2.4, drop).turn('z', turn).at(x, y))
    metal, rest = cooling(b)
    parts += rest + labels(b)

    # ---------- питание ----------
    parts.append(b.can(6.3, 8., n=16).many([(x, y, 0, 180) for x, y in CANS]))
    parts.append(b.can(5.6, 6.6, '#3a2c0c', ('100', '16V'), n=16, body='gold').many([(x, y, 0, 180) for x, y in AUDIO]))
    parts.append(b.choke(8., 8.5, 6.6, 'R30', '#1b1c1f').many([(x, y, 0, 0 if y < 85 else 90) for x, y, *_ in CHOKES]))
    parts.append(b.choke(6.6, 6.2, 3.1, '1R0', '#34363a').many([(x, y) for x, y in COILS]))
    stud = join(lathe([(2.7, 0), (2.7, 1.9), (2.2, 2.2), (1.2, 2.2), (1.2, .8)], 16), cap([disc(0, 0, 1.2, 12)], .8))
    parts.append(b.c(stud, 'gold').many(STANDOFFS))

    # ---------- корпуса ----------
    script = {'NCT6687D': [('nuvoTon', 0, 3., 1.7), ('NCT6687D-R', 0, -.4, 1.35), ('114A7C1 GH', 0, -2.8, 1.1)], 'ALC897': [('REALTEK', 0, 1.2, .95), ('ALC897', 0, -.6, 1.05)], 'RTL8125B': [('REALTEK', 0, 1., .85), ('RTL8125B', 0, -.6, .9)], 'W25Q256': [('Winbond', 0, .8, .8), ('25Q256JW', 0, -.7, .8)]}
    done = {}
    for i, (name, x, y, w, h) in enumerate(CHIPS):
        if name not in done: done[name] = b.chip(w, h, 1.4 if w > 9 else .95, b.art(w, h, script.get(name, [(name, 0, .3, .8)]), seed=60 + i))
        parts.append(done[name].at(x, y, .02))
    box = lambda w, h, t, name: b.c(bar(w, h, 0, t).without(BOTTOM), name)
    tiny = lambda body, t: join(box(.6, .48, t, body), box(.24, .52, t + .02, 'tin').many([(-.4, 0), (.4, 0)]))
    kinds = {'c': tiny('mlcc', .5), 'C': join(box(1.1, .78, .78, 'mlcc2'), box(.32, .82, .8, 'tin').many([(-.66, 0), (.66, 0)])), 'B': b.two(2., 1.25, 1.1, 'mlcc'),
             'sot': join(box(1.5, 2.9, 1., 'epoxy').turn('z', 90), box(.5, .9, .2, 'tin').many([(-.95, -.95), (.95, -.95), (0, .95)]))}
    for kind, piece in kinds.items(): parts.append(piece.many([(x, y, 0, turn) for k, x, y, turn in spots if k == kind]))

    m.mesh('board', face.wrap(faces.pick(up)), *parts, join(metal).of('board-heatsink'))
    m.root('board', ('board-body', 'board', (0, 0, 0)))
    return m
