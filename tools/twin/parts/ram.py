"""Память DDR4 UDIMM 8 ГБ 1Rx8: 133.35 x 31.25 мм. Микросхемы в +z, контакты в -y. Планки 1 и 3 — Kingston, 2 и 4 — Samsung."""
import numpy as np

from bits import Bits
from kit import arc, plate, rect, rounded
from model import Model
from paint import Sheet, gather, noise
from pcb import GOLD, Pcb, mask_edge, route

L, H, T = 133.35, 31.25, 1.4
CX = (-57., -44.4, -31.8, -19.2, 19.2, 31.8, 44.4, 57.)   # центры микросхем
CY, CW, CH, CT = 3.3, 7.5, 11., 1.12
AY = -8.35                                                # ряд резисторных сборок
PINS = np.concatenate([-63.325 + .85 * np.arange(77), 7.225 + .85 * np.arange(67)])
SPD = (-2.6, 8.3)
KEY = 4.25                                                # ключ между контактами 77 и 78
KINDS = {
    'kingston': dict(mask='#0e4426', copper='#1b6a3a', seed=61, side=-38.1, chip=[('1JE77', 0, 1.5, 1.15), ('D9WFL', 0, -.3, 1.15), ('M', -2.2, 3.4, 1.0)]),
    'samsung': dict(mask='#0a4230', copper='#146349', seed=83, side=38.1, chip=[('SEC 122', 0, 2.5, .95), ('K4A8G08', 0, 1.1, .95), ('5WE BCWE', 0, -.3, .95), ('DGN1407C', 0, -2.6, .72)]),
}


def floor(x):
    """Нижний край DDR4 выгнут: середина на полмиллиметра ниже краёв."""
    return np.interp(x, [-34.4, -24.2, 30.2, 40.4], [-15.125, -15.625, -15.625, -15.125])


def layout():
    """Где стоит мелочь: сборки, конденсаторы, резисторы — (x, y, поворот)."""
    arrays = [(x + d, AY, 0) for x in CX for d in (-3.1, 0, 3.1)] + [(63.7, y, 90) for y in (5.4, 8.4, 11.4)]
    mids = [(a + b) / 2 for a, b in zip(CX[:-1], CX[1:]) if b - a < 20]
    caps = [(x + d, 9.85, 0) for x in CX for d in (-2.3, 2.3)] + [(x + d, y, 90) for x in mids for d in (-.75, .75) for y in (7.2, -.4)]
    caps += [(-7.4, 9.2, 90), (-6.3, 9.2, 90), (1.0, 9.2, 90), (6.6, 9.8, 0), (8.4, 9.8, 0), (6.6, 8.7, 0), (8.4, 8.7, 0), (11.6, 7.4, 90), (12.7, 7.4, 90), (-12.6, 7.4, 90), (-11.5, 7.4, 90)]
    res = [(-4.9, 5.4, 0), (-3.0, 5.4, 0), (-1.1, 5.4, 0), (2.4, 9.2, 90), (-64.2, 12.6, 90), (-63.1, 12.6, 90)] + [(-12.4 + i * 1.5, -9.6, 90) for i in range(6)] + [(10.0 + i * 1.5, -9.6, 90) for i in range(3)]
    return arrays, caps, res


def face(kind, back=False):
    """Рисунок платы; изнанка рисуется так, как её видят, перевернув планку вокруг вертикали."""
    k, way = KINDS[kind], -1 if back else 1
    s = Sheet(-67, -16, 67, 16, 11 if back else 15, k['mask'], .34)
    p = Pcb(s, k['copper'], hole='#07170e', white='#dfe3dc', high=.03, seed=k['seed'] + back)
    rng = p.rng
    p.pour([rect(-66.1, -11.3, 66.1, 15.1, .6, 2)])
    wires, holes = [], []
    top = lambda x: float(floor(way * x)) + 3.95
    # данные: контакт, сборка, микросхема
    for x in CX if not back else [-q for q in CX]:
        near = np.sort((way * PINS)[np.argsort(np.abs(way * PINS - x))[:14]])[1:13]
        for j, pin in enumerate(near):
            a = x + (j // 4 - 1) * 3.1 + (j % 4 - 1.5) * .5
            wires.append(route((a, AY - .4), (pin, top(pin)), .25))
            b = x + (j - 5.5) * .56
            if back: wires.append(route((a, AY - .4), (b, CY - 4 + (j % 3) * 1.2), .5)); holes.append((b, CY - 4 + (j % 3) * 1.2)); continue
            if j in (4, 7):  # змейка выравнивания длины
                y0, y1, d = AY + .4, CY - CH / 2, .42
                mid = [(a, y0 + .5)] + [(a + (d if i % 2 else -d), y0 + .8 + i * .42) for i in range(9)]
                wires.append([(a, y0)] + mid + [(a, y0 + .8 + 9 * .42), (b, y1)])
            else: wires.append(route((a, AY + .4), (b, CY - CH / 2 + .1), .3))
    # адреса: вложенные уголки от середины к обеим половинам
    centre = np.sort(way * PINS[(PINS > -12.4) & (PINS < 14.6)])
    left, right = centre[centre < way * 1.7], centre[centre >= way * 1.7]
    for group, d in ((left, -1), (right[::-1], 1)):
        for i, x in enumerate(group):
            y, end = -6.6 + i * .62, d * (14.2 - (i % 2) * .55)
            if y > 7: break
            if (end - x) * d < .8: continue
            wires.append([(x, top(x)), (x, y - .5), (x + d * .5, y), (end, y)])
            holes.append((end, y))
    # верхняя шина обходит все микросхемы
    for i in range(11):
        y = 11.0 + i * .34
        j = .9 if i > 5 else 0
        wires.append([(-62.4 + i * .3, y), (-16 - i * .2, y), (-16 - i * .2 + j, y + j * .55), (13 + i * .2, y + j * .55), (13 + i * .2 + j, y), (62.4 - i * .3, y)])
        holes += [(x + (i - 5) * .62, y) for x in CX if (i + int(x)) % 2 == 0]
    for a, b in zip(CX[:-1], CX[1:]):
        if b - a > 20: continue
        for i in range(4):
            x = (a + b) / 2 - 1.65 + i * 1.1
            wires.append([(x, 10.2), (x, 8.6 if i in (1, 2) else 3), (x + .35, 8.25 if i in (1, 2) else 2.65), (x + .35, -5.6)])
            holes += [(x, 10.2), (x + .35, -5.6)]
    for w in wires: s.line(w, .33, color=k['mask'], lift=-.021)
    for w in wires: p.track(w, .14)
    for x, y in holes: p.via(x, y, .25)
    for x, y in zip(rng.uniform(-65, 65, 260), rng.uniform(-11, 14.6, 260)): p.via(x, y, .22)
    # площадки под деталями
    arrays, caps, res = layout()
    if not back:
        def pads(spots, dots, w, h):
            for x, y, turn in spots:
                for a, b in dots:
                    q = (x + a, y + b) if not turn else (x - b, y + a)
                    p.pad(*q, *((w, h) if not turn else (h, w)))
        pads(arrays, [(i * .5 - .75, e * .5) for i in range(4) for e in (-1, 1)], .32, .5)
        pads(caps + res, [(-.52, 0), (.52, 0)], .5, .56)
        for e in (-1, 1):
            for i in range(4): p.pad(SPD[0] + e * 1.5, SPD[1] + (i - 1.5) * .5, .5, .3)
        for i, x in enumerate(CX):
            p.note(f'U{i + 1}', x, 9.85, .85)
            p.corners(x, CY, CW + .5, CH + .5, .9, .12)
        p.note('U9', SPD[0] - 2.7, SPD[1] + 1.4, .8)
        p.note('94V-0', -60.5, -10.2, .85); p.note('E186014', -53.9, -10.2, .85)
        p.note({'kingston': '2207071-1', 'samsung': 'M378A1K43EB2'}[kind], 53.4, 14.35, .85)
    else:
        for i in range(8): p.via(-56 + i * 16, 14.2, .5, True)
        s.text({'kingston': 'DDR4 UDIMM 1Rx8', 'samsung': 'SAMSUNG  M378A1K4'}[kind], 0, 7.4, 1.5, 'arial.ttf', 'c', True, color=k['copper'], lift=.03)
        p.note('PCB 0.8', 58, -9.9, .85)
    # окно маски и контакты
    s.box(0, -14.05, 131, 5.0, 0, color='#2b3517', rough=.6, lift=-.02)
    edge = [(x, float(floor(way * x))) for x in np.linspace(-66, 66, 60)]
    s.line(edge, .5, color='#8d7d4d', rough=.75)
    for x in PINS:
        y = float(floor(x)) + .36
        s.box(way * x, y + 1.75, .61, 3.5, .1, **GOLD, lift=.035)
        s.box(way * x, y + .75, .3, .7, .1, color='#f3d391', rough=.2, lift=-.004)  # след от прошлой установки
    s.lift += noise(s.h, s.w, 5, k['seed'] + 5) * .0012
    return s.mottle(.035, 10, k['seed'] + 6, .02)


def label(kind):
    s = Sheet(-23.6, -4.4, 23.6, 4.4, 24, '#eeefec', .5)
    ink = dict(color='#141416', rough=.46)
    if kind == 'kingston':
        s.text('Kingston', -22.4, 1.75, 1.9, 'georgiab.ttf', fit=11.2, **ink)
        s.text('ACR32D4S2S1ME-8', -9.6, 1.85, 1.62, 'arialbd.ttf', fit=20.2, **ink)
        s.text('8GB 1Rx8 PC4-3200', -22.4, -.75, 1.62, 'arialbd.ttf', fit=21.8, **ink)
        s.text('9905744-066.A00G', 1.0, -.6, 1.0, 'arial.ttf', gap=.05, **ink)
        s.text('0000009614932-P000235   1.2V', -22.4, -2.4, .95, 'arial.ttf', gap=.05, **ink)
        s.text('WARRANTY VOID IF REMOVED', 1.0, -2.4, .84, 'arialbd.ttf', fit=14.6, **ink)
        s.bars(-22.4, -4.0, 21.8, 1.2, 9905, **ink)
        s.text('ASSY IN CHINA (1)', 1.0, -3.8, .8, 'arial.ttf', gap=.04, **ink)
        s.matrix(16.9, -3.7, 5.6, 12, 18, **ink)
        s.bin(20.9, 3.0, .42, **ink)
    else:
        s.text('SAMSUNG', -22.4, 1.55, 2.15, 'ariblk.ttf', fit=15.6, **ink)
        s.text('8GB 1Rx8 PC4-3200AA', -5.4, 1.75, 1.62, 'arialbd.ttf', fit=21.4, **ink)
        s.text('M378A1K43EB2-CWE', -22.4, -.85, 1.72, 'arialbd.ttf', fit=23.0, **ink)
        s.text('UA2-11-1010-A1', 2.4, -.7, 1.1, 'arial.ttf', gap=.05, fit=12.6, **ink)
        s.text('352A0B14  2104   PRODUCT OF CHINA', -22.4, -2.5, .92, 'arial.ttf', gap=.04, **ink)
        s.bars(-22.4, -4.0, 24.5, 1.15, 378, **ink)
        s.text('RoHS', 3.4, -3.5, 1.1, 'arialbd.ttf', **ink); s.text('CE', 8.0, -3.6, 1.3, 'GOTHICB.TTF', **ink)
        s.matrix(16.9, -3.8, 5.7, 78, 20, **ink)
    return s.mottle(.012, 7, 91, .02)


def outline():
    x = np.array([-65.3, -34.4, -24.2, KEY - .8])
    bottom = [(a, float(floor(a))) for a in x] + [(KEY - .8, -11.5), (KEY + .8, -11.5)] + [(a, float(floor(a))) for a in (KEY + .8, 30.2, 40.4, 65.3)]
    side = [(L / 2, -13.9), (L / 2, -7.7), (L / 2 - 2.2, -7.7), (L / 2 - 2.2, -5.3), (L / 2, -5.3)]
    bite = [tuple(q) for q in arc(L / 2 + .25, 1.6, 1.1, 256.9, 103.1, 8)]
    right = side + bite + [(L / 2, H / 2)]
    r = [.3, 0, 0, .35, .79, .79, .35, 0, 0, .3] + [.3, .2, 1.1, 1.1, .2] + [0] * len(bite) + [.7]
    q = bottom + right + [(-a, b) for a, b in right[::-1]]
    return rounded(q, r + r[:9:-1], 3)


def build(work):
    m = Model('ram', 6)
    b = Bits('ram-parts', 34, 22, 20)
    m.look('ram-parts', sheet=b.sheet)
    slab = plate([outline()], -T / 2, T / 2, .07, .07, seg=1).cut('y', -15.175).cut('y', -14.675)
    slab = slab.warp(lambda p: p * np.stack([np.ones(len(p)), np.ones(len(p)), 1 - .42 * np.clip((floor(p[:, 0]) + .45 - p[:, 1]) / .45, 0, 1)], -1))
    arrays, caps, res = layout()
    four, cap_, r_ = b.array(), b.c0402(), b.r0402()
    small = [four.many([(x, y, T / 2, a) for x, y, a in arrays]), cap_.many([(x, y, T / 2, a) for x, y, a in caps]), r_.many([(x, y, T / 2, a) for x, y, a in res])]
    small.append(b.chip(2.0, 3.0, .75, b.art(2.0, 3.0, [('34', 0, .5, .7), ('TS', 0, -.6, .7)])).at(*SPD, T / 2))

    for kind, k in KINDS.items():
        front, rear, paper = face(kind), face(kind, True), label(kind)
        look = m.look(f'ram-{kind}-board', sheet=gather(front, rear, paper), ao='sheet', depth=1.)
        faces, wall = mask_edge(slab, look)
        up = faces.n.reshape(-1, 3, 3)[:, :, 2].mean(1) > 0
        chip = b.bga(CW, CH, CT, b.art(CW, CH, k['chip'], strong=.62, seed=k['seed']))
        # бумага лежит на микросхемах и чуть провисает между ними
        z = T / 2 + CT + .015
        film = plate([rect(-23.6, -4.4, 23.6, 4.4, .5, 3)], z, z + .1, .03, seg=1, caps=(False, True))
        film = paper.wrap(film).at(k['side'], CY).of(look)
        gaps = sorted({round(x + e * (CW / 2 + d), 3) for x in CX for e in (-1, 1) for d in (0, .45, 1.0, 1.7, 2.45) if abs(x + e * (CW / 2 + d) - k['side']) < 23.5})
        for x in gaps: film = film.cut('x', x)
        far = lambda p: np.clip(np.abs(p[:, 0][:, None] - np.array(CX)).min(1) - CW / 2, 0, 2.55)
        film = film.warp(lambda p: p - np.stack([np.zeros(len(p)), np.zeros(len(p)), .1 * (1 - np.cos(np.pi * far(p) / 2.55))], -1), 30)
        m.mesh(f'ram-{kind}', front.wrap(faces.pick(up)), rear.wrap(faces.pick(~up), None, (0, 0), 'x'), b.c(wall, 'laminate'), chip.many([(x, CY, T / 2) for x in CX]), *small, film)
    for i in range(4):
        m.root(f'ram-{i + 1}', (f'ram-{i + 1}-body', f'ram-{list(KINDS)[i % 2]}', (0, 0, 0)))
    return m
