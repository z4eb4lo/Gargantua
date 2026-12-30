"""Kingston KC3000 1 ТБ, M.2 2280: 80 x 22 мм. Этикетка в +z, разъём в +x."""
import numpy as np

from bits import Bits
from kit import BOTTOM, EDGE, TOP, WALL, arc, bar, plate, rect, rounded
from model import Model
from paint import Sheet, blur, noise
from pcb import GOLD, Pcb, mask_edge

T = .8
CHIPS = [(28.3, -.6, 12.1, 16.6, 1.15), (15.9, -.6, 12.1, 16.6, 1.15), (3.4, 2.1, 12.2, 11.4, .98), (-8., 1., 7.8, 12.2, .98), (-18.6, -.6, 12.1, 16.4, 1.15), (-31., -1.8, 12.1, 15.8, 1.15)]
LID = T / 2 + 1.2                              # низ этикетки
FILM = (-33.4, -9.7, 35., 10.2)
BACK, PAPER = (0, 23), (0, 43)                 # места изнанки и бумажной этикетки на общем листе


def row(first, last): return [(38 - n) * .25 for n in range(first, last + 1, 2)]


def board_art():
    """Три вида на одном листе: лицо, изнанка, бумажная этикетка."""
    s = Sheet(-40.6, -11.4, 40.6, 52.2, 22, '#0a0d12', .40)
    p = Pcb(s, '#131922', white='#b9bec0', seed=22)
    rng = p.rng
    for side, at in ((1, 0), (-1, 23)):
        for x, y, w, h in ((-20, 4, 34, 11), (12, -3, 40, 15), (30, 5, 14, 9)): p.pour([rect(x - w / 2, at + y - h / 2, x + w / 2, at + y + h / 2, 1.2, 3)], lift=.012, color='#0c1017')
        for i in range(120):
            x, y = rng.uniform(-37, 35), rng.uniform(-10.3, 10.3)
            if np.hypot(x + side * 40, y) > 4: p.via(x, at + y, .2)
        for i in range(60):
            x, y, l, k = rng.uniform(-36, 26), rng.uniform(-9.5, 9.5), rng.uniform(2, 8), rng.choice([-1, 0, 1])
            j = min(abs(k), 1) * rng.uniform(.4, 1.6)
            for g in range(int(rng.integers(1, 4))): p.track([(x, at + y + g * .3), (x + l * .4, at + y + g * .3), (x + l * .4 + j, at + y + g * .3 + k * j), (x + l, at + y + g * .3 + k * j)], .12)
        # контакты ключа M: сверху нечётные, снизу чётные
        for y in (row(1, 57) + row(67, 75) if side > 0 else row(2, 58) + row(68, 74)):
            x = side * 38.5
            s.box(x, at + y, 2.5, .35, .08, **GOLD, lift=.03)
            if rng.random() < .8: p.track([(side * 37.4, at + y), (side * rng.uniform(34, 36.2), at + y)], .14)
        s.dot(-side * 40, at, 2.75, **GOLD, lift=.03)
    # лицо: площадки программатора и мелкие подписи
    for x, sq in ((-34.4, True), (-36.75, False)):
        if sq: p.pad(x, 9.3, 1.25, 1.25, .05)
        else: s.dot(x, 9.3, .62, color='#1c2430', lift=.02)
        s.dot(x, 9.3, .36, color='#07080a', lift=-.05)
    p.note('E1', -38.7, 8., .7)
    p.note('KC30', -38.8, -8.9, .7, turn=90)
    # изнанка: пустые площадки вдоль кромок
    for i in range(26): p.pad(-26 + i * .74, 23 - 10.0, .3, .32)
    for i in range(12): p.pad(8 + i * .8, 23 + 10.2, .34, .3)
    for i in range(9): p.pad(27 + i * .72, 23 - 10.0, .3, .32)
    for i in range(6): p.pad(38, 23 + 4.2 + i * .8, .32, .4)
    s.lift += noise(s.h, s.w, 4, 23) * .0010
    spec(s)
    return s.mottle(.02, 8, 24, .015)


def spec(s):
    """Бумажная этикетка с оборота."""
    ox, oy = PAPER
    s.box(.6, oy + .5, 71, 17.2, .8, color='#eceeed', rough=.5, metal=0, level=0)
    ink = dict(color='#141416', rough=.46)
    put = lambda t, x, y, cap, font='arialbd.ttf', align='l', **k: s.text(t, x, oy + y, cap, font, align, **{**ink, **k})
    put('Kingston', -33.8, 5.6, 2.2, 'georgiab.ttf', fit=12.2)
    s.dot(-18.7, oy + 6.4, 2.15, color='#2b3190', metal=.75, rough=.3)
    s.dot(-18.7, oy + 6.4, 1.7, .16, color='#6a70c8')
    s.dot(-18.7, oy + 6.4, .8, color='#4a51b4')
    put('WARRANTY VOID IF REMOVED', -15.7, 7.3, 1.08, fit=18.4)
    for i, t in enumerate(('SKC3000S/1024G', '9907477-001.A00G', '50026B7282A5D853', 'EIKF31.6')): put(t, -3.2, 5.05 - i * 2.05, 1.06, 'arial.ttf', 'r', gap=.05)
    a = s.text('1024', -33.6, oy - .9, 2.9, 'arialbi.ttf', fit=10.4, **ink)
    put('GB', -33.6 + a + .4, -.9, 2.9, 'ariali.ttf', fit=5.4)
    s.matrix(.2, oy + .6, 6.1, 31, 20, **ink)
    for i, t in enumerate(('9260748 - 2135', 'DC +3.3V  2.5A', 'TAIWAN')): put(t, 9.7, 5.05 - i * 2.05, 1.06, 'arial.ttf', gap=.05)
    s.dot(31.4, oy + 5.6, 1.9, .5, **ink)
    put('10', 31.4, 4.95, 1.3, 'arialbd.ttf', 'c')
    put('CE', -33.7, -7.2, 4.0, 'GOTHICB.TTF', wide=1.05)
    put('UK', -25.7, -4.7, 1.8); put('CA', -25.7, -7.2, 1.8)
    s.dot(-18.4, oy - 5.2, 1.95, .3, **ink)
    put('10', -18.4, -5.95, 1.5, 'arialbd.ttf', 'c')
    put('FC', -14.6, -4.3, 2.0, 'arialbd.ttf'); put('RoHS', -14.6, -7.1, 1.3)
    put('NVMe', -5.2, -4.4, 2.3, 'arialbi.ttf', wide=1.1); put('EXPRESS', 1.4, -5.6, .82, 'arialbi.ttf')
    put('PCI', 8.3, -3.5, 1.1, 'arialbd.ttf'); put('EXPRESS', 8.3, -5.0, 1.1, 'arialbd.ttf')
    put('CAN ICES-3(B)/NMB-3(B)', -4.2, -7.3, .95, 'arialbd.ttf', fit=17)
    s.box(18.2, oy - 5.1, 4.2, 4.2, 0, .32, **ink); put('KC', 18.2, -6.1, 2.0, 'arialbd.ttf', 'c')
    put('R-R-K98-', 21.4, -4.4, 1.0, 'arial.ttf', gap=.08); put('KC3000', 21.4, -6.3, 1.0, 'arial.ttf', gap=.08)
    s.bin(32.6, oy - 4.0, 1.12, **ink)


def film_art():
    """Чёрная теплораспределяющая этикетка: крупная надпись и рисунок дорожек."""
    s = Sheet(FILM[0] - .2, FILM[1] - .2, FILM[2] + .2, FILM[3] + .2, 28, '#24282f', .33, .72)
    white = dict(color='#e9edf0', rough=.5, metal=0.)
    w = s.text('KC3000', -31.7, -4.75, 3.15, 'consola.ttf', wide=1.02, **white)
    s.text('1024GB  PCIe 4.0 NVMe', -31.6, -7.15, 1.22, 'arialbd.ttf', fit=w + 1.6, **white)
    s.text('Kingston', 33.0, -6.85, 2.2, 'georgiab.ttf', 'r', fit=11.8, **white)
    for x in (-31.5, -29.5):
        for y in (8.65, 6.8): s.dot(x, y, .27, **white)
    at = lambda *q: [(a - 40, 11 - b) for a, b in q]  # точки сняты с фотографии от левого верхнего угла платы
    thin, ring = .17, .42
    paths = [
        (at((26.6, 16.8), (33.8, 16.6), (34.9, 17.6), (42.9, 17.7), (50.7, 10.1), (53, 10.), (54.1, 10.9)), at((34.9, 17.6), (39.2, 17.65)), at((26.2, 16.8))),
        (at((57.9, 11.1), (51.5, 11.06), (46.55, 16.), (46.55, 17.2), (44.3, 19.6)), at((46.55, 17.2), (44.3, 19.6)), at((58.3, 11.1))),
        (at((63.1, 8.4), (58.7, 12.8), (51.6, 12.9), (48.6, 15.8)), at((58.7, 12.8), (56.2, 12.85)), at((63.4, 8.1), (48.3, 16.1))),
        (at((72.1, 10.6), (63.1, 10.8), (59.8, 13.9), (52.2, 14.2), (46.6, 19.7)), at((63.1, 10.8), (65.9, 10.75)), at((72.5, 10.6))),
    ]
    for line, bold, ends in paths:
        s.line(line, thin, **white)
        s.line(bold, .34, **white)
        for x, y in ends: s.dot(x, y, ring, .17, **white)
    # под плёнкой угадываются корпуса микросхем
    bump = np.zeros((s.h, s.w), np.float32)
    for x, y, w, h, t in CHIPS:
        a, X, Y = s.window(x - w / 2, y - h / 2, x + w / 2, y + h / 2)
        if a: bump[a] = t / 1.15
    s.lift += blur(bump, .5 * s.ppm) * .055 + noise(s.h, s.w, 4.5, 31) * .0007 + noise(s.h, s.w, 60, 32) * .003
    s.box((FILM[0] + FILM[2]) / 2, (FILM[1] + FILM[3]) / 2, FILM[2] - FILM[0] - .5, FILM[3] - FILM[1] - .5, 1., .1, color='#2a2f37', alpha=.6)
    return s.mottle(.03, 12, 33, .02)


def shape():
    q = [(-40, -11), (36, -11), (36, -9.925), (40, -9.925), (40, -6.725), (36.5, -6.725), (36.5, -5.525), (40, -5.525), (40, 9.925), (36, 9.925), (36, 11), (-40, 11)]
    notch = [tuple(v) for v in arc(-40, 0, 1.75, 90, -90, 20)]
    return rounded(q + notch, [.15, .15, .3, .3, .25, .6, .6, .25, .3, .3, .15, .15] + [0] * len(notch), 3)


def build(work):
    m = Model('disk_e', 5)
    board, film = board_art(), film_art()
    b = Bits('disk-E-parts', 34, 26, 20)
    m.look('disk-E-board', sheet=board, ao='sheet', depth=1.)
    m.look('disk-E-label', sheet=film, ao='none')
    m.look('disk-E-parts', sheet=b.sheet)

    faces, wall = mask_edge(plate([shape()], -T / 2, T / 2, .05, .05, seg=1), 'disk-E-board')
    k = faces.n.reshape(-1, 3, 3)[:, :, 2].mean(1) > 0
    faces = [board.wrap(faces.pick(k)), board.wrap(faces.pick(~k), None, BACK, 'x')]
    mid = wall.p.reshape(-1, 3, 3).mean(1)
    near = np.hypot(mid[:, 0] + 40, mid[:, 1]) < 1.9
    parts = [b.c(wall.pick(near), 'gold'), b.c(wall.pick(~near), 'core')]

    # микросхемы: подложка, шарики припоя, литой верх
    mark = b.art(12.1, 15.8, [('FB25608UCT1-31', -4.2, 0, 1.0, 'arialbd.ttf', 90), ('Kingston', .5, 0, 1.6, 'georgiab.ttf', 90)], strong=.4)
    for i, (x, y, w, h, t) in enumerate(CHIPS):
        z = T / 2
        parts.append(b.bga(w, h, t, mark if i == 5 else None).at(x, y, z))
        if i not in (2, 3): parts.append(b.c(plate([rect(max(x - w / 2 + .6, FILM[0] + .6), y - h / 2 + .6, x + w / 2 - .6, y + h / 2 - .6)], z + t, LID), 'grey'))  # термопрокладка до этикетки

    # рассыпуха: ряд под нижней кромкой, силовая часть у контроллера, столбики у торцов
    rng = np.random.default_rng(7)
    small, mini = b.c0402().turn('z', 90), b.two(.62, .32, .3, 'mlcc')
    res = b.two(.62, .32, .24, 'black')
    z = T / 2
    row_ = [(33.4 - i * .8, -10.25, z) for i in range(29) if i not in (4, 11, 12, 20)]
    parts += [small.many(row_[::2]), b.r0402().turn('z', 90).many(row_[1::2])]
    for i, x in enumerate((9.6, 8.4, 7.2, 6.0, 4.8)): parts.append(b.c0603('mlcc2' if i % 2 else 'mlcc').turn('z', 90).at(x, -10.0, z))
    parts += [b.c0603('mlcc2').turn('z', 90 * (i % 2)).at(8.8 - i * 1.75, -7.6 - (i % 2) * .4, z) for i in range(4)]
    for x, y in ((1.6, -9.9), (-.8, -9.9)): parts.append(b.c(bar(2.0, 1.6, z, z + .95, r=.2, top=.12, seg=1, n=1), 'ferrite').at(x, y))
    for x, y in ((2.6, -7.3), (-4.6, -9.6), (-4.6, -7.2)): parts.append(b.c(bar(2.4, 2.1, z, z + 1.05, r=.25, top=.15, seg=2, n=1), 'grey').at(x, y))
    parts += [b.chip(3.5, 3.5, .75).at(-1.1, -7.0, z), b.pads(3.5, 3.5, 6, .5).at(-1.1, -7.0, z)]
    parts.append(small.many([(-6.6 - i * .85, -10.2, z) for i in range(7)]))
    parts.append(mini.turn('z', 90).many([(-20 - i * .62, -10.4, z) for i in range(12) if i not in (5, 6)]))
    parts.append(mini.many([(36.15, y + d, z) for y in (8.6, 5.5, 2.5, -.2, -2.7, -8.6) for d in (0, .55)]))
    parts.append(res.turn('z', 90).many([(-38.35, y + i * .85, z) for y in (4.0, -6.2) for i in range(4)]))
    parts.append(mini.turn('z', 90).many([(24 - i * .8, 10.55, z) for i in range(34) if i % 7 not in (3, 4)]))
    parts.append(b.c0603().turn('z', 90).at(11.6, -9.8, z))

    lid = plate([rect(*FILM, 1.1, 4)], LID, LID + .26, .07, .04, seg=2)
    parts.append(b.c(lid.only(WALL, BOTTOM), 'alu'))
    skin = film.wrap(lid.only(TOP, EDGE).pick(lid.only(TOP, EDGE).p.reshape(-1, 3, 3)[:, :, 2].mean(1) > LID + .1)).of('disk-E-label')
    parts.append(b.c(lid.only(EDGE).pick(lid.only(EDGE).p.reshape(-1, 3, 3)[:, :, 2].mean(1) <= LID + .1), 'alu'))

    paper = plate([rect(-36.1, -8.1, 34.9, 9.1, .8, 3)], T / 2, T / 2 + .09, .04, seg=1, caps=(False, True)).turn('y', 180)
    paper = board.wrap(paper, None, PAPER, 'x').of('disk-E-board')
    m.mesh('disk-E', *faces, *parts, skin, paper)
    m.root('disk-E', ('disk-E-body', 'disk-E', (0, 0, 0)))
    return m
