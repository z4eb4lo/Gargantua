"""WD Blue WD10EZEX 1 ТБ, 3.5": 101.6 x 147 x 25.4 мм. Крышка с этикеткой в +z, разъёмы в -y, плата в -z. Размеры сняты с фотографий."""
import math

import numpy as np

import tiles
from bits import Bits, sata
from kit import bar, cap, disc, dish, grow, inside, join, lathe, loop, minus, plate, rect, region, rounded, slope
from model import Model
from paint import Sheet, gather, noise
from pcb import Pcb, mask_edge

W, H = 101.6, 147.
SEAT, FLANGE, BAND, FIELD = 10.55, 11.35, 12.7, 11.9     # стык крышки, её борт, штампованный желоб, поле под этикеткой
DECK, FLOOR = -2.6, -6.2                                 # низ сплошной части отливки и дно ниши под платой
PCB = (-11.4, -9.8)
HUB = (-.4, 25.)
OUTER = rounded([(-31.3, 73.2), (-36.6, 68.4), (-47., 47.5), (-47., 17.8), (-39.8, 3.8), (-39.8, -2.2), (-47., -15.6), (-47., -50.), (-41.6, -57.), (-33.2, -65.8), (22., -65.8), (28.2, -58.9), (42.5, -58.9), (47., -53.6),
                 (47., -16.), (39.4, -1.6), (39.4, 3.2), (47., 18.), (47., 55.6), (31.6, 73.2)], [7, 6, 12, 10, 9, 9, 10, 10, 8, 7, 7, 5, 5, 5, 10, 9, 9, 10, 10, 8], 7)
INNER = rounded([(-31., 67.4), (-39.2, 52.6), (-39.2, 10.5), (-37., 4.5), (-37., -2.), (-39., -8.4), (-39., -47.2), (-31., -56.4), (28., -56.4), (36.2, -47.2), (36.2, 60.2), (28.4, 67.4)], [5, 8, 9, 6, 6, 9, 6, 5, 5, 6, 5, 5], 7)
LABEL = rounded([(-13.5, 61.5), (-29.4, 48.6), (-30.4, 43.), (-30.6, 8.), (-20.9, -4.6), (-20.8, -42.), (32., -42.), (32., 47.5), (15.4, 61.5)], [6, 7, 5, 7, 7, 10.5, 10.5, 7, 6], 8)
SCREWS = [(-44.2, 70.6), (44.4, 70.6), (-48., 0), (48., 0), (-42.5, -69.8), (45.6, -67.)]


def label():
    s = Sheet(-31., -42.4, 32.4, 61.9, 16, '#eceeee', .46)
    blue = dict(color='#0a3ea8', rough=.38)
    s.box(0, 53, 70, 17.7, **blue); s.box(0, -35.5, 70, 13.4, **blue)
    white = dict(color='#f2f4f4', rough=.42)
    ink = dict(color='#141518', rough=.42)
    narrow, bold = 'arialn.ttf', 'arialnb.ttf'
    s.box(-8.5, 54.3, 14.4, 8.5, 1., **white)
    s.text('WD', -8.6, 54.3, 4.9, 'arialbi.ttf', 'c', True, wide=1.12, **blue)
    s.text('Western', .3, 54.9, 3.05, 'arialbd.ttf', fit=16, **white); s.text('Digital', .3, 50.9, 3.05, 'arialbd.ttf', fit=12.8, **white)
    s.text('www.westerndigital.com', .1, 46.9, 2.15, narrow, 'c', fit=29.8, **white)
    s.text('1.0TB', -25.4, 34.2, 6.1, bold, fit=19.2, **ink)
    s.text('SATA / 64MB Cache', 6.6, 37.5, 2.75, narrow, fit=20.8, **ink)
    s.text('WD10EZEX', 6.7, 33.5, 3.25, bold, fit=17.3, **ink)
    s.matrix(-23.4, 10.7, 21.4, 15, 29, True, **ink)
    for i, t in enumerate(('WWN: 50014EE00355BD59', 'DATE: 09 JUN 2012', 'DCM : EHNNKV2AH', 'DCX : 5R04K0WK1', '5VDC  : 0.68A', '12VDC : 0.55A', 'R/N : 771824', 'Product of Malaysia')): s.text(t, .7, 28.6 - i * 2.17, 1.62, narrow, gap=.12, **ink)
    for i, t in enumerate(('Scan here with your mobile phone to learn more about your Advanced Format', 'drive. Product warranty will be void if seal, label or cover is removed or', 'damaged.')): s.text(t, -23.6, 7.6 - i * 1.75, 1.2, narrow, gap=.06, fit=52, **ink)
    s.text('S/N : WMC1S0351444', -17.6, .8, 1.7, narrow, gap=.14, **ink)
    s.bars(-17.6, -2.9, 43.4, 2.6, 351, **ink)
    s.text('MDL : WD10EZEX - 00RKKA0', -17.6, -5.2, 1.7, narrow, gap=.14, **ink)
    s.bars(-17.6, -8.8, 40.2, 2.6, 352, **ink)
    for i, t in enumerate(('U.S. Patents: 6178056, 5956196, 6289484, 6263459', 'Canada ICES - 003 Class B/', 'NMB - 003 Classe B')): s.text(t, -17.6, -10.8 - i * 2.6, 1.5, narrow, gap=.08, fit=44, **ink)
    s.matrix(16.9, -17., 4.6, 9, 16, **ink)
    # рюмка «хрупкое»
    s.area(loop((25.2, -11.6), (28.6, -11.6), (28.2, -14.4), (27.2, -15.3), (26.6, -15.3), (25.6, -14.4)), **ink); s.box(26.9, -15.9, .4, 1.8, **ink); s.box(26.9, -16.7, 2.4, .45, .1, **ink)
    s.text('FRAGILE', 26.9, -18.6, .95, narrow, 'c', gap=.1, **ink)
    # ряд знаков соответствия обычным набором
    s.dot(-15., -21.8, 2.2, .4, **ink); s.line([(-17.6, -21.8), (-12.8, -21.8)], .5, **ink); s.text('D33015', -15., -26.6, 1.2, narrow, 'c', gap=.08, **ink)
    s.text('RU', -8., -23.6, 3.3, 'arialbi.ttf', 'c', wide=1.1, **ink); s.text('c', -11.9, -23.6, 2., 'arialbd.ttf', **ink); s.text('us', -4.6, -23.6, 1.9, 'arialbd.ttf', **ink); s.text('E101559', -8., -26.2, 1.2, narrow, 'c', gap=.08, **ink)
    s.dot(-.8, -21.7, 2.2, .75, **ink); s.line([(-1.7, -21.5), (-.9, -22.7), (1.4, -19.9)], .55, **ink); s.text('N3565', -.8, -26.4, 1.2, narrow, 'c', gap=.08, **ink)
    s.dot(4.8, -22., 2.4, .55, **ink); s.text('20', 4.8, -22., 2., 'arialbd.ttf', 'c', True, **ink)
    s.text('KCC - REM -', 8.1, -21.8, 1.4, narrow, gap=.12, **ink); s.text('WDT - 1824', 8.6, -24.6, 1.4, narrow, gap=.12, **ink)
    s.bin(19.9, -21.9, 1.42, **ink); s.text('CE', 23.4, -25., 4.6, 'gothic.ttf', wide=1.04, **ink)
    s.text('ZEP', 28.4, -28.1, 1.1, narrow, color='#3f6fc0', rough=.4)
    # нижняя полоса: глобус из дуг и имя серии
    gx, gy, r = -8.5, -35.3, 4.2
    s.dot(gx, gy, r, .42, **white); s.line([(gx, gy - r), (gx, gy + r)], .34, **white); s.line([(gx - r, gy), (gx + r, gy)], .34, **white)
    s.line([(gx + r * .52 * math.cos(a), gy + r * math.sin(a)) for a in np.linspace(0, math.tau, 40)], .34, **white)
    for d in (-.5, .5): s.line([(gx - r * .87, gy + d * r), (gx + r * .87, gy + d * r)], .34, **white)
    s.text('WD Blue', -2.4, -35.0, 3.5, 'arialbd.ttf', fit=17.4, **white)
    s.text('Desktop Hard Drive', -2.3, -38.9, 1.75, 'arial.ttf', fit=18.4, **white)
    return s.mottle(.012, 16, 41, .02)


PLATE = rounded([(-48.3, -1.2), (-17.3, -1.2), (15.2, -33.8), (46.6, -33.8), (47.6, -36.), (47.6, -64.8), (-48.3, -64.8), (-48.3, -35.7), (-45.4, -34.4), (-44.3, -31.6), (-45.4, -28.9), (-48.3, -27.6)], [1.5, 1, 1, 1.2, 1.2, .4, .4, 1, 1.4, 1.6, 1.4, 1], 4)
BOLTS = [(-28.7, -4.6), (-42.7, -44.9), (-15.9, -55.1), (42.9, -51.1)]


def board():
    """Изнанка платы: детали спрятаны внутрь, наружу смотрят дорожки и контрольные точки. Координаты вида снизу."""
    s = Sheet(-49., -65.4, 48.4, -.6, 15, '#134d27', .34)
    p = Pcb(s, '#2a7a39', hole='#0b2413', white='#e6ebe4', high=.03, seed=1024)
    rng = p.rng
    p.pour([grow(PLATE, -.7)])
    j2 = np.array([1.4, -26.4]); along, across = np.array([.72, -.694]), np.array([.694, .72])
    free = lambda x, y, m=0.: not (abs(x + 16) < 6.6 + m and abs(y + 14) < 6.6 + m) and abs((np.array([x, y]) - j2) @ along) + abs((np.array([x, y]) - j2) @ across) * .8 > 13 + m and all(math.hypot(x - a, y - b) > 4.2 + m for a, b in BOLTS) \
        and not (abs(x - 37.6) < 2.6 and abs(y + 49) < 10)
    room = lambda x, y: bool(inside([grow(PLATE, -1.6)], [(x, y)])[0]) and free(x, y)
    spots = []
    while len(spots) < 66:
        x, y = rng.uniform(-46, 46), rng.uniform(-63, -3)
        if x > 14 and rng.random() < .75: continue
        if room(x, y) and all(math.hypot(x - a, y - b) > 2.7 for a, b in spots): spots.append((x, y))
    # дорожки: пучки к разъёму и одиночные между точками
    wires = []
    for i in range(14):
        a = j2 + along * (-3 + i * .7) - across * 4.2
        wires.append([tuple(a), tuple(a - across * (1.2 + i * .12)), (a[0] - 3.4 - i * .4, -44. - i * .36), (a[0] - 7 - i * .5, -47.4 - i * .3)])
        b = (22 + i * .1, -41.2 - i * .52)
        wires.append([(8.2 + i * .28, -36.6 - i * .24), (12. + i * .1, -40.4 - i * .42), b, (33.4 - (i % 4) * .8, -41.2 - i * .52)])
    for i in range(9): wires.append([(-41.5 + i * .55, -20 - i * .5), (-41.5 + i * .55, -34 - i * .3), (-36.5 + i * .55, -39 - i * .3), (-36.5 + i * .55, -60 + i * .4), (-34 + i * .5, -62.5 + i * .4 if i < 4 else -60.9)])
    order = rng.permutation(len(spots))
    for a, b in zip(order[:-1], order[1:]):
        (x0, y0), (x1, y1) = spots[a], spots[b]
        if math.hypot(x1 - x0, y1 - y0) > 26: continue
        d = min(abs(x1 - x0), abs(y1 - y0))
        mid = (x0 + math.copysign(d, x1 - x0), y0 + math.copysign(d, y1 - y0))
        wires.append([(x0, y0), mid, (x1, y1)])
    ok = [w for w in wires if all(room(*((np.array(a) + b) / 2)) for a, b in zip(w[:-1], w[1:]))]
    for w in ok: s.line(w, .52, color='#134d27', lift=-.02)
    for w in ok: p.track(w, .22)
    for x, y in zip(rng.uniform(-47, 46, 420), rng.uniform(-64, -2, 420)):
        if room(x, y): s.dot(x, y, .3, color='#c7a566', metal=.8, rough=.4, lift=.02); s.dot(x, y, .13, color='#3a2f1c', lift=-.03)
    for i, (x, y) in enumerate(spots):
        s.dot(x, y, .98, color='#2a7a39'); s.dot(x, y, .92, .17, color=p.white, lift=.012)
        s.dot(x, y, .5, color='#d9c79c', metal=.9, rough=.34, lift=.02); s.dot(x, y, .16, color='#4d4128')
        turn = (0, 90, 270)[i % 3]
        dx, dy = {0: (1.9, 0), 90: (0, 1.9), 270: (0, -1.9)}[turn]
        p.note(f'E{11 + (i * 7) % 88}', x + dx, y + dy, .95, turn=turn)
    # площадки разъёма головок
    for side in (-1, 1):
        for i in range(24):
            c = j2 + along * (i - 11.5) * .7 + across * side * 2.75
            s.line([c - across * 1.15, c + across * 1.15], .38, color='#cdbb8e', metal=.9, rough=.36, lift=.03)
    box = [tuple(j2 + along * a * 10.3 + across * b * 5.1) for a, b in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
    s.line(box, .2, True, color=p.white)
    for a in (-1, 1): s.dot(*(j2 + along * a * 9.3 + across * a * .9), .62, color='#07100a'); s.dot(*(j2 + along * a * 9.3 - across * a * 1.), .55, color='#d9c79c', metal=.9, rough=.35)
    p.note('J2', *(j2 + along * 11.6), 1.1, turn=270)
    # наклейка с кодом
    s.box(-16., -14., 11.4, 11.4, .2, .2, color=p.white)
    s.box(-16., -14., 10.3, 10.3, .8, color='#eceeec', rough=.5, metal=0, level=.09)
    dark = dict(color='#16171a', rough=.5, metal=0)
    s.matrix(-18.9, -16.9, 5.8, 4, 18, **dark)
    s.text('771824-006', -16., -9.6, .95, 'arialbd.ttf', 'c', turn=180, **dark); s.text('XLQVS8 2NS8', -16., -18.6, 1., 'arialbd.ttf', 'c', turn=180, **dark)
    s.text('5400 J48 J2', -20.3, -14., .95, 'arialbd.ttf', 'c', turn=90, **dark)
    s.box(37.6, -49., 2.9, 17.2, .1, color='#134d27'); s.text('2060-771824-006', 37.6, -49.4, 1.5, 'arialn.ttf', 'c', True, turn=90, fit=15.4, color='#2a7a39')
    p.note('REV A', 34.6, -44., 1.3, turn=90, color='#134d27'); p.note('E222034', -33.6, -8., 1.1, turn=90); p.note('94V-0', -35.4, -8., 1.1, turn=90)
    for x, y in BOLTS: s.dot(x, y, 3.7, color='#c9b98d', metal=.85, rough=.42, lift=.02)
    for x, y in ((-45.6, -38.3), (43.8, -37.3)): s.dot(x, y, 1.75, color='#0a0b0a', lift=-.1); s.dot(x, y, 1.95, .24, color='#c7a566', metal=.8, rough=.4)
    s.lift += noise(s.h, s.w, 5, 43) * .0011
    return s.mottle(.04, 12, 44, .02)


def flex():
    """Шлейф привода: медные полосы в янтарной плёнке."""
    s = Sheet(-27, -4, 4, 23, 12, '#a8581a', .3)
    for i in range(7): s.line([(-24.8 + i * 1.12, -4), (-24.6 + i * 1.12, 1.6), (-20.6 + i * 1.0, 5.4 - i * .28), (-13.4 + i * .8, 10. - i * .55), (-9 + i * .4, 13.8 - i * .6)], .62, color='#d08a3c', metal=.55, rough=.3, lift=.02)
    s.area(rounded([(-11.6, 13.6), (-5.4, 9.2), (.9, 13.6), (-5., 20.2)], 1.2, 3), color='#c47a2c', metal=.4, lift=.02)
    for x, y in ((-8.6, 16.6), (-3.2, 16.), (-6.9, 12.6), (-1.6, 12.9)): s.dot(x, y, 1.25, color='#d4d6d6', metal=1., rough=.28, lift=.12)
    return s.mottle(.05, 5, 45, .03)


def build(work):
    m = Model('disk_d', 14)
    b = Bits('disk-D-parts', 40, 20, 14)
    paper, back, tape = label(), board(), flex()
    m.look('disk-D-label', sheet=paper, ao='none')
    m.look('disk-D-board', sheet=gather(back, tape), ao='sheet', depth=1.)
    m.look('disk-D-parts', sheet=b.sheet)
    m.look('disk-D-lid', color='#b3b5b7', rough=.36, metal=1., tile=30, normal=tiles.brushed(work)[0], orm=tiles.brushed(work)[1], power=.55, ao='map', depth=1., fine=True)
    m.look('disk-D-case', color='#17181a', rough=.46, metal=.15, tile=26, normal=tiles.cast(work)[0], orm=tiles.cast(work)[1], power=.28, ao='map', depth=1.)

    # ---------- крышка ----------
    cutout = rounded([(-5.6, -75), (-5.2, -71.8), (-3.6, -70.6), (3., -70.6), (4.4, -71.8), (4.8, -75)], [0, 1, 1.2, 1.2, 1, 0], 4)
    edge = minus([rounded([(-49.9, -72.9), (49.9, -72.9), (49.9, 69.2), (46.2, 72.9), (-46.2, 72.9), (-49.9, 69.2)], [2, 2, 1, 1, 1, 1], 4)], cutout)
    small = [(-47., 61.7), (-48.6, -62.6)]
    lid = [plate(region(edge[0], grow(OUTER, .9), *[disc(x, y, 3.05, 32) for x, y in SCREWS], *[disc(x, y, 1., 18) for x, y in small]), SEAT, FLANGE, .28, seg=3, hole=0, caps=(True, True)),
           slope(OUTER, .9, -.9, FLANGE, BAND), cap(region(grow(OUTER, -.9), grow(INNER, .8)), BAND), slope(INNER, .8, -.9, BAND, FIELD),
           cap(region(grow(INNER, -.9), disc(-27.9, -9.2, 5.4, 48)), FIELD)]
    # выдавка над осью привода
    lid.append(lathe([(5.4, FIELD), (5.0, FIELD + .06), (4.5, FIELD + .3), (4.1, FIELD + .34), (3.7, FIELD + .28), (3.2, FIELD - .1), (2.7, FIELD - .2), (.95, FIELD - .2), (.8, FIELD - .6), (0, FIELD - .6)], 48).at(-27.9, -9.2))
    lid += [dish(6.1, .45, .5, 32).at(x, y, FLANGE) for x, y in SCREWS]
    tab = plate([rounded([(-3.4, -74), (-3.2, -72.6), (-1.8, -71.7), (1.4, -71.7), (2.6, -72.6), (2.8, -74)], [0, .8, 1, 1, .8, 0], 3)], SEAT - .6, SEAT + .2, .15, seg=2)
    lid.append(tab)

    parts = []
    for i, (x, y) in enumerate(SCREWS): parts.append(b.screw(4.7, 1.35, 'torx', deep=.7).turn('z', 17 * i).at(x, y, FLANGE - .42))
    parts.append(b.c(lathe([(1., 0), (.95, -1.4), (0, -1.4)], 18).many([(x, y, FLANGE) for x, y in small]), 'deep'))
    parts.append(b.c(cap([disc(-27.9, -9.2, .95, 20)], FIELD - .3), 'deep'))

    film = plate([LABEL], FIELD, FIELD + .11, .06, seg=1, caps=(False, True))
    film = paper.wrap(film).of('disk-D-label')

    # ---------- отливка ----------
    body = rect(-W / 2, -H / 2, W / 2, H / 2, 3.2, 5)
    rim = rect(-W / 2 + .45, -H / 2 + .45, W / 2 - .45, H / 2 - .45, 2.9, 5)
    case = [plate([body], DECK, SEAT - .05, .5, .5, seg=2)]
    niche = rounded([(-46.6, -80), (46.6, -80), (46.6, -38), (45.4, -35.6), (45.4, -28.6), (46.8, -26), (46.8, 8), (45.2, 9.6), (45.2, 16), (46.8, 17.6), (46.8, 66), (42, 70.4), (-42, 70.4), (-46.8, 66), (-46.8, 17.6), (-45.2, 16), (-45.2, 9.6), (-46.8, 8), (-46.8, -26), (-45.4, -28.6), (-45.4, -35.6), (-46.6, -38)], [0, 0] + [1.2] * 9 + [3, 3] + [1.2] * 9, 3)
    case.append(plate(minus([rim], niche), -12.5, DECK + .2, .0, .45, seg=2, caps=(True, False)))
    # дно ниши: ступица мотора, рёбра, площадки; строится лицом вверх и переворачивается
    down = lambda piece: piece.turn('y', 180)
    deck = [plate([rect(-46.9, -46.8, 46.9, 70.5)], 4, -FLOOR, caps=(False, True))]
    deck.append(lathe([(23.5, -FLOOR), (21.4, 7.2), (20.2, 8.2), (19.4, 8.5), (12.6, 8.5), (12.2, 9.3), (11.4, 9.8), (7.2, 9.8), (6.6, 9.2), (5.6, 9.2)], 72, 30).at(*HUB))
    for a, r1 in ((163, 48), (118, 47), (58, 50), (17, 48), (-14, 46), (205, 46)):
        rib = plate([rounded([(18, -1.7), (r1, -1.1), (r1, 1.1), (18, 1.7)], .3, 1)], -FLOOR - .5, 9.2, .5, seg=2, caps=(False, True))
        deck.append(rib.turn('z', a).at(*HUB))
    deck.append(plate([rounded([(8, 48), (22, 41), (33, 30), (38, 34), (27, 47.5), (12, 55.5)], 2.4, 4)], -FLOOR - .5, 8.6, .8, seg=3, caps=(False, True)))
    deck.append(plate([rounded([(18, 8), (44, 8), (44, -24), (27, -24)], 3, 4)], -FLOOR - .5, 8.0, .8, seg=3, caps=(False, True)))
    deck.append(plate([rounded([(-44, 6), (-28, 6), (-28, -6), (-44, -6)], 2, 3)], -FLOOR - .5, 7.6, .6, seg=2, caps=(False, True)))
    keep = lambda q: q.pick((np.abs(q.p[:, 0].reshape(-1, 3)).max(1) < 47.2) & (q.p[:, 1].reshape(-1, 3).max(1) < 70.8))
    case += [down(keep(q)) for q in deck]
    parts.append(b.c(down(lathe([(5.5, 9.2), (5.5, 10.4), (5.0, 10.8), (3.2, 10.8), (3.0, 10.5), (0, 10.5)], 48).at(*HUB)), 'steel'))
    parts.append(b.c(down(lathe([(3.7, -FLOOR), (3.7, 8.9), (3.3, 9.2), (0, 9.2)], 36).at(-22.2, 28.7)), 'alu'))
    parts.append(b.c(down(plate([rounded(np.array([(-9, -5), (9.5, -5), (9.5, 5), (-9, 5)]) @ [[.80, .60], [-.60, .80]], 3.4, 5)], 7.4, 8.4, .3, seg=2).at(-2.6, -6.6)), 'alu'))
    # точёные торцы бобышек и резьба по бокам
    boss = b.c(lathe([(2.75, 0), (2.75, .12), (2.55, .3), (1.75, .3), (1.45, .05)], 32), 'alu') + b.c(cap([disc(0, 0, 1.6, 24)], .06), 'deep')
    parts += [boss.turn('x', 180).at(e * 47.6, y, -12.5) for e in (-1, 1) for y in (-31.6, 12.6)]
    for y in (-45., -3.4, 56.6):
        parts += [boss.turn('y', 90).at(W / 2 - .46, y, -6.35), boss.turn('y', -90).at(-W / 2 + .46, y, -6.35)]

    # ---------- плата ----------
    faces, wall = mask_edge(plate([np.column_stack([-PLATE[:, 0], PLATE[:, 1]])[::-1]], *PCB, .05, .05, seg=1), 'disk-D-board')
    low = faces.n.reshape(-1, 3, 3)[:, :, 2].mean(1) < 0
    parts += [back.wrap(faces.pick(low), None, (0, 0), 'x'), b.c(faces.pick(~low), 'green'), b.c(wall, 'laminate')]
    for i, (x, y) in enumerate(BOLTS): parts.append(b.screw(6., 1.7, 'torx', dome=.6).turn('z', 25 * i).turn('y', 180).at(-x, y, PCB[0]))
    ribbon = plate([rounded([(-25.4, -3.4), (-17.2, -3.4), (-16.4, 3.0), (-8.6, 7.4), (-5.4, 8.2), (1.6, 13.4), (-5., 21.2), (-12.6, 14.6), (-14.4, 10.8), (-21., 6.4), (-25., 2.6)], [.4, .4, 2, 2, 1.4, 1.4, 1.4, 1.4, 2, 2, 2], 4)], 8.55, 8.75, .06, seg=1, caps=(False, True))
    parts.append(tape.wrap(ribbon).of('disk-D-board').turn('y', 180))

    # ---------- разъёмы ----------
    front = rounded([(-50.4, -12.1), (29.4, -12.1), (29.4, -4.2), (28., -2.95), (-50.4, -2.95)], [.5, .5, .5, .5, .5], 2)
    shell = plate(region(front, rect(13.9, -10.1, 26.3, -3.7, .3, 2), rect(4.7, -10.1, 12.6, -3.7, .3, 2), rect(-42.2, -11.2, .4, -6.1, .4, 2), rect(-46.6, -10.6, -43.6, -4., .2, 1), rect(-49.6, -10.6, -47.2, -4., .2, 1)), 65.2, 73.4, .25, .2, seg=2, hole=.2, caps=(False, True)).face('-y')
    parts += [b.c(shell, 'nylon'), b.c(plate([grow(front, -.1)], 64.6, 66.2, .1, seg=1).face('-y'), 'black')]
    parts.append(sata(b.c, posts=False).at(-17., -67.6, -8.7))
    parts.append(b.c(bar(.56, .56, 65.8, 72.4, top=.16, seg=1).many([(16.3 + i * 2.54, -8.1 + j * 2.54) for i in range(4) for j in range(2)]).face('-y'), 'gold'))
    for x in (28.2, 6.6, -15.7, -49.): parts.append(b.c(bar(2.4, 5.6, -12.1, -11.35, r=.3, top=.12, seg=1, n=1).at(x, -62.6), 'nylon'))
    parts.append(b.c(bar(.4, .7, -12., -11.3).many([(-4.9 - i * 1.27, -64.9) for i in range(7)] + [(-18.7 - i * 1.27, -64.9) for i in range(15)]), 'tin'))
    # мелочь, видная между платой и отливкой с торца
    parts.append(b.chip(14, 14, 1.3).at(20, -52, PCB[1])); parts.append(b.chip(10, 10, 1.2).at(-8, -46, PCB[1]))

    m.mesh('disk-D', join(lid).of('disk-D-lid'), join(case).of('disk-D-case'), film, *parts)
    m.root('disk-D', ('disk-D-body', 'disk-D', (0, 0, 0)))
    return m
